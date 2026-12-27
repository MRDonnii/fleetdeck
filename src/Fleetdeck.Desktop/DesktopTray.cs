using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Threading;
using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>
/// Tværplatforms tray-controller for Windows, macOS og Linux.
/// Ejer ét TrayIcon med én NativeMenu der altid muteres in-place, poller status/beskeder og styrer alle vinduer.
/// </summary>
public sealed class DesktopTray
{
    private readonly IClassicDesktopStyleApplicationLifetime _life;
    private readonly IPlatformHost _host;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly Dictionary<string, WindowIcon> _icons = [];
    private readonly NativeMenu _menu = new();
    private readonly HashSet<int> _announced = [];

    private TrayIcon? _icon;
    private bool _started;
    private TrayStatus? _st;
    private HelpdeskInbox? _hd;
    private DateTime _hdWritten;
    private string? _lastJob;
    private string? _menuSig;
    private DateTime? _toldPower;
    private DateTime? _countdownShownFor;
    private bool _toldAccess;

    private StatusWindow? _status;
    private FeaturesUsbWindow? _features;
    private MessageWindow? _messages;
    private CountdownWindow? _countdown;
    private AboutWindow? _about;
    private AccessWindow? _access;
    private SetupWindow? _setup;

    public bool Quitting { get; private set; }
    public IPlatformHost Host => _host;

    public DesktopTray(IClassicDesktopStyleApplicationLifetime life, IPlatformHost host)
    {
        _life = life;
        _host = host;
        DesktopStyle.ThemeChanged += RefreshOpenWindowsTheme;
    }

    public void Start()
    {
        if (_started) return;
        _started = true;

        _icon = new TrayIcon
        {
            ToolTipText = "Fleetdeck",
            Icon = IconFor("#6B7280"),
            Menu = _menu,
            IsVisible = true,
        };
        _icon.Clicked += (_, _) => ShowStatus();
        TrayIcon.SetIcons(Application.Current!, [_icon]);

        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
        SyncDockPolicy();
    }

    public void Refresh()
    {
        _st = _host.ReadStatus();
        var now = DateTime.UtcNow;
        var state = TrayView.Of(_st, now);

        if (_icon is not null)
        {
            var ic = IconFor(TrayView.Color(state));
            if (!ReferenceEquals(_icon.Icon, ic)) _icon.Icon = ic;
            _icon.ToolTipText = $"FleetDeck – {TrayView.Headline(_st, now)}";
        }

        var job = _st?.Job?.Title;
        if (TrayView.JobNotice(_lastJob, job) is { } n && (job is not null || _lastJob is not null))
            _host.Notify(n);
        _lastJob = job;

        // Planlagt genstart/sluk: besked straks + dedikeret nedtællingsvindue de sidste 5 min på alle 3 OS
        if (_st?.PowerAt is { } at && at > now)
        {
            var mode = _st.PowerMode ?? JobTypes.Reboot;
            if (_toldPower != at)
            {
                _toldPower = at;
                _host.Notify(
                    $"Maskinen {(mode == JobTypes.Reboot ? "genstarter" : "slukker")} kl. {at.ToLocalTime():HH:mm}. Gem dit arbejde.",
                    "Planlagt fra FleetDeck");
            }
            if (at - now <= TimeSpan.FromMinutes(5))
            {
                if (_countdown is not null)
                {
                    _countdown.UpdatePlan(mode, at);
                }
                else if (_countdownShownFor != at)
                {
                    _countdownShownFor = at;
                    ShowCountdown(mode, at);
                }
            }
        }
        else
        {
            if (_countdown is not null)
            {
                _countdown.Close();
                _countdown = null;
            }
            _countdownShownFor = null;
        }

        if (_host.SupportsFullDiskAccess && TrayView.NeedsFullDiskAccess(_st) && !_toldAccess)
        {
            _toldAccess = true;
            _host.Notify("Fleetdeck mangler Fuld diskadgang – åbn ikonet og vælg \"Ret det\".");
        }

        PollMessages();
        RebuildMenu(now);

        if (_status is { IsVisible: true }) _status.Show(_st);
        if (_features is { IsVisible: true }) _features.Show(_st);
    }

    private void PollMessages()
    {
        var hd = _host.ReadHelpdesk();
        if (hd is null) return;
        var changed = hd.Written != _hdWritten;
        _hd = hd;
        _hdWritten = hd.Written;

        if (changed && hd.Unread.Where(l => _announced.Add(l.Id)).ToList() is { Count: > 0 } fresh)
        {
            _host.Notify(HelpdeskText.Preview(fresh[^1].Text, 200), HelpdeskView.Title(hd));
            if (_messages is { Compose: true }) return;
            ShowMessages();
            return;
        }

        if (_messages is { Compose: false })
            _messages.Show(hd);
    }

