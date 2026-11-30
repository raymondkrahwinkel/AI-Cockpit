using System.Text.Json;
using System.Text.Json.Nodes;
using Cockpit.Plugins.Abstractions.Vault;

namespace Cockpit.Plugin.OnePassword;

// The 1Password side of the host's vault hub (AC-2348): one service account that reads exactly one vault.
internal sealed class OnePasswordProvider(OnePasswordCli cli, Func<bool> allowAgentWrites) : IVaultDirectReferenceProvider
{
    private const int ItemLimit = 200;

    private readonly SemaphoreSlim _itemsGate = new(1, 1);
    private static readonly TimeSpan ItemCacheDuration = TimeSpan.FromMinutes(3);
    private volatile ItemCache? _items;

    private IVaultProviderContext _context = UnavailableVaultProviderContext.Instance;

    public string Id => "1password";

    public string DisplayName => "1Password";

    public string ReferenceScheme => "op";

    public bool CanWrite => allowAgentWrites() && Availability == VaultAvailability.Available;

    public Task WriteAsync(string name, string? reference, string value, CancellationToken cancellationToken) =>
        _WriteAsync(name, reference, null, value, cancellationToken);

    public Task WriteAsync(string name, string reference, string value, VaultItemVersion expected, CancellationToken cancellationToken) =>
        _WriteAsync(name, reference, null, value, cancellationToken, expected);

    public Task WriteFieldsAsync(string name, string? reference, IReadOnlyDictionary<string, string> fields, CancellationToken cancellationToken) =>
        _WriteAsync(name, reference, fields, null, cancellationToken);

    public Task WriteFieldsAsync(string name, string reference, IReadOnlyDictionary<string, string> fields, VaultItemVersion expected, CancellationToken cancellationToken) =>
        _WriteAsync(name, reference, fields, null, cancellationToken, expected);

    public async Task<VaultItemVersion> GetVersionAsync(string reference, CancellationToken cancellationToken)
    {
        Connection connection = await _ConnectionAsync(cancellationToken).ConfigureAwait(false) ?? throw new OnePasswordException("not configured");
        if (!InVault(reference, connection))
        {
            throw new OnePasswordException("reference outside the connected vault");
        }

        var segments = reference["op://".Length..].Split('/');
        JsonObject item = JsonNode.Parse(await cli.RunAsync(connection.Token,
            ["item", "get", "--vault", connection.VaultId, "--format", "json", "--", segments[1]], cancellationToken).ConfigureAwait(false))?.AsObject()
            ?? throw new OnePasswordException("unexpected response");
        if (_MatchingFields(item, segments)?.Any(field => field["type"]?.GetValue<string>() is "CONCEALED" or "STRING") != true)
        {
            throw new OnePasswordException("writable field not found");
        }

        return _Version(connection, item);
    }

    private static IEnumerable<JsonObject>? _MatchingFields(JsonObject item, string[] segments) =>
        item["fields"]?.AsArray().OfType<JsonObject>().Where(field =>
            (field["id"]?.GetValue<string>() == segments[^1] || field["label"]?.GetValue<string>() == segments[^1])
            && (segments.Length == 3 ? field["section"] is null
                : field["section"]?["id"]?.GetValue<string>() == segments[2] || field["section"]?["label"]?.GetValue<string>() == segments[2]));

    private static VaultItemVersion _Version(Connection connection, JsonObject item) => new(
        connection.VaultId + "/" + (item["id"]?.GetValue<string>() ?? throw new OnePasswordException("item identity missing")),
        item["version"]?.ToJsonString() ?? throw new OnePasswordException("item revision missing"));

    private async Task _WriteAsync(string name, string? reference, IReadOnlyDictionary<string, string>? changes, string? value, CancellationToken cancellationToken, VaultItemVersion? expected = null)
    {
        await _itemsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!CanWrite)
            {
                throw new UnauthorizedAccessException("Agent writes are disabled.");
            }

