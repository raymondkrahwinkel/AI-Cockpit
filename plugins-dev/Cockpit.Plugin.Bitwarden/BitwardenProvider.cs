using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Vault;

namespace Cockpit.Plugin.Bitwarden;

// The Bitwarden side of the host's vault hub (AC-2349): connections, each a machine-account token and one Secrets Manager
// project it reads (AC-2453). All of them live in the provider's one encrypted credential.
internal sealed class BitwardenProvider(BitwardenCli cli, IPluginStorage storage) : IVaultDirectReferenceProvider
{
    private const string Prefix = "bws://";
    internal const int FieldLimit = 64;

    // Plugin storage mirrors "some connection allows writes", so CanWrite stays synchronous; before AC-2453 it was the one flag.
    internal const string AllowWritesKey = "allowAgentWrites";

    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _configGate = new(1, 1);

    private IVaultProviderContext _context = UnavailableVaultProviderContext.Instance;

    public string Id => "bitwarden";

    public string DisplayName => "Bitwarden";

    public string ReferenceScheme => "bws";

    public bool CanWrite => storage.Get<bool>(AllowWritesKey) && Availability == VaultAvailability.Available;

    public Task WriteAsync(string name, string? reference, string value, CancellationToken cancellationToken) =>
        _WriteAsync(name, reference, value, null, cancellationToken);

    public Task WriteAsync(string name, string reference, string value, VaultItemVersion expected, CancellationToken cancellationToken) =>
        _WriteAsync(name, reference, value, null, cancellationToken, expected);

    public Task WriteFieldsAsync(string name, string? reference, IReadOnlyDictionary<string, string> fields, CancellationToken cancellationToken) =>
        _WriteAsync(name, reference, null, fields, cancellationToken);

    public Task WriteFieldsAsync(string name, string reference, IReadOnlyDictionary<string, string> fields, VaultItemVersion expected, CancellationToken cancellationToken) =>
        _WriteAsync(name, reference, null, fields, cancellationToken, expected);

    public async Task<VaultItemVersion> GetVersionAsync(string reference, CancellationToken cancellationToken)
    {
        var (connection, id, _) = Locate(reference, await _VaultsAsync(cancellationToken).ConfigureAwait(false));
        using var document = JsonDocument.Parse(await cli.RunAsync(connection.Token, connection.Server, ["secret", "get", id], cancellationToken).ConfigureAwait(false));
        return _Version(connection, document.RootElement);
    }

