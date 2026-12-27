using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>
/// "Funktioner & USB" — det samlede kontrolpanel på Windows, macOS og Linux:
/// Sektion 1: Tilsluttede USB-enheder & USB/IP Pass-through (Del over LAN / Stop deling / Forbind på LAN / Frakobl / Opdatér USB)
/// Sektion 2: ESP Flasher, BIOS USB & Pi SD (1-klik ESP Flasher, Linux udev + dialout opsætning, hurtige links)
/// Sektion 3: Systemudvidelser & Måling (alle platformens udvidelser + temperatur-toggle på Mac)
/// </summary>
public sealed class FeaturesUsbWindow : Window, IThemeAware
{
    private readonly DesktopTray _tray;
    private readonly IPlatformHost _host;

    private readonly StackPanel _root = new() { Margin = new Thickness(24, 18), Spacing = 12 };
    private readonly StackPanel _usbList = new() { Spacing = 8 };
    private readonly StackPanel _usbIpPanel = new() { Spacing = 8 };
    private readonly StackPanel _espPanel = new() { Spacing = 8 };
    private readonly StackPanel _extList = new() { Spacing = 6 };
    private readonly Pill _result = new();

    private readonly TextBox _attachHost = new() { PlaceholderText = "Værts-IP (fx 192.168.1.50)", Width = 185 };
    private readonly TextBox _attachBusId = new() { PlaceholderText = "Bus-ID (fx 1-4)", Width = 130 };
    private readonly Button _attachBtn = Ui.Button("Forbind", primary: true, small: true);
    private readonly Button _refreshUsbBtn = Ui.Button("Opdatér USB", small: true);

    private readonly Dictionary<string, (bool On, DateTime At)> _sent = [];
    private readonly Dictionary<string, DateTime> _lastPending = [];
    private TrayStatus? _st;
    private string _usbSig = "";
    private string _extSig = "";
    private bool _busy;

