using Cockpit.Plugins.Abstractions.Mcp;
using Cockpit.Plugins.Abstractions.Sessions;

namespace Cockpit.Plugin.Ssh.Tests;

public sealed class SshConnectionRegistryTests
{
    [Fact]
    public async Task OnlyTheOwningLocalPaneCanAccessAConnection()
    {
        var owner = new McpCaller("owner", McpCallerKind.Session);
        var other = new McpCaller("other", McpCallerKind.Session);
        var connection = new FakeConnection();
        using var registry = new SshConnectionRegistry(new Sessions(), () => 0, _ => connection);
        var opened = await registry.OpenAsync(owner, "example", CancellationToken.None);

        Assert.Empty(registry.List(other));
        var missing = Assert.Throws<KeyNotFoundException>(() => registry.Get(other, "missing"));
        Assert.Equal(missing.Message, Assert.Throws<KeyNotFoundException>(() => registry.Get(other, opened.Id)).Message);
        Assert.Equal(missing.Message, Assert.Throws<KeyNotFoundException>(() => registry.Close(other, opened.Id)).Message);

        foreach (var denied in new McpCaller?[] { null, owner with { Kind = McpCallerKind.Remote } })
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => registry.OpenAsync(denied, "example", CancellationToken.None));
            Assert.Throws<UnauthorizedAccessException>(() => registry.List(denied));
            Assert.Throws<UnauthorizedAccessException>(() => registry.Get(denied, opened.Id));
            Assert.Throws<UnauthorizedAccessException>(() => registry.Close(denied, opened.Id));
        }

        Assert.Equal(opened, Assert.Single(registry.List(owner)));
        Assert.Same(connection, registry.Get(owner, opened.Id));
    }

    private sealed class Sessions : ICockpitSessionObserver
    {
        public IReadOnlyList<OpenCockpitSession> OpenSessions { get; } =
            [new("owner", "Owner"), new("other", "Other")];

        public event EventHandler<SessionOutputText>? OutputProduced { add { } remove { } }
    }

    private sealed class FakeConnection : ISshConnection
    {
        private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Ready => Task.CompletedTask;
        public Task Exited => _exited.Task;
        public Task<SshRunResult> RunAsync(string script, int timeoutSeconds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public bool TryExpire(TimeSpan idle) => false;
        public void Dispose() => _exited.TrySetResult();
    }
}