    private static VaultItemVersion _Version(Connection connection, JsonElement item)
    {
        string revision = item.GetProperty("revisionDate").GetString() ?? throw new BitwardenException("item revision missing");
        string value = item.GetProperty("value").GetString() ?? throw new BitwardenException("item value missing");
        string? note = item.TryGetProperty("note", out var metadata) ? metadata.GetString() : null;
        return new VaultItemVersion(connection.ProjectId + "/" + item.GetProperty("id").GetString(),
            revision + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value + "\0" + note))));
    }

    private async Task _WriteAsync(string name, string? reference, string? value, IReadOnlyDictionary<string, string>? changes, CancellationToken cancellationToken, VaultItemVersion? expected = null)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!CanWrite)
            {
                throw new UnauthorizedAccessException("Agent writes are disabled.");
            }

            var vaults = await _VaultsAsync(cancellationToken).ConfigureAwait(false);
            Connection connection;
            string? id = null;
            string? field = null;
            Dictionary<string, string>? fields = null;
            if (reference is null)
            {
                (connection, name) = CreateTarget(name, vaults.Select(vault => vault.Connection).ToList());
                var secretName = name;
                if (vaults.First(vault => vault.Connection == connection).Secrets.Any(secret => secret.Name == secretName))
                {
                    throw new BitwardenException("item already exists");
                }
            }
            else
            {
                (connection, id, field) = Locate(reference, vaults);
            }

            if (!connection.AllowWrites)
            {
                throw new UnauthorizedAccessException($"Agent writes are disabled for the Bitwarden connection {connection.Label}.");
            }

            if (reference is not null && id is not null)
            {
                string currentJson = await cli.RunAsync(connection.Token, connection.Server, ["secret", "get", id], cancellationToken).ConfigureAwait(false);
                using var current = JsonDocument.Parse(currentJson);
                if (expected is not null && _Version(connection, current.RootElement) != expected)
                {
                    throw new VaultWriteConflictException();
                }
                fields = _Fields(BitwardenCli.ParseValue(currentJson), _DeclaredFields(current.RootElement));
                if ((changes is not null || field is not null) && fields is null)
                {
                    throw new BitwardenException("item is not a field bundle");
                }

                if (fields is not null && changes is null && (field is null || !fields.ContainsKey(field)))
                {
                    throw new BitwardenException("choose an existing field reference");
                }
            }

            if (changes is not null)
            {
                fields ??= new Dictionary<string, string>(StringComparer.Ordinal);
                MergeFields(fields, changes);
            }
            else if (fields is not null && field is not null && value is not null)
            {
                fields[field] = value;
            }

            string storedValue = fields is null ? value ?? throw new BitwardenException("value missing")
                : JsonSerializer.Serialize(new Dictionary<string, object> { ["$cockpitFields"] = 1, ["fields"] = fields });

            if (!CanWrite)
            {
                throw new UnauthorizedAccessException("Agent writes are disabled.");
            }

            var arguments = new List<string> { "secret", reference is null ? "create" : "edit" };
            if (changes is not null && fields is not null)
            {
                arguments.AddRange(["--note", JsonSerializer.Serialize(new { cockpitVaultBundleVersion = 1, fieldNames = fields.Keys.ToArray() })]);
            }

            arguments.AddRange(reference is null ? ["--", name, storedValue, connection.ProjectId]
                : [id ?? throw new BitwardenException("item missing"), "--value=" + storedValue]);
            try
            {
                await cli.RunAsync(connection.Token, connection.Server, arguments, cancellationToken).ConfigureAwait(false);
            }
            catch (BitwardenException exception) when (exception.Reason == "write permission denied")
            {
                throw new UnauthorizedAccessException("The account does not permit writing.");
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    internal static void MergeFields(Dictionary<string, string> fields, IReadOnlyDictionary<string, string> changes)
    {
        if (fields.Keys.Concat(changes.Keys).Distinct(StringComparer.Ordinal).Count() > FieldLimit)
        {
            throw new BitwardenException("field bundle exceeds the supported field limit");
        }

        foreach (var change in changes)
        {
            fields[change.Key] = change.Value;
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
        var connections = await _ConnectionsAsync(cancellationToken).ConfigureAwait(false);
        if (connections.Count == 0)
        {
            return new VaultProviderStatus(VaultProviderState.NotConfigured);
        }

        var failed = (await _CheckAsync(connections, cancellationToken).ConfigureAwait(false)).Where(info => info.Error is not null).ToList();
        if (failed.Count > 0)
        {
            return new VaultProviderStatus(VaultProviderState.Error, Error: string.Join("; ", failed.Select(info => $"{info.Label}: {info.Error}")));
        }

        return new VaultProviderStatus(VaultProviderState.Connected, "machine account", connections is [{ } only]
            ? $"reads one project: {only.ProjectName}"
            : $"{connections.Count} connections: {string.Join(", ", connections.Select(connection => connection.Label))}");
    }

    // Per connection: is its project still readable with its token. One `project list` per distinct token and server.
    private async Task<List<ConnectionInfo>> _CheckAsync(IReadOnlyList<Connection> connections, CancellationToken cancellationToken)
    {
        var readable = new Dictionary<(string Token, string? Server), (HashSet<string>? Ids, string? Error)>();
        foreach (var key in connections.Select(connection => (connection.Token, connection.Server)).Distinct())
        {
            try
            {
                var projects = BitwardenCli.ParseProjects(await cli.RunAsync(key.Token, key.Server, ["project", "list"], cancellationToken).ConfigureAwait(false));
                readable[key] = (projects.Select(project => project.Id).ToHashSet(StringComparer.Ordinal), null);
            }
            catch (BitwardenException exception)
            {
                readable[key] = (null, exception.Shown);
            }
        }

        return connections.Select(connection => readable[(connection.Token, connection.Server)] switch
        {
            (_, { } error) => _Info(connection, error),
            ({ } ids, _) when ids.Contains(connection.ProjectId) => _Info(connection, null),
            _ => _Info(connection, "project no longer readable"),
        }).ToList();
    }

    private static ConnectionInfo _Info(Connection connection, string? error) =>
        new(connection.Label, connection.ProjectName, connection.AllowWrites, error);

    // Only the multi-field writer sets the public note flag; scalar contents never define metadata.
    public async Task<IReadOnlyList<VaultItem>> ListItemsAsync(CancellationToken cancellationToken) =>
        (await ListItemsWithIdsAsync(cancellationToken).ConfigureAwait(false)).Select(entry => entry.Item).ToList();

    public async Task<IReadOnlyList<(VaultItem Item, string? Id)>> ListItemsWithIdsAsync(CancellationToken cancellationToken)
    {
        var connections = await _ConnectionsAsync(cancellationToken).ConfigureAwait(false);
        if (connections.Count == 0)
        {
            throw new BitwardenException("not configured");
        }

        var result = new List<(VaultItem Item, string? Id)>();
        foreach (var connection in connections)
        {
            string json = await cli.RunAsync(connection.Token, connection.Server, ["secret", "list", connection.ProjectId], cancellationToken).ConfigureAwait(false);
            result.AddRange(ItemsWithIdsIn(json, connection, qualifyNames: connections.Count > 1));
        }

        if (result.Select(entry => entry.Item.Reference).Distinct(StringComparer.Ordinal).Count() != result.Count)
        {
            throw new BitwardenException("item or field references are ambiguous");
        }

        return result;
    }

    // References are always bws://<label>/<name>; a label that was a project name keeps the references made before AC-2453.
    internal static IReadOnlyList<VaultItem> ItemsIn(string json, Connection connection, bool qualifyNames = false) =>
        ItemsWithIdsIn(json, connection, qualifyNames).Select(entry => entry.Item).ToList();

    private static IReadOnlyList<(VaultItem Item, string? Id)> ItemsWithIdsIn(string json, Connection connection, bool qualifyNames)
    {
        var secrets = BitwardenCli.ParseSecrets(json);
        using var document = JsonDocument.Parse(json);
        var result = new List<(VaultItem Item, string? Id)>();
        foreach (var secret in secrets)
        {
            JsonElement element = document.RootElement.EnumerateArray().First(item => item.GetProperty("id").GetString() == secret.Id);
            string[]? fields = _DeclaredFields(element);
            string reference = $"{Prefix}{connection.Label}/{secret.Name}";
            string name = qualifyNames ? $"{connection.Label}/{secret.Name}" : secret.Name;
            if (fields is null)
            {
                result.Add((new VaultItem(reference, name), secret.Id));
            }
            else
            {
                result.AddRange(fields.Select(key => (new VaultItem(reference + "#field=" + Uri.EscapeDataString(key), $"{name} · {key}"), (string?)secret.Id)));
            }
        }

        return result;
    }

    public async Task<VaultItem?> DescribeReferenceAsync(string reference, CancellationToken cancellationToken)
    {
        if (!_TryIdReference(reference, out _, out _, out _))
        {
            var items = await ListItemsAsync(cancellationToken).ConfigureAwait(false);
            return items.FirstOrDefault(item => item.Reference == reference);
        }

        try
        {
            var vaults = await _VaultsAsync(cancellationToken).ConfigureAwait(false);
            var (connection, id, field) = Locate(reference, vaults);
            var name = vaults.First(vault => vault.Connection == connection).Secrets.First(secret => secret.Id == id).Name;
            string json = await cli.RunAsync(connection.Token, connection.Server, ["secret", "list", connection.ProjectId], cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var itemId) || itemId.GetString() != id)
                {
                    continue;
                }

                var fields = _DeclaredFields(item);
                if (field is null ? fields is not null : fields?.Contains(field, StringComparer.Ordinal) != true)
                {
                    return null;
                }

                string displayName = vaults.Count > 1 ? $"{connection.Label}/{name}" : name;
                return new VaultItem(reference, field is null ? displayName : $"{displayName} · {field}");
            }

            return null;
        }
        catch (BitwardenException exception)
        {
            throw new ReferenceException(exception.Reason);
        }
    }

    private sealed class ReferenceException(string reason) : VaultProviderException(reason);

    public async Task<string> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        var (connection, id, field) = Locate(reference, await _VaultsAsync(cancellationToken).ConfigureAwait(false));
        string json = await cli.RunAsync(connection.Token, connection.Server, ["secret", "get", id], cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        string stored = BitwardenCli.ParseValue(json);
        return field is null ? stored : _Fields(stored, _DeclaredFields(document.RootElement))?.GetValueOrDefault(field) ?? throw new BitwardenException("field missing");
    }

    private static string[]? _DeclaredFields(JsonElement item)
    {
        if (!item.TryGetProperty("note", out var note) || note.ValueKind != JsonValueKind.String || note.GetString() is not { } text)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (!document.RootElement.TryGetProperty("cockpitVaultBundleVersion", out var version) || version.GetInt32() != 1)
            {
                return null;
            }

            string[]? names = document.RootElement.GetProperty("fieldNames").Deserialize<string[]>();
            return names is { Length: > 0 and <= FieldLimit } && names.Distinct(StringComparer.Ordinal).Count() == names.Length
                && names.All(name => name is { Length: > 0 and <= 64 } && char.IsAsciiLetter(name[0])
                    && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-')) ? names : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    private static Dictionary<string, string>? _Fields(string value, string[]? declared)
    {
        if (declared is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            Dictionary<string, string>? result = document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("$cockpitFields", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number) && number == 1
                && document.RootElement.TryGetProperty("fields", out var fields)
                ? fields.Deserialize<Dictionary<string, string>>() : null;
            return result is not null && result.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(declared)
                ? result : throw new BitwardenException("bundle does not match declared field metadata");
        }
        catch (JsonException)
        {
            throw new BitwardenException("invalid declared field bundle");
        }
    }

    // Every secret a reference can mean, over all connections: bws://<label or project id>/<name> in that connection, and the
    // whole rest as a plain name in each. Exactly one hit resolves; more is refused, so a secret never comes from the wrong vault.
    internal static (Connection Connection, string Id, string? Field) Locate(string reference, IReadOnlyList<(Connection Connection, IReadOnlyList<(string Id, string Name)> Secrets)> vaults)
    {
        if (!reference.StartsWith(Prefix, StringComparison.Ordinal) || reference.Length == Prefix.Length || reference.Any(char.IsControl))
        {
            throw new BitwardenException("not a bws reference");
        }

        var rest = reference[Prefix.Length..];
        bool byId = _TryIdReference(reference, out var label, out var id, out var field);
        var searched = new List<string>();
        var idHits = new List<(Connection Connection, string Id, string? Field)>();
        bool idExistsOutsideScope = false;
        var hits = new List<(Connection Connection, string Id, string? Field)>();
        foreach (var (connection, secrets) in vaults)
        {
            hits.AddRange(_Matches(rest, connection, secrets));
            var slash = rest.IndexOf('/');
            if (slash > 0 && slash < rest.Length - 1 && _IsNamedBy(connection, rest[..slash]))
            {
                hits.AddRange(_Matches(rest[(slash + 1)..], connection, secrets));
            }

            if (byId)
            {
                var matchingIds = secrets.Where(secret => string.Equals(secret.Id, id, StringComparison.OrdinalIgnoreCase));
                if (label is null || _IsNamedBy(connection, label))
                {
                    searched.Add(connection.Label);
                    idHits.AddRange(matchingIds.Select(secret => (connection, secret.Id, field)));
                }
                else
                {
                    idExistsOutsideScope |= matchingIds.Any();
                }
            }
        }

        if (byId && idHits.Count == 0 && (hits.Count == 0 || idExistsOutsideScope))
        {
            throw new BitwardenException($"secret ID {id} is not readable. Searched Bitwarden connections: {(searched.Count == 0 ? "none" : string.Join(", ", searched))}");
        }

        var all = idHits.Count == 0 ? hits : hits.Union(idHits).ToList();
        return all switch
        {
            [var only] => only,
            [] => throw new BitwardenException("item missing"),
            _ => throw new BitwardenException($"ambiguous reference, use bws://<label>/<name> with one of: {string.Join(", ", all.Select(hit => hit.Connection.Label).Distinct())}"),
        };
    }

    private static bool _TryIdReference(string reference, out string? label, out string id, out string? field)
    {
        label = field = null;
        id = string.Empty;
        if (!reference.StartsWith(Prefix, StringComparison.Ordinal) || reference.Any(char.IsControl))
        {
            return false;
        }

        var rest = reference[Prefix.Length..];
        int separator = rest.LastIndexOf("#field=", StringComparison.Ordinal);
        var target = separator < 0 ? rest : rest[..separator];
        int slash = target.IndexOf('/');
        if (slash == 0 || !Guid.TryParseExact(target[(slash + 1)..], "D", out var guid))
        {
            return false;
        }

        label = slash < 0 ? null : target[..slash];
        id = guid.ToString("D");
        field = separator < 0 ? null : Uri.UnescapeDataString(rest[(separator + 7)..]);
        return true;
    }

    private static IEnumerable<(Connection, string, string?)> _Matches(string name, Connection connection, IReadOnlyList<(string Id, string Name)> secrets)
    {
        var exact = secrets.Where(secret => secret.Name == name).ToList();
        int separator = name.LastIndexOf("#field=", StringComparison.Ordinal);
        if (exact.Count == 0 && separator >= 0)
        {
            string field = Uri.UnescapeDataString(name[(separator + 7)..]);
            return secrets.Where(secret => secret.Name == name[..separator]).Select(secret => (connection, secret.Id, (string?)field)).ToList();
        }

        return exact.Select(secret => (connection, secret.Id, (string?)null)).ToList();
    }

    private static bool _IsNamedBy(Connection connection, string segment) =>
        string.Equals(segment, connection.Label, StringComparison.OrdinalIgnoreCase) || segment == connection.ProjectId;

    // A new item goes to the connection its name starts with (<label>/<name>); a bare name only when there is one connection.
    internal static (Connection Connection, string Name) CreateTarget(string name, IReadOnlyList<Connection> connections)
    {
        var slash = name.IndexOf('/');
        if (slash > 0 && slash < name.Length - 1 && connections.Where(connection => _IsNamedBy(connection, name[..slash])).ToList() is [{ } named])
        {
            return (named, name[(slash + 1)..]);
        }

        return connections is [{ } only]
            ? (only, name)
            : throw new BitwardenException($"choose a connection: name the item <label>/<name> with one of: {string.Join(", ", connections.Select(connection => connection.Label))}");
    }

    private async Task<List<(Connection Connection, IReadOnlyList<(string Id, string Name)> Secrets)>> _VaultsAsync(CancellationToken cancellationToken)
    {
        var connections = await _ConnectionsAsync(cancellationToken).ConfigureAwait(false);
        if (connections.Count == 0)
        {
            throw new BitwardenException("not configured");
        }

        var vaults = new List<(Connection, IReadOnlyList<(string, string)>)>();
        foreach (var connection in connections)
        {
            vaults.Add((connection, BitwardenCli.ParseSecrets(await cli.RunAsync(connection.Token, connection.Server, ["secret", "list", connection.ProjectId], cancellationToken).ConfigureAwait(false))));
        }

        return vaults;
    }

    // What the token can read, with the id and secret count of each project. Stores nothing.
    public async Task<TestReply> TestAsync(string token, string? server, CancellationToken cancellationToken)
    {
        try
        {
            var projects = new List<ProjectInfo>();
            foreach (var (id, name) in BitwardenCli.ParseProjects(await cli.RunAsync(token, server, ["project", "list"], cancellationToken).ConfigureAwait(false)))
            {
                var count = BitwardenCli.ParseSecrets(await cli.RunAsync(token, server, ["secret", "list", id], cancellationToken).ConfigureAwait(false)).Count;
                projects.Add(new ProjectInfo(id, name, count));
            }

            return new TestReply(true, null, projects);
        }
        catch (BitwardenException exception)
        {
            return new TestReply(false, exception.Shown, []);
        }
    }

    // Adds one connection for one project the token reads. One token may back several; a project is connected at most once.
    public async Task<StatusReply> AddAsync(string token, string? server, string projectId, string? label, CancellationToken cancellationToken)
    {
        if (_context.Availability != VaultAvailability.Available)
        {
            return await StatusAsync(cancellationToken).ConfigureAwait(false);
        }

        string? error;
        try
        {
            var project = BitwardenCli.ParseProjects(await cli.RunAsync(token, server, ["project", "list"], cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(candidate => candidate.Id == projectId);
            error = project.Id is null
                ? "the token does not read that project"
                : await _ChangeAsync(connections =>
                {
                    var name = string.IsNullOrWhiteSpace(label) ? project.Name : label.Trim();
                    if (LabelProblem(name, connections) is { } problem)
                    {
                        return (connections, problem);
                    }

                    return connections.Any(connection => connection.ProjectId == project.Id)
                        ? (connections, "that project is already connected")
                        : ([.. connections, new Connection(token, project.Id, project.Name, name, Server: server)], null);
                }, cancellationToken).ConfigureAwait(false);
        }
        catch (BitwardenException exception)
        {
            error = exception.Shown;
        }

        return await StatusAsync(cancellationToken, error).ConfigureAwait(false);
    }

    // Removes the connection here only; nothing in Bitwarden is touched.
    public async Task<StatusReply> RemoveAsync(string label, CancellationToken cancellationToken)
    {
        var error = await _ChangeAsync(connections => (connections.Where(connection => connection.Label != label).ToList(), null), cancellationToken).ConfigureAwait(false);
        return await StatusAsync(cancellationToken, error).ConfigureAwait(false);
    }

    public async Task<StatusReply> SetWritesAsync(string label, bool allow, CancellationToken cancellationToken)
    {
        var error = await _ChangeAsync(connections => (connections.Select(connection => connection.Label == label ? connection with { AllowWrites = allow } : connection).ToList(), null), cancellationToken).ConfigureAwait(false);
        return await StatusAsync(cancellationToken, error).ConfigureAwait(false);
    }

    public async Task<ConnectionInfo?> CheckAsync(string label, CancellationToken cancellationToken)
    {
        var connection = (await _ConnectionsAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(candidate => candidate.Label == label);
        return connection is null ? null : (await _CheckAsync([connection], cancellationToken).ConfigureAwait(false))[0];
    }

    // A label names its connection in references, so it must be unique, also against project ids, and cannot hold a slash.
    internal static string? LabelProblem(string label, IReadOnlyList<Connection> connections)
    {
        if (label.Length is 0 or > 64 || label.Any(character => char.IsControl(character) || character is '/' or '#'))
        {
            return "a label is 1 to 64 characters without / or #";
        }

        return connections.Any(connection => string.Equals(connection.Label, label, StringComparison.OrdinalIgnoreCase) || connection.ProjectId == label)
            ? $"the label {label} is already used; choose another"
            : null;
    }

    public async Task<StatusReply> StatusAsync(CancellationToken cancellationToken, string? error = null)
    {
        var connections = await _ConnectionsAsync(cancellationToken).ConfigureAwait(false);
        var infos = await _CheckAsync(connections, cancellationToken).ConfigureAwait(false);
        var state = connections.Count == 0 ? "NotConfigured" : infos.All(info => info.Error is null) ? "Connected" : "Error";
        return new StatusReply(_context.Availability.ToString(), state, error, infos);
    }

    // Read-modify-write of the one credential, one change at a time. Returns the change's own refusal, or why it was not stored.
    private async Task<string?> _ChangeAsync(Func<List<Connection>, (List<Connection> Connections, string? Error)> change, CancellationToken cancellationToken)
    {
        await _configGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (connections, error) = change([.. await _ConnectionsAsync(cancellationToken).ConfigureAwait(false)]);
            if (error is not null)
            {
                return error;
            }

            if (connections.Count == 0)
            {
                await _context.ClearCredentialAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (!await _context.TryStoreCredentialAsync(JsonSerializer.Serialize(new ConnectionList(connections)), cancellationToken).ConfigureAwait(false))
            {
                return "the vault could not store the connection";
            }

            storage.Set(AllowWritesKey, connections.Any(connection => connection.AllowWrites));
            return null;
        }
        finally
        {
            _configGate.Release();
        }
    }

    private async Task<IReadOnlyList<Connection>> _ConnectionsAsync(CancellationToken cancellationToken) =>
        await _context.ReadCredentialAsync(cancellationToken).ConfigureAwait(false) is { Length: > 0 } stored
            ? ParseConnections(stored, storage.Get<bool>(AllowWritesKey))
            : [];

    // Before AC-2453 the credential held one Connection and the plugin one write flag: that reads as the first and only
    // entry, labelled with its project name so its references stay valid. It is rewritten in the new shape on the next change.
    internal static IReadOnlyList<Connection> ParseConnections(string stored, bool legacyAllowWrites)
    {
        try
        {
            using var document = JsonDocument.Parse(stored);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            if (document.RootElement.TryGetProperty(nameof(ConnectionList.Connections), out _))
            {
                return (document.RootElement.Deserialize<ConnectionList>()?.Connections ?? [])
                    .Where(connection => connection is { Token.Length: > 0, ProjectId.Length: > 0, Label.Length: > 0 })
                    .ToList();
            }

            return document.RootElement.Deserialize<Connection>() is { Token.Length: > 0, ProjectId.Length: > 0 } legacy
                ? [legacy with { Label = legacy.ProjectName, AllowWrites = legacyAllowWrites }]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal sealed record Connection(string Token, string ProjectId, string ProjectName, string Label = "", bool AllowWrites = false, string? Server = null);

    internal sealed record ConnectionList(List<Connection> Connections);
}
