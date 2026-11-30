using System.Collections.Concurrent;

namespace Zenith.World;

/// <summary>
/// <see cref="IChunkStorage"/> that never makes the caller wait on the disk (ADR §41, §124, §168). A put lands in a
/// concurrent map and returns; one worker thread writes what has accumulated as a single atomic batch every
/// <see cref="DrainIntervalMs"/>. A put does not wake the worker: what arrives within one interval is one write, however fast
/// or slow the producer is, and a record waits at most one interval (the crash window ADR §124 bounds). Several puts of one
/// key between drains cost one write (the newest wins).
/// <para/>
/// Reads see their own writes: a pending record is returned from memory, anything else comes from the store on a
/// pool thread. That is why nothing needs to force a drain before a read.
/// </summary>
class WriteBehindStorage : IChunkStorage, IDisposable
{
    /// <summary>Worst-case time a put can sit unwritten before a crash loses it (ADR §124).</summary>
    public const int DrainIntervalMs = 50;

    private readonly IRecordStore _store;
    private readonly ConcurrentDictionary<RecordKey, byte[]> _pending = new();
    private readonly Lock _drainGate = new();
    // Wakes the worker only to stop it; drains run on the interval.
    private readonly AutoResetEvent _signal = new(false);
    private readonly TimeSpan _drainInterval;
    private readonly Thread _worker;
    private volatile bool _stopping;
    private bool _disposed;
    private readonly Action<string>? _report;
    private long _writeFailures;

    /// <summary>Drains that failed since boot (ADR §203); the records they held stayed pending and were retried.</summary>
    public long WriteFailures => Interlocked.Read(ref _writeFailures);

    /// <param name="drainInterval">How often the worker writes what accumulated; <see cref="DrainIntervalMs"/> unless a test needs it longer.</param>
    /// <param name="report">Told when a background drain fails; the worker keeps the records pending and retries with backoff.</param>
    public WriteBehindStorage(IRecordStore store, TimeSpan? drainInterval = null, Action<string>? report = null)
    {
        _store = store;
        _report = report;
        _drainInterval = drainInterval ?? TimeSpan.FromMilliseconds(DrainIntervalMs);
        if (_drainInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(drainInterval), drainInterval, "The drain interval must be positive.");
        _worker = new Thread(Run) { IsBackground = true, Name = "WriteBehind" };
        _worker.Start();
    }

    public ValueTask<byte[]?> GetAsync(RecordKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_pending.TryGetValue(key, out var pending))
            return ValueTask.FromResult<byte[]?>(pending);

        return new ValueTask<byte[]?>(
            Task.Run(() => _pending.TryGetValue(key, out var raced) ? raced : _store.Get(key), cancellationToken));
    }

    public ValueTask PutAsync(RecordKey key, byte[] blob, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_stopping || _disposed, this);
        _pending[key] = blob;
        return ValueTask.CompletedTask;
    }

    public ValueTask FlushAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Drain(durable: true);
        return ValueTask.CompletedTask;
    }

    public bool TryGetProperty(string property, out string value) => _store.TryGetProperty(property, out value);

    private void Run()
    {
        // A failed write (disk full, an I/O error) leaves every record pending: the store throws before anything is removed. The worker
        // reports it and retries, backing off up to 30 s, instead of dying and taking the pending writes with it (ADR §203).
        var wait = _drainInterval;
        while (!_stopping)
        {
            _signal.WaitOne(wait);
            if (_stopping) break; // Dispose drains durably itself
            try
            {
                Drain(durable: false);
                wait = _drainInterval;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Interlocked.Increment(ref _writeFailures);
                wait = TimeSpan.FromMilliseconds(Math.Min(30_000, Math.Max(wait.TotalMilliseconds * 2, 250)));
                _report?.Invoke(
                    $"World storage write failed ({exception.GetType().Name}: {exception.Message}); {_pending.Count} records stay pending, " +
                    $"retrying in {wait.TotalSeconds:0.#} s.");
            }
        }
    }

    private void Drain(bool durable)
    {
        lock (_drainGate)
        {
            if (_pending.IsEmpty && !durable) return;
            var batch = _pending.ToArray();
            _store.Write(batch, durable);

            // Remove only what was written: a newer value put meanwhile stays pending for the next drain.
            foreach (var entry in batch)
                ((ICollection<KeyValuePair<RecordKey, byte[]>>)_pending).Remove(entry);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _stopping = true;
        _signal.Set();
        _worker.Join(TimeSpan.FromSeconds(5));
        Drain(durable: true);
        _store.Dispose();
        _signal.Dispose();
        _disposed = true;
    }
}
