using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Fleetdeck.Shared;

namespace Fleetdeck.Agent.Windows;

/// <summary>
/// Windows: holder den samlede Avalonia-desktop-klient (Fleetdeck.Desktop.exe) opdateret og signeret mod serverens pinnede nøgle.
/// Henter første gang ved opstart (eller når den mangler) og derefter hver 6. time, stopper bruger-kopier, bytter atomisk og
/// opdaterer Start-menuens genvej samt genstarter ikonet med --tray.
/// </summary>
public static class DesktopSync
{
    private static DateTime _next = DateTime.MinValue;
    private static readonly TimeSpan Every = TimeSpan.FromHours(6), RetryMissing = TimeSpan.FromMinutes(30);

    public static async Task Tick(ServerClient api, AgentConfig cfg, TrayBridge tray, ILogger log, CancellationToken ct)
    {
        if (!AgentOptions.IsSystem || DateTime.UtcNow < _next) return;
        if (cfg.SigningKey is not { Length: > 0 } key) return;
        _next = DateTime.UtcNow + Every;

        var dest = TrayBridge.DesktopExePath;
        var tmp = dest + ".new";
        try
        {
            var json = await api.GetText("/api/agent/version?platform=windows&kind=desktop", ct);
            using var doc = JsonDocument.Parse(json);
            var wanted = doc.RootElement.TryGetProperty("version", out var v) ? v.GetString()?.Trim() ?? "" : "";
            if (wanted.Length == 0) return;   // serveren har endnu ikke desktop-klienten bygget ind

            var current = HashOf(dest);
            if (string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase)) return;

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var (hash, sig) = await api.Download("/api/agent/download?platform=windows&kind=desktop", tmp, ct);
            var got = HashOf(tmp);
            if (!string.Equals(got, wanted, StringComparison.OrdinalIgnoreCase))
            {
                log.LogWarning("Desktop-opdatering afvist: hash {Got} ≠ {Wanted}", got, wanted);
                TryDelete(tmp);
                return;
            }
            if (AgentSigning.CheckPinned(tmp, key, hash, sig) is { Ok: false } bad)
            {
                log.LogWarning("Desktop-opdatering afvist: {Why}", bad.Why);
                TryDelete(tmp);
                return;
            }

            StopUserProcesses(log);
            CleanupOld(dest);
            if (File.Exists(dest))
            {
                var old = dest + ".old";
                if (File.Exists(old)) old = $"{dest}.old-{DateTime.UtcNow:yyyyMMddHHmmss}";
                File.Move(dest, old);
                try { File.Move(tmp, dest, true); }
                catch { File.Move(old, dest); throw; }
            }
            else
            {
                File.Move(tmp, dest, true);
            }

            log.LogInformation(current is null
                ? "Fleetdeck.Desktop.exe ({Version}) er hentet og klar"
                : "Fleetdeck.Desktop.exe opdateret fra {Old} til {Version}", current, wanted);
            tray.RefreshShortcut();
            tray.EnsureTray(forceNow: true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("Fleetdeck.Desktop-synk fejlede: {Msg}", e.Message);
            TryDelete(tmp);
            if (!File.Exists(dest)) _next = DateTime.UtcNow + RetryMissing;
        }
    }

    private static string? HashOf(string path)
    {
        if (!File.Exists(path)) return null;
        using var fs = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(fs))[..12];
    }

    private static void CleanupOld(string dest)
    {
        var dir = Path.GetDirectoryName(dest)!;
        var name = Path.GetFileName(dest) + ".old*";
        foreach (var f in Directory.EnumerateFiles(dir, name)) TryDelete(f);
    }

    private static void StopUserProcesses(ILogger log)
    {
        foreach (var procName in new[] { Path.GetFileNameWithoutExtension(TrayBridge.DesktopExePath), Path.GetFileNameWithoutExtension(TrayBridge.ExePath) })
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try
                {
                    if (p.SessionId != 0 && p.Id != Environment.ProcessId) { p.Kill(); p.WaitForExit(5000); }
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                { log.LogDebug("Luk {Name} ({Id}): {Msg}", procName, p.Id, e.Message); }
                finally { p.Dispose(); }
            }
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
