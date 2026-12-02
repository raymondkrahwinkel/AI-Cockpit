namespace Cockpit.Plugins.Abstractions.Mcp;

/// <summary>Optional server instructions supplied by an MCP endpoint's tools object.</summary>
public interface IMcpServerInstructions
{
    string Instructions { get; }
}