    /// <summary>Muterer altid _menu.Items in-place (aldrig ny NativeMenu-instans).</summary>
    private void RebuildMenu(DateTime now)
    {
        var model = DesktopMenuBuilder.BuildModel(_st, _hd, _host.PlatformKey, now);
        var sig = string.Join("|", model.Select(m => $"{m.Id}:{m.Label}:{m.IsEnabled}:{m.IsChecked}:{m.Tag}"));
        if (sig == _menuSig) return;
        _menuSig = sig;

        _menu.Items.Clear();
        foreach (var item in model)
        {
            if (item.IsSeparator)
            {
                _menu.Items.Add(new NativeMenuItemSeparator());
                continue;
            }

            if (item.IsCheckable)
            {
                var check = new NativeMenuItem(item.Label)
                {
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = item.IsChecked,
                    IsEnabled = item.IsEnabled,
                };
                check.Click += (_, _) => HandleMenuClick(item);
                _menu.Items.Add(check);
                continue;
            }

            var mi = new NativeMenuItem(item.Label) { IsEnabled = item.IsEnabled };
            if (item.IsEnabled) mi.Click += (_, _) => HandleMenuClick(item);
            _menu.Items.Add(mi);
        }
    }

    private void HandleMenuClick(DesktopMenuItem item)
    {
        switch (item.Id)
        {
            case DesktopMenuIds.FullDiskAccess: ShowAccess(); break;
            case DesktopMenuIds.OpenStatus: ShowStatus(); break;
            case DesktopMenuIds.FeaturesUsb: ShowFeatures(); break;
            case DesktopMenuIds.Messages: ShowMessages(); break;
            case DesktopMenuIds.Compose: ShowCompose(); break;
            case DesktopMenuIds.Sync:
                SendUser(new TrayCommand { Action = "sync" }, "Synkroniserer med FleetDeck…");
                break;
            case DesktopMenuIds.UpgradeAll:
                SendUser(new TrayCommand { Action = "upgrade_all" }, "Opdatér alt er sat i gang");
                break;
            case DesktopMenuIds.KeepAwake:
                SendUser(new TrayCommand { Action = "keepawake", On = !item.IsChecked },
                    !item.IsChecked ? "Hold vågen på strøm slået til" : "Hold vågen på strøm slået fra");
                break;
            case DesktopMenuIds.PauseToggle:
                _ = SetPauseAsync(item.Tag != "resume");
                break;
            case DesktopMenuIds.PowerPostpone:
                SendUser(new TrayCommand { Action = "power_postpone" }, "Udsat med 60 min.");
                break;
            case DesktopMenuIds.PowerNow:
                SendUser(new TrayCommand { Action = "power_now", Id = item.Tag },
                    item.Tag == JobTypes.Reboot ? "Genstarter nu…" : "Slukker nu…");
                break;
            case DesktopMenuIds.OpenWeb: OpenWeb(); break;
            case DesktopMenuIds.OpenEsp: OpenEsp(); break;
            case DesktopMenuIds.Setup: ShowSetup(); break;
            case DesktopMenuIds.About: ShowAbout(); break;
            case DesktopMenuIds.HideIcon: HideIconAndExit(); break;
        }
    }

    public bool SendUser(TrayCommand cmd, string? okToast = null)
    {
        var ok = _host.SendUserCommand(cmd);
        if (ok && okToast is { Length: > 0 }) _host.Notify(okToast);
        else if (!ok) _host.Notify("Kunne ikke sende til Fleetdeck-tjenesten (kører den?)");
        return ok;
    }

    public async Task<(bool Ok, string? Error)> SetPauseAsync(bool on)
    {
        var res = await _host.SendAdminCommandAsync(
            new TrayCommand { Action = on ? "pause" : "resume", Minutes = 60 },
            on ? "Fleetdeck sætter installationer på pause i 1 time." : "Fleetdeck genoptager installationer.");
        if (res.Ok)
        {
            _host.Notify(on ? "Fleetdeck er sat på pause i 1 time" : "Fleetdeck kører igen");
            _menuSig = null;
        }
        return res;
    }

    public Task<(bool Ok, string? Error)> InstallExtensionAsync(string id) =>
        _host.SendAdminCommandAsync(new TrayCommand { Action = "extension", Id = id }, "Fleetdeck installerer en udvidelse.");

    public Task<(bool Ok, string? Error)> SetFeatureAsync(string id, bool on) =>
        _host.SendAdminCommandAsync(MacFeatures.Command(id, on), on ? "Slår funktion til." : "Slår funktion fra.");

