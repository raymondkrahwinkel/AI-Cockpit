using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Cockpit.Plugin.Ssh;

internal sealed class SshConnection : ISshConnection
{
    // The supervisor reads EOF even while a command runs, then wakes both of the client's output pipes.
    private const string RemoteShell = """
        sh -c 'child=
        isolated=false
        if command -v setsid >/dev/null 2>&1; then isolated=true; fi
        while IFS= read -r frame; do
            if [ -n "$child" ]; then wait "$child"; fi
            if "$isolated"; then setsid sh -c "$frame" </dev/null &
            else sh -c "$frame" </dev/null & fi
            child=$!
        done
        if kill -0 %+ 2>/dev/null; then
            if "$isolated"; then kill -TERM "-$child" 2>/dev/null || kill -TERM %+ 2>/dev/null
            else kill -TERM %+ 2>/dev/null; fi
        fi
        printf "\036"
        printf "\036" >&2'
        """;

    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Process? _process;
    private SshFrameReader? _stdout;
    private SshFrameReader? _stderr;
    private Task<SshRunResult>? _pending;
    private long _lastUse;
    private bool _disposed;

    public SshConnection(string host) => Ready = Task.Run(() => _OpenAsync(host));

    public Task Ready { get; }
    public Task Exited => _exited.Task;

    private async Task _OpenAsync(string host)
    {
        try
        {
            Task<SshRunResult> handshake;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var process = new Process { StartInfo = _StartInfo(host), EnableRaisingEvents = true };
                process.Exited += (_, _) => _exited.TrySetResult();
                try
                {
                    process.Start();
                }
                catch (Win32Exception ex)
                {
                    var executable = process.StartInfo.FileName;
                    process.Dispose();
                    throw new IOException($"Could not start the local OpenSSH client '{executable}': {ex.Message}", ex);
                }

                _process = process;
                _stdout = new SshFrameReader(process.StandardOutput.BaseStream);
                _stderr = new SshFrameReader(process.StandardError.BaseStream);
                handshake = _ExchangeAsync(":", handshake: true);
            }

            var result = await handshake.WaitAsync(TimeSpan.FromSeconds(120)).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                throw new IOException(result.ExitCode is null
                    ? $"SSH connection to {host} did not open. Check the host key in known_hosts and the SSH agent. {result.Stderr}".TrimEnd()
                    : $"SSH connection to {host} requires a POSIX shell and base64 on the remote host. {result.Stderr}".TrimEnd());
            }
        }
        catch (TimeoutException ex)
        {
            Dispose();
            throw new IOException($"Opening SSH to {host} timed out waiting for authentication and the remote shell.", ex);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public async Task<SshRunResult> RunAsync(string script, int timeoutSeconds, CancellationToken cancellationToken)
    {
        Task<SshRunResult> run;
        lock (_gate)
        {
            if (_disposed || Exited.IsCompleted)
            {
                throw new IOException("The SSH connection closed. Open a new connection.");
            }

            if (_pending is { IsCompleted: false })
            {
                throw new InvalidOperationException("A command is still running on this SSH connection.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            run = _pending = _ExchangeAsync(script, handshake: false);
        }

        try
        {
            return await run.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException) when (!run.IsCompleted)
        {
            return new SshRunResult("", "", null, Truncated: false, TimedOut: true, StillRunning: true);
        }
        catch (TimeoutException)
        {
            return await run.ConfigureAwait(false);
        }
    }

    private async Task<SshRunResult> _ExchangeAsync(string script, bool handshake)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var body = handshake
            ? "command -v base64 >/dev/null"
            : _ScriptCommand(script);
        var command = $"{body}; status=$?; printf '\\036{nonce} %s\\n' \"$status\"; printf '\\036{nonce}\\n' >&2\n";
        var stdout = _stdout!.ReadAsync($"\u001e{nonce} ", readExitCode: true);
        var stderr = _stderr!.ReadAsync($"\u001e{nonce}\n", readExitCode: false);

        try
        {
            var input = _process!.StandardInput.BaseStream;
            await Task.WhenAll(_WriteAsync(input, command), stdout, stderr).ConfigureAwait(false);
            var output = await stdout.ConfigureAwait(false);
            var errors = await stderr.ConfigureAwait(false);
            if (!handshake && (!output.Complete || !errors.Complete))
            {
                throw new IOException($"The SSH connection closed before the command finished. {errors.Text}".TrimEnd());
            }

            return new SshRunResult(output.Text, errors.Text, output.Complete && errors.Complete ? output.ExitCode : null,
                output.Truncated || errors.Truncated);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            Dispose();
            throw new IOException("The SSH connection closed or its output could not be read.", ex);
        }
        finally
        {
            lock (_gate)
            {
                _lastUse = Stopwatch.GetTimestamp();
            }
        }
    }

    private static async Task _WriteAsync(Stream input, string command)
    {
        await input.WriteAsync(Encoding.UTF8.GetBytes(command)).ConfigureAwait(false);
        await input.FlushAsync().ConfigureAwait(false);
    }

    private static string _ScriptCommand(string script)
    {
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
        // A trailing sentinel preserves the script's final newlines through shell command substitution.
        return $$"""if ck_script=$(printf %s '{{encoded}}' | base64 -d && printf .); then sh -c "${ck_script%.}" </dev/null; else false; fi""";
    }

    private static ProcessStartInfo _StartInfo(string host)
    {
        var start = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe")
                : "ssh",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        string[] arguments =
        [
            "-T", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", "UpdateHostKeys=no",
            "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=3",
            "-o", "ControlPath=none", "-o", "ClearAllForwardings=yes", "-o", "ForwardAgent=no",
            "--", host, RemoteShell,
        ];
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    public bool TryExpire(TimeSpan idle)
    {
        lock (_gate)
        {
            if (_disposed || _pending is { IsCompleted: false } || Stopwatch.GetElapsedTime(_lastUse) < idle)
            {
                return false;
            }

            Dispose();
            return true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_process is { } process)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                }
                finally
                {
                    process.Dispose();
                    _process = null;
                }
            }

            _exited.TrySetResult();
        }
    }
}

