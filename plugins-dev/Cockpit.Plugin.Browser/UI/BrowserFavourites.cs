using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Settings;

namespace Cockpit.Plugin.Browser.UI;

internal sealed record BrowserFavourite(Guid Id, string Name, string Address);

internal sealed class BrowserFavourites(IPluginStorage storage, IPluginSyncCategory? sync, Action<string> showError)
{
    private const string Key = "favourites";
    private readonly SemaphoreSlim _changes = new(1, 1);
    private bool _loaded;

    internal IReadOnlyList<BrowserFavourite> Items { get; private set; } = [];
    internal bool BarVisible => storage.Get<bool?>("favouritesBarVisible") ?? true;
    internal event Action? Changed;

    internal async Task LoadAsync()
    {
        await _changes.WaitAsync();
        try
        {
            await _LoadAsync();
        }
        finally
        {
            _changes.Release();
        }
    }

    internal void ToggleBar()
    {
        storage.Set("favouritesBarVisible", BarVisible == false);
        Changed?.Invoke();
    }

    internal Task<PluginSyncTargets> TargetsAsync() =>
        sync?.ReadTargetsAsync() ?? Task.FromResult(new PluginSyncTargets(false, []));

    internal async Task<BrowserFavourite?> AddAsync(string address, string name)
    {
        if (WebAddress(address) == false)
        {
            return null;
        }

        BrowserFavourite? item = null;
        var saved = await _WriteAsync(items =>
        {
            item = items.Find(favourite => favourite.Address == address);
            if (item is not null)
            {
                return false;
            }
            item = new BrowserFavourite(Guid.NewGuid(), string.IsNullOrWhiteSpace(name) ? address : name.Trim(), address);
            items.Add(item);
            return true;
        });
        return saved || (item is not null && Items.Any(entry => entry.Id == item.Id)) ? item : null;
    }

    internal Task<bool> EditAsync(BrowserFavourite item) => _WriteAsync(items =>
    {
        var index = items.FindIndex(entry => entry.Id == item.Id);
        if (index < 0 || items.Any(entry => entry.Id != item.Id && entry.Address == item.Address))
        {
            return false;
        }
        items[index] = item;
        return true;
    });

    internal Task<bool> RemoveAsync(Guid id) => _WriteAsync(items => items.RemoveAll(item => item.Id == id) != 0);

    internal Task<bool> RestoreAsync(BrowserFavourite item, int index) => _WriteAsync(items =>
    {
        if (items.Any(entry => entry.Address == item.Address))
        {
            return false;
        }
        items.Insert(Math.Min(index, items.Count), item);
        return true;
    });

    internal Task<bool> MoveAsync(Guid id, Guid destination) => _WriteAsync(items =>
    {
        var source = items.FindIndex(item => item.Id == id);
        var target = items.FindIndex(item => item.Id == destination);
        if (source < 0 || target < 0 || source == target)
        {
            return false;
        }
        var item = items[source];
        items.RemoveAt(source);
        items.Insert(target, item);
        return true;
    });

    internal static bool WebAddress(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private async Task<bool> _LoadAsync()
    {
        if (_loaded)
        {
            return true;
        }
        try
        {
            var stored = sync is null ? null : await sync.ReadAsync<List<BrowserFavourite>>();
            if (stored is null)
            {
                stored = storage.Get<List<BrowserFavourite>>(Key);
                if (stored is not null && sync is not null)
                {
                    await sync.SaveAsync(stored);
                }
            }
            Items = (stored ?? []).Where(item => item is not null && WebAddress(item.Address)).ToArray();
            _loaded = true;
            Changed?.Invoke();
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            showError("Browser favourites could not be loaded.");
            return false;
        }
    }

    private async Task<bool> _WriteAsync(Func<List<BrowserFavourite>, bool> change)
    {
        await _changes.WaitAsync();
        try
        {
            // Sync may have taken favourites over since the last read; build the write on what is stored now.
            _loaded = _loaded && sync is null;
            if (await _LoadAsync() == false)
            {
                return false;
            }
            var items = Items.ToList();
            if (change(items) == false)
            {
                return false;
            }
            if (sync is null)
            {
                storage.Set(Key, items);
            }
            else
            {
                await sync.SaveAsync(items);
            }
            Items = items;
            Changed?.Invoke();
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            showError("Browser favourites could not be saved.");
            return false;
        }
        finally
        {
            _changes.Release();
        }
    }
}