    public FeaturesUsbWindow(DesktopTray tray)
    {
        _tray = tray;
        _host = tray.Host;

        Title = "FleetDeck – Funktioner & USB";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.StyleWindow(this);

        _root.Children.Add(Ui.Hero(
            Ui.Text("Funktioner & USB"),
            Ui.Text($"Tilsluttede USB-enheder, USB/IP pass-through, ESP Flasher og udvidelser på {_host.PlatformLabel}.")));

        // Sektion 1: Tilsluttede USB-enheder & USB/IP Pass-through
        _refreshUsbBtn.Click += (_, _) =>
        {
            if (_host.SendUserCommand(new TrayCommand { Action = "usb_refresh" }))
                _result.Set("Opdaterer USB-oversigt fra agenten…", 'i');
            else
                _result.Set("Kunne ikke sende usb_refresh – kører FleetDeck-tjenesten?", 'w');
        };

        _attachBtn.Click += async (_, _) => await AttachUsbIpAsync();

        var usbHeader = Ui.Pair(Ui.Section("1 · Tilsluttede USB-enheder & USB/IP Pass-through"), _refreshUsbBtn);
        _root.Children.Add(Ui.Card(usbHeader, _usbIpPanel, _usbList));

        // Sektion 2: ESP Flasher, BIOS USB & Pi SD
        _root.Children.Add(Ui.Card(Ui.Section("2 · ESP Flasher, BIOS USB & Pi SD"), _espPanel));

        // Sektion 3: Systemudvidelser & Måling
        _root.Children.Add(Ui.Card(Ui.Section("3 · Systemudvidelser & Måling"), _extList));

        _root.Children.Add(_result);

        var close = Ui.Button("Luk");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Click += (_, _) => Hide();
        _root.Children.Add(close);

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

    public void ApplyTheme()
    {
        var p = Ui.Pal;
        Ui.StyleWindow(this);
        foreach (var child in _root.Children)
        {
            if (child is Border b && b != _result)
            {
                b.Background = p.Surface;
                b.BorderBrush = p.Border;
                b.CornerRadius = new CornerRadius(p.CardCorner);
            }
        }
        _usbSig = "";
        _extSig = "";
        Show(_st);
    }

    public void Show(TrayStatus? s)
    {
        _st = s;
        RenderUsbSection(s);
        RenderEspSection(s);
        RenderExtensionsSection(s);
    }

    private void RenderUsbSection(TrayStatus? s)
    {
        var ip = s?.UsbIp;
        var devs = s?.UsbDevices ?? [];
        var sig = $"{_host.PlatformKey}|{ip?.Available}|{ip?.Tool}|{ip?.CanShare}|{ip?.CanAttach}|{ip?.SharedCount}|{ip?.AttachedCount}|{ip?.Note}|" +
                  string.Join(";", devs.Select(d => $"{d.Kind}:{d.Name}:{d.Detail}:{d.State}:{d.BusId}:{d.VidPid}:{d.CanShare}:{d.Shared}:{d.Host}:{d.Port}")) +
                  $"|busy:{_busy}";
        if (sig == _usbSig) return;
        _usbSig = sig;

        _usbIpPanel.Children.Clear();
        _usbList.Children.Clear();

        var p = Ui.Pal;

        // USB/IP Pass-through status & attach-boks
        if (!_host.SupportsUsbIpShare && !_host.SupportsUsbIpAttach)
        {
            _usbIpPanel.Children.Add(Ui.ElevatedCard(
                Ui.Pair(
                    Ui.Text("USB/IP Pass-through", 13, weight: FontWeight.SemiBold),
                    Ui.Badge("Ikke understøttet", DesktopPalette.LedIdle)),
                Ui.Text("macOS understøtter ikke kernetilføjelsen usbip – brug Linux eller Windows som vært/klient.", 12, muted: true)));
        }
        else
        {
            var ready = ip?.Available == true;
            var toolLabel = ip?.Tool is { Length: > 0 } t && t != "none"
                ? t
                : _host.PlatformKey == Platforms.Windows ? "usbipd" : "usbip";
            var statusText = ready
                ? $"{toolLabel} er klar · {ip!.SharedCount} delt · {ip.AttachedCount} forbundet"
                : ip?.Note is { Length: > 0 } note
                    ? note
                    : $"{toolLabel} er ikke installeret eller tjenesten kører ikke";

            var summaryCard = Ui.ElevatedCard(
                Ui.Pair(
                    new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            Ui.Text($"USB/IP Pass-through ({toolLabel})", 13, weight: FontWeight.SemiBold),
                            Ui.Text(statusText, 12, muted: true),
                        },
                    },
                    Ui.Badge(ready ? "Klar" : "Ikke klar", ready ? DesktopPalette.LedOk : DesktopPalette.LedWarn)));

            if (_host.SupportsUsbIpAttach && (ip?.CanAttach ?? true))
            {
                var attachBox = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
                attachBox.Children.Add(Ui.Text("Forbind til delt USB-enhed på LAN", 12.5, weight: FontWeight.SemiBold));
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(_attachHost);
                row.Children.Add(_attachBusId);
                _attachBtn.IsEnabled = !_busy;
                row.Children.Add(_attachBtn);
                attachBox.Children.Add(row);
                attachBox.Children.Add(Ui.Text("Kun lokale LAN-/Tailscale-adresser (RFC1918, 100.64.0.0/10, loopback) og gyldigt Bus-ID (fx 1-4).", 11, muted: true));
                ((StackPanel)summaryCard.Child!).Children.Add(attachBox);
            }

            _usbIpPanel.Children.Add(summaryCard);
        }

        // Liste af tilsluttede USB-enheder grupperet med badges
        if (devs.Count == 0)
        {
            _usbList.Children.Add(Ui.Text("Ingen USB-enheder registreret endnu. Klik \"Opdatér USB\" for at scanne nu.", 12, muted: true));
            return;
        }

