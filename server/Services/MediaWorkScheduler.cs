using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace WebGallery.Services;

/// <summary>
/// Coordinates server-side concurrency and priority between:
///  - High-priority active media playback (/api/media) — runs immediately on Kestrel's ThreadPool
///    and temporarily preempts background thumbnail/metadata workers during playback startup bursts.
///  - Low-priority background STA workers (/api/thumb, /api/meta) — fixed, reusable STA threads
///    running at ThreadPriority.BelowNormal with a LIFO (newest-first) queue so items currently
///    in the user's viewport load first instead of waiting behind 200 scrolled-past items.
///
/// Configured via WEBGALLERY_THUMB_THREADS and WEBGALLERY_META_THREADS ("auto" or numeric count).
/// </summary>
public sealed class MediaWorkScheduler : IDisposable
{
    public int ThumbThreads { get; }
    public int MetaThreads { get; }
    public string ThumbThreadsSpec { get; }
    public string MetaThreadsSpec { get; }

    private int _activeMediaRequests;
    private long _mediaPriorityUntilTicks; // brief startup boost window when a user opens media

    private readonly StaLifoPool _thumbPool;
    private readonly StaLifoPool _metaPool;

    public MediaWorkScheduler(IConfiguration config)
    {
        (ThumbThreads, ThumbThreadsSpec) = ResolveThreadCount(config["WEBGALLERY_THUMB_THREADS"]);
        (MetaThreads, MetaThreadsSpec) = ResolveThreadCount(config["WEBGALLERY_META_THREADS"]);

        _thumbPool = new StaLifoPool("ThumbWorker", ThumbThreads, ShouldThrottleBackground);
        _metaPool = new StaLifoPool("MetaWorker", MetaThreads, ShouldThrottleBackground);
    }

    /// <summary>
    /// Marks a high-priority /api/media request as active. While active (especially during the initial
    /// 350ms startup/seek burst), background thumbnail & metadata workers yield CPU/disk I/O.
    /// </summary>
    public IDisposable EnterHighPriorityMedia()
    {
        Interlocked.Increment(ref _activeMediaRequests);
        var until = DateTime.UtcNow.AddMilliseconds(350).Ticks;
        Interlocked.Exchange(ref _mediaPriorityUntilTicks, until);
        return new MediaLease(this);
    }

    public Task<T> RunThumbAsync<T>(Func<T> work, CancellationToken ct) =>
        _thumbPool.EnqueueAsync(work, ct);

    public Task<T> RunMetaAsync<T>(Func<T> work, CancellationToken ct) =>
        _metaPool.EnqueueAsync(work, ct);

    private bool ShouldThrottleBackground()
    {
        if (Volatile.Read(ref _activeMediaRequests) > 0) return true;
        return DateTime.UtcNow.Ticks < Volatile.Read(ref _mediaPriorityUntilTicks);
    }

