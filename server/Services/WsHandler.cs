using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace WebGallery.Services;

/// <summary>
/// Control plane: JSON request/response over a WebSocket, correlated by client `id`.
/// Ops: "drives" (top-level origins), "list" (directory listing).
/// </summary>
public sealed class WsHandler(PathGuard guard, FileSystemService fs, ILogger<WsHandler> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RunAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var message = new MemoryStream();

        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            message.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                    return;
                }
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            var response = Handle(message.ToArray());
            await socket.SendAsync(response, WebSocketMessageType.Text, endOfMessage: true, ct);
        }
    }

    private byte[] Handle(byte[] raw)
    {
        string id = "";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            id = root.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
            var op = root.TryGetProperty("op", out var opEl) ? opEl.GetString() : null;

            switch (op)
            {
                case "drives":
                    if (!guard.Configured) return Error(id, PathGuard.SetupHint);
                    return Ok(id, new { entries = fs.GetOrigins(), fullAccess = guard.FullAccess });

                case "list":
                {
                    var requested = root.TryGetProperty("path", out var pEl) ? pEl.GetString() : null;
                    var full = guard.Resolve(requested, out var reason);
                    if (full is null) return Error(id, reason);

                    var (parent, entries) = fs.List(full);
                    return Ok(id, new { path = full, parent, entries });
                }

                default:
                    return Error(id, $"Unknown op: {op}");
            }
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "WS request failed");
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