        foreach (var d in devs)
        {
            var (badgeLabel, badgeBrush) = d.Kind switch
            {
                "ipad" => ("iPad USB", DesktopPalette.LedJob),
                "esp" => ("ESP Flasher", DesktopPalette.LedOk),
                "usbip" => ("USB/IP", p.Accent),
                "bios_usb" => ("BIOS USB", DesktopPalette.LedWarn),
                "pi_sd" => ("Pi SD", DesktopPalette.LedOk),
                _ => (d.Kind.ToUpperInvariant(), DesktopPalette.LedIdle),
            };

            var info = new StackPanel { Spacing = 2 };
            var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            titleLine.Children.Add(Ui.Badge(badgeLabel, badgeBrush));
            titleLine.Children.Add(Ui.Text(d.Name, 13, weight: FontWeight.SemiBold));
            info.Children.Add(titleLine);

            var meta = new List<string>();
            if (!string.IsNullOrWhiteSpace(d.Detail)) meta.Add(d.Detail);
            if (!string.IsNullOrWhiteSpace(d.BusId)) meta.Add($"Bus {d.BusId}");
            if (!string.IsNullOrWhiteSpace(d.VidPid)) meta.Add(d.VidPid);
            if (!string.IsNullOrWhiteSpace(d.Host)) meta.Add($"Vært {d.Host}");
            if (d.Port is int port) meta.Add($"Port {port}");
            if (!string.IsNullOrWhiteSpace(d.State)) meta.Add(d.State);
            if (meta.Count > 0) info.Children.Add(Ui.Text(string.Join(" · ", meta), 11.5, muted: true));

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

            if (_host.SupportsUsbIpShare && d.CanShare && !string.IsNullOrWhiteSpace(d.BusId))
            {
                var shareBtn = Ui.Button(d.Shared ? "Stop deling" : "Del over LAN", primary: !d.Shared, small: true);
                shareBtn.IsEnabled = !_busy;
                shareBtn.Click += async (_, _) => await ShareUsbIpAsync(d);
                actions.Children.Add(shareBtn);
            }

            if (_host.SupportsUsbIpAttach &&
                (string.Equals(d.State, "attached", StringComparison.OrdinalIgnoreCase) || d.Port is not null) &&
                d.Port is int attachedPort)
            {
                var detachBtn = Ui.Button("Frakobl", small: true);
                detachBtn.IsEnabled = !_busy;
                detachBtn.Click += async (_, _) => await DetachUsbIpAsync(attachedPort, d.Name);
                actions.Children.Add(detachBtn);
            }

            _usbList.Children.Add(Ui.ElevatedCard(Ui.Pair(info, actions)));
        }
    }

    private void RenderEspSection(TrayStatus? s)
    {
        _espPanel.Children.Clear();

        var espBtn = Ui.Button("Åbn ESP Flasher (localhost:8587)", primary: true);
        espBtn.Click += (_, _) => _tray.OpenEsp();

        _espPanel.Children.Add(Ui.Pair(
            new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    Ui.Text("ESP Flasher via sikker localhost-bro", 13, weight: FontWeight.SemiBold),
                    Ui.Text("Giver Web Serial-adgang direkte i Chrome/Edge uden ekstra certifikater.", 11.5, muted: true),
                },
            },
            espBtn));

        // Linux: udev-regler + dialout boks hvis LinuxEspUdevOk == false
        if (_host.PlatformKey == Platforms.Linux && s?.UsbIp?.LinuxEspUdevOk == false)
        {
            var udevBtn = Ui.Button("Opsæt USB-adgang (udev + dialout)", primary: true, small: true);
            udevBtn.IsEnabled = !_busy;
            udevBtn.Click += async (_, _) => await SetupLinuxUdevAsync();

            var warnCard = Ui.ElevatedCard(Ui.Pair(
                new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        Ui.Text("Linux USB-adgang til ESP mangler", 13, weight: FontWeight.SemiBold),
                        Ui.Text(s.UsbIp.LinuxEspUdevHint is { Length: > 0 } h
                            ? h
                            : "udev-regler (99-fleetdeck-esp.rules) og dialout-gruppe skal opsættes for seriel adgang uden root.",
                            11.5, muted: true),
                    },
                },
                udevBtn));
            warnCard.BorderBrush = DesktopPalette.LedWarn;
            _espPanel.Children.Add(warnCard);
        }

        // Hurtige links til BIOS USB-stik og Pi SD-kort i FleetDeck OS
        var biosBtn = Ui.Button("BIOS USB-stik i FleetDeck OS", small: true);
        biosBtn.Click += (_, _) => _tray.OpenWeb("/bios-usb");
        var piBtn = Ui.Button("Pi SD-kort i FleetDeck OS", small: true);
        piBtn.Click += (_, _) => _tray.OpenWeb("/pi-sd");

        var linksRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { biosBtn, piBtn },
        };
        _espPanel.Children.Add(linksRow);
    }

    private void RenderExtensionsSection(TrayStatus? s)
    {
        var now = DateTime.UtcNow;
        foreach (var e in s?.Extensions ?? [])
            if (e.Pending) _lastPending[e.Id] = now;

        // På macOS bruger vi MacFeatures.Rows som inkluderer Temperaturmåling-toggle + platformens værktøjer
        if (_host.PlatformKey == Platforms.Mac)
        {
            var rows = MacFeatures.Rows(s, Fleetdeck.Shared.Extensions.BuiltIn, _sent, now);
            foreach (var r in rows)
            {
                if (!_sent.TryGetValue(r.Id, out var x)) continue;
                if (MacFeatures.Outcome(r, x, _lastPending.TryGetValue(r.Id, out var lp) ? lp : null, now) is not { } o) continue;
                _result.Set(o.Text, o.Tone);
                _sent.Remove(r.Id);
                _lastPending.Remove(r.Id);
            }

            var sig = string.Join("|", rows.Select(r => $"{r.Id}:{r.On}:{r.Busy}:{r.CanChange}:{r.Sub}")) + $"|busy:{_busy}";
            if (sig == _extSig) return;
            _extSig = sig;
            _extList.Children.Clear();

            foreach (var r in rows)
            {
                Control right;
                if (r.Kind == MacFeatures.Kind.Toggle)
                {
                    var t = Ui.Toggle(r.On);
                    t.IsEnabled = r.CanChange && !_busy;
                    t.IsCheckedChanged += async (_, _) => await ToggleMacFeatureAsync(r, t.IsChecked == true);
                    right = t;
                }
                else if (r.On)
                {
                    right = Ui.Badge("Installeret", DesktopPalette.LedOk);
                }
                else if (r.Busy)
                {
                    right = Ui.Badge("Installeres…", DesktopPalette.LedJob);
                }
                else
                {
                    var b = Ui.Button("Installér", small: true);
                    b.IsEnabled = r.CanChange && !_busy;
                    b.Click += async (_, _) => await InstallExtAsync(r.Id, r.Title);
                    right = b;
                }

                _extList.Children.Add(Ui.Row(r.Title, r.Sub, right, divider: _extList.Children.Count > 0));
            }
            return;
        }

        // Windows & Linux: kombinér status.Extensions med platformens BuiltIn
        var builtIn = Fleetdeck.Shared.Extensions.BuiltIn
            .Where(e => e.For(_host.PlatformKey) is not null)
            .ToList();
        var known = s?.Extensions ?? [];

        var list = new List<(string Id, string Name, string Sub, bool Installed, bool Pending)>();
        foreach (var d in builtIn)
        {
            var match = known.FirstOrDefault(k => k.Id == d.Id);
            var inst = match?.Installed ?? false;
            var pend = !inst && ((match?.Pending ?? false) || (_sent.TryGetValue(d.Id, out var x) && now - x.At < TimeSpan.FromSeconds(45)));
            var sub = inst ? "Installeret" : pend ? "Installeres…" : d.Gives;
            list.Add((d.Id, d.Name, sub, inst, pend));
        }
        foreach (var k in known.Where(k => builtIn.All(d => d.Id != k.Id)))
        {
            var pend = !k.Installed && (k.Pending || (_sent.TryGetValue(k.Id, out var x) && now - x.At < TimeSpan.FromSeconds(45)));
            list.Add((k.Id, k.Name, k.Installed ? "Installeret" : pend ? "Installeres…" : k.Gives, k.Installed, pend));
        }

        var wSig = string.Join("|", list.Select(r => $"{r.Id}:{r.Installed}:{r.Pending}:{r.Sub}")) + $"|busy:{_busy}";
        if (wSig == _extSig) return;
        _extSig = wSig;
        _extList.Children.Clear();

        if (list.Count == 0)
        {
            _extList.Children.Add(Ui.Text("Ingen udvidelser fundet for denne platform.", 12, muted: true));
            return;
        }

        foreach (var r in list)
        {
            Control right;
            if (r.Installed) right = Ui.Badge("Installeret", DesktopPalette.LedOk);
            else if (r.Pending) right = Ui.Badge("Installeres…", DesktopPalette.LedJob);
            else
            {
                var btn = Ui.Button("Installér", small: true);
                btn.IsEnabled = s is not null && !_busy;
                btn.Click += async (_, _) => await InstallExtAsync(r.Id, r.Name);
                right = btn;
            }
            _extList.Children.Add(Ui.Row(r.Name, r.Sub, right, divider: _extList.Children.Count > 0));
        }
    }

    private async Task ShareUsbIpAsync(TrayUsbDevice d)
    {
        if (_busy || string.IsNullOrWhiteSpace(d.BusId)) return;
        _busy = true;
        _usbSig = "";
        Show(_st);
        var action = d.Shared ? "usbip_unbind" : "usbip_bind";
        _result.Set(d.Shared ? $"Stopper deling af {d.Name} ({d.BusId})…" : $"Deler {d.Name} ({d.BusId}) over LAN…", 'i');
        var (ok, err) = await _host.SendAdminCommandAsync(
            new TrayCommand { Action = action, BusId = d.BusId },
            d.Shared ? "Stop USB/IP-deling." : "Del USB-enhed over LAN.");
        _busy = false;
        if (ok)
        {
            _host.SendUserCommand(new TrayCommand { Action = "usb_refresh" });
            _result.Set(d.Shared ? $"Deling af {d.Name} stoppet." : $"{d.Name} deles nu over LAN (Bus {d.BusId}).", 'o');
        }
        else
        {
            _result.Set(err ?? "USB/IP-handlingen blev annulleret eller fejlede.", 'w');
        }
        _usbSig = "";
        Show(_st);
    }

    private async Task AttachUsbIpAsync()
    {
        if (_busy) return;
        var host = _attachHost.Text?.Trim() ?? "";
        var busId = _attachBusId.Text?.Trim() ?? "";
        if (!UsbIpPolicy.IsAllowedLanHost(host))
        {
            _result.Set("Ugyldig værts-IP: kun lokale LAN-/Tailscale-IP-adresser (RFC1918, 100.64.0.0/10, loopback) er tilladt.", 'w');
            return;
        }
        if (!UsbIpPolicy.IsValidBusId(busId))
        {
            _result.Set("Ugyldigt Bus-ID (forventet format fx 1-4 eller 2-1.3).", 'w');
            return;
        }

        _busy = true;
        _usbSig = "";
        Show(_st);
        _result.Set($"Forbinder til {host} (Bus {busId})…", 'i');
        var (ok, err) = await _host.SendAdminCommandAsync(
            new TrayCommand { Action = "usbip_attach", Host = host, BusId = busId },
            $"Forbind til delt USB-enhed {busId} på {host}.");
        _busy = false;
        if (ok)
        {
            _host.SendUserCommand(new TrayCommand { Action = "usb_refresh" });
            _result.Set($"Forbindelse til {host} ({busId}) sendt – enheden vises om lidt.", 'o');
        }
        else
        {
            _result.Set(err ?? "Kunne ikke forbinde til USB/IP-enheden.", 'w');
        }
        _usbSig = "";
        Show(_st);
    }

    private async Task DetachUsbIpAsync(int port, string name)
    {
        if (_busy) return;
        _busy = true;
        _usbSig = "";
        Show(_st);
        _result.Set($"Frakobler {name} (Port {port})…", 'i');
        var (ok, err) = await _host.SendAdminCommandAsync(
            new TrayCommand { Action = "usbip_detach", Port = port },
            $"Frakobl USB/IP port {port}.");
        _busy = false;
        if (ok)
        {
            _host.SendUserCommand(new TrayCommand { Action = "usb_refresh" });
            _result.Set($"{name} (Port {port}) frakoblet.", 'o');
        }
        else
        {
            _result.Set(err ?? "Kunne ikke frakoble USB/IP-porten.", 'w');
        }
        _usbSig = "";
        Show(_st);
    }

    private async Task SetupLinuxUdevAsync()
    {
        if (_busy) return;
        _busy = true;
        Show(_st);
        _result.Set("Opsætter udev-regler og dialout-gruppe for ESP-boards…", 'i');
        var (ok, err) = await _host.SendAdminCommandAsync(
            new TrayCommand { Action = "linux_udev_esp" },
            "Opsæt USB-rettigheder (udev + dialout) til ESP Flasher.");
        _busy = false;
        if (ok)
        {
            _host.SendUserCommand(new TrayCommand { Action = "usb_refresh" });
            _result.Set("udev-regler og dialout er opsat! Log evt. ind igen eller genindsæt ESP-kablet.", 'o');
        }
        else
        {
            _result.Set(err ?? "Opsætning af udev-regler blev afbrudt eller fejlede.", 'w');
        }
        _usbSig = "";
        Show(_st);
    }

    private async Task ToggleMacFeatureAsync(MacFeatures.Row r, bool on)
    {
        if (_busy || on == r.On) return;
        _busy = true;
        _extSig = "";
        _result.Set(on ? $"Slår {r.Title.ToLowerInvariant()} til…" : $"Slår {r.Title.ToLowerInvariant()} fra…", 'i');
        var (ok, err) = await _tray.SetFeatureAsync(r.Id, on);
        _busy = false;
        if (ok)
        {
            _sent[r.Id] = (on, DateTime.UtcNow);
            _result.Set("Sendt til FleetDeck-tjenesten – venter på svar…", 'i');
        }
        else
        {
            _result.Set(err ?? "Ikke ændret (annulleret).", 'w');
        }
        _extSig = "";
        Show(_st);
    }

    private async Task InstallExtAsync(string id, string name)
    {
        if (_busy) return;
        _busy = true;
        _extSig = "";
        Show(_st);
        _result.Set($"Installerer {name} – godkend venligst som administrator…", 'i');
        var (ok, err) = await _tray.InstallExtensionAsync(id);
        _busy = false;
        if (ok)
        {
            _sent[id] = (true, DateTime.UtcNow);
            _result.Set($"{name} installeres – det kan tage nogle minutter.", 'i');
        }
        else
        {
            _result.Set(err ?? "Ikke installeret (annulleret).", 'w');
        }
        _extSig = "";
        Show(_st);
    }
}
