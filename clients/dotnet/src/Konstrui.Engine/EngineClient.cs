using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Konstrui.Engine.Model;

namespace Konstrui.Engine;

/// <summary>
/// Talks to one engine process. The engine runs one request at a time, so calls on one client are
/// queued; use <see cref="EnginePool"/> to run several at once.
/// </summary>
/// <remarks>
/// The engine starts on the first call. If it crashes, times out or a call is cancelled, it is
/// stopped, the call throws, and the next call starts a fresh engine
/// (<see cref="EngineClientOptions.RestartAutomatically"/>). An <see cref="EngineException"/> means the
/// engine answered with a refusal and is still running.
/// </remarks>
public sealed class EngineClient : IAsyncDisposable, IDisposable
{
    private const int KeepBufferBytes = 4 << 20;

    private readonly EngineClientOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private EngineProcess? _process;
    private ArrayBufferWriter<byte> _requestBuffer = new(64 * 1024);
    private ulong _nextId;
    private bool _recycleBeforeNext;
    private bool _failed;
    private int _disposed;

    public EngineClient(EngineClientOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.ExecutablePath)) throw new ArgumentException("ExecutablePath is required.", nameof(options));
    }

    /// <summary>What the running engine reported about itself when it started.</summary>
    public EngineInfo? Info { get; private set; }

    /// <summary>How many engine processes this client has started.</summary>
    public int Starts { get; private set; }

    /// <summary>The running engine's process id, or null when none is running.</summary>
    public int? ProcessId => _process?.Id;

    /// <summary>Starts the engine now, instead of on the first call.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { await EnsureStartedAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>Runs an analysis on a model given as raw UTF-8 JSON. The fastest path for big models.</summary>
    /// <param name="method">An engine method, such as <c>linear3d</c> (see <see cref="EngineInfo.Methods"/>).</param>
    /// <param name="inputJson">The analysis input, exactly as the engine reads it.</param>
    public Task<EngineResult> CallAsync(string method, ReadOnlyMemory<byte> inputJson, AnalysisOptions? options = null, CancellationToken ct = default) =>
        SendAsync(method, w => w.WriteRawValue(inputJson.Span, skipInputValidation: true), options, null, ct);

    /// <summary>Runs an analysis on any input that System.Text.Json can write.</summary>
    public Task<EngineResult> CallAsync<TInput>(string method, TInput input, JsonTypeInfo<TInput> inputType, AnalysisOptions? options = null, CancellationToken ct = default) =>
        SendAsync(method, w => JsonSerializer.Serialize(w, input, inputType), options, null, ct);

    /// <summary>Runs an analysis and reads the result into a type.</summary>
    public async Task<TResult> CallAsync<TInput, TResult>(string method, TInput input, JsonTypeInfo<TInput> inputType, JsonTypeInfo<TResult> resultType, AnalysisOptions? options = null, CancellationToken ct = default)
    {
        using var r = await CallAsync(method, input, inputType, options, ct).ConfigureAwait(false);
        return r.Deserialize(resultType);
    }

    /// <summary>Sends a request whose whole <c>params</c> object is given as raw JSON (or null for none).</summary>
    public Task<EngineResult> CallRawAsync(string method, ReadOnlyMemory<byte>? paramsJson, CancellationToken ct = default) =>
        SendAsync(method, null, null, paramsJson is { } p ? w => w.WriteRawValue(p.Span, skipInputValidation: true) : w => w.WriteNullValue(), ct);

    /// <summary>Linear static analysis of a 3D frame model.</summary>
    public Task<LinearResults3D> Linear3dAsync(FrameModel3D model, CancellationToken ct = default) =>
        CallAsync("linear3d", model, EngineJson.Default.FrameModel3D, EngineJson.Default.LinearResults3D, null, ct);

    /// <summary>Second-order (P-delta) analysis of a 3D frame model.</summary>
    public Task<PDeltaResults3D> PDelta3dAsync(FrameModel3D model, int maxIter = 50, double tolerance = 1e-6, CancellationToken ct = default) =>
        CallAsync("pdelta3d", model, EngineJson.Default.FrameModel3D, EngineJson.Default.PDeltaResults3D, new AnalysisOptions { MaxIter = maxIter, Tolerance = tolerance }, ct);

    /// <summary>Linear buckling of a 3D frame model under its applied loads.</summary>
    public Task<BucklingResults3D> Buckling3dAsync(FrameModel3D model, int numModes = 3, CancellationToken ct = default) =>
        CallAsync("buckling3d", model, EngineJson.Default.FrameModel3D, EngineJson.Default.BucklingResults3D, new AnalysisOptions { NumModes = numModes }, ct);

    /// <summary>Natural frequencies and mode shapes of a 3D frame model.</summary>
    public Task<ModalResults3D> Modal3dAsync(ModalInput3D input, int numModes = 6, CancellationToken ct = default) =>
        CallAsync("modal3d", input, EngineJson.Default.ModalInput3D, EngineJson.Default.ModalResults3D, new AnalysisOptions { NumModes = numModes }, ct);

    /// <summary>Checks the engine is answering.</summary>
    public async Task PingAsync(CancellationToken ct = default)
    {
        using var _ = await CallRawAsync("ping", null, ct).ConfigureAwait(false);
    }

    private async Task<EngineResult> SendAsync(string method, Action<Utf8JsonWriter>? writeInput, AnalysisOptions? options, Action<Utf8JsonWriter>? writeParams, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        ArgumentException.ThrowIfNullOrEmpty(method);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_recycleBeforeNext && _process != null)
            {
                Log($"recycling engine {_process.Id}: it held more memory than allowed");
                StopProcess(graceful: true);
            }
            _recycleBeforeNext = false;
            await EnsureStartedAsync(ct).ConfigureAwait(false);
            var result = await ExchangeAsync(_process!, method, writeInput, options, writeParams, _options.RequestTimeout, ct).ConfigureAwait(false);
            if (_options.RecycleAboveBytes is long limit && result.Stats?.RssBytes is long rss && rss > limit) _recycleBeforeNext = true;
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureStartedAsync(CancellationToken ct)
    {
        if (_process is { } p)
        {
            if (!p.HasExited) return;
            // It ended between calls (killed from outside, or a crash after its last answer).
            Log($"engine {p.Id} had exited (code {p.ExitCode?.ToString() ?? "unknown"})");
            StopProcess(graceful: false);
            _failed = true;
        }
        if (_failed && !_options.RestartAutomatically && Starts > 0)
            throw new EngineCrashedException("The engine stopped earlier and automatic restart is off.", null, "");

        var process = EngineProcess.Start(_options);
        Starts++;
        try
        {
            using var info = await ExchangeAsync(process, "engine.info", null, null, w => w.WriteNullValue(), _options.StartupTimeout, ct).ConfigureAwait(false);
            var parsed = info.Deserialize(EngineJson.Default.EngineInfo);
            if (parsed.Protocol != Protocol.Name || parsed.ProtocolVersion != Protocol.Version)
                throw new EngineStartException($"{_options.ExecutablePath} speaks {parsed.Protocol} v{parsed.ProtocolVersion}; this client needs {Protocol.Name} v{Protocol.Version}.");
            Info = parsed;
        }
        catch (OperationCanceledException)
        {
            process.Dispose();
            throw;
        }
        catch (EngineStartException)
        {
            process.Dispose();
            throw;
        }
        catch (Exception e)
        {
            var tail = process.StderrTail(waitForEnd: true);
            process.Dispose();
            throw new EngineStartException($"The engine at {_options.ExecutablePath} started but did not answer properly: {e.Message}" + (tail.Length > 0 ? $"\nLast engine output:\n{tail}" : ""), e);
        }
        _process = process;
        _failed = false;
        Log($"engine {process.Id} started ({Info?.EngineVersion})");
    }

    /// <summary>One request and its answer. Any failure other than a refusal stops the process.</summary>
    private async Task<EngineResult> ExchangeAsync(EngineProcess process, string method, Action<Utf8JsonWriter>? writeInput, AnalysisOptions? options, Action<Utf8JsonWriter>? writeParams, TimeSpan timeout, CancellationToken ct)
    {
        var id = ++_nextId;
        ReadOnlyMemory<byte> frame;
        try
        {
            Protocol.WriteRequest(_requestBuffer, id, method, writeInput, options, writeParams);
            frame = Protocol.Finish(_requestBuffer);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            TrimRequestBuffer();
            throw new ArgumentException($"Could not write the request for {method}: {e.Message}", e);
        }
        if (frame.Length - 4 > _options.MaxRequestBytes)
        {
            TrimRequestBuffer();
            throw new ArgumentException($"The request is {frame.Length - 4} bytes, more than the {_options.MaxRequestBytes} allowed (EngineClientOptions.MaxRequestBytes).");
        }

        using var timer = timeout == Timeout.InfiniteTimeSpan ? new CancellationTokenSource() : new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
        // Pipe reads on Windows don't always honour cancellation, so stopping the process is what
        // actually ends a stuck read.
        await using var stop = linked.Token.Register(process.Kill);

        byte[]? buffer = null;
        try
        {
            await process.WriteAsync(frame, linked.Token).ConfigureAwait(false);
            TrimRequestBuffer();
            var (buf, length) = await process.ReadAsync(_options.MaxResponseBytes, linked.Token).ConfigureAwait(false);
            buffer = buf;

            Protocol.Envelope env;
            try
            {
                env = Protocol.ReadEnvelope(buffer.AsSpan(0, length));
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                throw new EngineProtocolException($"The engine sent a response that is not valid JSON: {e.Message} ({Protocol.Preview(buffer.AsSpan(0, length))})", e);
            }
            if (env.V != Protocol.Version)
                throw new EngineProtocolException($"The engine answered with protocol version {env.V}.");
            if (env.Ok == true)
            {
                if (env.Id != id) throw new EngineProtocolException($"The engine answered request {env.Id} when {id} was expected.");
                if (env.ResultStart < 0) throw new EngineProtocolException("The engine's answer has no result.");
                var result = new EngineResult(buffer, env.ResultStart, env.ResultLength, env.Stats);
                buffer = null;
                return result;
            }
            if (env.Ok == false && env.ErrorCode is { } code)
            {
                if (env.Id != null && env.Id != id) throw new EngineProtocolException($"The engine answered request {env.Id} when {id} was expected.");
                throw new EngineException(code, env.ErrorMessage ?? "", env.ErrorDetails, env.Stats);
            }
            throw new EngineProtocolException($"The engine's answer is neither a result nor an error: {Protocol.Preview(buffer.AsSpan(0, length))}");
        }
        catch (EngineException)
        {
            throw; // A refusal: the engine is fine.
        }
        catch (Exception e)
        {
            TrimRequestBuffer();
            process.Kill();
            if (ReferenceEquals(process, _process)) _failed = true;
            if (timer.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                Log($"engine {process.Id} stopped: {method} timed out after {timeout}");
                DropIfCurrent(process);
                throw new EngineTimeoutException(timeout, method);
            }
            if (ct.IsCancellationRequested)
            {
                Log($"engine {process.Id} stopped: {method} was cancelled");
                DropIfCurrent(process);
                throw new OperationCanceledException($"{method} was cancelled and the engine was stopped.", e, ct);
            }
            if (e is EngineProtocolException)
            {
                Log($"engine {process.Id} stopped: {e.Message}");
                DropIfCurrent(process);
                throw;
            }
            var exit = process.WaitForExitCode(TimeSpan.FromSeconds(2));
            var tail = process.StderrTail(waitForEnd: true);
            Log($"engine {process.Id} crashed during {method} (exit code {exit?.ToString() ?? "unknown"})");
            DropIfCurrent(process);
            throw new EngineCrashedException($"The engine stopped while running {method}", exit, tail, e);
        }
        finally
        {
            if (buffer != null) FrameBuffers.Return(buffer);
        }
    }

    private void DropIfCurrent(EngineProcess process)
    {
        if (ReferenceEquals(process, _process))
        {
            _process = null;
            process.Dispose();
        }
    }

    private void TrimRequestBuffer()
    {
        if (_requestBuffer.Capacity > KeepBufferBytes) _requestBuffer = new ArrayBufferWriter<byte>(64 * 1024);
        else _requestBuffer.ResetWrittenCount();
    }

    private void StopProcess(bool graceful)
    {
        var p = _process;
        _process = null;
        if (p == null) return;
        if (graceful) p.Close(TimeSpan.FromSeconds(2));
        p.Dispose();
    }

    private void Log(string line) => _options.Log?.Invoke($"[konstrui-engine] {line}");

    /// <summary>Stops the engine. A call in flight fails with <see cref="EngineCrashedException"/>.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        // Kill first so a call holding the gate finishes promptly, then clean up.
        _process?.Kill();
        if (_gate.Wait(TimeSpan.FromSeconds(5)))
        {
            StopProcess(graceful: false);
            _gate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
