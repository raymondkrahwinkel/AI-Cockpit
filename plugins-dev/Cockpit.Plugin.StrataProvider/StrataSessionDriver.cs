using System.ClientModel;
using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.Plugins.OpenAiCompat;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Cockpit.Plugin.StrataProvider;

internal sealed class StrataSessionDriver(StrataConfig config, StrataServerLifecycle lifecycle, Action showStarting) : IPluginSessionDriver
{
    private OpenAiCompatPluginSessionDriver? _driver;
    private StrataServerLifecycle.Lease? _lease;

    public PluginSessionCapabilities Capabilities => _driver?.Capabilities ?? new(false, false);
    public string? SessionId => _driver?.SessionId;
    public PluginConversationId Conversation => PluginConversationId.Unsupported;
    public PluginSessionStatus? Status => _driver?.Status;
    public IAsyncEnumerable<PluginSessionEvent> Events => Driver.Events;

    public Task StartAsync(string? model = null, CancellationToken cancellationToken = default) =>
        StartAsync(model, null, null, null, null, null, null, cancellationToken);

    public async Task StartAsync(string? model, string? workingDirectory, string? resumeSessionId,
        IReadOnlyDictionary<string, string>? options, IReadOnlyList<PluginMcpServer>? mcpServers,
        IReadOnlyDictionary<string, string>? environment, IPluginToolset? toolset, CancellationToken cancellationToken)
    {
        if (!config.IsValid())
        {
            throw new InvalidOperationException("The Strata profile has invalid settings.");
        }

        _lease = await lifecycle.AcquireAsync(config, showStarting, cancellationToken);
        try
        {
            var clientOptions = new OpenAIClientOptions { Endpoint = config.Endpoint, NetworkTimeout = Timeout.InfiniteTimeSpan };
            var chatClient = new OpenAIClient(new ApiKeyCredential("not-needed"), clientOptions).GetChatClient(_lease.Model).AsIChatClient();
            _driver = new OpenAiCompatPluginSessionDriver(chatClient, _lease.Model,
                turnLimits: new ChatTurnLimits { ContextWindowTokens = config.Context, ProtectRecentTokens = config.Context / 2 },
                streamIdleTimeout: StreamSilenceTimeout.DefaultFor(config.Endpoint.ToString()), providerName: "Strata");
            await _driver.StartAsync(null, workingDirectory, resumeSessionId, options, mcpServers, environment, toolset, cancellationToken);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public Task SendUserMessageAsync(string text, CancellationToken cancellationToken = default) =>
        Driver.SendUserMessageAsync(text, cancellationToken);

    public Task InterruptAsync(CancellationToken cancellationToken = default) =>
        Driver.InterruptAsync(cancellationToken);

    public Task RespondToPermissionAsync(string toolUseId, bool allow, CancellationToken cancellationToken = default) =>
        Driver.RespondToPermissionAsync(toolUseId, allow, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (Interlocked.Exchange(ref _driver, null) is { } driver)
            {
                await driver.DisposeAsync();
            }
        }
        finally
        {
            if (Interlocked.Exchange(ref _lease, null) is { } lease)
            {
                await lease.DisposeAsync();
            }
        }
    }

    private OpenAiCompatPluginSessionDriver Driver => _driver ?? throw new InvalidOperationException("The Strata session has not started.");
}

internal sealed class StrataDriverFactory(StrataServerLifecycle lifecycle, Action showStarting) : IPluginSessionDriverFactory
{
    public IPluginSessionDriver Create(string configJson) => new StrataSessionDriver(StrataConfig.Read(configJson), lifecycle, showStarting);
}
