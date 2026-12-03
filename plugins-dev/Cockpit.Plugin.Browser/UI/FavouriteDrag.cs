using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Cockpit.Plugin.Browser.UI;

internal static class FavouriteDrag
{
    private static readonly DataFormat<string> Format = DataFormat.CreateInProcessFormat<string>("cockpit/browser-favourite");

    internal static void Attach(Control handle, Control row, Guid id, BrowserFavourites favourites, bool startOnMove)
    {
        Point? start = null;
        PointerPressedEventArgs? press = null;
        async Task Begin(PointerPressedEventArgs e)
        {
            start = null;
            press = null;
            e.Handled = true;
            using var data = new DataTransfer();
            data.Add(DataTransferItem.Create(Format, id.ToString()));
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
        }

        handle.AddHandler(InputElement.PointerPressedEvent, async (_, e) =>
        {
            if (e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
            {
                if (startOnMove)
                {
                    start = e.GetPosition(handle);
                    press = e;
                }
                else
                {
                    await Begin(e);
                }
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        handle.PointerMoved += async (_, e) =>
        {
            var position = e.GetPosition(handle);
            if (start is { } point && press is { } pressed && e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed &&
                (Math.Abs(position.X - point.X) >= 4 || Math.Abs(position.Y - point.Y) >= 4))
            {
                e.Handled = true;
                await Begin(pressed);
            }
        };
        handle.PointerReleased += (_, _) =>
        {
            start = null;
            press = null;
        };

        DragDrop.SetAllowDrop(row, true);
        row.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = _Source(e) is { } source && source != id ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        });
        row.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.Handled = true;
            if (_Source(e) is { } source && source != id)
            {
                await favourites.MoveAsync(source, id);
            }
        });
    }

    private static Guid? _Source(DragEventArgs e) =>
        Guid.TryParse(e.DataTransfer.TryGetValue(Format), out var id) ? id : null;
}
