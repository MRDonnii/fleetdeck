using Fleetdeck.Desktop;
using Fleetdeck.Shared;

namespace Fleetdeck.Tests;

public sealed class DesktopClientTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);

    private static TrayStatus SampleStatus(string platform, bool macNeedsFda = false) => new()
    {
        Machine = "TEST-NODE",
        Platform = platform,
        Server = "http://192.168.1.29:8585",
        WebUrl = "http://192.168.1.29:8585",
        LocalUrl = "http://localhost:8587",
        Connected = true,
        Enrolled = true,
        Upgrades = 3,
        Alerts = 0,
        Written = Now,
        KeepAwake = new KeepAwakeState { Setting = true, State = MacKeepAwake.States.Held, OnAc = true },
        MacAccess = macNeedsFda ? new MacAccessInfo { FullDiskAccess = false } : null,
        UsbDevices =
        [
            new TrayUsbDevice { Kind = "esp", Name = "CP210x USB-UART", BusId = "1-2", VidPid = "10c4:ea60", State = "local", CanShare = true },
            new TrayUsbDevice { Kind = "ipad", Name = "iPad Air", State = "connected" },
        ],
        UsbIp = new TrayUsbIpSummary { Available = true, Tool = platform == Platforms.Windows ? "usbipd" : "usbip", CanShare = platform != Platforms.Mac, CanAttach = platform == Platforms.Linux },
    };

    [Theory]
    [InlineData(Platforms.Windows)]
    [InlineData(Platforms.Mac)]
    [InlineData(Platforms.Linux)]
    public void UnifiedMenuContainsCoreItemsAcrossAllThreePlatforms(string platform)
    {
        var st = SampleStatus(platform);
        var inbox = new HelpdeskInbox
        {
            Lines =
            [
                new HelpdeskLine { Id = 1, Mine = false, Who = "Admin", Text = "Hej fra support", Read = false },
            ],
        };

        var items = DesktopMenuBuilder.BuildModel(st, inbox, platform, Now);
        var ids = items.Select(i => i.Id).ToList();

        Assert.Contains(DesktopMenuIds.Header, ids);
        Assert.Contains(DesktopMenuIds.Summary, ids);
        Assert.Contains(DesktopMenuIds.OpenStatus, ids);
        Assert.Contains(DesktopMenuIds.FeaturesUsb, ids);
        Assert.Contains(DesktopMenuIds.Messages, ids);
        Assert.Contains(DesktopMenuIds.Compose, ids);
        Assert.Contains(DesktopMenuIds.Sync, ids);
        Assert.Contains(DesktopMenuIds.UpgradeAll, ids);
        Assert.Contains(DesktopMenuIds.KeepAwake, ids);
        Assert.Contains(DesktopMenuIds.PauseToggle, ids);
        Assert.Contains(DesktopMenuIds.OpenWeb, ids);
        Assert.Contains(DesktopMenuIds.OpenEsp, ids);
        Assert.Contains(DesktopMenuIds.Setup, ids);
        Assert.Contains(DesktopMenuIds.About, ids);
        Assert.Contains(DesktopMenuIds.HideIcon, ids);

        Assert.Contains("3 opd.", items.Single(i => i.Id == DesktopMenuIds.Summary).Label);
        Assert.Contains("2 USB", items.Single(i => i.Id == DesktopMenuIds.Summary).Label);
        Assert.Contains("1 ulæste", items.Single(i => i.Id == DesktopMenuIds.Messages).Label);
        Assert.Equal("http://localhost:8587/esp", items.Single(i => i.Id == DesktopMenuIds.OpenEsp).Tag);
        Assert.True(items.Single(i => i.Id == DesktopMenuIds.KeepAwake).IsChecked);
    }

    [Fact]
    public void FullDiskAccessWarningAppearsOnlyOnMacWhenMissing()
    {
        var macItems = DesktopMenuBuilder.BuildModel(SampleStatus(Platforms.Mac, macNeedsFda: true), null, Platforms.Mac, Now);
        var winItems = DesktopMenuBuilder.BuildModel(SampleStatus(Platforms.Windows, macNeedsFda: true), null, Platforms.Windows, Now);
        var linItems = DesktopMenuBuilder.BuildModel(SampleStatus(Platforms.Linux, macNeedsFda: true), null, Platforms.Linux, Now);

        Assert.Contains(macItems, i => i.Id == DesktopMenuIds.FullDiskAccess);
        Assert.DoesNotContain(winItems, i => i.Id == DesktopMenuIds.FullDiskAccess);
        Assert.DoesNotContain(linItems, i => i.Id == DesktopMenuIds.FullDiskAccess);
    }

    [Fact]
    public void PowerCountdownItemsAppearWhenRebootOrShutdownScheduled()
    {
        var st = SampleStatus(Platforms.Linux);
        st.PowerAt = Now.AddMinutes(4);
        st.PowerMode = JobTypes.Reboot;

        var items = DesktopMenuBuilder.BuildModel(st, null, Platforms.Linux, Now);
        Assert.Contains(items, i => i.Id == DesktopMenuIds.PowerPostpone && i.Label.Contains("genstart"));
        Assert.Contains(items, i => i.Id == DesktopMenuIds.PowerNow && i.Tag == JobTypes.Reboot);
    }

    [Fact]
    public void InstallScriptIncludesLinuxUdevPolkitAndDesktopEntries()
    {
        var root = FindRepoRoot();
        var sh = File.ReadAllText(Path.Combine(root, "src/Fleetdeck.Server/Templates/install.sh"));
        Assert.Contains("99-fleetdeck-esp.rules", sh);
        Assert.Contains("dk.fleetdeck.agent.policy", sh);
        Assert.Contains("fleetdeck.desktop", sh);
        Assert.Contains("fleetdeck-desktop.desktop", sh);
    }

    [Fact]
    public void WindowsAgentWorkerGuardedServiceBlockHasBraces()
    {
        var root = FindRepoRoot();
        var worker = File.ReadAllText(Path.Combine(root, "src/Fleetdeck.Agent.Windows/AgentWorker.cs"));
        var remoteIdx = worker.IndexOf("RemoteDesk.Ensure", StringComparison.Ordinal);
        Assert.True(remoteIdx > 0);
        var ifIdx = worker.LastIndexOf("if (opt.IsService)", remoteIdx, StringComparison.Ordinal);
        Assert.True(ifIdx >= 0);
        var snippet = worker.Substring(ifIdx, Math.Min(650, worker.Length - ifIdx));
        Assert.Contains("{", snippet);
        Assert.Contains("RemoteDesk.Ensure", snippet);
        Assert.Contains("Autostart.Ensure", snippet);
        Assert.Contains("Amt.Info", snippet);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Fleetdeck.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Fleetdeck.slnx ikke fundet");
    }
}