            Connection connection = await _ConnectionAsync(cancellationToken).ConfigureAwait(false) ?? throw new OnePasswordException("not configured");
            JsonObject item;
            string[] arguments;
            if (reference is null)
            {
                if (OnePasswordCli.ParseItems(await cli.RunAsync(connection.Token, ["item", "list", "--vault", connection.VaultId, "--format", "json"], cancellationToken).ConfigureAwait(false)).Any(item => item.Name == name))
                {
                    throw new OnePasswordException("item already exists; use its reference to update");
                }

                item = new JsonObject
                {
                    ["title"] = name,
                    ["category"] = "PASSWORD",
                    ["fields"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "password", ["label"] = "password", ["type"] = "CONCEALED", ["purpose"] = "PASSWORD", ["value"] = value,
                    }),
                };
                if (changes is not null)
                {
                    item["category"] = "SECURE_NOTE";
                    item["fields"] = new JsonArray(changes.Select(field => (JsonNode)new JsonObject
                    {
                        ["label"] = field.Key, ["type"] = "CONCEALED", ["value"] = field.Value,
                    }).ToArray());
                }

                arguments = ["item", "create", "-", "--vault", connection.VaultId, "--format", "json"];
            }
            else
            {
                if (!InVault(reference, connection))
                {
                    throw new OnePasswordException("reference outside the connected vault");
                }

                string[] segments = reference["op://".Length..].Split('/');
                if (segments.Length is not (3 or 4))
                {
                    throw new OnePasswordException("invalid field reference");
                }

                item = JsonNode.Parse(await cli.RunAsync(connection.Token,
                    ["item", "get", "--vault", connection.VaultId, "--format", "json", "--reveal", "--", segments[1]], cancellationToken).ConfigureAwait(false))?.AsObject()
                    ?? throw new OnePasswordException("unexpected response");
                if (expected is not null && _Version(connection, item) != expected)
                {
                    throw new VaultWriteConflictException();
                }
                var fields = _MatchingFields(item, segments)?.ToList();
                if (changes is null && (fields is not [{ } target] || target["type"]?.GetValue<string>() != "CONCEALED"))
                {
                    throw new OnePasswordException("concealed field not found or not unique");
                }

                if (changes is null)
                {
                    JsonObject selected = fields?.Single() ?? throw new OnePasswordException("field missing");
                    selected["value"] = value;
                }
                else
                {
                    JsonArray allFields = item["fields"]?.AsArray() ?? throw new OnePasswordException("fields missing");
                    foreach (var change in changes)
                    {
                        var matches = allFields.OfType<JsonObject>().Where(field => field["section"] is null
                            && (field["id"]?.GetValue<string>() == change.Key || field["label"]?.GetValue<string>() == change.Key)).ToList();
                        if (matches.Count > 1 || matches.Any(field => field["type"]?.GetValue<string>() is not ("CONCEALED" or "STRING")))
                        {
                            throw new OnePasswordException("field is ambiguous or not a text field");
                        }

                        if (matches.Count == 0)
                        {
                            allFields.Add(new JsonObject { ["label"] = change.Key, ["type"] = "CONCEALED", ["value"] = change.Value });
                        }
                        else
                        {
                            matches[0]["value"] = change.Value;
                        }
                    }
                }
                arguments = ["item", "edit", "--vault", connection.VaultId, "--format", "json", "--",
                    item["id"]?.GetValue<string>() ?? throw new OnePasswordException("item id missing")];
            }

            if (!CanWrite)
            {
                throw new UnauthorizedAccessException("Agent writes are disabled.");
            }

            try
            {
                await cli.RunAsync(connection.Token, arguments, cancellationToken, item.ToJsonString()).ConfigureAwait(false);
            }
            finally
            {
                if (_items is { } cache && cache.Matches(connection))
                {
                    _items = null;
                }
            }
        }
        finally
        {
            _itemsGate.Release();
        }
    }

    public void Bind(IVaultProviderContext context) => _context = context;

    public VaultAvailability Availability => _context.Availability;

    public void OpenEncryptionSettings() => _context.OpenEncryptionSettings();

    public event EventHandler? AvailabilityChanged
    {
        add => _context.AvailabilityChanged += value;
        remove => _context.AvailabilityChanged -= value;
    }

    public async Task<VaultProviderStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var status = await StatusAsync(cancellationToken).ConfigureAwait(false);
        return status.State switch
        {
            "Connected" => new VaultProviderStatus(VaultProviderState.Connected, "service account", $"reads one vault: {status.Vault}"),
            "Error" => new VaultProviderStatus(VaultProviderState.Error, Error: status.Error),
            _ => new VaultProviderStatus(VaultProviderState.NotConfigured),
        };
    }

    public async Task<IReadOnlyList<VaultItem>> ListItemsAsync(CancellationToken cancellationToken)
    {
        await _itemsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await _ConnectionAsync(cancellationToken).ConfigureAwait(false) ?? throw new OnePasswordException("not configured");
            if (_items is { } cache && cache.Matches(connection) && cache.ExpiresAt > DateTimeOffset.UtcNow)
            {
                return cache.Items;
            }

            var items = OnePasswordCli.ParseItems(await cli.RunAsync(connection.Token, ["item", "list", "--vault", connection.VaultId, "--format", "json"], cancellationToken).ConfigureAwait(false));
            var result = new List<VaultItem>();
            foreach (var (id, title) in items.Take(ItemLimit))
            {
                var json = await cli.RunAsync(connection.Token, ["item", "get", id, "--vault", connection.VaultId, "--format", "json"], cancellationToken).ConfigureAwait(false);
                result.AddRange(TextFields(title, json, connection.VaultId, id));
            }

            var snapshot = result.AsReadOnly();
            _items = new ItemCache(connection.VaultId, OnePasswordCli.TokenIdentity(connection.Token), DateTimeOffset.UtcNow + ItemCacheDuration, snapshot);
            return snapshot;
        }
        finally
        {
            _itemsGate.Release();
        }
    }

    public async Task<VaultItem?> DescribeReferenceAsync(string reference, CancellationToken cancellationToken)
    {
        var connection = await _ConnectionAsync(cancellationToken).ConfigureAwait(false) ?? throw new OnePasswordException("not configured");
        if (!InVault(reference, connection))
        {
            return null;
        }

        var cache = _items;
        var known = cache is not null && cache.Matches(connection) && cache.ExpiresAt > DateTimeOffset.UtcNow
            ? cache.Items.FirstOrDefault(item => item.Reference == reference) : null;
        return known ?? new VaultItem(reference, reference);
    }

    public async Task<string> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        var connection = await _ConnectionAsync(cancellationToken).ConfigureAwait(false) ?? throw new OnePasswordException("not configured");
        if (!InVault(reference, connection))
        {
            throw new OnePasswordException("reference outside the connected vault");
        }

        var fieldPath = reference[reference.IndexOf('/', "op://".Length)..];
        return await cli.RunAsync(connection.Token, ["read", "--no-newline", $"op://{connection.VaultId}{fieldPath}"], cancellationToken).ConfigureAwait(false);
    }

    // What the token can read, with the item count of each vault. Stores nothing.
    public async Task<TestReply> TestAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            var vaults = new List<VaultInfo>();
            foreach (var (id, name) in OnePasswordCli.ParseVaults(await cli.RunAsync(token, ["vault", "list", "--format", "json"], cancellationToken).ConfigureAwait(false)))
            {
                var count = OnePasswordCli.ParseItems(await cli.RunAsync(token, ["item", "list", "--vault", id, "--format", "json"], cancellationToken).ConfigureAwait(false)).Count;
                vaults.Add(new VaultInfo(name, count));
            }

            await cli.RefreshStatusAsync(token, cancellationToken).ConfigureAwait(false);
            return new TestReply(true, null, vaults);
        }
        catch (OnePasswordException exception)
        {
            return new TestReply(false, exception.Reason, []);
        }
    }

    // Stores the token only when it reads exactly one vault; the page offers no way around that.
    public async Task<StatusReply> ConnectAsync(string token, CancellationToken cancellationToken)
    {
        var availability = _context.Availability;
        if (availability != VaultAvailability.Available)
        {
            return new StatusReply(availability.ToString(), "NotConfigured", null, null);
        }

        try
        {
            var vaults = OnePasswordCli.ParseVaults(await cli.RunAsync(token, ["vault", "list", "--format", "json"], cancellationToken).ConfigureAwait(false));
            if (vaults is not [{ } only])
            {
                return new StatusReply(availability.ToString(), "Error", null, vaults.Count == 0 ? "token reads no vault" : "token reads more than one vault");
            }

            var stored = await _context.TryStoreCredentialAsync(JsonSerializer.Serialize(new Connection(token, only.Id, only.Name)), cancellationToken).ConfigureAwait(false);
            if (stored)
            {
                _items = null;
            }

            return stored
                ? new StatusReply(availability.ToString(), "Connected", only.Name, null)
                : new StatusReply(_context.Availability.ToString(), "NotConfigured", null, null);
        }
        catch (OnePasswordException exception)
        {
            return new StatusReply(availability.ToString(), "Error", null, exception.Reason);
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        await _context.ClearCredentialAsync(cancellationToken).ConfigureAwait(false);
        _items = null;
    }

    public async Task<StatusReply> StatusAsync(CancellationToken cancellationToken)
    {
        var availability = _context.Availability.ToString();
        if (await _ConnectionAsync(cancellationToken).ConfigureAwait(false) is not { } connection)
        {
            return new StatusReply(availability, "NotConfigured", null, null);
        }

        var (error, usage) = cli.Status(connection.Token);
        return new StatusReply(availability, error is null ? "Connected" : "Error", connection.VaultName, error, usage);
    }

    public async Task<StatusReply> RetestAsync(CancellationToken cancellationToken)
    {
        if (await _ConnectionAsync(cancellationToken).ConfigureAwait(false) is { } connection)
        {
            try
            {
                var vaults = OnePasswordCli.ParseVaults(await cli.RunAsync(connection.Token, ["vault", "list", "--format", "json"], cancellationToken).ConfigureAwait(false));
                var healthError = vaults is [{ } only] && only.Id == connection.VaultId
                    ? null : "token does not read only the connected vault";
                await cli.RefreshStatusAsync(connection.Token, cancellationToken, healthError).ConfigureAwait(false);
            }
            catch (OnePasswordException exception)
            {
                return await StatusAsync(cancellationToken).ConfigureAwait(false) with { State = "Error", Error = exception.Reason };
            }
        }

        return await StatusAsync(cancellationToken).ConfigureAwait(false);
    }

    // True when the reference is op://<vault>/<item>/… and the vault segment is the connected vault, by name or id.
    internal static bool InVault(string reference, Connection connection)
    {
        const string Prefix = "op://";
        if (!reference.StartsWith(Prefix, StringComparison.Ordinal) || reference.Any(char.IsControl))
        {
            return false;
        }

        var query = reference.IndexOf('?');
        if (query >= 0 && !reference.AsSpan(query).SequenceEqual("?ssh-format=openssh"))
        {
            return false;
        }

        var segments = (query < 0 ? reference[Prefix.Length..] : reference[Prefix.Length..query]).Split('/');
        return segments.Length is 3 or 4
            && segments.All(segment => segment.Length > 0)
            && (string.Equals(segments[0], connection.VaultName, StringComparison.OrdinalIgnoreCase) || segments[0] == connection.VaultId);
    }

    // Field references and labels only; values stay inside the provider.
    internal static IEnumerable<VaultItem> TextFields(string title, string itemJson, string vaultId, string itemId)
    {
        using var document = JsonDocument.Parse(itemJson);
        if (!document.RootElement.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        bool sshItem = document.RootElement.TryGetProperty("category", out var category)
            && category.ValueKind == JsonValueKind.String && category.ValueEquals("SSH_KEY");
        var found = new List<VaultItem>();
        foreach (var field in fields.EnumerateArray())
        {
            string? fieldType = field.TryGetProperty("type", out var type) ? type.GetString() : null;
            bool sshKey = sshItem && fieldType == "SSHKEY" && field.TryGetProperty("id", out var id) && id.GetString() == "private_key";
            if (!sshKey && fieldType is not ("CONCEALED" or "STRING"))
            {
                continue;
            }

            string? reference = field.TryGetProperty("reference", out var referenceElement) ? referenceElement.GetString() : null;
            if (sshKey)
            {
                string fieldReference = string.IsNullOrEmpty(reference) ? $"op://{vaultId}/{itemId}/private_key" : reference.Split('?', 2)[0];
                reference = fieldReference + "?ssh-format=openssh";
            }

            if (reference is { Length: > 0 })
            {
                var label = field.TryGetProperty("label", out var labelElement) ? labelElement.GetString() : null;
                found.Add(new VaultItem(reference, string.IsNullOrEmpty(label) ? title : $"{title} · {label}"));
            }
        }

        return found;
    }

    private async Task<Connection?> _ConnectionAsync(CancellationToken cancellationToken)
    {
        if (await _context.ReadCredentialAsync(cancellationToken).ConfigureAwait(false) is not { Length: > 0 } stored)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Connection>(stored) is { Token.Length: > 0 } connection ? connection : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal sealed record Connection(string Token, string VaultId, string VaultName);

    private sealed record ItemCache(string VaultId, string TokenIdentity, DateTimeOffset ExpiresAt, IReadOnlyList<VaultItem> Items)
    {
        public bool Matches(Connection connection) => VaultId == connection.VaultId && TokenIdentity == OnePasswordCli.TokenIdentity(connection.Token);
    }
}
