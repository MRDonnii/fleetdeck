using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>
/// FleetDeck OS statusvindue: maskinnavn + LED, evt. Mac Fuld diskadgang-banner, 3 KPI-kort, live job-kort,
/// hurtige switches, live FleetDeck OS tema-skifter (Skarp/Rund × Grafit/Aluminium/System), kompakt USB-oversigt,
/// support-knap og link til FleetDeck OS.
/// </summary>
public sealed class StatusWindow : Window, IThemeAware
{
    private readonly DesktopTray _tray;
    private readonly IPlatformHost _host;

    private readonly TextBlock _title = Ui.Text("FleetDeck");
    private readonly TextBlock _sub = Ui.Text("Forbinder…");
    private readonly Border _led = Ui.LedDot(DesktopPalette.LedIdle, 12);
    private readonly Border _accessBanner;

    private readonly TextBlock _kUp = Kpi(), _kAl = Kpi(), _kHe = Kpi();
    private readonly TextBlock _jobTitle = Ui.Text("Ingen opgaver kører");
    private readonly TextBlock _jobStep = Ui.Text("", 11.5, muted: true);
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100, Height = 6, IsVisible = false, Margin = new Thickness(0, 6, 0, 0) };

    private readonly ToggleSwitch _pause = Ui.Toggle();
    private readonly ToggleSwitch _notify = Ui.Toggle(DesktopSettings.Current.Notifications);
    private readonly ToggleSwitch _auto;
    private readonly ToggleSwitch _keepAwake = Ui.Toggle();
    private readonly TextBlock _keepAwakeState = Ui.Text("", 11.5, muted: true);
    private readonly Border _keepAwakeCard;
    private (bool On, DateTime At)? _keepAwakeSent;

    private readonly ComboBox _shapeBox = new() { MinWidth = 170 };
    private readonly ComboBox _materialBox = new() { MinWidth = 185 };

    private readonly TextBlock _usbSummary = Ui.Text("Ingen USB-enheder fundet", 12.5);
    private readonly TextBlock _extSummary = Ui.Text("", 11.5, muted: true);
    private readonly TextBlock _foot = Ui.Text("", 11.5, muted: true);

    private readonly StackPanel _root = new() { Margin = new Thickness(24, 18), Spacing = 10 };
    private TrayStatus? _lastStatus;
    private bool _loading;

    private static TextBlock Kpi() => new() { Text = "–", FontSize = 22, FontWeight = FontWeight.Bold };

    public StatusWindow(DesktopTray tray)
    {
        _tray = tray;
        _host = tray.Host;
        _auto = Ui.Toggle(_host.GetAutostart());

        Title = "FleetDeck";
        Width = 490;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.StyleWindow(this);

        // 1. Hero med maskinnavn + hardware LED
        _root.Children.Add(Ui.Hero(_title, _sub, _led));

        // 2. Mac Fuld diskadgang-banner
        var fixBtn = Ui.Button("Ret det…", primary: true, small: true);
        fixBtn.Click += (_, _) => _tray.ShowAccess();
        _accessBanner = Ui.Card(Ui.Pair(
            new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    Ui.Text("Fuld diskadgang mangler", 13, weight: FontWeight.SemiBold),
                    Ui.Text("FleetDeck kan ikke tage iPad-backup eller se hele Mac'en.", 11.5, muted: true),
                },
            },
            fixBtn));
        _accessBanner.BorderBrush = DesktopPalette.LedWarn;
        _accessBanner.IsVisible = false;
        _root.Children.Add(_accessBanner);

        // 3. 3 KPI-kort (Opdateringer, Alarmer, Helbred)
        var kpis = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        (TextBlock Val, string Label)[] kpiList = [(_kUp, "opdateringer"), (_kAl, "alarmer"), (_kHe, "helbred")];
        for (var i = 0; i < 3; i++)
        {
            var c = Ui.Card(kpiList[i].Val, Ui.Text(kpiList[i].Label, 11.5, muted: true));
            c.Margin = new Thickness(i == 0 ? 0 : 4, 0, i == 2 ? 0 : 4, 0);
            Grid.SetColumn(c, i);
            kpis.Children.Add(c);
        }
        _root.Children.Add(kpis);

        // 4. Live job-kort
        _root.Children.Add(Ui.Card(Ui.Section("I gang nu"), _jobTitle, _jobStep, _bar));

        // 5. Hurtige switches
        _root.Children.Add(Ui.Card(
            Ui.Section("Hurtig styring"),
            Ui.Row("Pause i 1 time", "Sætter installationer og opdateringer på pause (kræver administrator)", _pause, divider: false),
            Ui.Row("Vis ved login", "Starter FleetDeck-ikonet automatisk når du logger ind", _auto),
            Ui.Row("Desktop-notifikationer", "Vis besked ved nye jobs, beskeder og genstart", _notify)));

        _pause.IsCheckedChanged += async (_, _) =>
        {
            if (_loading) return;
            var on = _pause.IsChecked == true;
            var (ok, _) = await _tray.SetPauseAsync(on);
            if (!ok)
            {
                _loading = true;
                _pause.IsChecked = !on;
                _loading = false;
            }
        };
        _auto.IsCheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _host.SetAutostart(_auto.IsChecked == true);
        };
        _notify.IsCheckedChanged += (_, _) =>
        {
            if (_loading) return;
            DesktopSettings.Current.Notifications = _notify.IsChecked == true;
            DesktopSettings.Current.Save();
        };

        // 6. Hold vågen på strøm (betinget)
        _keepAwakeCard = Ui.Card(
            Ui.Row("Hold vågen på strøm", "Holder maskinen vågen når den er tilsluttet strøm", _keepAwake, divider: false),
            _keepAwakeState);
        _keepAwakeCard.IsVisible = false;
        _root.Children.Add(_keepAwakeCard);
        _keepAwake.IsCheckedChanged += (_, _) =>
        {
            if (_loading) return;
            var on = _keepAwake.IsChecked == true;
            if (_host.SendUserCommand(new TrayCommand { Action = "keepawake", On = on }))
            {
                _keepAwakeSent = (on, DateTime.UtcNow);
                _keepAwakeState.Text = "Sendes til FleetDeck-tjenesten…";
            }
            else
            {
                _loading = true;
                _keepAwake.IsChecked = !on;
                _loading = false;
                _keepAwakeState.Text = "Kunne ikke sende ordren – kører FleetDeck-tjenesten?";
            }
        };

        // 7. Live FleetDeck OS tema-/stilskifter
        _shapeBox.Items.Add("Rund · Nordisk (14 px)");
        _shapeBox.Items.Add("Skarp · Rack (4 px)");
        _shapeBox.SelectedIndex = DesktopSettings.Current.GetShape() == UiShape.Rack ? 1 : 0;

        _materialBox.Items.Add("Følg systemet");
        _materialBox.Items.Add("Anodiseret Grafit (Mørk)");
        _materialBox.Items.Add("Børstet Aluminium (Lys)");
        _materialBox.SelectedIndex = DesktopSettings.Current.GetMaterial() switch
        {
            UiMaterial.Graphite => 1,
            UiMaterial.Aluminium => 2,
            _ => 0,
        };

        _shapeBox.SelectionChanged += (_, _) => ApplyThemeFromControls();
        _materialBox.SelectionChanged += (_, _) => ApplyThemeFromControls();

        _root.Children.Add(Ui.Card(
            Ui.Section("Udseende · FleetDeck OS"),
            Ui.Row("Form", "Vælg hjørnegeometri for vinduer og kort", _shapeBox, divider: false),
            Ui.Row("Materiale", "Skift mellem Grafit, Aluminium eller systemtema", _materialBox)));

        // 8. Kompakt USB & funktioner oversigt
        var featBtn = Ui.Button("Funktioner & USB…", primary: true);
        featBtn.Click += (_, _) => _tray.ShowFeatures();
        _root.Children.Add(Ui.Card(
            Ui.Section("Funktioner & USB"),
            Ui.Pair(new StackPanel { Spacing = 2, Children = { _usbSummary, _extSummary } }, featBtn)));

        // 9. Support & FleetDeck OS browser
        var msgBtn = Ui.Button("Skriv til support…");
        msgBtn.Click += (_, _) => _tray.ShowCompose();
        var webBtn = Ui.Button("Åbn FleetDeck OS", primary: true);
        webBtn.Click += (_, _) => _tray.OpenWeb();

        var bottomRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { msgBtn, webBtn },
        };
        _foot.VerticalAlignment = VerticalAlignment.Center;
        _root.Children.Add(Ui.Pair(_foot, bottomRight));

        Content = new ScrollViewer
        {
            Content = _root,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };

        Opened += (_, _) => Ui.FitToScreen(this);
        Closing += (_, e) =>
        {
            if (!_tray.Quitting)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    private void ApplyThemeFromControls()
    {
        if (_loading) return;
        var shape = _shapeBox.SelectedIndex == 1 ? UiShape.Rack : UiShape.Nordic;
        var mat = _materialBox.SelectedIndex switch
        {
            1 => UiMaterial.Graphite,
            2 => UiMaterial.Aluminium,
            _ => UiMaterial.System,
        };
        DesktopStyle.SetTheme(shape, mat);
    }

    public void ApplyTheme()
    {
        var p = Ui.Pal;
        Ui.StyleWindow(this);
        foreach (var child in _root.Children)
        {
            if (child is Border b && b != _accessBanner)
            {
                b.Background = p.Surface;
                b.BorderBrush = p.Border;
                b.CornerRadius = new CornerRadius(p.CardCorner);
            }
            else if (child is Grid g)
            {
                foreach (var gc in g.Children)
                {
                    if (gc is Border kb)
                    {
                        kb.Background = p.Surface;
                        kb.BorderBrush = p.Border;
                        kb.CornerRadius = new CornerRadius(p.CardCorner);
                    }
                }
            }
        }
        _accessBanner.CornerRadius = new CornerRadius(p.CardCorner);
        _accessBanner.Background = p.Surface;
        _title.Foreground = p.Text;
        _sub.Foreground = p.Muted;
        _jobTitle.Foreground = p.Text;
        _jobStep.Foreground = p.Muted;
        _usbSummary.Foreground = p.Text;
        _extSummary.Foreground = p.Muted;
        _foot.Foreground = p.Muted;
        Show(_lastStatus);
    }

    public void Show(TrayStatus? s)
    {
        _lastStatus = s;
        _loading = true;
        var now = DateTime.UtcNow;
        var p = Ui.Pal;
        var state = TrayView.Of(s, now);

        _title.Text = s?.Machine is { Length: > 0 } m ? m : Environment.MachineName;
        _sub.Text = $"{_host.PlatformLabel} · " + (state is TrayView.State.Job or TrayView.State.Power
            ? $"Forbundet{(s!.Profile is { Length: > 0 } pr ? $" · profil {pr}" : "")}"
            : TrayView.Headline(s, now));
        _led.Background = p.LedFor(state);
        _accessBanner.IsVisible = _host.SupportsFullDiskAccess && TrayView.NeedsFullDiskAccess(s);

        if (s is null)
        {
            _loading = false;
            return;
        }

        _kUp.Text = s.Upgrades.ToString();
        _kUp.Foreground = s.Upgrades > 0 ? DesktopPalette.LedWarn : p.Text;
        _kAl.Text = s.Alerts.ToString();
        _kAl.Foreground = s.Alerts > 0 ? DesktopPalette.LedError : p.Text;
        _kHe.Text = TrayView.Health(s.Health);
        _kHe.Foreground = s.Health switch
        {
            "ok" => DesktopPalette.LedOk,
            "warning" => DesktopPalette.LedWarn,
            "critical" => DesktopPalette.LedError,
            _ => p.Text,
        };

        if (s.Job is { } j)
        {
            _jobTitle.Text = j.Title;
            _jobStep.Text = j.Step;
            _bar.IsVisible = true;
            _bar.IsIndeterminate = j.Percent is null;
            _bar.Value = j.Percent ?? 0;
        }
        else if (s.PowerAt is { } pa && pa > now)
        {
            _jobTitle.Text = $"{(s.PowerMode == JobTypes.Reboot ? "Genstarter" : "Slukker")} kl. {pa.ToLocalTime():HH:mm}";
            _jobStep.Text = "Planlagt fra FleetDeck – gem dit arbejde";
            _bar.IsVisible = false;
        }
        else
        {
            _jobTitle.Text = s.PausedUntil is { } u && u > now
                ? $"På pause til {u.ToLocalTime():HH:mm}"
                : "Ingen opgaver kører";
            _jobStep.Text = "";
            _bar.IsVisible = false;
        }

        _pause.IsChecked = s.PausedUntil > now;
        _auto.IsChecked = _host.GetAutostart();
        _keepAwakeCard.IsVisible = s.KeepAwake is not null;
        if (s.KeepAwake is { } ka)
        {
            var waiting = _keepAwakeSent is { } sent && sent.On != ka.Setting && now - sent.At < TimeSpan.FromSeconds(15);
            if (!waiting)
            {
                _keepAwakeSent = null;
                _keepAwake.IsChecked = ka.Setting;
                _keepAwakeState.Text = MacKeepAwake.Text(ka);
            }
        }

        // Kompakt USB-resumé
        var usbCount = s.UsbDevices.Count;
        var shared = s.UsbIp?.SharedCount ?? s.UsbDevices.Count(d => d.Shared);
        var attached = s.UsbIp?.AttachedCount ?? s.UsbDevices.Count(d => string.Equals(d.State, "attached", StringComparison.OrdinalIgnoreCase));
        _usbSummary.Text = usbCount == 0
            ? "Ingen tilsluttede USB-enheder (ESP, iPad, BIOS, Pi SD)"
            : $"{usbCount} USB-enhed{(usbCount == 1 ? "" : "er")}" +
              (shared > 0 ? $" · {shared} delt over LAN" : "") +
              (attached > 0 ? $" · {attached} forbundet" : "");

        var installedExt = s.Extensions.Count(e => e.Installed);
        var totalExt = s.Extensions.Count > 0 ? s.Extensions.Count : Fleetdeck.Shared.Extensions.BuiltIn.Count(e => e.For(_host.PlatformKey) is not null);
        _extSummary.Text = $"{installedExt} af {totalExt} udvidelser klar";

        _foot.Text = s.LastContact is { } lc ? $"Sidst i kontakt: {TrayView.Ago(lc, now)}" : s.Error ?? "";
        _loading = false;
    }
}