    public void OpenWeb(string? relativePath = null)
    {
        var url = _st?.WebUrl ?? _st?.Server;
        if (url is not { Length: > 0 } || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        var full = string.IsNullOrWhiteSpace(relativePath)
            ? url
            : url.TrimEnd('/') + "/" + relativePath.TrimStart('/');
        _host.OpenUrl(full);
    }

    public void OpenEsp()
    {
        var url = LocalWeb.EspUrl(_st?.LocalUrl, _st?.WebUrl ?? _st?.Server) ?? "http://localhost:8587/esp";
        _host.OpenUrl(url);
    }

    public void ShowStatus()
    {
        if (_status is null)
        {
            _status = new StatusWindow(this);
            _status.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) SyncDockPolicy(); };
        }
        _status.Show(_st ?? _host.ReadStatus());
        Present(_status);
    }

    public void ShowFeatures()
    {
        if (_features is null)
        {
            _features = new FeaturesUsbWindow(this);
            _features.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) SyncDockPolicy(); };
        }
        _features.Show(_st ?? _host.ReadStatus());
        Present(_features);
    }

    public void ShowMessages()
    {
        var hd = _hd ?? _host.ReadHelpdesk() ?? new HelpdeskInbox();
        foreach (var l in hd.Unread) _announced.Add(l.Id);
        if (_messages is { Compose: true }) _messages.Close();
        if (_messages is null)
        {
            var w = _messages = new MessageWindow(_host, compose: false);
            w.Closed += (_, _) => { if (_messages == w) _messages = null; SyncDockPolicy(); };
        }
        _messages.Show(hd);
        Present(_messages);
    }

    public void ShowCompose()
    {
        _messages?.Close();
        var w = _messages = new MessageWindow(_host, compose: true);
        w.Closed += (_, _) =>
        {
            if (_messages != w) return;
            _messages = null;
            SyncDockPolicy();
            if (_hd?.Unread.Any() == true) ShowMessages();
        };
        Present(w);
    }

    public void ShowCountdown(string mode, DateTime atUtc)
    {
        if (_countdown is not null)
        {
            _countdown.UpdatePlan(mode, atUtc);
            Present(_countdown);
            return;
        }
        var w = _countdown = new CountdownWindow(
            mode,
            atUtc,
            () => SendUser(new TrayCommand { Action = "power_postpone" }, "Udsat med 60 min."),
            () => SendUser(new TrayCommand { Action = "power_now", Id = mode }, mode == JobTypes.Reboot ? "Genstarter nu…" : "Slukker nu…"));
        w.Closed += (_, _) => { if (_countdown == w) _countdown = null; SyncDockPolicy(); };
        Present(w);
    }

    public void ShowAccess()
    {
        if (!_host.SupportsFullDiskAccess) return;
        if (_access is null)
        {
            _access = new AccessWindow();
            _access.Closed += (_, _) => { _access = null; SyncDockPolicy(); };
        }
        Present(_access);
    }

    public void ShowAbout()
    {
        if (_about is null)
        {
            _about = new AboutWindow(this);
            _about.Closed += (_, _) => { _about = null; SyncDockPolicy(); };
        }
        else _about.Refresh();
        Present(_about);
    }

    public void ShowSetup()
    {
        if (_setup is null)
        {
            _setup = new SetupWindow(this);
            _setup.Closed += (_, _) => { _setup = null; SyncDockPolicy(); if (_icon is null) Quit(); };
        }
        Present(_setup);
    }

    public void Reopen()
    {
        if (!_host.IsAgentInstalled)
        {
            ShowSetup();
            return;
        }
        Start();
        ShowStatus();
    }

    public void DockClicked()
    {
        var open = VisibleWindows();
        if (open.Count > 0) Present(open.FirstOrDefault(w => w.IsActive) ?? open[^1]);
        else Reopen();
    }

    public void HideIconAndExit()
    {
        _host.SetAutostart(false);
        Quit();
    }

    public void PrepareQuit()
    {
        Quitting = true;
        _timer.Stop();
        if (_icon is not null) _icon.IsVisible = false;
    }

    public void Quit()
    {
        PrepareQuit();
        SingleInstance.Stop();
        _life.Shutdown();
    }

    private void Present(Window w)
    {
        _host.SetMacDockVisibility(true);
        if (Application.Current?.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime act)
            act.TryLeaveBackground();
        _host.ActivateApp();
        if (!w.IsVisible) w.Show();
        w.WindowState = WindowState.Normal;
        w.Topmost = true;
        w.Activate();
        DispatcherTimer.RunOnce(() => w.Topmost = false, TimeSpan.FromMilliseconds(500));
        SyncDockPolicy();
    }

    private List<Window> VisibleWindows() =>
        _life.Windows.Where(w => w.IsVisible).ToList();

    private void SyncDockPolicy() =>
        _host.SetMacDockVisibility(VisibleWindows().Count > 0);

    private void RefreshOpenWindowsTheme()
    {
        foreach (var w in _life.Windows)
        {
            Ui.StyleWindow(w);
            if (w is IThemeAware ta) ta.ApplyTheme();
        }
    }

    private WindowIcon IconFor(string color)
    {
        if (_icons.TryGetValue(color, out var cached)) return cached;
        var name = color switch
        {
            "#dc2626" or "#EF4444" => "red",
            "#2563eb" or "#3B82F6" => "blue",
            "#d97706" or "#F59E0B" => "amber",
            "#16a34a" or "#22C55E" => "green",
            _ => "gray",
        };
        WindowIcon icon;
        try
        {
            icon = new WindowIcon(AssetLoader.Open(new Uri($"avares://Fleetdeck.Desktop/Assets/tray-{name}.png")));
        }
        catch (Exception)
        {
            icon = Ui.AppIcon;
        }
        return _icons[color] = icon;
    }
}

public interface IThemeAware
{
    void ApplyTheme();
}
