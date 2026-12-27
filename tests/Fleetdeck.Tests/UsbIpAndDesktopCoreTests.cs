using System.Text.Json;
using System.Xml.Linq;
using Fleetdeck.Shared;
using Xunit;

namespace Fleetdeck.Tests;

public class UsbIpAndDesktopCoreTests
{
    [Theory]
    [InlineData("192.168.1.50", true)]
    [InlineData("10.20.30.40", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.254", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.127.255.254", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:192.168.1.25", true)]
    [InlineData("::ffff:10.20.30.40", true)]
    [InlineData("fd00::1", true)]
    [InlineData("fc00::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("1.1.1.1", false)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("100.128.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("localhost", false)]
    [InlineData("example.com", false)]
    [InlineData("2130706433", false)]
    public void IsAllowedLanHostAcceptsOnlyLanVpnAndLoopback(string? host, bool expected)
        => Assert.Equal(expected, UsbIpPolicy.IsAllowedLanHost(host));

    [Theory]
    [InlineData("1-2", true)]
    [InlineData("2-1.4", true)]
    [InlineData("10-1.2.3.4", true)]
    [InlineData("1-2; rm -rf /", false)]
    [InlineData("1-2\n", false)]
    [InlineData(" 1-2", false)]
    [InlineData("1-2 ", false)]
    [InlineData("../1-2", false)]
    [InlineData("1-2 && id", false)]
    [InlineData("1-12345678901234567890123", false)] // > 24 tegn
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidBusIdRejectsInjectionAndInvalidFormats(string? busId, bool expected)
        => Assert.Equal(expected, UsbIpPolicy.IsValidBusId(busId));

    [Theory]
    [InlineData(0, true)]
    [InlineData(15, true)]
    [InlineData(31, true)]
    [InlineData(-1, false)]
    [InlineData(32, false)]
    public void IsValidPortChecksBounds(int port, bool expected)
        => Assert.Equal(expected, UsbIpPolicy.IsValidPort(port));

    [Fact]
    public void CheckShareSafetyBlocksRootHubsAndSystemDisks()
    {
        var hubByVid = UsbIpPolicy.CheckShareSafety("1D6B:0002", "Linux Foundation 2.0");
        Assert.True(hubByVid.Blocked);
        Assert.Equal("USB root hub kan ikke deles over USB/IP", hubByVid.Reason);

        var hubByDesc = UsbIpPolicy.CheckShareSafety("0000:0000", "Generic Root Hub");
        Assert.True(hubByDesc.Blocked);
        Assert.Equal("USB root hub kan ikke deles over USB/IP", hubByDesc.Reason);

        var sysDisk = UsbIpPolicy.CheckShareSafety("0781:5583", "SanDisk System Disk");
        Assert.True(sysDisk.Blocked);
        Assert.Equal("System-/boot-disk kan ikke deles over USB/IP", sysDisk.Reason);

        var bootDrive = UsbIpPolicy.CheckShareSafety("0781:5583", "Crucial Boot Drive NVMe");
        Assert.True(bootDrive.Blocked);

        var esp = UsbIpPolicy.CheckShareSafety("10c4:ea60", "Silicon Labs CP210x UART Bridge");
        Assert.False(esp.Blocked);
        Assert.Null(esp.Reason);
    }

    [Fact]
    public void ParseLinuxLocalParsableFormat()
    {
        const string output = """
            busid=1-2#usbid=10c4:ea60#
            busid=1-1.3#usbid=1d6b:0002#
            """;

        var devs = UsbIpParsers.ParseLinuxLocal(output);
        Assert.Equal(2, devs.Count);

        Assert.Equal("1-2", devs[0].BusId);
        Assert.Equal("10c4:ea60", devs[0].VidPid);
        Assert.Equal("local", devs[0].State);
        Assert.False(devs[0].IsBlocked);
        Assert.False(devs[0].IsHub);

        Assert.Equal("1-1.3", devs[1].BusId);
        Assert.True(devs[1].IsHub);
        Assert.True(devs[1].IsBlocked);
    }

    [Fact]
    public void ParseLinuxLocalHumanReadableFormat()
    {
        const string output = """
             - busid 1-2 (10c4:ea60)
               Silicon Labs : CP210x UART Bridge (10c4:ea60)

             - busid 2-1 (1d6b:0003)
               Linux Foundation : 3.0 root hub (1d6b:0003)
            """;

        var devs = UsbIpParsers.ParseLinuxLocal(output);
        Assert.Equal(2, devs.Count);

        Assert.Equal("1-2", devs[0].BusId);
        Assert.Equal("Silicon Labs : CP210x UART Bridge", devs[0].Description);
        Assert.False(devs[0].IsBlocked);

        Assert.Equal("2-1", devs[1].BusId);
        Assert.True(devs[1].IsHub);
        Assert.True(devs[1].IsBlocked);
        Assert.Contains("root hub", devs[1].BlockReason);
    }

    [Fact]
    public void ParseLinuxRemoteParsesStandardAndParsableOutput()
    {
        const string output = """
            Exportable USB devices
            ======================
             - 10.20.30.40
                    1-2: Silicon Labs : CP210x UART Bridge (10c4:ea60)
                    busid=1-4#usbid=303a:1001#
            """;

        var devs = UsbIpParsers.ParseLinuxRemote(output, "10.20.30.40");
        Assert.Equal(2, devs.Count);

        Assert.Equal("1-2", devs[0].BusId);
        Assert.Equal("1-2", devs[0].RemoteBusId);
        Assert.Equal("10.20.30.40", devs[0].Host);
        Assert.Equal("shared", devs[0].State);
        Assert.Equal("Silicon Labs : CP210x UART Bridge", devs[0].Description);
        Assert.Equal("10c4:ea60", devs[0].VidPid);

        Assert.Equal("1-4", devs[1].BusId);
        Assert.Equal("303a:1001", devs[1].VidPid);
        Assert.Equal("shared", devs[1].State);
    }

    [Fact]
    public void ParseLinuxPortsParsesAttachedDevices()
    {
        const string output = """
            Imported USB devices
            ====================
            Port 00: <Port in Use> at Full Speed(12Mbps)
                   Silicon Labs : CP210x UART Bridge (10c4:ea60)
                   5-1 -> usbip://10.20.30.40:3240/1-2
                       -> remote bus/dev 001/002
            Port 01: <Port in Use> at High Speed(480Mbps)
                   -> usbip://192.168.1.55:3240/2-3.1
                   Espressif USB JTAG/serial (303a:1001)
            """;

        var devs = UsbIpParsers.ParseLinuxPorts(output);
        Assert.Equal(2, devs.Count);

        Assert.Equal("attached", devs[0].State);
        Assert.Equal(0, devs[0].Port);
        Assert.Equal("10.20.30.40", devs[0].Host);
        Assert.Equal("1-2", devs[0].RemoteBusId);
        Assert.Equal("5-1", devs[0].BusId);
        Assert.Equal("10c4:ea60", devs[0].VidPid);
        Assert.Equal("Silicon Labs : CP210x UART Bridge", devs[0].Description);

        Assert.Equal(1, devs[1].Port);
        Assert.Equal("192.168.1.55", devs[1].Host);
        Assert.Equal("2-3.1", devs[1].RemoteBusId);
        Assert.Equal("303a:1001", devs[1].VidPid);
    }

    [Fact]
    public void ParseWindowsUsbipdStopsAtPersistedAndMapsStates()
    {
        const string output = """
            Connected:
            BUSID  VID:PID    DEVICE                                            STATE
            1-2    10c4:ea60  Silicon Labs CP210x USB to UART Bridge (COM3)     Not shared
            1-4    303a:1001  USB JTAG/serial debug unit                        Shared
            2-1    0403:6001  USB Serial Converter                              Attached
            2-9    1d6b:0002  USB Root Hub (USB 2.0)                            Not shared

            Persisted:
            GUID                                  BUSID  DEVICE
            a1b2c3d4-0000-0000-0000-000000000000  9-9    Skal ignoreres (0403:6001)
            9-9    0403:6001  Skal ikke med efter Persisted                     Shared
            """;

        var devs = UsbIpParsers.ParseWindowsUsbipd(output);
        Assert.Equal(4, devs.Count);

        Assert.Equal(("1-2", "10c4:ea60", "local", false), (devs[0].BusId, devs[0].VidPid, devs[0].State, devs[0].IsBlocked));
        Assert.Equal(("1-4", "303a:1001", "shared", false), (devs[1].BusId, devs[1].VidPid, devs[1].State, devs[1].IsBlocked));
        Assert.Equal(("2-1", "0403:6001", "attached", false), (devs[2].BusId, devs[2].VidPid, devs[2].State, devs[2].IsBlocked));
        Assert.True(devs[3].IsBlocked);
        Assert.True(devs[3].IsHub);
    }

    [Theory]
    [InlineData("10c4:ea60", "Silicon Labs CP210x")]
    [InlineData("1A86:7523", "WCH CH340/CH343")]
    [InlineData("0403:6001", "FTDI USB-UART")]
    [InlineData("303a:1001", "Espressif USB-JTAG/CDC")]
    [InlineData("239a:80f4", "Adafruit")]
    [InlineData("2e8a:000a", "Raspberry Pi RP2040")]
    [InlineData("dead:beef", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void LinuxEspUdevDescribeChipIdentifiesKnownVendors(string? vidPid, string? expected)
        => Assert.Equal(expected, LinuxEspUdev.DescribeChip(vidPid));

    [Fact]
    public void LinuxEspUdevGeneratesCompleteUdevRulesAndValidPolkitXml()
    {
        var rules = LinuxEspUdev.GenerateUdevRules();
        Assert.Contains("TAG+=\"uaccess\"", rules);
        Assert.Contains("GROUP=\"dialout\"", rules);
        foreach (var chip in LinuxEspUdev.KnownChips)
            Assert.Contains($"ATTRS{{idVendor}}==\"{chip.VendorId}\"", rules);
        Assert.Contains("SUBSYSTEM==\"usb\", ATTRS{idVendor}==\"303a\"", rules);

        var xml = LinuxEspUdev.GeneratePolkitPolicy("/opt/fleetdeck/fleetdeck-agent");
        var doc = XDocument.Parse(xml);
        var action = doc.Root?.Element("action");
        Assert.NotNull(action);
        Assert.Equal("dk.fleetdeck.agent.tray-cmd", action!.Attribute("id")?.Value);
        Assert.Equal("auth_admin_keep", action.Element("defaults")?.Element("allow_active")?.Value);
        var annotate = action.Element("annotate");
        Assert.Equal("org.freedesktop.policykit.exec.path", annotate?.Attribute("key")?.Value);
        Assert.Equal("/opt/fleetdeck/fleetdeck-agent", annotate?.Value);

        // Escaper specialtegn korrekt så XML forbliver gyldig
        var escapedDoc = XDocument.Parse(LinuxEspUdev.GeneratePolkitPolicy("/opt/fleet&deck/agent<1>"));
        Assert.Equal("/opt/fleet&deck/agent<1>", escapedDoc.Root?.Element("action")?.Element("annotate")?.Value);
    }

    [Fact]
    public void PiSdSafetyRejectsUnsafeTargetsAndAllowsValidUsbSd()
    {
        var valid = new PiSdCandidate("sdb", "SanDisk SD Reader", 32L * 1024 * 1024 * 1024, "ABC123",
            IsUsb: true, IsNew: true, IsSystemOrBoot: false, IsTimeMachineOrApfs: false, IsLvmOrLuks: false);
        Assert.Null(PiSdSafety.ValidateTarget(valid));

        Assert.NotNull(PiSdSafety.ValidateTarget(valid with { DiskId = "" }));
        Assert.NotNull(PiSdSafety.ValidateTarget(valid with { IsUsb = false }));
        Assert.NotNull(PiSdSafety.ValidateTarget(valid with { IsNew = false }));
        Assert.NotNull(PiSdSafety.ValidateTarget(valid with { IsSystemOrBoot = true }));
        Assert.NotNull(PiSdSafety.ValidateTarget(valid with { IsTimeMachineOrApfs = true }));
        Assert.NotNull(PiSdSafety.ValidateTarget(valid with { IsLvmOrLuks = true }));
        Assert.NotNull(PiSdSafety.ValidateTarget(valid with { SizeBytes = PiSdSafety.MinBytes - 1 }));

        var large = valid with { SizeBytes = PiSdSafety.MaxDefaultBytes + 1 };
        Assert.NotNull(PiSdSafety.ValidateTarget(large, allowLarge: false));
        Assert.Null(PiSdSafety.ValidateTarget(large, allowLarge: true));
    }

    [Theory]
    [InlineData("raspios.img", true)]
    [InlineData("raspios-lite.img.xz", true)]
    [InlineData("ubuntu.IMG.GZ", true)]
    [InlineData("disk.raw", true)]
    [InlineData(".img", false)]
    [InlineData("raspios.iso", false)]
    [InlineData("../raspios.img", false)]
    [InlineData("dir/raspios.img", false)]
    [InlineData("dir\\raspios.img", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void PiSdSafetyValidatesImageNames(string? fileName, bool expected)
        => Assert.Equal(expected, PiSdSafety.IsSupportedImageName(fileName));

    [Fact]
    public void AtomicFileWritesAndOverwritesWithoutLeftoverTempFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fleetdeck-atomic-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var file = Path.Combine(dir, "status.json");
            AtomicFile.WriteAllText(file, "{\"v\":1}");
            Assert.Equal("{\"v\":1}", File.ReadAllText(file));

            AtomicFile.WriteAllText(file, "{\"v\":2}");
            Assert.Equal("{\"v\":2}", File.ReadAllText(file));

            var files = Directory.GetFiles(dir);
            Assert.Single(files);
            Assert.Equal(file, files[0]);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void TrayCommandsAllowUserUsbRefreshAndAdminUsbIpActions()
    {
        Assert.True(TrayCommands.UserAllowed("usb_refresh"));
        Assert.False(TrayCommands.UserAllowed("usbip_bind"));

        foreach (var a in new[] { "pause", "resume", "extension", "feature", "usbip_bind", "usbip_unbind", "usbip_attach", "usbip_detach", "linux_udev_esp" })
            Assert.True(TrayCommands.AdminAllowed(a), a);

        foreach (var a in new[] { "sync", "usb_refresh", "upgrade_all", "", null })
            Assert.False(TrayCommands.AdminAllowed(a), a ?? "null");
    }

    [Fact]
    public void TrayStatusAndCommandRoundTripJsonWithUsbDevicesAndUsbIp()
    {
        var status = new TrayStatus
        {
            Machine = "LIN-01",
            Platform = "linux",
            Connected = true,
            Written = new DateTime(2026, 12, 27, 9, 0, 0, DateTimeKind.Utc),
            UsbDevices =
            [
                new TrayUsbDevice
                {
                    Kind = "esp",
                    Name = "ESP32-S3",
                    Detail = "Silicon Labs CP210x",
                    State = "shared",
                    BusId = "1-2",
                    VidPid = "10c4:ea60",
                    CanShare = true,
                    Shared = true,
                    Host = "10.20.30.40",
                    Port = 0,
                }
            ],
            UsbIp = new TrayUsbIpSummary
            {
                Available = true,
                Tool = "usbip",
                CanShare = true,
                CanAttach = true,
                SharedCount = 1,
                AttachedCount = 0,
                LinuxEspUdevOk = true,
                LinuxEspUdevHint = null,
            }
        };

        var json = JsonSerializer.Serialize(status, TrayCommands.Json);
        var back = JsonSerializer.Deserialize<TrayStatus>(json, TrayCommands.Json)!;
        Assert.Equal("linux", back.Platform);
        Assert.Single(back.UsbDevices);
        Assert.Equal(("esp", "1-2", "10c4:ea60", true, 0),
            (back.UsbDevices[0].Kind, back.UsbDevices[0].BusId, back.UsbDevices[0].VidPid, back.UsbDevices[0].Shared, back.UsbDevices[0].Port));
        Assert.NotNull(back.UsbIp);
        Assert.Equal(("usbip", true, 1), (back.UsbIp!.Tool, back.UsbIp.LinuxEspUdevOk, back.UsbIp.SharedCount));

        var cmd = new TrayCommand { Action = "usbip_attach", Host = "10.20.30.40", BusId = "1-2", Port = 1 };
        var decoded = TrayCommands.Decode(TrayCommands.Encode(cmd))!;
        Assert.Equal(("usbip_attach", "10.20.30.40", "1-2", 1), (decoded.Action, decoded.Host, decoded.BusId, decoded.Port));
    }

    [Fact]
    public void ContractsAndLinuxAppPathsAreConsistent()
    {
        Assert.Equal("usbip", JobTypes.UsbIp);
        Assert.Equal("pi_sd_write", JobTypes.PiSdWrite);
        Assert.Equal("/var/lib/fleetdeck/tray/status.json", LinuxApp.StatusFile);
        Assert.Equal("/var/lib/fleetdeck/tray/cmd", LinuxApp.UserCmdDir);
        Assert.Equal("/var/lib/fleetdeck/admin-cmd", LinuxApp.AdminCmdDir);
        Assert.Equal("/opt/fleetdeck/fleetdeck-desktop", LinuxApp.DesktopExe);
    }
}
