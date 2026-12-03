using Cockpit.Plugin.Browser.Ipc;
using Material.Icons;

namespace Cockpit.Plugin.Browser.UI;

internal sealed record BrowserDevicePreset(string Name, int Width, int Height, double Scale, MaterialIconKind Icon)
{
    internal static readonly BrowserDevicePreset[] Tablets =
    [
        new("iPad Air", 820, 1180, 2, MaterialIconKind.Tablet),
        new("Galaxy Tab S9", 800, 1280, 2, MaterialIconKind.Tablet),
    ];

    internal static readonly BrowserDevicePreset[] Phones =
    [
        new("iPhone 15", 393, 852, 3, MaterialIconKind.Cellphone),
        new("iPhone SE", 375, 667, 2, MaterialIconKind.Cellphone),
        new("Pixel 8", 412, 915, 2.625, MaterialIconKind.Cellphone),
        new("Galaxy S24", 360, 780, 3, MaterialIconKind.Cellphone),
    ];

    internal bool IsSupported => Width is >= 240 and <= 3840 && Height > 0 &&
        Scale is >= 1 and <= 3 && BrowserIpcFrameDescriptor.SupportsDimensions(Width * Scale, Height * Scale);
}

internal sealed record BrowserDeviceMode(BrowserDevicePreset Preset, bool Fit = true, bool Rotated = false)
{
    internal int Width => Rotated ? Preset.Height : Preset.Width;
    internal int Height => Rotated ? Preset.Width : Preset.Height;
    internal bool Landscape => Width > Height;
}
