using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Fleetdeck.Shared;

/// <summary>Handlinger for <see cref="JobTypes.UsbIp"/>-job.</summary>
public static class UsbIpActions
{
    public const string Bind = "bind", Unbind = "unbind", Attach = "attach", Detach = "detach", List = "list";
}

/// <summary>Én lokal, delt eller tilsluttet USB/IP-enhed.</summary>
public sealed class UsbIpDevice
{
    public string BusId { get; set; } = "";
    public string VidPid { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary><c>local</c>, <c>shared</c> eller <c>attached</c>.</summary>
    public string State { get; set; } = "local";
    public string? Host { get; set; }
    public string? RemoteBusId { get; set; }
    public int? Port { get; set; }
    public bool IsHub { get; set; }
    public bool IsBlocked { get; set; }
    public string? BlockReason { get; set; }
}

/// <summary>Maskinens aktuelle USB/IP-tilstand (værktøj, rettigheder og enheder).</summary>
public sealed class UsbIpState
{
    public bool Available { get; set; }
    /// <summary><c>usbip</c>, <c>usbipd</c> eller <c>none</c>.</summary>
    public string Tool { get; set; } = "none";
    public bool CanShare { get; set; }
    public bool CanAttach { get; set; }
    public int ListenPort { get; set; } = 3240;
    public bool DaemonRunning { get; set; }
    public string? Note { get; set; }
    public List<UsbIpDevice> Devices { get; set; } = [];
}

/// <summary>Sikkerhedsregler og inputvalidering for USB/IP pass-through.</summary>
public static partial class UsbIpPolicy
{
    public static bool IsValidBusId(string? busId) =>
        !string.IsNullOrEmpty(busId) && busId.Length <= 24 && BusIdRx().IsMatch(busId);

    public static bool IsValidPort(int port) => port is >= 0 and <= 31;

    /// <summary>
    /// Tillader kun lokale LAN-/VPN-adresser: RFC1918 IPv4, Tailscale/CGNAT (100.64.0.0/10),
    /// loopback (127.0.0.0/8 og ::1), IPv6 ULA (fc00::/7) og IPv6 link-local (fe80::/10).
    /// </summary>
    public static bool IsAllowedLanHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var trimmed = host.Trim();
        if (!trimmed.Contains('.') && !trimmed.Contains(':')) return false;
        if (!IPAddress.TryParse(trimmed, out var ip)) return false;

        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            if (!ip.TryWriteBytes(b, out var written) || written != 4) return false;
            return b[0] switch
            {
                10 => true,                                           // 10.0.0.0/8
                172 => b[1] is >= 16 and <= 31,                       // 172.16.0.0/12
                192 => b[1] == 168,                                   // 192.168.0.0/16
                100 => b[1] is >= 64 and <= 127,                      // 100.64.0.0/10 (Tailscale/CGNAT)
                127 => true,                                          // 127.0.0.0/8
                _ => false,
            };
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(ip)) return true;                // ::1
            Span<byte> b = stackalloc byte[16];
            if (!ip.TryWriteBytes(b, out var written) || written != 16) return false;
            if ((b[0] & 0xFE) == 0xFC) return true;                   // fc00::/7 (ULA)
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return true;   // fe80::/10 (Link-Local)
        }

        return false;
    }

    public static (bool Blocked, string? Reason) CheckShareSafety(string? vidPid, string? description)
    {
        var vp = vidPid?.Trim() ?? "";
        var desc = description ?? "";

        if (vp.StartsWith("1d6b:", StringComparison.OrdinalIgnoreCase) ||
            desc.Contains("root hub", StringComparison.OrdinalIgnoreCase))
        {
            return (true, "USB root hub kan ikke deles over USB/IP");
        }

        if (desc.Contains("system disk", StringComparison.OrdinalIgnoreCase) ||
            desc.Contains("boot drive", StringComparison.OrdinalIgnoreCase))
        {
            return (true, "System-/boot-disk kan ikke deles over USB/IP");
        }

        return (false, null);
    }

    [GeneratedRegex(@"^[0-9]+-[0-9]+(\.[0-9]+)*\z")]
    private static partial Regex BusIdRx();
}

/// <summary>Parsere til output fra <c>usbip</c> (Linux) og <c>usbipd</c> (Windows).</summary>
public static partial class UsbIpParsers
{
    public static List<UsbIpDevice> ParseLinuxLocal(string? output)
    {
        var list = new List<UsbIpDevice>();
        if (string.IsNullOrWhiteSpace(output)) return list;

        UsbIpDevice? pending = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                pending = null;
                continue;
            }

