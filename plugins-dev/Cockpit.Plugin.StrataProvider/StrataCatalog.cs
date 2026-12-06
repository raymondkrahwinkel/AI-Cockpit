namespace Cockpit.Plugin.StrataProvider;

internal sealed record StrataCatalog(string? Backend, double RamGiB, int Cores, int Threads, int SuggestedContext,
    StrataDevice[] Devices, StrataModel[] Models);
internal sealed record StrataDevice(string Name, int Index, double? VramGiB, string? Vendor, bool NativeHip)
{
    internal string? Backend => Vendor switch
    {
        "amd" => "hip",
        "nvidia" => "cuda",
        "intel" => "sycl",
        _ => null,
    };

    public override string ToString() => $"{Name} ({VramGiB:0.#} GiB)";
}

internal sealed record StrataModel(string Id, string Family, string Variant, string Title, double DownloadGiB, double VramGiB, double RamGiB,
    double SpillGiB, bool Installed, bool Update, bool Recommended, string Verdict, string Reason, bool NeedsSetup = false)
{
    // Downloaded, but setup still has to run for the chosen GPU: no profile on disk, or one built for another backend.
    internal bool NeedsDownload => !Installed || Update || NeedsSetup;

    public override string ToString() => $"{Title}{(Recommended ? " (recommended)" : "")}";
}

internal sealed record StrataMachineSettings(string? Device = null, int VramReserveMiB = 3072, int RamReserveGiB = 10, int CoreReserve = 1, bool AutoUpdate = false);
internal sealed record StrataSettingsRequest(StrataConfig Config, StrataMachineSettings? Machine = null, string? ModelId = null);
internal sealed record StrataInstallationStatus(bool Installed, StrataMachineSettings Machine, string? Message = null, StrataDownloadState? Download = null);

// One model download as the operator sees it. Phase: downloading, verifying, preparing while it runs; done, failed, cancelled, paused once it ended.
internal sealed record StrataDownloadState(string ModelId, string Phase, long DoneBytes, long TotalBytes, double BytesPerSecond, string? Message = null)
{
    internal bool IsTerminal => Phase is "done" or "failed" or "cancelled" or "paused";

    internal double Fraction => TotalBytes > 0 ? Math.Clamp((double)DoneBytes / TotalBytes, 0, 1) : 0;

    internal string Describe()
    {
        if (IsTerminal)
        {
            return Message ?? Phase;
        }

        var text = Phase switch { "downloading" => "Downloading", "verifying" => "Verifying", _ => "Preparing" };
        if (TotalBytes > 0)
        {
            text += FormattableString.Invariant($" · {DoneBytes / 1e9:0.0} / {TotalBytes / 1e9:0.0} GB · {(int)Math.Min(99, Fraction * 100)}%");
        }

        if (Phase == "downloading" && BytesPerSecond > 0)
        {
            text += FormattableString.Invariant($" · {BytesPerSecond / 1e6:0.#} MB/s");
        }

        return Phase == "preparing" && !string.IsNullOrEmpty(Message) ? $"{text} · {Message}" : text;
    }
}
