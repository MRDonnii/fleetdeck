using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>
/// macOS Fuld diskadgang-vejledning: tre nummererede trin + live polling af agentens status.json.
/// </summary>
public sealed class AccessPanel : StackPanel
{
    private readonly Border _state = new() { Margin = new Thickness(2, 10, 2, 0) };
    private readonly Button _check;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _busy, _granted;
    public event Action? Granted;

    public AccessPanel()
    {
        Spacing = 6;
        var p = Ui.Pal;

        var open = Ui.Button("Åbn", primary: true, small: true);
        open.Click += async (_, _) =>
        {
            await CopyAsync(MacPaths.AgentExe);
            PlatformHost.Current.OpenSystemSettings(MacPaths.FullDiskAccessPane);
        };

        var reveal = Ui.Button("Vis i Finder", small: true);
        reveal.Click += (_, _) => PlatformHost.Current.RevealFile(MacPaths.AgentExe);

        var chip = new Button
        {
            Content = MacPaths.AgentExe,
            FontFamily = Ui.Mono,
            FontSize = 11,
            Padding = new Thickness(8, 3),
            Background = p.Elevated,
            BorderBrush = p.Border,
        };
        chip.Click += async (_, _) =>
        {
            await CopyAsync(MacPaths.AgentExe);
            SetState(SetupTone.Info, $"Stien er kopieret: {MacPaths.AgentExe}");
        };
        ToolTip.SetTip(chip, "Kopiér stien – indsæt den med ⌘ ⇧ G i vinduet, der åbner, når du trykker ＋.");

        var step2Left = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Ui.Text("2. Tryk ＋ og vælg agenten", 13, weight: FontWeight.SemiBold),
                Ui.Text("Brug ⌘ ⇧ G i filvælgeren og indsæt stien herunder:", 11.5, muted: true),
                chip,
            },
        };

        var illus = Ui.Toggle(true);
        illus.IsHitTestVisible = false;

        Children.Add(Ui.Card(
            Ui.Row("1. Åbn Fuld diskadgang i Systemindstillinger", "Anonymitet og sikkerhed → Fuld diskadgang.", open, divider: false),
            new Border { Height = 1, Background = p.Border, Margin = new Thickness(0, 8, 0, 8) },
            Ui.Pair(step2Left, reveal),
            Ui.Row("3. Slå kontakten til ved fleetdeck-agent", "Lås op med din adgangskode eller Touch ID, hvis Mac'en spørger.", illus, divider: true)));

        Children.Add(_state);

        _check = Ui.Button("Jeg har slået det til – tjek igen");
        _check.HorizontalAlignment = HorizontalAlignment.Center;
        _check.Margin = new Thickness(0, 6, 0, 0);
        _check.Click += async (_, _) => await RecheckAsync();
        Children.Add(_check);

        _timer.Tick += (_, _) => Poll();
        AttachedToVisualTree += (_, _) => { Poll(); _timer.Start(); };
        DetachedFromVisualTree += (_, _) => _timer.Stop();
    }

    private void SetState(SetupTone tone, string text)
    {
        var p = Ui.Pal;
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(Ui.LedDot(p.ToneBrush(tone), 9));
        var t = Ui.Text(text, 12, muted: tone != SetupTone.Ok);
        t.MaxWidth = 440;
        sp.Children.Add(t);
        _state.Child = sp;
    }

    private async Task CopyAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
            await cb.SetTextAsync(text);
    }

    private void Poll()
    {
        if (_busy) return;
        var s = PlatformHost.Current.ReadStatus();
        var fda = s?.MacAccess?.FullDiskAccess;
        if (fda == true) Done();
        else if (s is null || DateTime.UtcNow - s.Written > TrayView.Stale)
            SetState(SetupTone.Info, "Venter på, at Fleetdeck-tjenesten starter…");
        else if (fda == false)
            SetState(SetupTone.Warn, "Venter på adgang – Fleetdeck tjekker af sig selv.");
        else
            SetState(SetupTone.Info, "Venter på, at tjenesten tjekker adgangen…");
    }

    private void Done()
    {
        SetState(SetupTone.Ok, "Fuld diskadgang er givet. Fleetdeck kan nu tage iPad-backup og se hele Mac'en.");
        _check.IsVisible = false;
        if (_granted) return;
        _granted = true;
        Granted?.Invoke();
    }

    private async Task RecheckAsync()
    {
        _busy = true;
        _check.IsEnabled = false;
        try
        {
            SetState(SetupTone.Info, "Tjekker adgangen…");
            PlatformHost.Current.SendUserCommand(new TrayCommand { Action = "recheck_access" });
            if (await WaitForAsync(TimeSpan.FromSeconds(15))) { Done(); return; }
            SetState(SetupTone.Info, "Tjenesten skal genstartes for at få adgangen. Mac'en beder om din adgangskode…");
            var (ok, err) = await PlatformHost.Current.SendAdminCommandAsync(
                new TrayCommand { Action = "recheck_access" },
                "Fleetdeck genstarter kontrollen med administratoradgang.");
            if (!ok)
            {
                SetState(SetupTone.Warn, err ?? "Genstart afbrudt.");
                return;
            }
            if (await WaitForAsync(TimeSpan.FromSeconds(30))) { Done(); return; }
            SetState(SetupTone.Warn, "Fleetdeck ser stadig ikke Fuld diskadgang. Tjek, at fleetdeck-agent står i listen og er slået til.");
        }
        finally
        {
            _busy = false;
            _check.IsEnabled = true;
        }
    }

    private static async Task<bool> WaitForAsync(TimeSpan max)
    {
        var until = DateTime.UtcNow + max;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(1500);
            if (PlatformHost.Current.ReadStatus()?.MacAccess?.FullDiskAccess == true) return true;
        }
        return false;
    }
}

public sealed class AccessWindow : Window
{
    public AccessWindow()
    {
        Title = "Fleetdeck – Fuld diskadgang";
        Width = 540;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.StyleWindow(this);

        var sp = new StackPanel { Margin = new Thickness(26, 22), Spacing = 12 };
        sp.Children.Add(Ui.Hero(
            Ui.Text("Giv Fleetdeck Fuld diskadgang"),
            Ui.Text("Så kan Fleetdeck se og opdatere alle programmer og tage backup af iPads. macOS kræver, at du selv slår det til."),
            Ui.LedDot(DesktopPalette.LedWarn, 11)));
        sp.Children.Add(new AccessPanel());
        var close = Ui.Button("Luk", primary: true);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Click += (_, _) => Close();
        sp.Children.Add(close);
        Content = sp;
    }
}
