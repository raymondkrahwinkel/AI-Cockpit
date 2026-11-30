using Cockpit.Plugin.Depot.Model;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Files;
using Cockpit.Plugins.Abstractions.Projects;
using Cockpit.Plugin.Depot.Browser;
using Cockpit.Plugin.Depot.Contracts;
using Cockpit.Plugin.Depot.Notes.Live;
using System.Text;
using System.Text.Json;

namespace Cockpit.Plugin.Depot.Files;

internal sealed class DepotFileSourceProvider(ICockpitHost host,
    Func<IReadOnlyList<DepotConnectionRegistration>> connections,
    Func<DepotNoteLive?>? noteLive = null) : IFileSourceProvider
{
    public IReadOnlyList<FileConnection> Connections =>
        [.. connections().Select(c => new FileConnection(c.Id, c.Name, "depot", false))];
    public event EventHandler? ConnectionsChanged;
    private readonly DepotNoteImages _images = new(host, connections);
    public void NotifyChanged()
    {
        _images.Clear();
        ConnectionsChanged?.Invoke(this, EventArgs.Empty);
    }
    public IFileSource Open(string connectionId) => new DepotFileSource(host, connections, connectionId, noteLive, _images);

    public ProjectMemorySourceRegistration WithMemoryFiles(ProjectMemorySourceRegistration registration, DepotConnectionRegistration connection)
    {
        var source = new DepotFileSource(host, connections, connection.Id, noteLive, _images, connection);
        return registration with { ReadAsync = source.ReadMemoryFileAsync, WriteAsync = source.WriteMemoryFileAsync };
    }

    private sealed class DepotFileSource(ICockpitHost host,
        Func<IReadOnlyList<DepotConnectionRegistration>> connections, string connectionId,
        Func<DepotNoteLive?>? noteLive, DepotNoteImages images, DepotConnectionRegistration? expectedConnection = null)
        : IFileSource, ILiveFileSource, IFileImageSource
    {
        public Task<byte[]> ReadImageAsync(FileRef document, string target, CancellationToken cancellationToken) =>
            images.ReadAsync(document, target, cancellationToken);
        public FileSourceCapabilities Capabilities { get; } = new(true, FileSourceChannel.MaxContentBytes);
        public Task<FileReadResult> ReadAsync(FileRef file, CancellationToken cancellationToken) =>
            _RunAsync(async () =>
            {
                var (project, path) = DepotFileRefs.Parse(file, connectionId);
                var connection = _Connection();
                var role = await _AuthorizeAsync(connection, project, false, cancellationToken).ConfigureAwait(false);
                var (text, version, modified, modifiedBy) = await _ReadTextAsync(connection, project, path, cancellationToken).ConfigureAwait(false);
                var bytes = Encoding.UTF8.GetBytes(text);
                if (bytes.Length > FileSourceChannel.MaxContentBytes)
                {
                    throw new FileSourceException(FileSourceErrorKind.TooLarge, "This file is too large to edit in Cockpit.");
                }
                return new FileReadResult(new MemoryStream(bytes, writable: false), version, bytes.LongLength, modified, "text/markdown")
                {
                    CanWrite = role.CanWrite(),
                    ModifiedBy = modifiedBy,
                };
            }, cancellationToken);

        public Task<FileWriteResult> WriteAsync(FileRef file, Stream content, string? ifVersion,
            bool mustNotExist, CancellationToken cancellationToken) =>
            _RunAsync(async () =>
            {
                FileSourceChannel.ValidateWrite(ifVersion, mustNotExist);
                var (project, path) = DepotFileRefs.Parse(file, connectionId);
                var connection = _Connection();
                var address = project.Split('/');
                if (address.Length == 2 && noteLive?.Invoke() is { } live && !live.MayWrite(new DepotNoteLiveRequest(connectionId, address[0], address[1], path)))
                {
                    throw new FileSourceException(FileSourceErrorKind.SignIn, "Sign in to Depot again as the account this note was opened with.");
                }

                await _AuthorizeAsync(connection, project, true, cancellationToken).ConfigureAwait(false);
                var bytes = await FileSourceChannel.ReadContentAsync(content, Capabilities.MaxWriteBytes, cancellationToken).ConfigureAwait(false);
                var text = new UTF8Encoding(false, true).GetString(bytes);
                return await _WriteTextAsync(connection, project, path, text, mustNotExist ? string.Empty : ifVersion, cancellationToken).ConfigureAwait(false);
            }, cancellationToken);

        public async Task<ProjectMemoryReadResult> ReadMemoryFileAsync(string location, string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var (project, relativePath) = _MemoryFile(location, path);
                var (text, checksum, _, _) = await _RunAsync(() =>
                    _ReadTextAsync(_Connection(), project, relativePath, cancellationToken), cancellationToken).ConfigureAwait(false);
                return new(ProjectMemoryReadOutcome.Success, text, checksum);
            }
            catch (FileSourceException failure)
            {
                return new(failure.Kind switch
                {
                    FileSourceErrorKind.NotFound => ProjectMemoryReadOutcome.NotFound,
                    FileSourceErrorKind.Forbidden => ProjectMemoryReadOutcome.Forbidden,
                    FileSourceErrorKind.SignIn => ProjectMemoryReadOutcome.AuthorizationRequired,
                    _ => ProjectMemoryReadOutcome.Unavailable,
                });
            }
        }

        public async Task<ProjectMemoryWriteResult> WriteMemoryFileAsync(
            string location, string path, string content, string baseChecksum, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (baseChecksum is null)
            {
                return new(ProjectMemoryWriteOutcome.Unavailable);
            }

            try
            {
                var (project, relativePath) = _MemoryFile(location, path);
                var result = await _RunAsync(() =>
                    _WriteTextAsync(_Connection(), project, relativePath, content, baseChecksum, cancellationToken), cancellationToken).ConfigureAwait(false);
                return result.Status == FileWriteStatus.Written
                    ? new(ProjectMemoryWriteOutcome.Written, result.Version)
                    : new(ProjectMemoryWriteOutcome.Conflict);
            }
            catch (FileSourceException failure)
            {
                return new(failure.Kind switch
                {
                    FileSourceErrorKind.Conflict => ProjectMemoryWriteOutcome.Conflict,
                    FileSourceErrorKind.Forbidden => ProjectMemoryWriteOutcome.Forbidden,
                    FileSourceErrorKind.SignIn => ProjectMemoryWriteOutcome.AuthorizationRequired,
                    _ => ProjectMemoryWriteOutcome.Unavailable,
                });
            }
        }

        private (string Project, string Path) _MemoryFile(string location, string path)
        {
            if (path is null || path is [_, ':', ..] || path.Contains('\0'))
            {
                throw new FileSourceException(FileSourceErrorKind.Unsupported, "The Depot file path must be relative.");
            }
            return DepotFileRefs.Parse(DepotFileRefs.Create(connectionId, location, path), connectionId);
        }

        private async Task<(string Text, string Checksum, DateTimeOffset? Modified, string? ModifiedBy)> _ReadTextAsync(
            DepotConnectionRegistration connection, string project, string path, CancellationToken cancellationToken)
        {
            using var response = await _PostAsync(connection, project, "read", new[] { path }, cancellationToken, "includeChecksums=true").ConfigureAwait(false);
            var root = response.RootElement;
            root.TryGetProperty("truncated", out var truncated);
            if (truncated.ValueKind == JsonValueKind.True)
            {
                throw new FileSourceException(FileSourceErrorKind.TooLarge, "Depot truncated the file; no partial text was opened.");
            }

            var entry = _FileEntry(root, "files", path);
            if (expectedConnection is not null && truncated.ValueKind != JsonValueKind.False)
            {
                throw new FileSourceException(FileSourceErrorKind.Unavailable, "Depot did not confirm that the read was complete.");
            }

            var missing = _Entries(root, "missing");
            if (entry.ValueKind != JsonValueKind.Object && (expectedConnection is null
                || root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array
                && files.GetArrayLength() == 0 && missing.Any(e => e.ValueKind == JsonValueKind.String && e.GetString() == path)))
            {
                throw new FileSourceException(FileSourceErrorKind.NotFound, "The file is no longer available in Depot.");
            }

            var content = DepotRequests.String(entry, "content");
            var checksum = DepotRequests.String(entry, "checksum");
            if (content is null || string.IsNullOrWhiteSpace(checksum)
                || expectedConnection is not null && missing.Any())
            {
                throw new FileSourceException(FileSourceErrorKind.Unavailable, "Depot did not return the file and its version.");
            }
            var modified = DateTimeOffset.TryParse(DepotRequests.String(entry, "updatedAt"), out var timestamp) ? timestamp : (DateTimeOffset?)null;
            return (content, checksum, modified, DepotRequests.String(entry, "updatedBy"));
        }

        private async Task<FileWriteResult> _WriteTextAsync(
            DepotConnectionRegistration connection, string project, string path, string content, string? baseChecksum, CancellationToken cancellationToken)
        {
            using var response = await _PostAsync(connection, project, "write",
                new[] { new { path, content, baseChecksum } }, cancellationToken).ConfigureAwait(false);
            var entry = _FileEntry(response.RootElement, "results", path);
            var checksum = DepotRequests.String(entry, "checksum");
            return DepotRequests.String(entry, "status") switch
            {
                "written" when !string.IsNullOrWhiteSpace(checksum) => new FileWriteResult(FileWriteStatus.Written, checksum),
                "conflict" => new FileWriteResult(FileWriteStatus.Conflict, checksum),
                "quota" => throw new FileSourceException(FileSourceErrorKind.TooLarge, "Depot has no space for this file."),
                _ => throw new FileSourceException(FileSourceErrorKind.Unavailable, "Depot did not confirm the saved file."),
            };
        }

        public Task<ILiveFileSession> OpenLiveAsync(FileRef file, CancellationToken cancellationToken)
        {
            var (project, path) = DepotFileRefs.Parse(file, connectionId);
            _Connection();
            var address = project.Split('/');
            var request = new DepotNoteLiveRequest(connectionId, address[0], address[1], path);
            if (noteLive?.Invoke() is not { } live)
            {
                throw new FileSourceException(FileSourceErrorKind.Unsupported, "Live notes are not available.");
            }

            return Task.FromResult<ILiveFileSession>(live.Open(request));
        }

        private DepotConnectionRegistration _Connection()
        {
            var current = connections().FirstOrDefault(c => c.Id == connectionId);
            if (expectedConnection is not null && (current is null || current.Url != expectedConnection.Url || current.Name != expectedConnection.Name))
            {
                throw new FileSourceException(FileSourceErrorKind.Unavailable, "The Depot connection changed. Get the current memory source.");
            }
            return current ?? throw new FileSourceException(FileSourceErrorKind.NotFound, "This Depot connection is no longer configured.");
        }

        private async Task<DepotProjectRole> _AuthorizeAsync(DepotConnectionRegistration connection, string project, bool write, CancellationToken cancellationToken)
        {
            var role = await new DepotRequests(host, () => [connection]).RoleAsync(connectionId, project, cancellationToken).ConfigureAwait(false);
            if (role == DepotProjectRole.Unknown || (write && !role.CanWrite()))
            {
                throw new FileSourceException(FileSourceErrorKind.Forbidden, "Your role does not allow this file operation.");
            }
            return role;
        }

        private async Task<JsonDocument> _PostAsync<T>(DepotConnectionRegistration connection, string project, string operation, T request, CancellationToken cancellationToken, string? query = null)
        {
            if (_Connection() != connection)
            {
                throw new FileSourceException(FileSourceErrorKind.Unavailable, "The Depot connection changed during this file operation. Open the file again.");
            }
            var address = project.Split('/');
            using var api = new DepotApi(host, connection);
            var endpoint = $"sync/{Uri.EscapeDataString(address[0])}/{Uri.EscapeDataString(address[1])}/{operation}" + (query is null ? string.Empty : $"?{query}");
            var result = await api.PostJsonAsync(endpoint,
                request, cancellationToken).ConfigureAwait(false);
            if (result.Outcome != DepotApiOutcome.Success)
            {
                throw new FileSourceException(result.Outcome switch
                {
                    DepotApiOutcome.NotSignedIn => FileSourceErrorKind.SignIn,
                    DepotApiOutcome.Forbidden => FileSourceErrorKind.Forbidden,
                    DepotApiOutcome.TooLarge => FileSourceErrorKind.TooLarge,
                    DepotApiOutcome.Conflict when expectedConnection is not null => FileSourceErrorKind.Conflict,
                    _ => FileSourceErrorKind.Unavailable,
                }, "Depot could not complete this file operation.");
            }
            var json = JsonDocument.Parse(result.Content);
            if (json.RootElement.ValueKind == JsonValueKind.Object)
            {
                return json;
            }
            json.Dispose();
            throw new FileSourceException(FileSourceErrorKind.Unavailable, "Depot returned an unexpected response.");
        }

        private JsonElement _FileEntry(JsonElement root, string name, string path)
        {
            var entries = _Entries(root, name);
            if (expectedConnection is null)
            {
                return entries.FirstOrDefault(e => DepotRequests.String(e, "path") == path);
            }

            var single = entries.Take(2).ToArray();
            return single.Length == 1 && string.Equals(DepotRequests.String(single[0], "path"), path, StringComparison.OrdinalIgnoreCase)
                ? single[0] : default;
        }

        private static IEnumerable<JsonElement> _Entries(JsonElement root, string name) =>
            root.TryGetProperty(name, out var entries) && entries.ValueKind == JsonValueKind.Array ? entries.EnumerateArray() : [];

        private static async Task<T> _RunAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
        {
            try { return await action().ConfigureAwait(false); }
            catch (DepotFailure failure)
            {
                throw new FileSourceException(failure.Status == DepotBrowserStatus.SignIn ? FileSourceErrorKind.SignIn : FileSourceErrorKind.Unavailable,
                    "Depot could not authorize this file operation.");
            }
            catch (Exception error) when (error is JsonException or DecoderFallbackException)
            {
                throw new FileSourceException(FileSourceErrorKind.Unsupported, "Depot could not read this file as UTF-8 text.");
            }
            catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                throw new FileSourceException(FileSourceErrorKind.Unavailable, "Depot could not be reached.");
            }
        }
    }
}
