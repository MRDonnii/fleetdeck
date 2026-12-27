using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using Fleetdeck.Shared;

namespace Fleetdeck.Agent.Windows;

/// <summary>
/// Tjenesten (SYSTEM) ↔ ikonet i proceslinjen (brugeren). Status skrives til userwork\status.json, som alle kan læse.
/// Ordrer kommer som filer: cmd\ (kun administratorer og SYSTEM – pause, udvidelser) og userwork\cmd\ (alle – kun
/// "opdatér nu" og "synkronisér"). Ikonet starter en administrator-ordre med UAC, så børn ikke kan sætte styringen på pause.
/// </summary>
public sealed class TrayBridge(AgentOptions opt, ILogger<TrayBridge> log)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
    public string StatusFile => Path.Combine(opt.UserWork, "status.json");
    public string AdminCmdDir => Path.Combine(opt.Dir, "cmd");
    public string UserCmdDir => Path.Combine(opt.UserWork, "cmd");
    public static string ExePath => Path.Combine(Installer.InstallDir, "Fleetdeck.exe");
    public static string DesktopExePath => Path.Combine(Installer.InstallDir, "Fleetdeck.Desktop.exe");

    public TrayStatus Status { get; } = new();
    private readonly object _writeLock = new();
    public object SyncRoot => _writeLock;
    private readonly Dictionary<uint, DateTime> _tried = [];
    private bool _shortcut;

    /// <summary>Genvej i Start-menuen, der åbner statusvinduet (og dermed ikonet igen, hvis det er lukket).</summary>
    public static string ShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Fleetdeck.lnk");

    public void Write()
    {
        lock (_writeLock)
        {
            try
            {
                Status.Written = DateTime.UtcNow;
                AtomicFile.WriteAllText(StatusFile, JsonSerializer.Serialize(Status, Json));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogDebug("status.json: {Msg}", e.Message); }
        }
    }

    /// <summary>Henter ordrer fra begge mapper (og sletter dem). Brugermappen må kun bede om "opdatér nu" og "synkronisér".</summary>
    public List<TrayCommand> TakeCommands()
    {
        var list = new List<TrayCommand>();
        foreach (var (dir, admin) in new[] { (AdminCmdDir, true), (UserCmdDir, false) })
        {
            try
            {
                Directory.CreateDirectory(dir);
                // ikonet skriver ordren som .tmp og omdøber den til .json, når den er færdig (en halvt skrevet ordre gik før tabt)
                foreach (var f in Directory.GetFiles(dir, "*.json"))
                {
                    try
                    {
                        if (File.GetAttributes(f).HasFlag(FileAttributes.ReparsePoint)) continue;   // aldrig gennem en genvej (slettes i finally)
                        var c = JsonSerializer.Deserialize<TrayCommand>(File.ReadAllText(f), Json);
                        var allowed = admin
                            ? TrayCommands.AdminAllowed(c?.Action) || TrayCommands.UserAllowed(c?.Action)
                            : TrayCommands.UserAllowed(c?.Action);
                        if (c is not null && allowed) list.Add(c);
                        else if (c is not null) log.LogWarning("Ordre '{Action}' fra {Dir} afvist (kræver administrator)", c.Action, admin ? "admin-mappen" : "brugermappen");
                    }
                    catch (JsonException) { }
                    finally { try { File.Delete(f); } catch (IOException) { } }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogDebug("cmd: {Msg}", e.Message); }
        }
        return list;
    }

    public void RefreshShortcut() { _shortcut = false; EnsureShortcut(force: true); }

    private void EnsureShortcut(bool force = false)
    {
        if (_shortcut && !force) return;
        _shortcut = true;
        var hasDesktop = File.Exists(DesktopExePath);
        if (!force && File.Exists(ShortcutPath)) return;
        var target = hasDesktop ? DesktopExePath : ExePath;
        var args = hasDesktop ? "" : "status";
        var ps = $"$s=(New-Object -ComObject WScript.Shell).CreateShortcut('{ShortcutPath}'); $s.TargetPath='{target}'; $s.Arguments='{args}'; " +
                 $"$s.IconLocation='{ExePath},0'; $s.Description='Fleetdeck – status for denne pc'; $s.Save()";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", ps }, CreateNoWindow = true, UseShellExecute = false });
            p?.WaitForExit(30000);
            log.LogInformation("Genvej i Start-menuen oprettet");
        }
        catch (System.ComponentModel.Win32Exception e) { log.LogDebug("Genvej: {Msg}", e.Message); }
    }

    /// <summary>Ikonet starter ved login for alle brugere (kan slås fra pr. bruger), og startes nu for den, der er logget ind.</summary>
    public void EnsureTray(bool forceNow = false)
    {
        if (!AgentOptions.IsSystem) return;
        var hasDesktop = File.Exists(DesktopExePath);
        var hasAgent = File.Exists(ExePath);
        if (!hasDesktop && !hasAgent) return;
        var launchCmd = hasDesktop ? $"\"{DesktopExePath}\" --tray" : $"\"{ExePath}\" tray";
        try
        {
            using var run = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (run is not null && run.GetValue("Fleetdeck") as string != launchCmd) run.SetValue("Fleetdeck", launchCmd);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { log.LogDebug("Run-nøgle: {Msg}", e.Message); }
        // brugermapperne til ordrer og output: brugere må kun oprette filer dér (ingen mapper, ingen genveje)
        Hardening.EnsureDropboxes(opt, m => log.LogDebug("{Msg}", m));
        EnsureShortcut();
        // ikonet startes igen, hvis det er lukket (højst hvert 2. minut); har brugeren slået det fra, lukker det straks selv
        var session = Native.WTSGetActiveConsoleSessionId();
        if (session == 0xFFFFFFFF || Native.ConsoleUser() is null) return;
        if (!forceNow && _tried.TryGetValue(session, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(2)) return;
        var running = IsProcessInSession(Path.GetFileNameWithoutExtension(DesktopExePath), session)
            || IsProcessInSession(Path.GetFileNameWithoutExtension(ExePath), session);
        if (running) return;
        _tried[session] = DateTime.UtcNow;
        try { Native.RunAsConsoleUser(launchCmd, false, TimeSpan.Zero, Installer.InstallDir, wait: false); log.LogInformation("Ikonet i proceslinjen er startet for brugeren"); }
        catch (System.ComponentModel.Win32Exception e) { log.LogDebug("Ikon: {Msg}", e.Message); }
    }

    private static bool IsProcessInSession(string processName, uint session) =>
        Process.GetProcessesByName(processName).Any(p => { try { return p.SessionId == session; } catch { return false; } finally { p.Dispose(); } });
}
