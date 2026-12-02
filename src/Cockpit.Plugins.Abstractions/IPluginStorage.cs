namespace Cockpit.Plugins.Abstractions;

/// <summary>
/// Per-plugin key/value storage, persisted in a plugin-scoped section of the host's <c>cockpit.json</c>. Values are serialized as JSON.
/// </summary>
/// <remarks>
/// Settings belong here — what the operator chose, and what only they can say again. A cache does not: use
/// <see cref="IPluginCache"/> for anything the plugin could rebuild. A restore replaces a plugin's whole slice
/// of <c>cockpit.json</c> at once, so a cache kept here is the source machine's cache after one (AC-1115).
/// </remarks>
public interface IPluginStorage
{
    T? Get<T>(string key);

    void Set<T>(string key, T value);

    /// <summary>
    /// Stores a value like <see cref="Set{T}"/>, and completes only once the host has saved it, so a plugin can hand the
    /// value to someone else knowing a restart will read the same one back. Faults when saving failed.
    /// </summary>
    /// <remarks>
    /// A storage that cannot confirm a save, such as a test double or an in-memory view, keeps this default: it throws
    /// <see cref="NotSupportedException"/> before storing anything, rather than report a save that did not happen (AC-2444).
    /// </remarks>
    Task SetAsync<T>(string key, T value) =>
        throw new NotSupportedException("This storage cannot confirm that a value was saved; use Set.");

    /// <summary>Removes a value that is no longer part of this plugin's settings.</summary>
    /// <remarks>Old hosts use this default no-op; a migration may leave its legacy value there on those hosts.</remarks>
    void Remove(string key)
    {
    }

    /// <summary>
    /// Stores a credential: a token, an API key, a webhook URL — anything that would be a problem in someone
    /// else's hands. Use this for a field name the host cannot guess is a secret (a <c>pat</c>, a
    /// <c>credential</c>); it already recognises names like <c>token</c>, <c>apiKey</c> and <c>secret</c>.
    /// </summary>
    /// <remarks>
    /// What is stored this way is encrypted at rest when the operator has turned that on, and is emptied from a
    /// backup that says it carries no credentials. A plugin can also declare the keys in its <c>plugin.json</c>
    /// (<c>"secretKeys": ["pat"]</c>) to cover values written before this existed.
    /// </remarks>
    /// <remarks>
    /// A default implementation, so this is an addition to the contract rather than a break of it: an existing
    /// plugin (or a test double) that implements <see cref="IPluginStorage"/> keeps compiling, and simply stores
    /// the value as it always did. The host's own implementation overrides it and does the declaring.
    /// </remarks>
    void SetSecret(string key, string value) => Set(key, value);

    /// <summary>
    /// Reads back what <see cref="SetSecret"/> stored. The same as <see cref="Get{T}"/> for a string — the difference is at the writing end, where the host has to be told what it is looking at.
    /// </summary>
    string? GetSecret(string key) => Get<string>(key);
}
