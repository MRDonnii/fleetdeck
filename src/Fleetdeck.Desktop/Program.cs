using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace Fleetdeck.Desktop;

public static class Program
{
    public static string Mode { get; private set; } = "show";

    [STAThread]
    public static int Main(string[] args)
    {
        Mode = args.Contains("--tray") ? "tray"
            : args.Contains("--setup") ? "setup"
            : args.Contains("--messages") ? "messages"
            : args.Contains("--new-message") ? "compose"
            : args.Contains("--features") || args.Contains("--usb") ? "features"
            : args.Contains("--about") ? "about"
            : "show";

        var host = PlatformHost.Current;
        if (Mode == "tray" && !host.GetAutostart()) return 0;
        if (SingleInstance.HandOff(Mode)) return 0;

        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont();

        if (OperatingSystem.IsMacOS())
            builder = builder.With(new MacOSPlatformOptions { ShowInDock = false });

        return builder.StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }
}

public sealed class App : Application
{
    private static DesktopTray? _tray;

    public override void Initialize()
    {
        Name = "FleetDeck";
        DesktopStyle.ApplyInitialThemeVariant(this);
        DesktopStyle.Apply(this);

        if (OperatingSystem.IsMacOS())
        {
            var menu = new NativeMenu();
            void Add(string header, Action<DesktopTray> click)
            {
                var i = new NativeMenuItem(header);
                i.Click += (_, _) => { if (_tray is { } t) click(t); };
                menu.Items.Add(i);
            }
            Add("Om FleetDeck…", t => t.ShowAbout());
            Add("Åbn status…", t => t.ShowStatus());
            Add("Funktioner & USB…", t => t.ShowFeatures());
            Add("Opsætning & Server…", t => t.ShowSetup());
            NativeMenu.SetMenu(this, menu);
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
        {
            var host = PlatformHost.Current;
            var tray = _tray = new DesktopTray(life, host);

            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime act)
                act.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen) tray.DockClicked(); };

            life.ShutdownRequested += (_, _) => tray.PrepareQuit();
            SingleInstance.Listen(msg => Dispatcher.UIThread.Post(() => HandleMode(tray, host, msg)));
            HandleMode(tray, host, Program.Mode);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static void HandleMode(DesktopTray tray, IPlatformHost host, string mode)
    {
        switch (mode)
        {
            case "tray":
                if (host.IsAgentInstalled) tray.Start();
                else tray.ShowSetup();
                break;
            case "setup":
                if (host.IsAgentInstalled) tray.Start();
                tray.ShowSetup();
                break;
            case "messages":
                if (host.IsAgentInstalled) tray.Start();
                tray.ShowMessages();
                break;
            case "compose":
                if (host.IsAgentInstalled) tray.Start();
                tray.ShowCompose();
                break;
            case "features":
                if (host.IsAgentInstalled) tray.Start();
                tray.ShowFeatures();
                break;
            case "about":
                if (host.IsAgentInstalled) tray.Start();
                tray.ShowAbout();
                break;
            default:
                tray.Reopen();
                break;
        }
    }
}
