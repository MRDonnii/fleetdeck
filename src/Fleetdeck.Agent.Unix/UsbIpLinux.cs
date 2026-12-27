using System.Text;
using Fleetdeck.Shared;

namespace Fleetdeck.Agent.Unix;

/// <summary>
/// USB/IP pass-through på Linux (<c>usbip</c> og <c>usbipd</c>). På macOS returneres en venlig besked om at kernetilføjelsen ikke findes.
/// </summary>
public static class UsbIpLinux
{
    private const string DriversUsbipHost = "/sys/bus/usb/drivers/usbip-host";
    private const string UsbDevicesSysfs = "/sys/bus/usb/devices";

    private static string? FindTool(string name)
    {
        var which = Shell.Out($"command -v {name} 2>/dev/null", 5);
        if (which.Length > 0 && File.Exists(which)) return which;
        foreach (var path in new[] { $"/usr/sbin/{name}", $"/usr/bin/{name}", $"/sbin/{name}", $"/bin/{name}" })
            if (File.Exists(path)) return path;
        return null;
    }

    private static bool IsUsbipdRunning()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/proc")) return false;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                var name = Path.GetFileName(dir);
                if (!int.TryParse(name, out _)) continue;
                try
                {
                    var comm = Path.Combine(dir, "comm");
                    if (File.Exists(comm) && File.ReadAllText(comm).Trim() == "usbipd")
                        return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private static string ReadSysfsLine(string dir, string file)
    {
        try
        {
            var path = Path.Combine(dir, file);
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static void EnrichFromSysfs(UsbIpDevice dev)
    {
        if (!UsbIpPolicy.IsValidBusId(dev.BusId)) return;
        var sysDir = Path.Combine(UsbDevicesSysfs, dev.BusId);
        if (!Directory.Exists(sysDir)) return;

        if (string.IsNullOrWhiteSpace(dev.Description))
        {
            var mfg = ReadSysfsLine(sysDir, "manufacturer");
            var prod = ReadSysfsLine(sysDir, "product");
            var combined = $"{mfg} {prod}".Trim();
            if (combined.Length > 0)
            {
                dev.Description = combined;
                var (blocked, reason) = UsbIpPolicy.CheckShareSafety(dev.VidPid, dev.Description);
                dev.IsBlocked = blocked;
                dev.BlockReason = reason;
                dev.IsHub = dev.VidPid.StartsWith("1d6b:", StringComparison.OrdinalIgnoreCase) ||
                            dev.Description.Contains("hub", StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    public static UsbIpState Collect()
    {
        if (Mac.Is)
        {
            return new UsbIpState
            {
                Available = false,
                Tool = "none",
                CanShare = false,
                CanAttach = false,
                Note = "macOS understøtter ikke kernetilføjelsen usbip – brug Linux eller Windows til USB/IP-deling/montering.",
            };
        }

        if (!OperatingSystem.IsLinux() || FindTool("usbip") is not { } usbip)
        {
            return new UsbIpState
            {
                Available = false,
                Tool = "none",
                CanShare = false,
                CanAttach = false,
                Note = "Installér pakken linux-tools-generic / usbip for USB/IP pass-through over LAN.",
            };
        }

        var localRes = Shell.Run($"{Pkg.Q(usbip)} list -p -l 2>/dev/null", TimeSpan.FromSeconds(10));
        if (localRes.ExitCode != 0 || string.IsNullOrWhiteSpace(localRes.Output))
            localRes = Shell.Run($"{Pkg.Q(usbip)} list -l 2>/dev/null", TimeSpan.FromSeconds(10));

        var local = UsbIpParsers.ParseLinuxLocal(localRes.Output);
        foreach (var dev in local)
        {
            if (Directory.Exists(Path.Combine(DriversUsbipHost, dev.BusId)))
                dev.State = "shared";
            EnrichFromSysfs(dev);
        }

        var portRes = Shell.Run($"{Pkg.Q(usbip)} port 2>/dev/null", TimeSpan.FromSeconds(10));
        var attached = UsbIpParsers.ParseLinuxPorts(portRes.Output);

        var attachedBusIds = attached.Select(a => a.BusId).Where(b => b.Length > 0).ToHashSet(StringComparer.Ordinal);
        var devices = new List<UsbIpDevice>(local.Count + attached.Count);
        foreach (var d in local)
        {
            if (!attachedBusIds.Contains(d.BusId))
                devices.Add(d);
        }
        devices.AddRange(attached);

        return new UsbIpState
        {
            Available = true,
            Tool = "usbip",
            CanShare = true,
            CanAttach = true,
            DaemonRunning = IsUsbipdRunning(),
            Devices = devices,
        };
    }

    public static JobResult RunAction(string action, string? busId, string? host, int? port, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (Mac.Is)
            return Fail("macOS understøtter ikke kernetilføjelsen usbip – brug Linux eller Windows til USB/IP-deling/montering.");

        if (!OperatingSystem.IsLinux() || FindTool("usbip") is not { } usbip)
            return Fail("usbip er ikke installeret (installér pakken linux-tools-generic / usbip).");

        switch (action.Trim().ToLowerInvariant())
        {
            case UsbIpActions.Bind:
            {
                if (!UsbIpPolicy.IsValidBusId(busId)) return Fail("Ugyldigt USB bus-id.");
                var safety = CheckBusSafety(busId!);
                if (safety.Blocked) return Fail(safety.Reason ?? "Enheden må ikke deles over USB/IP.");

                var mod = Shell.Run("modprobe usbip-core 2>&1 && modprobe usbip-host 2>&1", TimeSpan.FromSeconds(15));
                if (mod.ExitCode != 0)
                    return Fail($"Kunne ikke indlæse kernemodulerne usbip-core/usbip-host: {mod.Output.Trim()}");

                if (!IsUsbipdRunning())
                {
                    if (FindTool("usbipd") is not { } usbipd)
                        return Fail("usbipd blev ikke fundet på maskinen.");
                    var dRes = Shell.Run($"{Pkg.Q(usbipd)} -D >/dev/null 2>&1 </dev/null", TimeSpan.FromSeconds(10));
                    if (!IsUsbipdRunning())
                        Thread.Sleep(150);
                    if (!IsUsbipdRunning() && dRes.ExitCode != 0)
                        return Fail($"Kunne ikke starte usbipd: {dRes.Output.Trim()}");
                }

                var res = Shell.Run($"{Pkg.Q(usbip)} bind -b {Pkg.Q(busId!)} 2>&1", TimeSpan.FromSeconds(15));
                return Done(res, $"USB-enhed {busId} er delt via USB/IP.");
            }

            case UsbIpActions.Unbind:
            {
                if (!UsbIpPolicy.IsValidBusId(busId)) return Fail("Ugyldigt USB bus-id.");
                var res = Shell.Run($"{Pkg.Q(usbip)} unbind -b {Pkg.Q(busId!)} 2>&1", TimeSpan.FromSeconds(15));
                return Done(res, $"Deling af USB-enhed {busId} er stoppet.");
            }

            case UsbIpActions.Attach:
            {
                if (!UsbIpPolicy.IsAllowedLanHost(host))
                    return Fail("Afvist: værtsadressen skal være en lokal LAN-, VPN- (100.64.0.0/10) eller loopback-IP-adresse.");
                if (!UsbIpPolicy.IsValidBusId(busId)) return Fail("Ugyldigt USB bus-id.");

                var mod = Shell.Run("modprobe vhci-hcd 2>&1", TimeSpan.FromSeconds(15));
                if (mod.ExitCode != 0)
                    return Fail($"Kunne ikke indlæse kernemodulet vhci-hcd: {mod.Output.Trim()}");

                var res = Shell.Run($"{Pkg.Q(usbip)} attach -r {Pkg.Q(host!.Trim())} -b {Pkg.Q(busId!)} 2>&1", TimeSpan.FromSeconds(20));
                return Done(res, $"USB-enhed {busId} fra {host.Trim()} er monteret.");
            }

            case UsbIpActions.Detach:
            {
                if (port is not int p || !UsbIpPolicy.IsValidPort(p))
                    return Fail("Ugyldig USB/IP-port (skal være 0–31).");
                var res = Shell.Run($"{Pkg.Q(usbip)} detach -p {p} 2>&1", TimeSpan.FromSeconds(15));
                return Done(res, $"USB/IP-port {p} er frakoblet.");
            }

            case UsbIpActions.List:
            {
                var st = Collect();
                var sb = new StringBuilder();
                sb.AppendLine($"usbipd: {(st.DaemonRunning ? "kører" : "stoppet")}");
                if (st.Devices.Count == 0)
                    sb.AppendLine("Ingen lokale eller monterede USB/IP-enheder fundet.");
                else
                {
                    foreach (var d in st.Devices)
                    {
                        var extra = d.State == "attached" ? $" <- {d.Host} ({d.RemoteBusId}, port {d.Port})" : "";
                        var blocked = d.IsBlocked ? $" [blokeret: {d.BlockReason}]" : "";
                        sb.AppendLine($"{d.BusId}\t{d.VidPid}\t{d.State}\t{d.Description}{extra}{blocked}");
                    }
                }
                return new JobResult { Status = JobStatus.Success, ExitCode = 0, Output = sb.ToString().TrimEnd() };
            }

            default:
                return Fail($"Ukendt USB/IP-handling: {action}");
        }
    }

    private static (bool Blocked, string? Reason) CheckBusSafety(string busId)
    {
        var dev = Collect().Devices.FirstOrDefault(d => d.BusId == busId && d.State != "attached");
        if (dev is not null)
            return UsbIpPolicy.CheckShareSafety(dev.VidPid, dev.Description);

        var sysDir = Path.Combine(UsbDevicesSysfs, busId);
        if (!Directory.Exists(sysDir)) return (false, null);
        var vid = ReadSysfsLine(sysDir, "idVendor");
        var pid = ReadSysfsLine(sysDir, "idProduct");
        var vidPid = vid.Length > 0 && pid.Length > 0 ? $"{vid}:{pid}" : "";
        var desc = $"{ReadSysfsLine(sysDir, "manufacturer")} {ReadSysfsLine(sysDir, "product")}".Trim();
        return UsbIpPolicy.CheckShareSafety(vidPid, desc);
    }

    private static JobResult Done(ShellResult r, string okText) => new()
    {
        Status = r.ExitCode == 0 ? JobStatus.Success : JobStatus.Failed,
        ExitCode = r.ExitCode,
        Output = (r.TimedOut ? "[Agent] Tiden løb ud.\n" : "") + (r.Output.Length > 0 ? r.Output.Trim() : okText),
    };

    private static JobResult Fail(string text) => new() { Status = JobStatus.Failed, ExitCode = 1, Output = text };
}