    private static (int Count, string Spec) ResolveThreadCount(string? raw)
    {
        var autoCount = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
        if (string.IsNullOrWhiteSpace(raw) || raw.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
            return (autoCount, $"auto ({autoCount} of {Environment.ProcessorCount} logical cores)");

        if (int.TryParse(raw.Trim(), out var n) && n > 0)
        {
            var clamped = Math.Clamp(n, 1, Math.Max(32, Environment.ProcessorCount * 2));
            return (clamped, $"{clamped} (manual)");
        }

        return (autoCount, $"auto ({autoCount} of {Environment.ProcessorCount} logical cores)");
    }

    public void Dispose()
    {
        _thumbPool.Dispose();
        _metaPool.Dispose();
    }

    private sealed class MediaLease(MediaWorkScheduler owner) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                Interlocked.Decrement(ref owner._activeMediaRequests);
        }
    }

    /// <summary>
    /// Fixed pool of BelowNormal-priority STA threads consuming work items in LIFO (newest-first) order.
    /// Cancelled requests are discarded immediately without consuming Shell/GDI+ or disk I/O.
    /// </summary>
    private sealed class StaLifoPool : IDisposable
    {
        private sealed class WorkItem(Action execute, CancellationToken ct, Action onCancel)
        {
            public Action Execute { get; } = execute;
            public CancellationToken Ct { get; } = ct;
            public Action OnCancel { get; } = onCancel;
        }

        private readonly ConcurrentStack<WorkItem> _stack = new();
        private readonly SemaphoreSlim _signal = new(0);
        private readonly CancellationTokenSource _shutdown = new();
        private readonly Func<bool> _shouldThrottle;
        private readonly Thread[] _workers;
        private int _throttledBusy;

        public StaLifoPool(string prefix, int workerCount, Func<bool> shouldThrottle)
        {
            _shouldThrottle = shouldThrottle;
            _workers = new Thread[workerCount];
            for (int i = 0; i < workerCount; i++)
            {
                var idx = i;
                var t = new Thread(() => WorkerLoop(idx))
                {
                    IsBackground = true,
                    Priority = ThreadPriority.Normal,
                    Name = $"{prefix}-{idx + 1}",
                };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                _workers[i] = t;
            }
        }

        public Task<T> EnqueueAsync<T>(Func<T> work, CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
                return Task.FromCanceled<T>(ct);

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var item = new WorkItem(
                execute: () =>
                {
                    if (ct.IsCancellationRequested)
                    {
                        tcs.TrySetCanceled(ct);
                        return;
                    }
                    try { tcs.TrySetResult(work()); }
                    catch (OperationCanceledException) { tcs.TrySetCanceled(ct); }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                },
                ct: ct,
                onCancel: () => tcs.TrySetCanceled(ct));

            _stack.Push(item);
            _signal.Release();
            return tcs.Task;
        }

        private void WorkerLoop(int workerIndex)
        {
            var token = _shutdown.Token;
            var processedSinceCleanup = 0;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (!_signal.Wait(1500, token))
                    {
                        DrainStaMessages();
                        if (processedSinceCleanup > 0)
                        {
                            CoFreeUnusedLibraries();
                            processedSinceCleanup = 0;
                        }
                        continue;
                    }
                }
                catch (OperationCanceledException) { break; }

                if (!_stack.TryPop(out var item)) continue;
                if (item.Ct.IsCancellationRequested)
                {
                    item.OnCancel();
                    continue;
                }

                // When high-priority /api/media playback is active, allow at most 1 background worker
                // to trickle while extra workers pause briefly so disk & CPU stay wide open for video/image.
                if (_shouldThrottle())
                {
                    int waitMs = 0;
                    while (_shouldThrottle() && !item.Ct.IsCancellationRequested && !token.IsCancellationRequested && waitMs < 400)
                    {
                        if (workerIndex == 0 && Volatile.Read(ref _throttledBusy) == 0) break;
                        Thread.Sleep(25);
                        waitMs += 25;
                    }
                    if (item.Ct.IsCancellationRequested)
                    {
                        item.OnCancel();
                        continue;
                    }
                }

                Interlocked.Increment(ref _throttledBusy);
                try { item.Execute(); }
                finally
                {
                    Interlocked.Decrement(ref _throttledBusy);
                    DrainStaMessages();
                    if (++processedSinceCleanup >= 128)
                    {
                        CoFreeUnusedLibraries();
                        processedSinceCleanup = 0;
                    }
                }
            }
        }

        private static void DrainStaMessages()
        {
            while (PeekMessage(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }

        private const uint PM_REMOVE = 0x0001;

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public UIntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
        private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("ole32.dll")]
        private static extern void CoFreeUnusedLibraries();

        public void Dispose()
        {
            _shutdown.Cancel();
            while (_stack.TryPop(out var item)) item.OnCancel();
            _signal.Dispose();
            _shutdown.Dispose();
        }
    }
}
