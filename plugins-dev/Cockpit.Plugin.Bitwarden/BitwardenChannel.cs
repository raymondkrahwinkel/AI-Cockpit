using System.Text.Json;

namespace Cockpit.Plugin.Bitwarden;

// What the backend and the connect page say to each other over the plugin channel. Never carries a stored token.
internal static class BitwardenChannel
{
    public const string Status = "bitwarden.status";
    public const string Test = "bitwarden.test";
    public const string Add = "bitwarden.add";
    public const string Remove = "bitwarden.remove";
    public const string SetWrites = "bitwarden.set-writes";
    public const string Check = "bitwarden.check";
    public const string OpenSecurity = "bitwarden.open-security";
    public const string InstallCli = "bitwarden.install-cli";
    public const string AvailabilityChanged = "bitwarden.availability";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

internal sealed record TokenRequest(string Token, string? Server = null);

internal sealed record AddRequest(string Token, string ProjectId, string? Label, string? Server = null);

internal sealed record LabelRequest(string Label);

internal sealed record WritesRequest(string Label, bool Allow);

internal sealed record ProjectInfo(string Id, string Name, int Secrets);

// Error is a short reason ("token invalid", "bws CLI missing", "network", ...); Projects is what the token can read.
internal sealed record TestReply(bool Ok, string? Error, List<ProjectInfo> Projects);

// One connection as the page shows it (AC-2453); Error is null while its project is readable with its token.
internal sealed record ConnectionInfo(string Label, string Project, bool AllowWrites, string? Error);

// Availability is the host's (Available / EncryptionOff / Locked); State is NotConfigured / Connected / Error over all
// connections; Error is why the last change was refused.
internal sealed record StatusReply(string Availability, string State, string? Error, List<ConnectionInfo> Connections);
