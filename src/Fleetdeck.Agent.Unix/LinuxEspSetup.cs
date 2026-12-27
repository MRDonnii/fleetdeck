using Fleetdeck.Shared;

namespace Fleetdeck.Agent.Unix;

/// <summary>
/// Linux: scanner serielle porte (/dev/ttyUSB*, /dev/ttyACM*) for ESP-/udviklingsboards og installerer udev-regler + PolicyKit-politik.
/// </summary>
public static class LinuxEspSetup
{
    public static List<TrayUsbDevice> ScanSerialPorts()
    {
        var list = new List<TrayUsbDevice>();
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev")) return list;

        var ports = new List<string>();
        try
        {
            ports.AddRange(Directory.GetFiles("/dev", "ttyUSB*"));
            ports.AddRange(Directory.GetFiles("/dev", "ttyACM*"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return list; }

        ports.Sort(StringComparer.Ordinal);
        foreach (var devPath in ports)
        {
            var name = Path.GetFileName(devPath);
            var (vidPid, busId, product) = ReadUsbInfo(name);
            var chip = LinuxEspUdev.DescribeChip(vidPid);
            var validBus = UsbIpPolicy.IsValidBusId(busId) ? busId : null;

            list.Add(new TrayUsbDevice
            {
                Kind = "esp",
                Name = !string.IsNullOrWhiteSpace(product) ? product : chip ?? name,
                Detail = chip is not null ? $"{devPath} · {chip}" : devPath,
                State = "local",
                BusId = validBus,
                VidPid = vidPid,
                CanShare = validBus is not null,
            });
        }
        return list;
    }

    public static bool IsUdevInstalled() => OperatingSystem.IsLinux() && File.Exists(LinuxEspUdev.RulesPath);

    public static (bool Ok, string Message) InstallUdevAndPolkit()
    {
        if (!OperatingSystem.IsLinux() || Mac.Is || Unraid.Is)
            return (false, "udev-regler til ESP bruges kun på almindelig Linux.");

        try
        {
            AtomicFile.WriteAllText(LinuxEspUdev.RulesPath, LinuxEspUdev.GenerateUdevRules());
            File.SetUnixFileMode(LinuxEspUdev.RulesPath, (UnixFileMode)0b110_100_100);

            if (Shell.Has("udevadm"))
                Shell.Run("udevadm control --reload-rules 2>&1 && udevadm trigger 2>&1", TimeSpan.FromSeconds(15));

            if (Directory.Exists("/usr/share/polkit-1/actions"))
            {
                AtomicFile.WriteAllText(LinuxEspUdev.PolkitPath, LinuxEspUdev.GeneratePolkitPolicy());
                File.SetUnixFileMode(LinuxEspUdev.PolkitPath, (UnixFileMode)0b110_100_100);
            }

            return (true, "ESP udev-regler og PolicyKit-politik er installeret.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (false, $"Kunne ikke installere udev-regler: {e.Message}");
        }
    }

    private static (string? VidPid, string? BusId, string? Product) ReadUsbInfo(string ttyName)
    {
        try
        {
            var devLink = $"/sys/class/tty/{ttyName}/device";
            if (!Directory.Exists(devLink)) return (null, null, null);

            var resolved = Directory.ResolveLinkTarget(devLink, returnFinalTarget: true)?.FullName ?? devLink;
            var cur = new DirectoryInfo(resolved);
            for (var i = 0; i < 4 && cur is not null; i++, cur = cur.Parent)
            {
                var vidPath = Path.Combine(cur.FullName, "idVendor");
                var pidPath = Path.Combine(cur.FullName, "idProduct");
                if (File.Exists(vidPath) && File.Exists(pidPath))
                {
                    var vid = File.ReadAllText(vidPath).Trim().ToLowerInvariant();
                    var pid = File.ReadAllText(pidPath).Trim().ToLowerInvariant();
                    var vidPid = vid.Length > 0 && pid.Length > 0 ? $"{vid}:{pid}" : null;
                    var busId = cur.Name;
                    var prodPath = Path.Combine(cur.FullName, "product");
                    var product = File.Exists(prodPath) ? File.ReadAllText(prodPath).Trim() : null;
                    if (string.IsNullOrWhiteSpace(product)) product = null;
                    return (vidPid, busId, product);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (null, null, null);
    }
}
