using System.Text.Json;

namespace Konstrui.Engine;

/// <summary>Base type for everything the client throws about the engine.</summary>
public abstract class EngineFailureException : Exception
{
    protected EngineFailureException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// The engine answered and refused the request: bad input, a failed analysis, or a panic it caught.
/// The engine is still running and the next request can go straight through.
/// </summary>
public sealed class EngineException : EngineFailureException
{
    public EngineException(string code, string message, JsonElement? details, EngineStats? stats)
        : base($"{code}: {message}")
    {
        Code = code;
        EngineMessage = message;
        Details = details;
        Stats = stats;
    }

    /// <summary>One of <see cref="EngineErrorCodes"/>.</summary>
    public string Code { get; }

    /// <summary>The engine's own message, without the code.</summary>
    public string EngineMessage { get; }

    /// <summary>Structured diagnostics from the engine, when it sent any.</summary>
    public JsonElement? Details { get; }

    public EngineStats? Stats { get; }
}

/// <summary>The error codes the engine sends.</summary>
public static class EngineErrorCodes
{
    public const string BadRequest = "bad_request";
    public const string UnsupportedVersion = "unsupported_version";
    public const string UnknownMethod = "unknown_method";
    public const string InvalidInput = "invalid_input";
    public const string AnalysisFailed = "analysis_failed";
    public const string InternalPanic = "internal_panic";
    public const string FrameTooLarge = "frame_too_large";
}

/// <summary>The engine process ended (or broke its pipes) while a request was in flight.</summary>
public sealed class EngineCrashedException : EngineFailureException
{
    public EngineCrashedException(string message, int? exitCode, string stderrTail, Exception? inner = null)
        : base(message + (exitCode is int c ? $" (exit code {c})" : "") + (stderrTail.Length > 0 ? $"\nLast engine output:\n{stderrTail}" : ""), inner)
    {
        ExitCode = exitCode;
        StderrTail = stderrTail;
    }

    public int? ExitCode { get; }

    /// <summary>The engine's last lines of stderr, which usually say what went wrong.</summary>
    public string StderrTail { get; }
}

/// <summary>A request ran past <see cref="EngineClientOptions.RequestTimeout"/>. The engine was stopped.</summary>
public sealed class EngineTimeoutException : EngineFailureException
{
    public EngineTimeoutException(TimeSpan timeout, string method)
        : base($"The engine did not answer {method} within {timeout.TotalSeconds:0.###} s, so it was stopped.")
    {
        Timeout = timeout;
        Method = method;
    }

    public TimeSpan Timeout { get; }
    public string Method { get; }
}

/// <summary>The engine could not be started, or did not identify itself as a compatible engine.</summary>
public sealed class EngineStartException : EngineFailureException
{
    public EngineStartException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>The engine sent something that breaks the protocol. The engine was stopped.</summary>
public sealed class EngineProtocolException : EngineFailureException
{
    public EngineProtocolException(string message, Exception? inner = null) : base(message, inner) { }
}
