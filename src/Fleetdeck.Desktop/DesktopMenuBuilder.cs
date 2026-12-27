using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>Et punkt i den tværplatformsens bakkemenu – kan bygges og enhedstestes helt headless.</summary>
public sealed record DesktopMenuItem(
    string Id,
    string Label,
    bool IsEnabled = true,
    bool IsSeparator = false,
    bool IsCheckable = false,
    bool IsChecked = false,
    string? Tag = null);

public static class DesktopMenuIds
{
    public const string Header = "header";
    public const string Summary = "summary";
    public const string FullDiskAccess = "fda_warning";
    public const string OpenStatus = "open_status";
    public const string FeaturesUsb = "features_usb";
    public const string Messages = "messages";
    public const string Compose = "compose";
    public const string Sep1 = "sep_1";
    public const string Sync = "sync";
    public const string UpgradeAll = "upgrade_all";
    public const string KeepAwake = "keep_awake";
    public const string PauseToggle = "pause_toggle";
    public const string PowerPostpone = "power_postpone";
    public const string PowerNow = "power_now";
    public const string Sep2 = "sep_2";
    public const string OpenWeb = "open_web";
    public const string OpenEsp = "open_esp";
    public const string Setup = "setup";
    public const string About = "about";
    public const string Sep3 = "sep_3";
    public const string HideIcon = "hide_icon";
}

/// <summary>
/// Bygger 100 % ens menustruktur til Windows, macOS og Linux ud fra <see cref="TrayStatus"/> og <see cref="HelpdeskInbox"/>.
/// </summary>
public static class DesktopMenuBuilder
{
    public static IReadOnlyList<DesktopMenuItem> BuildModel(
        TrayStatus? st,
        HelpdeskInbox? inbox,
        string platform,
        DateTime nowUtc)
    {
        var items = new List<DesktopMenuItem>();
        var isMac = string.Equals(platform, Platforms.Mac, StringComparison.OrdinalIgnoreCase);

        var machine = st?.Machine is { Length: > 0 } m ? m : Environment.MachineName;
        var state = TrayView.Of(st, nowUtc);
        var head = st is null
            ? $"FleetDeck · {machine} · tjenesten kører ikke"
            : $"FleetDeck · {machine}";

        items.Add(new DesktopMenuItem(DesktopMenuIds.Header, head, IsEnabled: false));

        var statusLine = TrayView.Headline(st, nowUtc);
        var parts = new List<string> { statusLine };
        if (st is not null)
        {
            if (st.Upgrades > 0) parts.Add($"{st.Upgrades} opd.");
            if (st.UsbDevices.Count > 0) parts.Add($"{st.UsbDevices.Count} USB");
        }
        items.Add(new DesktopMenuItem(DesktopMenuIds.Summary, string.Join(" · ", parts), IsEnabled: false));

        if (isMac && TrayView.NeedsFullDiskAccess(st))
            items.Add(new DesktopMenuItem(DesktopMenuIds.FullDiskAccess, "⚠ Fuld diskadgang mangler – ret det…"));

        items.Add(new DesktopMenuItem(DesktopMenuIds.OpenStatus, "Åbn status…"));
        items.Add(new DesktopMenuItem(DesktopMenuIds.FeaturesUsb, "Funktioner & USB…"));

        if (inbox?.Lines.Count > 0)
        {
            var unread = inbox.Unread.Count();
            var msgLabel = unread > 0 ? $"Beskeder ({unread} ulæste)…" : "Beskeder…";
            items.Add(new DesktopMenuItem(DesktopMenuIds.Messages, msgLabel));
        }

        items.Add(new DesktopMenuItem(DesktopMenuIds.Compose, "Skriv til support…"));
        items.Add(new DesktopMenuItem(DesktopMenuIds.Sep1, "---", IsSeparator: true));

        items.Add(new DesktopMenuItem(DesktopMenuIds.Sync, "Synkronisér nu"));
        var upgLabel = st?.Upgrades > 0 ? $"Opdatér alt nu ({st.Upgrades})" : "Opdatér alt nu";
        items.Add(new DesktopMenuItem(DesktopMenuIds.UpgradeAll, upgLabel));

        if (st?.KeepAwake is { } ka)
        {
            items.Add(new DesktopMenuItem(
                DesktopMenuIds.KeepAwake,
                "Hold vågen på strøm",
                IsCheckable: true,
                IsChecked: ka.Setting));
        }

        var paused = st?.PausedUntil is { } pu && pu > nowUtc;
        var pauseLabel = paused
            ? $"Genoptag (pause til {st!.PausedUntil!.Value.ToLocalTime():HH:mm})"
            : "Pause i 1 time";
        items.Add(new DesktopMenuItem(DesktopMenuIds.PauseToggle, pauseLabel, Tag: paused ? "resume" : "pause"));

        if (st?.PowerAt is { } powerAt && powerAt > nowUtc)
        {
            var mode = st.PowerMode ?? JobTypes.Reboot;
            var postponeText = mode == JobTypes.Reboot
                ? $"Udsæt genstart {PlannedPower.PostponeMinutes} min."
                : $"Udsæt sluk {PlannedPower.PostponeMinutes} min.";
            items.Add(new DesktopMenuItem(DesktopMenuIds.PowerPostpone, postponeText));
            items.Add(new DesktopMenuItem(DesktopMenuIds.PowerNow, PlannedPower.NowLabel(mode), Tag: mode));
        }

        items.Add(new DesktopMenuItem(DesktopMenuIds.Sep2, "---", IsSeparator: true));

        var webUrl = st?.WebUrl ?? st?.Server;
        items.Add(new DesktopMenuItem(
            DesktopMenuIds.OpenWeb,
            "Åbn FleetDeck OS i browseren",
            IsEnabled: webUrl is { Length: > 0 } && webUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase),
            Tag: webUrl));

        var espUrl = LocalWeb.EspUrl(st?.LocalUrl, webUrl);
        items.Add(new DesktopMenuItem(
            DesktopMenuIds.OpenEsp,
            "ESP Flasher (USB)",
            IsEnabled: espUrl is not null,
            Tag: espUrl));

        items.Add(new DesktopMenuItem(DesktopMenuIds.Setup, "Opsætning & Server…"));
        items.Add(new DesktopMenuItem(DesktopMenuIds.About, "Om & Fejlfinding…"));
        items.Add(new DesktopMenuItem(DesktopMenuIds.Sep3, "---", IsSeparator: true));
        items.Add(new DesktopMenuItem(DesktopMenuIds.HideIcon, "Skjul ikonet"));

        return items;
    }
}
