using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;

namespace Konstrui.Engine;

/// <summary>One running engine: the process, its pipes, and the tail of its stderr.</summary>
internal sealed class EngineProcess : IDisposable
{
    private readonly Process _process;
    private readonly Stream _stdin;
    private readonly Stream _stdout;
    private readonly StreamReader _stderrReader;
    private readonly Queue<string> _stderr = new();
    private readonly int _stderrKept;
    private readonly Task _stderrPump;
    private readonly byte[] _header = new byte[4];
    private int _killed;

    private EngineProcess(Process process, int stderrKept)
    {
        _process = process;
        _stderrKept = Math.Max(1, stderrKept);
        _stdin = process.StandardInput.BaseStream;
        _stdout = process.StandardOutput.BaseStream;
        _stderrReader = process.StandardError;
        // The engine must never block on a full stderr pipe, so it is always drained.
        _stderrPump = Task.Run(PumpStderr);
    }

    public int Id => _process.Id;

    public bool HasExited
    {
        get
        {
            try { return _process.HasExited; }
            catch (InvalidOperationException) { return true; }
        }
    }

    public int? ExitCode
    {
        get
        {
            try { return _process.HasExited ? _process.ExitCode : null; }
            catch (InvalidOperationException) { return null; }
        }
    }

    public static EngineProcess Start(EngineClientOptions options)
    {
        var psi = new ProcessStartInfo
        {
            FileName = options.ExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        // Caller's arguments first, so a wrapper (a test's shell script) can take them as its own.
        foreach (var a in options.Arguments) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--max-frame-bytes");
        psi.ArgumentList.Add(options.MaxRequestBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var (k, v) in options.EnvironmentVariables) psi.Environment[k] = v;

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new EngineStartException($"Could not start {options.ExecutablePath}.");
        }
        catch (Win32Exception e)
        {
            throw new EngineStartException($"Could not start the engine at {options.ExecutablePath}: {e.Message}", e);
        }
        catch (FileNotFoundException e)
        {
            throw new EngineStartException($"Could not start the engine at {options.ExecutablePath}: {e.Message}", e);
        }
        if (OperatingSystem.IsWindows()) JobObject.Adopt(process);
        return new EngineProcess(process, options.StderrLinesKept);
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        await _stdin.WriteAsync(frame, ct).ConfigureAwait(false);
        await _stdin.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads one frame into a pooled buffer. Returns the buffer and the body length.</summary>
    public async ValueTask<(byte[] Buffer, int Length)> ReadAsync(int maxBytes, CancellationToken ct)
    {
        await _stdout.ReadExactlyAsync(_header, ct).ConfigureAwait(false);
        var len = BinaryPrimitives.ReadUInt32LittleEndian(_header);
        if (len > (uint)maxBytes)
            throw new EngineProtocolException($"The engine announced a {len}-byte response, more than the {maxBytes} allowed.");
        var buffer = FrameBuffers.Rent((int)len);
        try
        {
            await _stdout.ReadExactlyAsync(buffer.AsMemory(0, (int)len), ct).ConfigureAwait(false);
        }
        catch
        {
            FrameBuffers.Return(buffer);
            throw;
        }
        return (buffer, (int)len);
    }

    private async Task PumpStderr()
    {
        try
        {
            while (await _stderrReader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                lock (_stderr)
                {
                    _stderr.Enqueue(line);
                    while (_stderr.Count > _stderrKept) _stderr.Dequeue();
                }
            }
        }
        catch (Exception)
        {
            // The process went away; whatever was read is kept.
        }
    }

    /// <summary>The last lines the engine wrote to stderr.</summary>
    public string StderrTail(bool waitForEnd = false)
    {
        if (waitForEnd) _stderrPump.Wait(TimeSpan.FromSeconds(2));
        lock (_stderr) return string.Join("\n", _stderr);
    }

    /// <summary>Waits briefly for the process to end and returns its exit code.</summary>
    public int? WaitForExitCode(TimeSpan wait)
    {
        try
        {
            if (_process.WaitForExit(wait)) return _process.ExitCode;
        }
        catch (InvalidOperationException) { }
        catch (SystemException) { }
        return null;
    }

    /// <summary>Stops the engine at once (with any child processes).</summary>
    public void Kill()
    {
        if (Interlocked.Exchange(ref _killed, 1) == 1) return;
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
        catch (NotSupportedException) { }
    }

    /// <summary>Asks the engine to stop by closing its input, then kills it if it doesn't.</summary>
    public void Close(TimeSpan grace)
    {
        try { _stdin.Dispose(); } catch (IOException) { }
        if (WaitForExitCode(grace) is null) Kill();
    }

    public void Dispose()
    {
        Kill();
        try { _process.WaitForExit(2000); } catch (SystemException) { }
        // Process.Dispose leaves the pipes to whoever asked for them. Close them here, so an engine that
        // was stopped does not leave six handles behind until the garbage collector comes by.
        CloseQuietly(_stdin);
        CloseQuietly(_stdout);
        if (_stderrPump.Wait(TimeSpan.FromSeconds(1))) CloseQuietly(_stderrReader);
        _process.Dispose();
    }

    private static void CloseQuietly(IDisposable pipe)
    {
        try { pipe.Dispose(); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { /* its other end is gone */ }
    }
}
