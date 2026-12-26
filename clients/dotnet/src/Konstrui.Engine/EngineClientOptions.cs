namespace Konstrui.Engine;

/// <summary>How an <see cref="EngineClient"/> starts and watches the engine program.</summary>
public sealed class EngineClientOptions
{
    /// <summary>Path to <c>konstrui-engine.exe</c> (or <c>konstrui-engine</c> on Linux and macOS).</summary>
    public required string ExecutablePath { get; init; }

    /// <summary>Extra command-line arguments, after the ones the client adds itself.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();

    /// <summary>Environment variables set for the engine process.</summary>
    public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Longest a single request may take before the engine is stopped and
    /// <see cref="EngineTimeoutException"/> is thrown. <see cref="Timeout.InfiniteTimeSpan"/> waits forever.
    /// Default: 10 minutes.
    /// </summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Longest the engine may take to start and answer its first request. Default: 15 seconds.</summary>
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Largest request the engine accepts, in bytes; passed to it as <c>--max-frame-bytes</c>.
    /// Default: 1 GiB.
    /// </summary>
    public int MaxRequestBytes { get; init; } = 1 << 30;

    /// <summary>Largest response the client accepts, in bytes. Default: the largest .NET array.</summary>
    public int MaxResponseBytes { get; init; } = Array.MaxLength;

    /// <summary>
    /// Start a fresh engine on the next call after the last one crashed, timed out or was cancelled.
    /// Default: true.
    /// </summary>
    public bool RestartAutomatically { get; init; } = true;

    /// <summary>
    /// When the engine reports more resident memory than this after a request, it is replaced with a
    /// fresh process before the next one, so a single huge model can't keep memory pinned.
    /// Null (the default) never recycles.
    /// </summary>
    public long? RecycleAboveBytes { get; init; }

    /// <summary>How many of the engine's most recent stderr lines to keep for error reports. Default: 200.</summary>
    public int StderrLinesKept { get; init; } = 200;

    /// <summary>Receives one line per lifecycle event (start, exit, restart, recycle). Optional.</summary>
    public Action<string>? Log { get; init; }
}
