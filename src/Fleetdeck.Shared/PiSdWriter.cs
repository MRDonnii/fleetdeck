namespace Fleetdeck.Shared;

public sealed record PiSdCandidate(
    string DiskId,
    string Name,
    long SizeBytes,
    string? Serial,
    bool IsUsb,
    bool IsNew,
    bool IsSystemOrBoot,
    bool IsTimeMachineOrApfs,
    bool IsLvmOrLuks);

/// <summary>Sikkerhedstjek før skrivning af Raspberry Pi-image til et USB SD-kort.</summary>
public static class PiSdSafety
{
    public const long MinBytes = 2L * 1024 * 1024 * 1024;
    public const long MaxDefaultBytes = 256L * 1024 * 1024 * 1024;

    private static readonly string[] SupportedExtensions = [".img.xz", ".img.gz", ".img", ".raw"];

    /// <summary>Returnerer en dansk afslagsgrund, eller <c>null</c> hvis disken er helt sikker at skrive til.</summary>
    public static string? ValidateTarget(PiSdCandidate disk, bool allowLarge = false)
    {
        if (string.IsNullOrWhiteSpace(disk.DiskId))
            return "Disk-id mangler.";
        if (disk.IsSystemOrBoot)
            return "System- eller opstartsdisk kan ikke overskrives.";
        if (!disk.IsUsb)
            return "Kun USB-tilsluttede SD-kortlæsere er tilladt.";
        if (!disk.IsNew)
            return "Disken skal indsættes efter startbilledet for at bekræfte målet.";
        if (disk.IsTimeMachineOrApfs)
            return "Disk med Time Machine eller APFS kan ikke bruges som SD-mål.";
        if (disk.IsLvmOrLuks)
            return "Disk med LVM eller LUKS-kryptering kan ikke bruges som SD-mål.";
        if (disk.SizeBytes < MinBytes)
            return "Disken er mindre end 2 GiB og for lille til et Pi-image.";
        if (!allowLarge && disk.SizeBytes > MaxDefaultBytes)
            return "Disken er over 256 GiB – kræver udtrykkelig bekræftelse af stor disk.";
        return null;
    }

    public static bool IsSupportedImageName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains("..") || fileName.Contains('\0'))
            return false;
        var trimmed = fileName.Trim();
        if (trimmed.Length != fileName.Length) return false;

        foreach (var ext in SupportedExtensions)
        {
            if (trimmed.Length > ext.Length && trimmed.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
