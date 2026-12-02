namespace Cockpit.Plugins.Abstractions.Vault;

/// <summary>A provider failure with a classified reason that can be shown to an agent or written to the log.</summary>
public abstract class VaultProviderException(string safeReason) : Exception(safeReason)
{
    /// <summary>A provider-defined label. Never include credentials, raw command output or diagnostics.</summary>
    public string Reason { get; } = safeReason;
}
