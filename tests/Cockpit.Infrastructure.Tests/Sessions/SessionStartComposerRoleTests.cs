using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Abstractions.Projects;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Profiles;
using Cockpit.Core.Workspaces;
using Cockpit.Infrastructure.Plugins;
using Cockpit.Infrastructure.Sessions;
using Cockpit.Plugins.Abstractions.Projects;
using NSubstitute;

namespace Cockpit.Infrastructure.Tests.Sessions;

// AC-2176: a slow first handshake of the role source must not turn a valid role into a refused start.
public sealed class SessionStartComposerRoleTests
{
    [Fact]
    public async Task ValidRole_WhoseFirstLoadHangsPastTheBound_LoadsOnTheSecondAttempt()
    {
        var calls = 0;
        var registry = new ProjectMemorySourceRegistry();
        registry.Register(new ProjectMemorySourceRegistration("roles", "Roles", "Read memory")
        {
            BrainInstruction = _ => "Load the brain",
            LoadRoleAsync = async (_, _, ct) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                return new RoleLoadResult(RoleSourceOutcome.Success, "Be a programmer");
            },
        });
        var composer = new SessionStartComposer(Substitute.For<IProjectStore>(), Substitute.For<IMcpServerCatalog>(), memorySources: registry,
            roles: new SessionRoleResolver(registry));
        var profile = new SessionProfile("work", new ClaudeConfig(string.Empty)) { Assistant = "roles:org/brain@server" };
        var request = new SessionLaunchRequest("ws", profile, null, null, null, PaneSessionKind.Sdk, null, null, null, false) { Role = "Programmer" };

        var composed = await composer.ComposeRoleAsync(request, CancellationToken.None);

        Assert.Null(composed.RoleFailure);
        Assert.Contains("Be a programmer", composed.RoleInstruction);
        Assert.Equal(2, calls);
    }
}
