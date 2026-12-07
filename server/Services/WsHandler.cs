using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace WebGallery.Services;

/// <summary>
/// Control plane: JSON request/response over a WebSocket, correlated by client `id`.
/// Ops: "drives" (top-level origins), "list" (directory listing, optionally recursive via `flat: true`).
/// Long-running `list` scans run asynchronously and auto-cancel if superseded by a newer `list` request.
/// </summary>
public sealed class WsHandler(PathGuard guard, FileSystemService fs, ILogger<WsHandler> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RunAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var message = new MemoryStream();
        using var sendGate = new SemaphoreSlim(1, 1);
        CancellationTokenSource? activeListCts = null;

        async Task SendAsync(byte[] payload)
        {
            if (socket.State != WebSocketState.Open || ct.IsCancellationRequested) return;
            await sendGate.WaitAsync(ct);
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, ct);
            }
            catch (WebSocketException) { }
            catch (OperationCanceledException) { }
            finally
            {
                sendGate.Release();
            }
        }

        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                message.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        activeListCts?.Cancel();
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                        return;
                    }
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var raw = message.ToArray();
                Dispatch(raw, ct, ref activeListCts, SendAsync);
            }
        }
        finally
        {
            try { activeListCts?.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private void Dispatch(
        byte[] raw,
        CancellationToken connCt,
        ref CancellationTokenSource? activeListCts,
        Func<byte[], Task> sendAsync)
    {
        string id = "";
        string? op = null;
        string? requestedPath = null;
        bool flat = false;

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            id = root.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
            op = root.TryGetProperty("op", out var opEl) ? opEl.GetString() : null;
            requestedPath = root.TryGetProperty("path", out var pEl) ? pEl.GetString() : null;
            flat = root.TryGetProperty("flat", out var fEl) && fEl.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Invalid WS JSON");
            _ = sendAsync(Error(id, "Malformed JSON request."));
            return;
        }

        switch (op)
        {
            case "drives":
                _ = sendAsync(guard.Configured
                    ? Ok(id, new { entries = fs.GetOrigins(), fullAccess = guard.FullAccess })
                    : Error(id, PathGuard.SetupHint));
                return;

            case "list":
            {
                // Cancel any previous in-flight listing/flatten scan so UI stays snappy
                try { activeListCts?.Cancel(); } catch (ObjectDisposedException) { }
                var scanCts = CancellationTokenSource.CreateLinkedTokenSource(connCt);
                var scanToken = scanCts.Token;
                activeListCts = scanCts;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        var response = HandleList(id, requestedPath, flat, scanToken);
                        await sendAsync(response);
                    }
                    finally
                    {
                        scanCts.Dispose();
                    }
                }, CancellationToken.None);
                return;
            }

            default:
                _ = sendAsync(Error(id, $"Unknown op: {op}"));
                return;
        }
    }

    private byte[] HandleList(string id, string? requested, bool flat, CancellationToken ct)
    {
        try
        {
            var full = guard.Resolve(requested, out var reason);
            if (full is null) return Error(id, reason);

            if (flat)
            {
                var (parent, entries, truncated, scannedDirs) = fs.ListFlat(full, ct);
                return Ok(id, new { path = full, parent, entries, flat = true, truncated, scannedDirs });
            }
            else
            {
                var (parent, entries) = fs.List(full);
                return Ok(id, new { path = full, parent, entries, flat = false, truncated = false, scannedDirs = 1 });
            }
        }
        catch (OperationCanceledException)
        {
            return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                new { id, ok = false, cancelled = true, error = "Cancelled" }, Json));
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "WS list request failed");
            return Error(id, ex is DirectoryNotFoundException or UnauthorizedAccessException
                ? ex.Message
                : "Internal error handling request.");
        }
    }

    private static byte[] Ok(string id, object payload)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms))
        {
            writer.WriteStartObject();
            writer.WriteString("id", id);
            writer.WriteBoolean("ok", true);
            foreach (var prop in JsonSerializer.SerializeToElement(payload, Json).EnumerateObject())
                prop.WriteTo(writer);
            writer.WriteEndObject();
        }
        return ms.ToArray();
    }

    private static byte[] Error(string id, string error) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id, ok = false, error }, Json));
}
