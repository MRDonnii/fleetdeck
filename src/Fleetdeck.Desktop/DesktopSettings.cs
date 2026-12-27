using System.Text.Json;
using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>Geometri/form i FleetDeck OS-designsystemet.</summary>
public enum UiShape
{
    /// <summary>Skarp · Rack (4 px hjørner).</summary>
    Rack,
    /// <summary>Rund · Nordisk (14 px hjørner).</summary>
    Nordic,
}

/// <summary>Materiale / farvetema i FleetDeck OS-designsystemet.</summary>
public enum UiMaterial
{
    /// <summary>Følg operativsystemets lyse/mørke tema.</summary>
    System,
    /// <summary>Anodiseret Grafit (mørkt tema med #F97316 accent).</summary>
    Graphite,
    /// <summary>Børstet Aluminium (lyst tema med #EA580C accent).</summary>
    Aluminium,
}

/// <summary>
/// Brugerens indstillinger gemt platformskonsistent:
/// Linux: ~/.config/fleetdeck/desktop.json
/// macOS: ~/Library/Application Support/Fleetdeck/settings.json
/// Windows: %LocalAppData%\Fleetdeck\settings.json
/// </summary>
public sealed class DesktopSettings
{
    public bool Notifications { get; set; } = true;
    public bool Autostart { get; set; } = true;
    public string Shape { get; set; } = "nordic";
    public string Material { get; set; } = "system";

    public UiShape GetShape() =>
        string.Equals(Shape, "rack", StringComparison.OrdinalIgnoreCase) ? UiShape.Rack : UiShape.Nordic;

    public void SetShape(UiShape value) =>
        Shape = value == UiShape.Rack ? "rack" : "nordic";

    public UiMaterial GetMaterial() => Material?.ToLowerInvariant() switch
    {
        "graphite" or "dark" => UiMaterial.Graphite,
        "aluminium" or "light" => UiMaterial.Aluminium,
        _ => UiMaterial.System,
    };

    public void SetMaterial(UiMaterial value) => Material = value switch
    {
        UiMaterial.Graphite => "graphite",
        UiMaterial.Aluminium => "aluminium",
        _ => "system",
    };

    public static string SettingsPath
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(local)) local = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Path.Combine(local, "Fleetdeck", "settings.json");
            }
            if (OperatingSystem.IsMacOS())
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Path.Combine(home, "Library", "Application Support", "Fleetdeck", "settings.json");
            }
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var cfg = !string.IsNullOrEmpty(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(cfg, "fleetdeck", "desktop.json");
        }
    }

    private static DesktopSettings? _current;
    public static DesktopSettings Current => _current ??= Load();

    public static DesktopSettings Load(string? path = null)
    {
        var p = path ?? SettingsPath;
        try
        {
            if (File.Exists(p))
                return JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(p), TrayCommands.Json) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save(string? path = null)
    {
        var p = path ?? SettingsPath;
        try
        {
            AtomicFile.WriteAllText(p, JsonSerializer.Serialize(this, TrayCommands.Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
