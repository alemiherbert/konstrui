using System.Threading.Channels;

namespace Konstrui.Engine;

/// <summary>
/// Several engine processes, so independent analyses (load cases, design iterations) run at the
/// same time. Each call goes to whichever engine is free. Each engine still restarts on its own
/// after a crash.
/// </summary>
public sealed class EnginePool : IAsyncDisposable, IDisposable
{
    private readonly EngineClient[] _clients;
    private readonly Channel<EngineClient> _free;
    private int _disposed;

    /// <param name="size">Number of engines. Default: half the processor count, at least 1.</param>
    public EnginePool(EngineClientOptions options, int? size = null)
    {
        var n = size ?? Math.Max(1, Environment.ProcessorCount / 2);
        if (n < 1) throw new ArgumentOutOfRangeException(nameof(size), "A pool needs at least one engine.");
        _clients = Enumerable.Range(0, n).Select(_ => new EngineClient(options)).ToArray();
        _free = Channel.CreateBounded<EngineClient>(n);
        foreach (var c in _clients) _free.Writer.TryWrite(c);
    }

    public int Size => _clients.Length;

    /// <summary>The engines, for inspection (process ids, start counts).</summary>
    public IReadOnlyList<EngineClient> Clients => _clients;

    /// <summary>Starts every engine now, instead of on first use.</summary>
    public Task StartAllAsync(CancellationToken ct = default) => Task.WhenAll(_clients.Select(c => c.StartAsync(ct)));

    /// <summary>Runs <paramref name="work"/> on the next free engine.</summary>
    public async Task<T> RunAsync<T>(Func<EngineClient, Task<T>> work, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        var client = await _free.Reader.ReadAsync(ct).ConfigureAwait(false);
        try
        {
            return await work(client).ConfigureAwait(false);
        }
        finally
        {
            _free.Writer.TryWrite(client);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _free.Writer.TryComplete();
        foreach (var c in _clients) c.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
