namespace Cockpit.Plugins.Abstractions.Vault;

/// <summary>A provider that can validate the scope of an exact reference without enumerating its items.</summary>
public interface IVaultDirectReferenceProvider : IVaultProvider
{
    /// <summary>Describes an in-scope reference for consent, or returns null if outside the provider's scope.</summary>
    Task<VaultItem?> DescribeReferenceAsync(string reference, CancellationToken cancellationToken);
}
