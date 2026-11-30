using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Mcp;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Cockpit.Plugin.Ssh;

internal sealed partial class SshMcpTools(ICockpitHost cockpit, SshConnectionRegistry connections) : IMcpServerInstructions
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Instructions =>
        "For multiple commands to the same SSH host, use ssh_open once and reuse the returned id with ssh_run. " +
        "OpenSSH uses your existing SSH configuration, known_hosts and SSH agent. Close the connection with ssh_close when finished.";

    [McpServerTool(Name = "ssh_open", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Open or reuse the calling local session's SSH connection to a host. Use ssh_run for commands on the returned id.")]
    public Task<string> Open(
        [Description("SSH host or SSH config alias, optionally prefixed with user@. The host key must already be trusted.")] string host,
        CancellationToken cancellationToken) =>
        _CallAsync(() => connections.OpenAsync(cockpit.CurrentMcpCaller, _ValidateHost(host), cancellationToken));

    [McpServerTool(Name = "ssh_run", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [Description("Run a POSIX shell script over an existing SSH connection. Returns stdout, stderr and exit code. One command at a time. A timeout may leave it running.")]
    public Task<string> Run(
        [Description("Connection id returned by ssh_open.")] string id,
        [Description("POSIX shell script. Multiple lines and shell quoting are supported.")] string script,
        [Description("Seconds to wait, from 1 to 600. Default 60.")] int timeoutSeconds = 60,
        CancellationToken cancellationToken = default) =>
        _CallAsync(() =>
        {
            var connection = connections.Get(cockpit.CurrentMcpCaller, id);
            if (timeoutSeconds is < 1 or > 600)
            {
                throw new ArgumentException("Timeout must be between 1 and 600 seconds.");
            }

            return connection.RunAsync(script, timeoutSeconds, cancellationToken);
        });

    [McpServerTool(Name = "ssh_close", ReadOnly = false, Destructive = false, OpenWorld = true)]
    [Description("Close an SSH connection owned by the calling local session.")]
    public Task<string> Close([Description("Connection id returned by ssh_open.")] string id) =>
        _CallAsync(() =>
        {
            connections.Close(cockpit.CurrentMcpCaller, id);
            return Task.FromResult(new { closed = true });
        });

    [McpServerTool(Name = "ssh_list", ReadOnly = true, OpenWorld = false)]
    [Description("List the SSH connections owned by the calling local session.")]
    public Task<string> List() => _CallAsync(() => Task.FromResult(connections.List(cockpit.CurrentMcpCaller)));

    private static async Task<string> _CallAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return JsonSerializer.Serialize(await action().ConfigureAwait(false), Json);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException
                                       or KeyNotFoundException or UnauthorizedAccessException)
        {
            throw new McpException(ex.Message);
        }
    }

    private static string _ValidateHost(string value) =>
        HostPattern().IsMatch(value)
            ? value
            : throw new ArgumentException("Enter an SSH host or config alias, optionally prefixed with user@.");

    [GeneratedRegex(@"\A(?:[a-zA-Z0-9_][a-zA-Z0-9_.-]*@)?[a-zA-Z0-9_:][a-zA-Z0-9_.:-]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex HostPattern();
}