internal sealed class SshFrameReader(Stream stream)
{
    private const int OutputLimit = 64 * 1024;
    private readonly byte[] _buffer = new byte[4096];
    private int _offset;
    private int _length;

    public async Task<Frame> ReadAsync(string marker, bool readExitCode)
    {
        var prefix = Encoding.ASCII.GetBytes(marker);
        using var output = new MemoryStream();
        var matched = 0;
        var truncated = false;
        var exitCode = "";
        while (true)
        {
            if (_offset == _length)
            {
                _length = await stream.ReadAsync(_buffer).ConfigureAwait(false);
                _offset = 0;
                if (_length == 0)
                {
                    for (var i = 0; i < Math.Min(matched, prefix.Length); i++)
                    {
                        _Append(prefix[i]);
                    }

                    return _Result(complete: false, code: null);
                }
            }

            var value = _buffer[_offset++];
            if (matched == prefix.Length)
            {
                if (value == '\n' && int.TryParse(exitCode, NumberStyles.None, CultureInfo.InvariantCulture, out var code))
                {
                    return _Result(complete: true, code);
                }

                if (exitCode.Length == 3 || value is < (byte)'0' or > (byte)'9')
                {
                    throw new IOException("The remote shell returned an invalid SSH command status marker.");
                }

                exitCode += (char)value;
                continue;
            }

            if (value == prefix[matched])
            {
                matched++;
                if (matched == prefix.Length && !readExitCode)
                {
                    return _Result(complete: true, code: null);
                }

                continue;
            }

            for (var i = 0; i < matched; i++)
            {
                _Append(prefix[i]);
            }

            matched = value == prefix[0] ? 1 : 0;
            if (matched == 0)
            {
                _Append(value);
            }
        }

        void _Append(byte value)
        {
            if (output.Length < OutputLimit)
            {
                output.WriteByte(value);
            }
            else
            {
                truncated = true;
            }
        }

        Frame _Result(bool complete, int? code) => new(
            Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length), truncated, complete, code);
    }

    public sealed record Frame(string Text, bool Truncated, bool Complete, int? ExitCode);
}
