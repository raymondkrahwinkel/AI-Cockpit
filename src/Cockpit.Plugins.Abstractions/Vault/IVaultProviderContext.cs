namespace Cockpit.Plugins.Abstractions.Vault;

/// <summary>
/// What the hub hands a provider: its own credential slot, gated on the host's credential encryption.
/// </summary>
/// <remarks>
/// A provider keeps its token here and nowhere else (not in <see cref="IPluginStorage"/>), so it is encrypted with the vault and only removed by <see cref="ClearCredentialAsync"/>.
/// </remarks>
public interface IVaultProviderContext
{
    VaultAvailability Availability { get; }

    event EventHandler? AvailabilityChanged;

    /// <summary>
    /// Stores the provider's credential; false while the vault is not <see cref="VaultAvailability.Available"/>.
    /// </summary>
    [Obsolete("Blocks the calling thread on the host's config I/O. Use TryStoreCredentialAsync instead (AC-2391).")]
    bool TryStoreCredential(string value);

    /// <summary>
    /// The stored credential; null while the vault is not available, or when none is stored or it cannot be read.
    /// </summary>
    [Obsolete("Blocks the calling thread on the host's config I/O. Use ReadCredentialAsync instead (AC-2391).")]
    string? ReadCredential();

    [Obsolete("Blocks the calling thread on the host's config I/O. Use ClearCredentialAsync instead (AC-2391).")]
    void ClearCredential();

#pragma warning disable CS0618 // The defaults keep an implementation written before AC-2391 working; the host overrides them.
    /// <summary>
    /// Stores the provider's credential without blocking the caller; false while the vault is not <see cref="VaultAvailability.Available"/>.
    /// </summary>
    Task<bool> TryStoreCredentialAsync(string value, CancellationToken cancellationToken) => Task.FromResult(TryStoreCredential(value));

    /// <summary>
    /// The stored credential, read without blocking the caller; null while the vault is not available, or when none is stored or it cannot be read.
    /// </summary>
    Task<string?> ReadCredentialAsync(CancellationToken cancellationToken) => Task.FromResult(ReadCredential());

    Task ClearCredentialAsync(CancellationToken cancellationToken)
    {
        ClearCredential();
        return Task.CompletedTask;
    }
#pragma warning restore CS0618

    /// <summary>
    /// Opens Options › Security, where the operator turns encryption on.
    /// </summary>
    void OpenEncryptionSettings();
}

/// <summary>
/// The context of a host without a vault hub: never available, stores nothing.
/// </summary>
public sealed class UnavailableVaultProviderContext : IVaultProviderContext
{
    public static UnavailableVaultProviderContext Instance { get; } = new();

    private UnavailableVaultProviderContext()
    {
    }

    public VaultAvailability Availability => VaultAvailability.EncryptionOff;

    public event EventHandler? AvailabilityChanged
    {
        add { }
        remove { }
    }

    public bool TryStoreCredential(string value) => false;

    public string? ReadCredential() => null;

    public void ClearCredential()
    {
    }

    public Task<bool> TryStoreCredentialAsync(string value, CancellationToken cancellationToken) => Task.FromResult(false);

    public Task<string?> ReadCredentialAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task ClearCredentialAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void OpenEncryptionSettings()
    {
    }
}
