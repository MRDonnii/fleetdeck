using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>
/// Dedikeret nedtællingsvindue på Windows, macOS og Linux de sidste 5 minutter før en planlagt genstart eller slukning.
/// Viser live mm:ss, progress bar, "Udsæt 60 min.", "Genstart nu" / "Sluk nu" og "OK".
/// </summary>
public sealed class CountdownWindow : Window
{
    private readonly TextBlock _title = Ui.Text("");
    private readonly TextBlock _sub = Ui.Text("");
    private readonly TextBlock _head = Ui.Text("", 12.5, muted: true);
    private readonly TextBlock _left = new() { FontSize = 32, FontWeight = FontWeight.Bold };
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100, Height = 8, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button _postpone;
    private readonly Button _nowBtn;
    private readonly Button _okBtn;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };

    private DateTime _atUtc;
    private string _mode;
    private readonly double _totalSeconds;
    private readonly Action _onPostpone;
    private readonly Action _onNow;

    public CountdownWindow(string mode, DateTime atUtc, Action onPostpone, Action onNow)
    {
        _mode = mode;
        _atUtc = atUtc;
        _onPostpone = onPostpone;
        _onNow = onNow;
        _totalSeconds = Math.Max(60, (atUtc - DateTime.UtcNow).TotalSeconds);

        Title = "Fleetdeck – Planlagt genstart/sluk";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.StyleWindow(this);

        var root = new StackPanel { Margin = new Thickness(24, 18), Spacing = 12 };
        root.Children.Add(Ui.Hero(_title, _sub, Ui.LedDot(DesktopPalette.LedWarn, 12)));

        var card = Ui.Card(_head, _left, _bar);
        root.Children.Add(card);

        _nowBtn = Ui.Button(PlannedPower.NowLabel(mode));
        _nowBtn.Click += (_, _) => { _onNow(); Close(); };

        _postpone = Ui.Button($"Udsæt {PlannedPower.PostponeMinutes} min.");
        _postpone.Click += (_, _) => { _onPostpone(); Close(); };

        _okBtn = Ui.Button("OK", primary: true);
        _okBtn.Click += (_, _) => Close();

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { _nowBtn, _postpone, _okBtn },
        };
        root.Children.Add(btnRow);

        Content = root;
        UpdateTexts();

        _tick.Tick += (_, _) => UpdateTime();
        Opened += (_, _) => { UpdateTime(); _tick.Start(); };
        Closed += (_, _) => _tick.Stop();
    }

    public void UpdatePlan(string mode, DateTime atUtc)
    {
        _mode = mode;
        _atUtc = atUtc;
        UpdateTexts();
        UpdateTime();
    }

    private void UpdateTexts()
    {
        var reboot = _mode == JobTypes.Reboot;
        _title.Text = reboot ? "Maskinen genstarter snart" : "Maskinen slukker snart";
        _sub.Text = "Gem dit arbejde og luk dine programmer.";
        _nowBtn.Content = PlannedPower.NowLabel(_mode);
    }

    private void UpdateTime()
    {
        var rem = _atUtc - DateTime.UtcNow;
        if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
        _head.Text = $"Planlagt kl. {_atUtc.ToLocalTime():HH:mm} – om";
        _left.Text = $"{(int)rem.TotalMinutes}:{rem.Seconds:00}";
        _left.Foreground = rem.TotalSeconds <= 60 ? DesktopPalette.LedError : Ui.Pal.Text;
        _bar.Value = Math.Clamp(100 - 100 * rem.TotalSeconds / _totalSeconds, 0, 100);
    }
}
