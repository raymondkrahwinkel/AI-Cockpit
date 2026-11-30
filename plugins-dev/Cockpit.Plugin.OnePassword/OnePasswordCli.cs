using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.ManagedCli;
using Cockpit.Plugins.Abstractions.Vault;

namespace Cockpit.Plugin.OnePassword;

internal sealed class OnePasswordException(string reason, bool limited = false, TimeSpan? retryAfter = null) : VaultProviderException(reason)
{
    public bool Limited { get; } = limited;

    public TimeSpan? RetryAfter { get; } = retryAfter;

    public static OnePasswordException RateLimited(TimeSpan? delay) => new(delay is { } wait
        ? FormattableString.Invariant($"rate-limited (retry in {Math.Ceiling(wait.TotalSeconds)} seconds)")
        : "rate-limited", limited: true, retryAfter: delay);
}

// Runs the official `op` CLI. The service-account token goes only into the child's environment, never into an argument.
internal sealed class OnePasswordCli(ICockpitHost host)
{
    private readonly SemaphoreSlim _requests = new(1, 1);
    private readonly ConcurrentDictionary<string, OnePasswordUsage> _usage = new(StringComparer.Ordinal);
    private string? _executable;

    public event Action? StatusChanged;

    internal static string TokenIdentity(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public (string? Error, UsageReply Usage) Status(string token) => _Usage(token).Snapshot(DateTimeOffset.UtcNow);

    private OnePasswordUsage _Usage(string token) => _usage.GetOrAdd(TokenIdentity(token), static _ => new OnePasswordUsage());

    internal async Task<ManagedCliInstallResult?> FindInstalledAsync(CancellationToken cancellationToken)
    {
        foreach (var candidate in _Candidates())
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                var text = await _RunAsync(candidate, string.Empty, ["--version"], cancellationToken).ConfigureAwait(false);
                if (Version.TryParse(text.Trim(), out var version) && version >= OnePasswordManagedCli.MinimumVersion)
                {
                    return ManagedCliInstallResult.Ok(version.ToString(), Path.GetFullPath(candidate));
                }
            }
            catch (OnePasswordException)
            {
            }
        }