            if (ParsableRx().Match(line) is { Success: true } pm)
            {
                pending = null;
                var busId = pm.Groups[1].Value;
                if (!UsbIpPolicy.IsValidBusId(busId)) continue;
                var vidPid = pm.Groups[2].Value.ToLowerInvariant();
                list.Add(BuildDevice(busId, vidPid, "", "local"));
                continue;
            }

            if (HumanLocalRx().Match(line) is { Success: true } hm)
            {
                var busId = hm.Groups[1].Value;
                if (!UsbIpPolicy.IsValidBusId(busId))
                {
                    pending = null;
                    continue;
                }
                var vidPid = hm.Groups[2].Value.ToLowerInvariant();
                pending = BuildDevice(busId, vidPid, "", "local");
                list.Add(pending);
                continue;
            }

            if (pending is not null && string.IsNullOrEmpty(pending.Description))
            {
                var desc = StripTrailingVidPid(line, pending.VidPid);
                pending.Description = desc;
                ApplySafety(pending);
                pending = null;
            }
        }

        return list;
    }

    public static List<UsbIpDevice> ParseLinuxRemote(string? output, string host)
    {
        var list = new List<UsbIpDevice>();
        if (string.IsNullOrWhiteSpace(output)) return list;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            if (ParsableRx().Match(line) is { Success: true } pm)
            {
                var busId = pm.Groups[1].Value;
                if (!UsbIpPolicy.IsValidBusId(busId)) continue;
                var vidPid = pm.Groups[2].Value.ToLowerInvariant();
                var dev = BuildDevice(busId, vidPid, "", "shared");
                dev.Host = host;
                dev.RemoteBusId = busId;
                list.Add(dev);
                continue;
            }

            if (HumanRemoteRx().Match(line) is { Success: true } rm)
            {
                var busId = rm.Groups[1].Value;
                if (!UsbIpPolicy.IsValidBusId(busId)) continue;
                var desc = rm.Groups[2].Value.Trim();
                var vidPid = rm.Groups[3].Value.ToLowerInvariant();
                var dev = BuildDevice(busId, vidPid, desc, "shared");
                dev.Host = host;
                dev.RemoteBusId = busId;
                list.Add(dev);
            }
        }

        return list;
    }

    public static List<UsbIpDevice> ParseLinuxPorts(string? output)
    {
        var list = new List<UsbIpDevice>();
        if (string.IsNullOrWhiteSpace(output)) return list;

        UsbIpDevice? current = null;

        void FlushCurrent()
        {
            if (current is null) return;
            if (!string.IsNullOrEmpty(current.Host) && !string.IsNullOrEmpty(current.RemoteBusId))
            {
                if (string.IsNullOrEmpty(current.BusId))
                    current.BusId = current.RemoteBusId;
                ApplySafety(current);
                list.Add(current);
            }
            current = null;
        }

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            if (PortHeaderRx().Match(line) is { Success: true } ph)
            {
                FlushCurrent();
                if (int.TryParse(ph.Groups[1].Value, out var port) && UsbIpPolicy.IsValidPort(port))
                {
                    current = new UsbIpDevice { State = "attached", Port = port };
                }
                continue;
            }

            if (current is null) continue;

            if (PortUrlRx().Match(line) is { Success: true } pu)
            {
                var localBus = pu.Groups[1].Value;
                var host = pu.Groups[2].Value.Trim('[', ']');
                var remoteBus = pu.Groups[3].Value;
                if (UsbIpPolicy.IsValidBusId(localBus)) current.BusId = localBus;
                current.Host = host;
                if (UsbIpPolicy.IsValidBusId(remoteBus)) current.RemoteBusId = remoteBus;
                continue;
            }

            if (line.StartsWith("-> remote bus/dev", StringComparison.OrdinalIgnoreCase)) continue;

            if (VidPidParenRx().Match(line) is { Success: true } vp)
            {
                current.VidPid = vp.Groups[1].Value.ToLowerInvariant();
                var desc = StripTrailingVidPid(line, current.VidPid);
                if (desc.Length > 0) current.Description = desc;
                continue;
            }

            if (string.IsNullOrEmpty(current.Description) && !line.StartsWith("->"))
                current.Description = line;
        }

        FlushCurrent();
        return list;
    }

    public static List<UsbIpDevice> ParseWindowsUsbipd(string? output)
    {
        var list = new List<UsbIpDevice>();
        if (string.IsNullOrWhiteSpace(output)) return list;

        var inPersisted = false;
        var sawConnected = false;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            if (line.Equals("Persisted:", StringComparison.OrdinalIgnoreCase))
            {
                inPersisted = true;
                break;
            }
            if (inPersisted) break;

            if (line.Equals("Connected:", StringComparison.OrdinalIgnoreCase))
            {
                sawConnected = true;
                continue;
            }

            if (line.StartsWith("BUSID", StringComparison.OrdinalIgnoreCase) &&
                line.Contains("VID:PID", StringComparison.OrdinalIgnoreCase))
            {
                sawConnected = true;
                continue;
            }

            if (!sawConnected && !WindowsRowRx().IsMatch(line)) continue;

            if (WindowsRowRx().Match(line) is { Success: true } m)
            {
                var busId = m.Groups[1].Value;
                if (!UsbIpPolicy.IsValidBusId(busId)) continue;
                var vidPid = m.Groups[2].Value.ToLowerInvariant();
                var desc = m.Groups[3].Value.Trim();
                var rawState = m.Groups[4].Value.Trim();

                var (state, host) = MapWindowsState(rawState);
                var dev = BuildDevice(busId, vidPid, desc, state);
                dev.Host = host;
                list.Add(dev);
            }
        }

        return list;
    }

    private static (string State, string? Host) MapWindowsState(string rawState)
    {
        if (rawState.StartsWith("Attached", StringComparison.OrdinalIgnoreCase))
        {
            var dash = rawState.IndexOf('-');
            var host = dash >= 0 ? rawState[(dash + 1)..].Trim() : null;
            return ("attached", string.IsNullOrWhiteSpace(host) ? null : host);
        }
        if (rawState.StartsWith("Shared", StringComparison.OrdinalIgnoreCase)) return ("shared", null);
        return ("local", null);
    }

    private static UsbIpDevice BuildDevice(string busId, string vidPid, string description, string state)
    {
        var dev = new UsbIpDevice
        {
            BusId = busId,
            VidPid = vidPid,
            Description = description,
            State = state,
        };
        ApplySafety(dev);
        return dev;
    }

    private static void ApplySafety(UsbIpDevice dev)
    {
        var (blocked, reason) = UsbIpPolicy.CheckShareSafety(dev.VidPid, dev.Description);
        dev.IsBlocked = blocked;
        dev.BlockReason = reason;
        dev.IsHub = dev.VidPid.StartsWith("1d6b:", StringComparison.OrdinalIgnoreCase) ||
                    dev.Description.Contains("hub", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripTrailingVidPid(string line, string vidPid)
    {
        if (string.IsNullOrEmpty(vidPid)) return line.Trim();
        var suffix = $"({vidPid})";
        var idx = line.LastIndexOf(suffix, StringComparison.OrdinalIgnoreCase);
        return idx >= 0 ? line[..idx].Trim() : line.Trim();
    }

    [GeneratedRegex(@"^busid=([0-9]+-[0-9]+(?:\.[0-9]+)*)#usbid=([0-9a-fA-F]{4}:[0-9a-fA-F]{4})#")]
    private static partial Regex ParsableRx();

    [GeneratedRegex(@"^-\s*busid\s+([0-9]+-[0-9]+(?:\.[0-9]+)*)\s+\(([0-9a-fA-F]{4}:[0-9a-fA-F]{4})\)$")]
    private static partial Regex HumanLocalRx();

    [GeneratedRegex(@"^([0-9]+-[0-9]+(?:\.[0-9]+)*):\s*(.+?)\s+\(([0-9a-fA-F]{4}:[0-9a-fA-F]{4})\)$")]
    private static partial Regex HumanRemoteRx();

    [GeneratedRegex(@"^Port\s+(\d+):", RegexOptions.IgnoreCase)]
    private static partial Regex PortHeaderRx();

    [GeneratedRegex(@"^(?:([0-9]+-[0-9]+(?:\.[0-9]+)*)\s*)?->\s*usbip://(\[[^\]]+\]|[^/:]+)(?::\d+)?/([^\s]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PortUrlRx();

    [GeneratedRegex(@"\(([0-9a-fA-F]{4}:[0-9a-fA-F]{4})\)")]
    private static partial Regex VidPidParenRx();

    [GeneratedRegex(@"^([0-9]+-[0-9]+(?:\.[0-9]+)*)\s+([0-9a-fA-F]{4}:[0-9a-fA-F]{4})\s+(.+?)\s+(Not shared|Shared(?:\s+\([^)]+\))?|Attached(?:\s*-\s*\S+)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsRowRx();
}
