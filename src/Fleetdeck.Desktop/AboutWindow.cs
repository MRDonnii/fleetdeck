using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>
/// "Om & Fejlfinding": version, OS/arkitektur, platformstatus, read-only log-tail (60 linjer),
/// "Kopiér fejlfindingsinfo", "Gem diagnose…" og (kun Mac) "Fuld diskadgang…".
/// </summary>
public sealed class AboutWindow : Window, IThemeAware
{
    private readonly DesktopTray _tray;
    private readonly IPlatformHost _host;

    private readonly TextBlock _facts = Ui.Text("", 12);
    private readonly TextBox _log = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        Height = 230,
        FontSize = 11,
        FontFamily = Ui.Mono,
    };
    private readonly Pill _status = new();
    private readonly StackPanel _root = new() { Margin = new Thickness(24, 18), Spacing = 10 };

    public AboutWindow(DesktopTray tray)
    {
        _tray = tray;
        _host = tray.Host;

        Title = "FleetDeck – Om & Fejlfinding";
        Width = 650;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.StyleWindow(this);

        _root.Children.Add(Ui.Hero(
            Ui.Text($"FleetDeck Desktop ({_host.PlatformLabel})"),
            Ui.Text($"App {PlatformHostBase.AppVersion} · {RuntimeInformation.OSArchitecture} · {Environment.OSVersion.VersionString}")));

        _root.Children.Add(Ui.Card(Ui.Section("Platformstatus"), _facts));
        _root.Children.Add(Ui.Card(Ui.Section($"Agentlog ({_host.LogFile})"), _log));

        var copyBtn = Ui.Button("Kopiér fejlfindingsinfo");
        copyBtn.Click += async (_, _) =>
        {
            if (Clipboard is { } cb)
            {
                await cb.SetTextAsync(BuildReport());
                _status.Set("Fejlfindingsinfo kopieret til udklipsholderen.", 'o');
            }
        };

        var diagBtn = Ui.Button("Gem diagnose…", primary: true);
        diagBtn.Click += async (_, _) =>
        {
            var (path, err) = await _host.ExportDiagnoseAsync(_host.ReadStatus());
            _status.Set(path is not null ? $"Diagnose gemt: {path}" : $"Kunne ikke gemme diagnose: {err}", path is not null ? 'o' : 'b');
        };

        var setupBtn = Ui.Button("Opsætning & Server…");
        setupBtn.Click += (_, _) => _tray.ShowSetup();

        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { copyBtn, diagBtn, setupBtn })
        {
            b.Margin = new Thickness(0, 0, 8, 6);
            row.Children.Add(b);
        }

        if (_host.SupportsFullDiskAccess)
        {
            var accessBtn = Ui.Button("Fuld diskadgang…");
            accessBtn.Margin = new Thickness(0, 0, 8, 6);
            accessBtn.Click += (_, _) => _tray.ShowAccess();
            row.Children.Add(accessBtn);
        }

        var closeBtn = Ui.Button("Luk");
        closeBtn.Margin = new Thickness(0, 0, 8, 6);
        closeBtn.Click += (_, _) => Close();
        row.Children.Add(closeBtn);

        _root.Children.Add(row);
        _root.Children.Add(_status);

        Content = new ScrollViewer
        {
            Content = _root,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };

        Opened += (_, _) => { Ui.FitToScreen(this); Refresh(); };
    }

    public void ApplyTheme()
    {
        var p = Ui.Pal;
        Ui.StyleWindow(this);
        foreach (var child in _root.Children)
        {
            if (child is Border b && b != _status)
            {
                b.Background = p.Surface;
                b.BorderBrush = p.Border;
                b.CornerRadius = new CornerRadius(p.CardCorner);
            }
        }
        _facts.Foreground = p.Text;
    }

    public void Refresh()
    {
        var s = _host.ReadStatus();
        var now = DateTime.UtcNow;
        var lines = new List<string>
        {
            $"Platform:          {_host.PlatformLabel} ({RuntimeInformation.OSArchitecture}) · .NET {Environment.Version}",
            $"Agent installeret: {(_host.IsAgentInstalled ? "ja" : "nej")}  ·  status skrevet: {(s is null ? "aldrig" : TrayView.Ago(s.Written, now))}",
            $"Maskine:           {s?.Machine ?? Environment.MachineName}  ·  server: {(s?.Server is { Length: > 0 } sv ? sv : "–")}",
            $"Forbindelse:       {TrayView.Headline(s, now)}{(s?.Error is { Length: > 0 } e ? $" ({e})" : "")}",
            $"Agent-version:     {(s?.Version is { Length: > 0 } v ? v : "–")}  ·  sidst i kontakt: {(s?.LastContact is { } lc ? TrayView.Ago(lc, now) : "–")}",
            $"USB/IP:            {(_host.SupportsUsbIpShare ? (s?.UsbIp?.Available == true ? $"{s.UsbIp.Tool} klar" : "ikke klar") : "ikke understøttet på macOS")}",
        };
        if (_host.SupportsFullDiskAccess)
        {
            var a = s?.MacAccess;
            lines.Add($"Fuld diskadgang:   {(a?.FullDiskAccess switch { true => "ja", false => "MANGLER", _ => "ukendt" })}  ·  signatur: {a?.Signature ?? "–"}");
        }
        _facts.Text = string.Join('\n', lines);

        _log.Text = _host.ReadLogTail(60);
        _log.CaretIndex = _log.Text?.Length ?? 0;
    }

    private string BuildReport() =>
        $"FleetDeck Desktop {PlatformHostBase.AppVersion} ({_host.PlatformLabel}, {RuntimeInformation.OSArchitecture})\n" +
        $"{_facts.Text}\n\n--- Seneste 60 loglinjer ---\n{_log.Text}";
}
