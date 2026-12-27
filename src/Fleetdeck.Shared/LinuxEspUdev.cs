using System.Security;
using System.Text;

namespace Fleetdeck.Shared;

public sealed record EspUsbChip(string VendorId, string Name);

/// <summary>Linux udev-regler (dialout/uaccess) og PolicyKit-politik til ESP USB-UART/JTAG-chips og tray-kommandoer.</summary>
public static class LinuxEspUdev
{
    public const string RulesPath = "/etc/udev/rules.d/99-fleetdeck-esp.rules";
    public const string PolkitPath = "/usr/share/polkit-1/actions/dk.fleetdeck.agent.policy";

    public static readonly IReadOnlyList<EspUsbChip> KnownChips =
    [
        new("10c4", "Silicon Labs CP210x"),
        new("1a86", "WCH CH340/CH343"),
        new("0403", "FTDI USB-UART"),
        new("303a", "Espressif USB-JTAG/CDC"),
        new("239a", "Adafruit"),
        new("2e8a", "Raspberry Pi RP2040"),
    ];

    public static string? DescribeChip(string? vidPid)
    {
        if (string.IsNullOrWhiteSpace(vidPid)) return null;
        var colon = vidPid.IndexOf(':');
        var vid = (colon >= 0 ? vidPid[..colon] : vidPid).Trim();
        if (vid.Length == 0) return null;

        foreach (var chip in KnownChips)
        {
            if (string.Equals(chip.VendorId, vid, StringComparison.OrdinalIgnoreCase))
                return chip.Name;
        }
        return null;
    }

    public static string GenerateUdevRules()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Fleetdeck: seriel/JTAG-adgang til ESP- og udviklingsboards uden root");
        foreach (var chip in KnownChips)
        {
            sb.AppendLine($"# {chip.Name}");
            sb.AppendLine($"SUBSYSTEM==\"tty\", ATTRS{{idVendor}}==\"{chip.VendorId}\", MODE=\"0660\", GROUP=\"dialout\", TAG+=\"uaccess\"");
        }
        sb.AppendLine("# Espressif indbygget USB-JTAG/CDC");
        sb.AppendLine("SUBSYSTEM==\"usb\", ATTRS{idVendor}==\"303a\", MODE=\"0660\", GROUP=\"dialout\", TAG+=\"uaccess\"");
        return sb.ToString();
    }

    public static string GeneratePolkitPolicy(string agentExe = "/opt/fleetdeck/fleetdeck-agent")
    {
        var exe = SecurityElement.Escape(agentExe) ?? "/opt/fleetdeck/fleetdeck-agent";
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE policyconfig PUBLIC "-//freedesktop//DTD PolicyKit Policy Configuration 1.0//EN" "http://www.freedesktop.org/standards/PolicyKit/1/policyconfig.dtd">
            <policyconfig>
              <vendor>Fleetdeck</vendor>
              <vendor_url>https://fleetdeck.dk</vendor_url>
              <action id="dk.fleetdeck.agent.tray-cmd">
                <description>Kør Fleetdeck-administratorhandling</description>
                <message>Godkendelse kræves for at udføre en Fleetdeck-administratorhandling på denne maskine.</message>
                <defaults>
                  <allow_any>auth_admin</allow_any>
                  <allow_inactive>auth_admin</allow_inactive>
                  <allow_active>auth_admin_keep</allow_active>
                </defaults>
                <annotate key="org.freedesktop.policykit.exec.path">{exe}</annotate>
              </action>
            </policyconfig>
            """;
    }
}