        return null;
    }

    private IEnumerable<string> _Candidates()
    {
        if (host.ResolveManagedCliPath("op") is { Length: > 0 } installed)
        {
            yield return installed;
        }

        var fileName = OperatingSystem.IsWindows() ? "op.exe" : "op";
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate;
            try
            {
                candidate = Path.GetFullPath(Path.Combine(directory.Trim('"'), fileName));
            }
            catch (ArgumentException)
            {
                continue;
            }

            yield return candidate;
        }
    }

    internal async Task<ManagedCliInstallResult> EnsureInstalledAsync(CancellationToken cancellationToken)
    {
        if (await FindInstalledAsync(cancellationToken).ConfigureAwait(false) is { } installed)
        {
            return installed;
        }

        var result = await host.InstallManagedCliAsync("op", cancellationToken).ConfigureAwait(false);
        return result.Success && result.ExecutablePath is { Length: > 0 }
            ? result
            : throw new OnePasswordException("op CLI missing");
    }

    public const string TokenVariable = "OP_SERVICE_ACCOUNT_TOKEN";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public async Task<string> RunAsync(string token, IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? input = null)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new OnePasswordException("token invalid");
        }

        var usage = _Usage(token);
        await _requests.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var backoff = usage.Backoff(DateTimeOffset.UtcNow);
            if (backoff > TimeSpan.Zero)
            {
                throw OnePasswordException.RateLimited(backoff);
            }

            try
            {
                var executable = await _ExecutableAsync(cancellationToken).ConfigureAwait(false);
                usage.CountCall(DateTimeOffset.UtcNow);
                var output = await _RunAsync(executable, token, arguments, cancellationToken, input).ConfigureAwait(false);
                if (usage.SetError(null))
                {
                    StatusChanged?.Invoke();
                }

                return output;
            }
            catch (OnePasswordException exception) when (exception.Limited)
            {
                var failedAt = DateTimeOffset.UtcNow;
                usage.RecordLimit(failedAt, exception.RetryAfter);
                await _RefreshLimitsAsync(usage, token, cancellationToken).ConfigureAwait(false);
                var retryAt = usage.RecordLimit(failedAt, exception.RetryAfter);
                StatusChanged?.Invoke();
                throw OnePasswordException.RateLimited(retryAt - failedAt);
            }
            catch (OnePasswordException exception)
            {
                usage.SetError(exception.Reason);
                StatusChanged?.Invoke();
                throw;
            }
        }
        finally
        {
            _requests.Release();
        }
    }

    public async Task RefreshStatusAsync(string token, CancellationToken cancellationToken, string? healthError = null)
    {
        var usage = _Usage(token);
        await _requests.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            usage.SetHealthError(healthError);
            await _RefreshLimitsAsync(usage, token, cancellationToken).ConfigureAwait(false);
            StatusChanged?.Invoke();
        }
        finally
        {
            _requests.Release();
        }
    }

    private async Task _RefreshLimitsAsync(OnePasswordUsage usage, string token, CancellationToken cancellationToken)
    {
        try
        {
            var executable = await _ExecutableAsync(cancellationToken).ConfigureAwait(false);
            var text = await _RunAsync(executable, token,
                ["service-account", "ratelimit", "--format", "human-readable", "--no-color"], cancellationToken).ConfigureAwait(false);
            usage.ReadLimits(text, DateTimeOffset.UtcNow);
        }
        catch (OnePasswordException)
        {
            // A quota lookup can fail too. Keep the previous snapshot and report the original failure.
        }
    }

    private async Task<string> _ExecutableAsync(CancellationToken cancellationToken)
    {
        if (_executable is not { } executable || !File.Exists(executable))
        {
            _executable = (await EnsureInstalledAsync(cancellationToken).ConfigureAwait(false)).ExecutablePath;
        }

        return _executable ?? throw new OnePasswordException("op CLI missing");
    }

    private static async Task<string> _RunAsync(string executable, string token, IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? input = null)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // A Connect server in the environment would win over the service account; this process must not see one.
        start.Environment.Remove("OP_CONNECT_HOST");
        start.Environment.Remove("OP_CONNECT_TOKEN");
        start.Environment[TokenVariable] = token;
        start.Environment["OP_CACHE"] = "false";

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new OnePasswordException("op CLI missing");
        }
        catch (Win32Exception)
        {
            throw new OnePasswordException("op CLI missing");
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                bool inputSent = true;
                if (input is not null)
                {
                    try
                    {
                        await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token).ConfigureAwait(false);
                        process.StandardInput.Close();
                    }
                    catch (IOException)
                    {
                        inputSent = false;
                    }
                }

                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                if (process.ExitCode != 0)
                {
                    throw Classify(await error.ConfigureAwait(false));
                }

                return inputSent ? await output.ConfigureAwait(false) : throw new OnePasswordException("op failed");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                process.Kill(entireProcessTree: true);
                throw new OnePasswordException("network");
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
        }
    }

    // Maps op's stderr to a short reason; the text itself is never passed on.
    internal static OnePasswordException Classify(string standardError)
    {
        var text = standardError.ToLowerInvariant();
        if (text.Contains("rate-limited") || text.Contains("rate limit") || text.Contains("too many requests"))
        {
            return OnePasswordException.RateLimited(OnePasswordUsage.RetryAfter(standardError));
        }

        if (text.Contains("403") || text.Contains("forbidden") || text.Contains("permission") || text.Contains("read-only") || text.Contains("read only"))
        {
            return new OnePasswordException("write permission denied");
        }

        if (text.Contains("token") || text.Contains("authenticat") || text.Contains("401") || text.Contains("unauthori"))
        {
            return new OnePasswordException("token invalid");
        }

        return new OnePasswordException(text.Contains("network") || text.Contains("dial") || text.Contains("lookup") || text.Contains("timeout") || text.Contains("connect")
            ? "network"
            : "op failed");
    }

    internal static List<(string Id, string Name)> ParseVaults(string json) => _Parse(json, "name");

    internal static List<(string Id, string Name)> ParseItems(string json) => _Parse(json, "title");

    private static List<(string Id, string Name)> _Parse(string json, string nameProperty)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var list = new List<(string, string)>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.TryGetProperty("id", out var id) && element.TryGetProperty(nameProperty, out var name)
                    && id.GetString() is { Length: > 0 } idText && name.GetString() is { Length: > 0 } nameText)
                {
                    list.Add((idText, nameText));
                }
            }

            return list;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new OnePasswordException("unexpected response");
        }
    }
}
