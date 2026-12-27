using System.Diagnostics;
using System.Net.Http.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>
/// Tværplatforms opsætnings- og oversigtsvindue:
/// - Oversigt (forbindelse, server, maskine, profil, tilmelding)
/// - Server & tilmelding (søg på LAN, test forbindelse, skift server/nøgle)
/// - Profil & tilvalg (platformens udvidelser)
/// - Fuld diskadgang (kun Mac via AccessPanel)
/// - Diagnose & afinstallér
/// </summary>
public sealed class SetupWindow : Window, IThemeAware
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    private readonly DesktopTray _tray;
    private readonly IPlatformHost _host;

    private readonly StackPanel _nav = new() { Spacing = 4 };
    private readonly ContentControl _page = new();
    private readonly Pill _pill = new();

    private readonly TextBox _server = new() { PlaceholderText = SetupTexts.ServerPlaceholder };
    private readonly TextBox _key = new() { PlaceholderText = SetupTexts.KeyPlaceholder, PasswordChar = '•' };
    private readonly ComboBox _profileBox = new() { MinWidth = 240 };

    private string _section = "overview";
    private bool _confirmUninstall;
    private List<ProfileOption> _profiles = [];
    private Border? _sidebarBorder;

    public SetupWindow(DesktopTray tray)
    {
        _tray = tray;
        _host = tray.Host;

        Title = "FleetDeck – Opsætning & Server";
        Width = 760;
        Height = 560;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.StyleWindow(this);

        var st = _host.ReadStatus();
        if (st?.Server is { Length: > 0 } sv) _server.Text = sv;

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("210,*") };

        _sidebarBorder = new Border
        {
            Background = Ui.Pal.Sidebar,
            BorderBrush = Ui.Pal.Border,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(14, 18),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 10,
                        Children =
                        {
                            new Image { Source = Ui.Logo, Width = 32, Height = 32 },
                            new StackPanel
                            {
                                VerticalAlignment = VerticalAlignment.Center,
                                Children =
                                {
                                    Ui.Text("FleetDeck", 15, weight: FontWeight.Bold),
                                    Ui.Text(_host.PlatformLabel, 11, muted: true),
                                },
                            },
                        },
                    },
                    _nav,
                },
            },
        };
        Grid.SetColumn(_sidebarBorder, 0);
        layout.Children.Add(_sidebarBorder);

        var rightBody = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(24, 20) };
        var scroll = new ScrollViewer
        {
            Content = _page,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(scroll, 0);
        rightBody.Children.Add(scroll);

        var footer = new StackPanel { Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        footer.Children.Add(_pill);
        var closeBtn = Ui.Button("Luk");
        closeBtn.HorizontalAlignment = HorizontalAlignment.Right;
        closeBtn.Click += (_, _) => Close();
        footer.Children.Add(closeBtn);
        Grid.SetRow(footer, 1);
        rightBody.Children.Add(footer);

        Grid.SetColumn(rightBody, 1);
        layout.Children.Add(rightBody);

        Content = layout;
        BuildNav();
        RenderSection();
    }

    private SetupOs CurrentOs => _host.PlatformKey switch
    {
        Platforms.Mac => SetupOs.Mac,
        Platforms.Windows => SetupOs.Windows,
        _ => SetupOs.Linux,
    };

    public void ApplyTheme()
    {
        var p = Ui.Pal;
        Ui.StyleWindow(this);
        if (_sidebarBorder is not null)
        {
            _sidebarBorder.Background = p.Sidebar;
            _sidebarBorder.BorderBrush = p.Border;
        }
        BuildNav();
        RenderSection();
    }

    private void BuildNav()
    {
        _nav.Children.Clear();
        var items = new List<(string Id, string Title, string Icon)>
        {
            ("overview", "Oversigt", "pulse"),
            ("server", "Server & Tilmelding", "server"),
            ("profile", "Profil & Tilvalg", "stack"),
        };
        if (_host.SupportsFullDiskAccess)
            items.Add(("access", "Fuld diskadgang", "lock"));
        items.Add(("manage", "Diagnose & Afinstallér", "info"));

        var p = Ui.Pal;
        foreach (var (id, title, icon) in items)
        {
            var active = _section == id;
            var row = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = active ? p.AccentSoft : Brushes.Transparent,
                BorderBrush = active ? p.Accent : Brushes.Transparent,
                Padding = new Thickness(10, 8),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    Children =
                    {
                        Ui.SvgIcon(icon, 16, active ? p.Accent : p.Muted),
                        Ui.Text(title, 12.5, muted: !active, weight: active ? FontWeight.SemiBold : FontWeight.Normal),
                    },
                },
            };
            row.Click += (_, _) =>
            {
                _section = id;
                _pill.Clear();
                BuildNav();
                RenderSection();
            };
            _nav.Children.Add(row);
        }
    }

    private void RenderSection()
    {
        _page.Content = _section switch
        {
            "server" => BuildServerSection(),
            "profile" => BuildProfileSection(),
            "access" => BuildAccessSection(),
            "manage" => BuildManageSection(),
            _ => BuildOverviewSection(),
        };
    }

    private Control BuildOverviewSection()
    {
        var st = _host.ReadStatus();
        var now = DateTime.UtcNow;
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(Ui.Text("Oversigt", 18, weight: FontWeight.Bold));
        sp.Children.Add(Ui.Text($"Aktuel konfiguration og status for FleetDeck på {_host.PlatformLabel}.", 12.5, muted: true));

        var lines = new List<(string K, string V)>
        {
            ("Agent installeret", _host.IsAgentInstalled ? "Ja" : "Nej"),
            ("Maskine", st?.Machine is { Length: > 0 } m ? m : Environment.MachineName),
            ("Server", st?.Server is { Length: > 0 } sv ? sv : "Ikke konfigureret"),
            ("Profil", MacSetup.ProfileLabel(st?.Profile)),
            ("Forbindelse", st is null ? "Tjenesten kører ikke" : st.Connected ? $"Forbundet ({TrayView.Ago(st.LastContact ?? st.Written, now)})" : $"Ingen forbindelse{(st.Error is { Length: > 0 } e ? $": {e}" : "")}"),
            ("Tilmeldt", MacSetup.IsEnrolled(st) ? "Ja" : "Ikke tilmeldt endnu"),
        };
        if (_host.SupportsFullDiskAccess)
            lines.Add(("Fuld diskadgang", st?.MacAccess?.FullDiskAccess switch { true => "Givet ✓", false => "Mangler", _ => "Ukendt" }));

        var cardRows = new List<Control>();
        foreach (var (k, v) in lines)
        {
            cardRows.Add(Ui.Row(k, "", Ui.Text(v, 12.5, muted: true), divider: cardRows.Count > 0));
        }
        sp.Children.Add(Ui.Card(cardRows.ToArray()));

        var syncBtn = Ui.Button("Synkronisér nu", primary: true);
        syncBtn.Click += (_, _) =>
        {
            var ok = _tray.SendUser(new TrayCommand { Action = "sync" }, "Synkroniserer med FleetDeck…");
            _pill.Set(ok ? "Synkronisering sat i gang." : "Kunne ikke sende til agenten – kører tjenesten?", ok ? 'o' : 'w');
        };
        var diagBtn = Ui.Button("Gem diagnose…");
        diagBtn.Click += async (_, _) => await ExportDiagnoseAsync();

        sp.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { syncBtn, diagBtn },
        });
        return sp;
    }

    private Control BuildServerSection()
    {
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(Ui.Text("Server & Tilmelding", 18, weight: FontWeight.Bold));
        sp.Children.Add(Ui.Text("Skift FleetDeck-server eller indtast ny tilmeldingsnøgle. Kræver administratorrettigheder for at opdatere agenten.", 12.5, muted: true));

        var searchBtn = Ui.Button("Søg på LAN", small: true);
        searchBtn.Click += async (_, _) =>
        {
            _pill.Set("Søger efter FleetDeck-servere på det lokale netværk…", 'i');
            searchBtn.IsEnabled = false;
            try
            {
                var found = await Discovery.Search(TimeSpan.FromSeconds(3));
                if (found.Count == 0)
                {
                    _pill.Set("Fandt ingen server automatisk på LAN – indtast adressen manuelt.", 'w');
                }
                else
                {
                    _server.Text = found[0].Url;
                    _pill.Set($"Fandt {found[0].Url} (version {found[0].Version}).", 'o');
                }
            }
            finally
            {
                searchBtn.IsEnabled = true;
            }
        };

        var testBtn = Ui.Button("Test forbindelse");
        testBtn.Click += async (_, _) =>
        {
            var url = Discovery.Normalize(_server.Text ?? "");
            if (url.Length == 0) { _pill.Set("Skriv serverens adresse først.", 'w'); return; }
            _server.Text = url;
            _pill.Set($"Tester {url}…", 'i');
            var chk = await SetupProbe.Test(Http, url, _key.Text, CurrentOs);
            _pill.Set(chk.Line, chk.Ok ? 'o' : 'b');
            if (chk.Ok && !string.IsNullOrWhiteSpace(_key.Text))
                await LoadProfilesAsync(url, _key.Text.Trim());
        };

        var applyBtn = Ui.Button("Gem & tilmeld agent", primary: true);
        applyBtn.Click += async (_, _) => await ReconfigureAgentAsync();

        sp.Children.Add(Ui.Card(
            Ui.Section("Serveradresse"),
            Ui.Pair(_server, searchBtn),
            Ui.Section("Tilmeldingsnøgle"),
            _key,
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Margin = new Thickness(0, 8, 0, 0),
                Children = { testBtn, applyBtn },
            }));

        return sp;
    }

    private Control BuildProfileSection()
    {
        var st = _host.ReadStatus();
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(Ui.Text("Profil & Tilvalg", 18, weight: FontWeight.Bold));
        sp.Children.Add(Ui.Text($"Nuværende profil: {MacSetup.ProfileLabel(st?.Profile)}. Nye profiler hentes når nøgle og server er udfyldt under \"Server & Tilmelding\".", 12.5, muted: true));

        _profileBox.Items.Clear();
        _profileBox.Items.Add("Ingen profil");
        foreach (var pr in _profiles) _profileBox.Items.Add(pr.Name);
        if (_profileBox.SelectedIndex < 0) _profileBox.SelectedIndex = 0;

        var openFeatures = Ui.Button("Åbn Funktioner & USB…", primary: true);
        openFeatures.Click += (_, _) => _tray.ShowFeatures();

        sp.Children.Add(Ui.Card(
            Ui.Section("Profil"),
            _profileBox,
            Ui.Text("Tilvalg og udvidelser installeres og administreres under Funktioner & USB.", 12, muted: true),
            openFeatures));
        return sp;
    }

    private Control BuildAccessSection()
    {
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(Ui.Text("Fuld diskadgang (macOS)", 18, weight: FontWeight.Bold));
        sp.Children.Add(new AccessPanel());
        return sp;
    }

    private Control BuildManageSection()
    {
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(Ui.Text("Diagnose & Afinstallér", 18, weight: FontWeight.Bold));

        var diagBtn = Ui.Button("Gem diagnose…", primary: true);
        diagBtn.Click += async (_, _) => await ExportDiagnoseAsync();

        var logBtn = Ui.Button("Åbn Om & Log…");
        logBtn.Click += (_, _) => _tray.ShowAbout();

        sp.Children.Add(Ui.Card(
            Ui.Section("Fejlfinding"),
            Ui.Text("Gemmer agentens status, OS-oplysninger og seneste loglinjer (uden adgangskoder eller tokens) på skrivebordet.", 12, muted: true),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Children = { diagBtn, logBtn } }));

        var uninstBtn = Ui.Button(_confirmUninstall ? "Bekræft afinstallation" : "Afinstallér FleetDeck-agent");
        uninstBtn.Click += async (_, _) =>
        {
            if (!_confirmUninstall)
            {
                _confirmUninstall = true;
                RenderSection();
                _pill.Set("Klik på \"Bekræft afinstallation\" for at fjerne agenten fra denne maskine.", 'w');
                return;
            }
            await UninstallAgentAsync();
        };

        sp.Children.Add(Ui.Card(
            Ui.Section("Afinstallation"),
            Ui.Text("Fjerner FleetDeck-agenten og tjenesten fra denne maskine (kræver administratorrettigheder).", 12, muted: true),
            uninstBtn));

        return sp;
    }

    private async Task LoadProfilesAsync(string url, string key)
    {
        try
        {
            _profiles = await Http.GetFromJsonAsync<List<ProfileOption>>(
                $"{url}/api/agent/profiles?key={Uri.EscapeDataString(key)}",
                TrayCommands.Json) ?? [];
        }
        catch { }
    }

    private async Task ReconfigureAgentAsync()
    {
        var url = Discovery.Normalize(_server.Text ?? "");
        var key = _key.Text?.Trim() ?? "";
        if (url.Length == 0) { _pill.Set("Skriv serverens adresse først.", 'w'); return; }
        if (key.Length == 0) { _pill.Set("Skriv tilmeldingsnøglen først.", 'w'); return; }

        _pill.Set("Tester server og nøgle…", 'i');
        var chk = await SetupProbe.Test(Http, url, key, CurrentOs);
        if (!chk.Ok) { _pill.Set(chk.Line, 'b'); return; }

        var profileArg = _profileBox.SelectedIndex > 0 && _profileBox.SelectedIndex - 1 < _profiles.Count
            ? $" --profile {_profiles[_profileBox.SelectedIndex - 1].Id}"
            : "";

        _pill.Set("Kører installation/skift af server som administrator…", 'i');
        var (ok, err) = await RunElevatedAgentCliAsync($"install --server {QuoteArg(url)} --key {QuoteArg(key)}{profileArg}");
        _pill.Set(ok ? "Agenten er opdateret og genstartet." : (err ?? "Handlingen blev annulleret eller fejlede."), ok ? 'o' : 'b');
    }

    private async Task UninstallAgentAsync()
    {
        _pill.Set("Afinstallerer FleetDeck-agent…", 'i');
        var (ok, err) = await RunElevatedAgentCliAsync("uninstall");
        _confirmUninstall = false;
        _pill.Set(ok ? "FleetDeck-agenten er afinstalleret." : (err ?? "Afinstallation blev annulleret eller fejlede."), ok ? 'o' : 'b');
        RenderSection();
    }

    private async Task ExportDiagnoseAsync()
    {
        var (path, err) = await _host.ExportDiagnoseAsync(_host.ReadStatus());
        _pill.Set(path is not null ? $"Diagnose gemt: {path}" : $"Kunne ikke gemme diagnose: {err}", path is not null ? 'o' : 'b');
    }

    private async Task<(bool Ok, string? Error)> RunElevatedAgentCliAsync(string rawArgs)
    {
        try
        {
            if (_host.PlatformKey == Platforms.Windows)
            {
                var exe = WindowsPlatformHost.AgentExePath;
                if (!File.Exists(exe)) return (false, $"Agenten blev ikke fundet ({exe}).");
                var psi = new ProcessStartInfo(exe, rawArgs) { UseShellExecute = true, Verb = "runas" };
                using var p = Process.Start(psi);
                if (p is null) return (false, "Kunne ikke starte processen.");
                await p.WaitForExitAsync();
                return p.ExitCode == 0 ? (true, null) : (false, $"Kode {p.ExitCode}");
            }

            if (_host.PlatformKey == Platforms.Mac)
            {
                var script = $"{MacInstall.Sh(MacPaths.AgentExe)} {rawArgs}";
                var psi = new ProcessStartInfo("/usr/bin/osascript")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                foreach (var a in MacInstall.Elevated(script, "FleetDeck opdaterer agentens opsætning."))
                    psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                if (p is null) return (false, "Kunne ikke starte osascript.");
                var outp = await p.StandardOutput.ReadToEndAsync() + await p.StandardError.ReadToEndAsync();
                await p.WaitForExitAsync();
                return MacInstall.ScriptExitCode(p.ExitCode, outp) == 0 ? (true, null) : (false, MacInstall.CleanOsaOutput(outp));
            }

            var linuxExe = File.Exists(LinuxApp.AgentExe) ? LinuxApp.AgentExe : "/opt/fleetdeck/fleetdeck-agent";
            var lpsi = new ProcessStartInfo("pkexec")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            lpsi.ArgumentList.Add(linuxExe);
            foreach (var part in SplitArgs(rawArgs)) lpsi.ArgumentList.Add(part);
            using var lp = Process.Start(lpsi);
            if (lp is null) return (false, "Kunne ikke starte pkexec.");
            var lout = await lp.StandardOutput.ReadToEndAsync() + await lp.StandardError.ReadToEndAsync();
            await lp.WaitForExitAsync();
            return lp.ExitCode == 0 ? (true, null) : (false, lout.Trim());
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return (false, e.NativeErrorCode == 1223 ? "Annulleret af brugeren." : e.Message);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            return (false, e.Message);
        }
    }

    private static string QuoteArg(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

    private static IEnumerable<string> SplitArgs(string raw)
    {
        var list = new List<string>();
        var cur = new System.Text.StringBuilder();
        var inQ = false;
        foreach (var ch in raw)
        {
            if (ch == '"') { inQ = !inQ; continue; }
            if (char.IsWhiteSpace(ch) && !inQ)
            {
                if (cur.Length > 0) { list.Add(cur.ToString()); cur.Clear(); }
                continue;
            }
            cur.Append(ch);
        }
        if (cur.Length > 0) list.Add(cur.ToString());
        return list;
    }
}
