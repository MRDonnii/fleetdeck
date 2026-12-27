using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>
/// Samtale med support + "Skriv til support".
/// Enter sender, Skift+Enter giver ny linje. Understøtter svarknapper, "Vedhæft skærmbillede" (Win/Mac/Linux) og "Send logfiler".
/// </summary>
public sealed class MessageWindow : Window
{
    private readonly IPlatformHost _host;
    private readonly bool _compose;
    private readonly TextBlock _title = Ui.Text("");
    private readonly TextBlock _sub = Ui.Text("");
    private readonly StackPanel _convo = new() { Spacing = 4 };
    private readonly ScrollViewer _scroll;
    private readonly Border _convoCard;
    private readonly TextBox _reply;
    private readonly Border _shotRow;
    private readonly TextBlock _shotLabel = Ui.Text("", 11.5, muted: true);
    private readonly Button _shotBtn;
    private readonly TextBlock _state = Ui.Text("", 11.5, muted: true);
    private readonly WrapPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

    private HelpdeskInbox _inbox = new();
    private DateTime _written;
    private string? _sentNote;
    private string? _attachedScreenshotFile;

    public bool Compose => _compose;

    public MessageWindow(IPlatformHost host, bool compose)
    {
        _host = host;
        _compose = compose;

        Title = "Fleetdeck – Beskeder";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.StyleWindow(this);

        var root = new StackPanel { Margin = new Thickness(24, 18), Spacing = 10 };
        root.Children.Add(Ui.Hero(_title, _sub));

        _scroll = new ScrollViewer
        {
            MaxHeight = 250,
            Content = _convo,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        _convoCard = Ui.Card(_scroll);
        _convoCard.IsVisible = false;
        root.Children.Add(_convoCard);

        _reply = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 86,
            MaxLength = HelpdeskText.MaxText,
            PlaceholderText = compose
                ? "Hvad er der galt? (Enter sender, Skift+Enter giver ny linje)"
                : HelpdeskView.ReplyHint,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8),
        };
        _reply.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return)) return;
            var m = e.KeyModifiers;
            if (!HelpdeskView.EnterSends(
                    m.HasFlag(KeyModifiers.Shift),
                    m.HasFlag(KeyModifiers.Control) || m.HasFlag(KeyModifiers.Meta),
                    m.HasFlag(KeyModifiers.Alt))) return;
            e.Handled = true;
            Submit();
        }, RoutingStrategies.Tunnel);
        root.Children.Add(_reply);

        _shotBtn = Ui.Button("Vedhæft skærmbillede", small: true);
        _shotBtn.Click += async (_, _) => await CaptureScreenshotAsync();

        var clearShot = Ui.Button("Fjern", small: true);
        clearShot.Click += (_, _) => ClearScreenshot(deleteFile: true);

        _shotRow = new Border
        {
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _shotBtn, _shotLabel, clearShot },
            },
        };
        clearShot.IsVisible = false;
        _shotBtn.Tag = clearShot;
        root.Children.Add(_shotRow);

        root.Children.Add(_state);
        root.Children.Add(_buttons);

        Content = new ScrollViewer
        {
            Content = root,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };

        Opened += (_, _) => { Ui.FitToScreen(this); FocusReply(); };
        Activated += (_, _) => FocusReply();

        if (compose)
        {
            _title.Text = "Skriv til support";
            _sub.Text = "Beskriv problemet. Svaret kommer her i Fleetdeck.";
            BuildButtons();
        }
    }

    public void FocusReply() =>
        Dispatcher.UIThread.Post(() =>
        {
            _reply.Focus();
            _reply.CaretIndex = _reply.Text?.Length ?? 0;
        }, DispatcherPriority.Input);

    public void Show(HelpdeskInbox inbox)
    {
        if (_compose) return;
        if (inbox.Written == _written && _convo.Children.Count > 0)
        {
            _state.Text = _sentNote ?? HelpdeskText.SendState(inbox.Lines, DateTime.UtcNow);
            return;
        }

        _inbox = inbox;
        _written = inbox.Written;
        _sentNote = null;

        _title.Text = HelpdeskView.Title(inbox);
        _sub.Text = HelpdeskView.Sub(inbox);

        _convo.Children.Clear();
        foreach (var l in HelpdeskView.Recent(inbox))
        {
            _convo.Children.Add(Ui.Text(HelpdeskView.Head(l), 11.5, muted: true));
            var body = Ui.Text(HelpdeskView.Body(l), 13, weight: l.Mine ? FontWeight.Normal : FontWeight.SemiBold);
            body.Margin = new Thickness(0, 0, 0, 8);
            _convo.Children.Add(body);
            if (HelpdeskView.Answered(l) is { } a)
                _convo.Children.Add(Ui.Text(a, 12, muted: true));
        }

        _convoCard.IsVisible = _convo.Children.Count > 0;
        _state.Text = HelpdeskText.SendState(inbox.Lines, DateTime.UtcNow);
        BuildButtons();
        Dispatcher.UIThread.Post(() => _scroll.ScrollToEnd(), DispatcherPriority.Background);

        var unread = inbox.Unread.Select(l => l.Id).ToList();
        if (unread.Count > 0)
            _host.SendUserCommand(new TrayCommand { Action = "helpdesk_read", Ids = unread });
    }

    private void BuildButtons()
    {
        _buttons.Children.Clear();
        var list = new List<Button>();
        if (_compose)
        {
            list.Add(Btn(HelpdeskView.LogsLabel, () => Send("helpdesk_logs", null, allowEmpty: true)));
            list.Add(Btn("Annullér", () => { ClearScreenshot(deleteFile: true); Close(); }));
            list.Add(Btn("Send", Submit, primary: true));
        }
        else
        {
            if (HelpdeskView.Ask(_inbox) is { } ask)
            {
                for (var i = 0; i < ask.Buttons.Count; i++)
                {
                    var idx = i;
                    list.Add(Btn(ask.Buttons[i].Label, () => Send("helpdesk_reply", idx, allowEmpty: true, replyTo: ask.Id)));
                }
            }
            else
            {
                list.Add(Btn(HelpdeskView.CloseLabel, Close));
            }
            list.Insert(0, Btn(HelpdeskView.LogsLabel, () => Send("helpdesk_logs", null, allowEmpty: true)));
            list.Add(Btn(HelpdeskView.SendLabel, Submit, primary: true));
        }

        foreach (var b in list)
        {
            b.Margin = new Thickness(8, 4, 0, 0);
            _buttons.Children.Add(b);
        }
    }

    private static Button Btn(string text, Action click, bool primary = false)
    {
        var b = Ui.Button(text, primary);
        b.Click += (_, _) => click();
        return b;
    }

    private async Task CaptureScreenshotAsync()
    {
        _shotBtn.IsEnabled = false;
        _shotLabel.Text = "Tager skærmbillede…";
        var wasOpacity = Opacity;
        try
        {
            Opacity = 0;
            await Task.Delay(220);
            var fileName = await _host.CaptureScreenshotToUserCmdAsync();
            Opacity = wasOpacity;

            if (fileName is null)
            {
                _shotLabel.Text = "Kunne ikke tage skærmbillede (intet skærmværktøj fundet eller nægtet adgang).";
                return;
            }

            ClearScreenshot(deleteFile: true);
            _attachedScreenshotFile = fileName;
            _shotLabel.Text = "Skærmbillede vedhæftet ✓";
            if (_shotBtn.Tag is Button clear) clear.IsVisible = true;
        }
        finally
        {
            Opacity = wasOpacity;
            _shotBtn.IsEnabled = true;
            FocusReply();
        }
    }

    private void ClearScreenshot(bool deleteFile)
    {
        if (deleteFile && _attachedScreenshotFile is { Length: > 0 } old)
        {
            try
            {
                var p = Path.Combine(_host.UserCmdDir, old);
                if (File.Exists(p)) File.Delete(p);
            }
            catch { }
        }
        _attachedScreenshotFile = null;
        _shotLabel.Text = "";
        if (_shotBtn.Tag is Button clear) clear.IsVisible = false;
    }

    private void Submit() => Send("helpdesk_reply", null, allowEmpty: false);

    private void Send(string action, int? button, bool allowEmpty, int? replyTo = null)
    {
        var text = _reply.Text ?? "";
        var hasShot = _attachedScreenshotFile is { Length: > 0 };
        if (!allowEmpty && string.IsNullOrWhiteSpace(text) && !hasShot)
        {
            _state.Text = "Skriv et svar først (eller vedhæft et skærmbillede).";
            FocusReply();
            return;
        }

        var c = new TrayCommand
        {
            Action = action,
            Text = text,
            Button = button,
            ReplyTo = _compose ? null : replyTo ?? HelpdeskView.LastFromSupport(_inbox),
            File = action == "helpdesk_reply" ? _attachedScreenshotFile : null,
        };

        if (!_host.SendUserCommand(c))
        {
            _state.Text = "Kunne ikke sendes – kører Fleetdeck-tjenesten?";
            return;
        }

        _reply.Text = "";
        ClearScreenshot(deleteFile: false);

        if (_compose)
        {
            _host.Notify(action == "helpdesk_logs" ? "Logfilerne sendes. Du får svar her." : "Sendt. Du får svar her.");
            Close();
            return;
        }

        _sentNote = action == "helpdesk_logs" ? "Samler og sender logfiler…" : "Sendes…";
        _state.Text = _sentNote;
        FocusReply();
    }
}
