using System.Security.Cryptography;
using System.Text.Json;
using Fleetdeck.Shared;

namespace Fleetdeck.Agent.Unix;

/// <summary>
/// Linux-skrivebord: holder den samlede Avalonia-desktop-klient (/opt/fleetdeck/fleetdeck-desktop) opdateret og signeret mod
/// serverens pinnede nøgle. Kører kun på maskiner med skrivebordsmiljø (X11/Wayland eller allerede installeret klient), så
/// headless-servere og Raspberry Pi'er uden skærm holdes lette.
/// </summary>
public static class LinuxDesktopSync
{
    private static DateTime _next = DateTime.MinValue;
    private static readonly TimeSpan Every = TimeSpan.FromHours(6), RetryMissing = TimeSpan.FromMinutes(30);

    public static bool HasDesktopEnvironment() =>
        OperatingSystem.IsLinux() && !Mac.Is && !Unraid.Is &&
        (Directory.Exists("/usr/share/xsessions") || Directory.Exists("/usr/share/wayland-sessions") || File.Exists(LinuxApp.DesktopExe));

    public static async Task Tick(Api api, AgentConfig cfg, string arch, CancellationToken ct)
    {
        if (Mac.Is || Unraid.Is || !OperatingSystem.IsLinux() || DateTime.UtcNow < _next) return;
        if (arch is not ("x64" or "arm64")) return;
        if (!HasDesktopEnvironment()) return;
        if (cfg.SigningKey is not { Length: > 0 } key) return;
        _next = DateTime.UtcNow + Every;

        var dest = LinuxApp.DesktopExe;
        var tmp = dest + ".new";
        try
        {
            var json = await api.GetText($"/api/agent/version?platform={Platforms.Linux}&arch={arch}&kind=desktop", ct);
            using var doc = JsonDocument.Parse(json);
            var wanted = doc.RootElement.TryGetProperty("version", out var v) ? v.GetString()?.Trim() ?? "" : "";
            if (wanted.Length == 0) return;

            var current = HashOf(dest);
            if (string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase))
            {
                EnsureDesktopEntries();
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var (hash, sig) = await api.Download($"/api/agent/download?platform={Platforms.Linux}&arch={arch}&kind=desktop", tmp, ct);
            var got = HashOf(tmp);
            if (!string.Equals(got, wanted, StringComparison.OrdinalIgnoreCase))
            {
                Log.Warn($"Linux desktop-opdatering afvist: hash {got} ≠ {wanted}");
                TryDelete(tmp);
                return;
            }
            if (AgentSigning.CheckPinned(tmp, key, hash, sig) is { Ok: false } bad)
            {
                Log.Warn($"Linux desktop-opdatering afvist: {bad.Why}");
                TryDelete(tmp);
                return;
            }

            File.SetUnixFileMode(tmp, (UnixFileMode)0b111_101_101);
            File.Move(tmp, dest, true);
            EnsureDesktopEntries();
            Log.Info(current is null
                ? $"fleetdeck-desktop ({wanted}) er hentet og klar på skrivebordet"
                : $"fleetdeck-desktop opdateret fra {current} til {wanted}");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Warn($"Linux desktop-synk fejlede: {e.Message}");
            TryDelete(tmp);
            if (!File.Exists(dest)) _next = DateTime.UtcNow + RetryMissing;
        }
    }

    public static void EnsureDesktopEntries()
    {
        if (!OperatingSystem.IsLinux() || Mac.Is || Unraid.Is || !File.Exists(LinuxApp.DesktopExe)) return;
        try
        {
            if (Directory.Exists("/usr/share/applications") && !File.Exists(LinuxApp.DesktopEntry))
            {
                AtomicFile.WriteAllText(LinuxApp.DesktopEntry, """
                    [Desktop Entry]
                    Type=Application
                    Name=Fleetdeck
                    Comment=Fleetdeck-status, enheder og beskeder
                    Exec=/opt/fleetdeck/fleetdeck-desktop
                    Terminal=false
                    Categories=System;Utility;
                    StartupNotify=true
                    """);
                File.SetUnixFileMode(LinuxApp.DesktopEntry, (UnixFileMode)0b110_100_100);
            }
            if (Directory.Exists("/etc/xdg/autostart") && !File.Exists(LinuxApp.AutostartEntry))
            {
                AtomicFile.WriteAllText(LinuxApp.AutostartEntry, """
                    [Desktop Entry]
                    Type=Application
                    Name=Fleetdeck
                    Comment=Fleetdeck i proceslinjen
                    Exec=/opt/fleetdeck/fleetdeck-desktop --tray
                    Terminal=false
                    X-GNOME-Autostart-enabled=true
                    """);
                File.SetUnixFileMode(LinuxApp.AutostartEntry, (UnixFileMode)0b110_100_100);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Desktop-genveje: {e.Message}"); }
    }

    private static string? HashOf(string path)
    {
        if (!File.Exists(path)) return null;
        using var fs = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(fs))[..12];
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
