using CommunityToolkit.Mvvm.ComponentModel;

namespace Cockpit.App.ViewModels;

// AC-105 session-header pill segment: chosen metrics get severity styling, hover detail and a non-first divider.
// Observable so a segment that counts down changes in place and keeps its tooltip open (AC-2413).
public sealed partial class UsagePillItem(string displayText, string severityBrushKey, string tooltip) : ObservableObject
{
    [ObservableProperty]
    private string _displayText = displayText;

    [ObservableProperty]
    private string _severityBrushKey = severityBrushKey;

    [ObservableProperty]
    private string _tooltip = tooltip;

    public bool ShowLeadingDivider { get; set; }
}
