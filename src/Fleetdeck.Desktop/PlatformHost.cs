using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;
using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>Rent OS-abstraktionslag for Windows, macOS og Linux.</summary>
public interface IPlatformHost
{
    string PlatformKey { get; }
    string PlatformLabel { get; }
    bool SupportsFullDiskAccess { get; }
    bool SupportsUsbIpShare { get; }
    bool SupportsUsbIpAttach { get; }

    string StatusFile { get; }
    string HelpdeskFile { get; }
    string UserCmdDir { get; }
    string LogFile { get; }
    string SettingsFile { get; }
    string RuntimeDir { get; }

    bool IsAgentInstalled { get; }
    bool IsAdmin { get; }

    bool SendUserCommand(TrayCommand cmd);
    Task<(bool Ok, string? Error)> SendAdminCommandAsync(TrayCommand cmd, string? prompt = null);
    void OpenUrl(string url);
    void OpenSystemSettings(string target);
    void RevealFile(string path);
    void Notify(string text, string? subtitle = null);

    bool GetAutostart();
    void SetAutostart(bool enabled);

    Task<string?> CaptureScreenshotToUserCmdAsync();
    void SetMacDockVisibility(bool visible);
    void ActivateApp();

    TrayStatus? ReadStatus();
    HelpdeskInbox? ReadHelpdesk();
    string ReadLogTail(int lines = 60);
    Task<(string? Path, string? Error)> ExportDiagnoseAsync(TrayStatus? status);
}

public static class PlatformHost
{
    private static IPlatformHost? _current;
    public static IPlatformHost Current => _current ??= Create();

    public static IPlatformHost Create()
    {
        if (OperatingSystem.IsWindows()) return new WindowsPlatformHost();
        if (OperatingSystem.IsMacOS()) return new MacPlatformHost();
        return new LinuxPlatformHost();
    }
}

public abstract class PlatformHostBase : IPlatformHost
{
    public abstract string PlatformKey { get; }
    public abstract string PlatformLabel { get; }
    public virtual bool SupportsFullDiskAccess => false;
    public virtual bool SupportsUsbIpShare => true;
    public virtual bool SupportsUsbIpAttach => false;

    public abstract string StatusFile { get; }
    public abstract string HelpdeskFile { get; }
    public abstract string UserCmdDir { get; }
    public abstract string LogFile { get; }
    public string SettingsFile => DesktopSettings.SettingsPath;
    public virtual string RuntimeDir => Path.GetDirectoryName(SettingsFile) ?? Path.GetTempPath();

    public abstract bool IsAgentInstalled { get; }
    public virtual bool IsAdmin => false;

    public bool SendUserCommand(TrayCommand cmd)
    {
        try
        {
            var path = Path.Combine(UserCmdDir, $"{Guid.NewGuid():N}.json");
            AtomicFile.WriteAllText(path, TrayCommands.Serialize(cmd));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public abstract Task<(bool Ok, string? Error)> SendAdminCommandAsync(TrayCommand cmd, string? prompt = null);
    public abstract void OpenUrl(string url);
    public virtual void OpenSystemSettings(string target) => OpenUrl(target);
    public abstract void RevealFile(string path);
    public virtual void Notify(string text, string? subtitle = null) { }

    public virtual bool GetAutostart() => DesktopSettings.Current.Autostart;

    public virtual void SetAutostart(bool enabled)
    {
        DesktopSettings.Current.Autostart = enabled;
        DesktopSettings.Current.Save();
    }

    public abstract Task<string?> CaptureScreenshotToUserCmdAsync();
    public virtual void SetMacDockVisibility(bool visible) { }
    public virtual void ActivateApp() { }

    public TrayStatus? ReadStatus()
    {
        try
        {
            return File.Exists(StatusFile)
                ? JsonSerializer.Deserialize<TrayStatus>(File.ReadAllText(StatusFile), TrayCommands.Json)
                : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public HelpdeskInbox? ReadHelpdesk()
    {
        try
        {
            return File.Exists(HelpdeskFile)
                ? JsonSerializer.Deserialize<HelpdeskInbox>(File.ReadAllText(HelpdeskFile), TrayCommands.Json)
                : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public string ReadLogTail(int lines = 60)
    {
        try
        {
            if (!File.Exists(LogFile)) return "(ingen log endnu)";
            using var fs = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var start = Math.Max(0, fs.Length - 64 * 1024);
            fs.Position = start;
            var text = new StreamReader(fs).ReadToEnd();
            return string.Join('\n', text.Replace("\r\n", "\n").Split('\n').TakeLast(lines));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"(kan ikke læse loggen: {e.Message})";
        }
    }

    public virtual async Task<(string? Path, string? Error)> ExportDiagnoseAsync(TrayStatus? status)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Fleetdeck – diagnose ({PlatformLabel})");
        sb.AppendLine($"Tidspunkt (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"App-version:     {AppVersion}");
        sb.AppendLine($"OS:              {Environment.OSVersion.VersionString} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"Bruger:          {Environment.UserName}");
        sb.AppendLine($"Agent installeret: {(IsAgentInstalled ? "ja" : "nej")}");
        sb.AppendLine($"Autostart:       {(GetAutostart() ? "til" : "fra")}");
        sb.AppendLine();
        if (status is not null)
        {
            sb.AppendLine("== Status ==");
            sb.AppendLine($"Maskine:   {status.Machine}");
            sb.AppendLine($"Server:    {status.Server}");
            sb.AppendLine($"Forbundet: {(status.Connected ? "ja" : "nej")}");
            sb.AppendLine($"Tilmeldt:  {(status.Enrolled ? "ja" : "nej")}");
            sb.AppendLine($"Version:   {status.Version}");
            sb.AppendLine($"Profil:    {status.Profile ?? "–"}");
            sb.AppendLine($"Fejl:      {status.Error ?? "–"}");
            sb.AppendLine($"Helbred:   {status.Health ?? "–"}");
            sb.AppendLine();
        }
        sb.AppendLine($"== Agentlog ({LogFile}) ==");
        sb.AppendLine(ReadLogTail(200));

        var dir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = Path.Combine(dir, MacDiagnose.FileName(DateTime.Now));
        try
        {
            await File.WriteAllTextAsync(path, MacDiagnose.Redact(sb.ToString()));
            RevealFile(path);
            return (path, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, e.Message);
        }
    }

    public static string AppVersion =>
        typeof(PlatformHostBase).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    protected static async Task<(int Code, string Output)> RunProcessAsync(string file, IEnumerable<string> args, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return (-1, $"Kunne ikke starte {file}");
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(2));
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch (InvalidOperationException) { }
                return (-1, "Tiden løb ud");
            }
            return (p.ExitCode, (await o) + (await e));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            return (-1, ex.Message);
        }
    }

    protected static string? TryMoveValidScreenshot(string tmpFile, string targetDir, string ext)
    {
        try
        {
            if (!File.Exists(tmpFile)) return null;
            var bytes = File.ReadAllBytes(tmpFile);
            if (HelpdeskText.ImageType(bytes) is null)
            {
                try { File.Delete(tmpFile); } catch { }
                return null;
            }
            var fileName = $"{Guid.NewGuid():N}.{ext}";
            Directory.CreateDirectory(targetDir);
            var dest = Path.Combine(targetDir, fileName);
            File.Move(tmpFile, dest, overwrite: true);
            return fileName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }
            return null;
        }
    }
}

public sealed class WindowsPlatformHost : PlatformHostBase
{
    private static string ProgramDataFleetdeck =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Fleetdeck");
    private static string UserWorkDir => Path.Combine(ProgramDataFleetdeck, "userwork");

    public static string AgentExePath
    {
        get
        {
            var pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Fleetdeck", "Fleetdeck.exe");
            if (File.Exists(pf)) return pf;
            var local = Path.Combine(AppContext.BaseDirectory, "Fleetdeck.exe");
            return File.Exists(local) ? local : pf;
        }
    }

    public override string PlatformKey => Platforms.Windows;
    public override string PlatformLabel => "Windows";
    public override string StatusFile => Path.Combine(UserWorkDir, "status.json");
    public override string HelpdeskFile => Path.Combine(UserWorkDir, "helpdesk.json");
    public override string UserCmdDir => Path.Combine(UserWorkDir, "cmd");
    public override string LogFile => Path.Combine(ProgramDataFleetdeck, "agent.log");

    public override bool IsAgentInstalled =>
        File.Exists(AgentExePath) || Directory.Exists(ProgramDataFleetdeck);

    public override bool IsAdmin => true;

    public override async Task<(bool Ok, string? Error)> SendAdminCommandAsync(TrayCommand cmd, string? prompt = null)
    {
        var exe = AgentExePath;
        if (!File.Exists(exe))
            return (false, $"Fleetdeck-agenten blev ikke fundet ({exe}).");

        var args = $"tray-cmd {TrayCommands.Encode(cmd)}";
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            using var p = Process.Start(psi);
            if (p is null) return (false, "Kunne ikke starte administratorhandlingen.");
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? (true, null) : (false, $"Handlingen returnerede kode {p.ExitCode}.");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            // 1223 = ERROR_CANCELLED (brugeren afviste UAC)
            return (false, e.NativeErrorCode == 1223 ? "UAC-anmodningen blev annulleret." : e.Message);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException)
        {
            return (false, e.Message);
        }
    }

    public override void OpenUrl(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    public override void RevealFile(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    public override void SetAutostart(bool enabled)
    {
        base.SetAutostart(enabled);
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            const string runKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
            const string trayKey = @"HKCU\Software\Fleetdeck";
            if (enabled)
            {
                _ = RunProcessAsync("reg.exe", ["add", runKey, "/v", "FleetdeckDesktop", "/t", "REG_SZ", "/d", $"\"{exe}\" --tray", "/f"]);
                _ = RunProcessAsync("reg.exe", ["add", trayKey, "/v", "Tray", "/t", "REG_DWORD", "/d", "1", "/f"]);
            }
            else
            {
                _ = RunProcessAsync("reg.exe", ["delete", runKey, "/v", "FleetdeckDesktop", "/f"]);
                _ = RunProcessAsync("reg.exe", ["add", trayKey, "/v", "Tray", "/t", "REG_DWORD", "/d", "0", "/f"]);
            }
        }
        catch { }
    }

    public override async Task<string?> CaptureScreenshotToUserCmdAsync()
    {
        Directory.CreateDirectory(UserCmdDir);
        var tmp = Path.Combine(UserCmdDir, $".shot-{Guid.NewGuid():N}.jpg.tmp");
        var ps = $$"""
            Add-Type -AssemblyName System.Windows.Forms,System.Drawing
            $vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
            $bmp = New-Object System.Drawing.Bitmap($vs.Width, $vs.Height)
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $g.CopyFromScreen($vs.Left, $vs.Top, 0, 0, $vs.Size)
            $g.Dispose()
            $scale = [Math]::Min(1.0, 1920.0 / [Math]::Max(1, $vs.Width))
            $w = [Math]::Max(1, [int]($vs.Width * $scale))
            $h = [Math]::Max(1, [int]($vs.Height * $scale))
            $small = New-Object System.Drawing.Bitmap($bmp, $w, $h)
            $bmp.Dispose()
            $enc = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.FormatID -eq [System.Drawing.Imaging.ImageFormat]::Jpeg.Guid } | Select-Object -First 1
            $ep = New-Object System.Drawing.Imaging.EncoderParameters(1)
            $ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter([System.Drawing.Imaging.Encoder]::Quality, 75L)
            $small.Save('{{tmp.Replace("'", "''")}}', $enc, $ep)
            $small.Dispose()
            """;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(ps));
        var (code, _) = await RunProcessAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-EncodedCommand", encoded], TimeSpan.FromSeconds(15));
        if (code != 0)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return null;
        }
        return TryMoveValidScreenshot(tmp, UserCmdDir, "jpg");
    }
}

public sealed class MacPlatformHost : PlatformHostBase
{
    public override string PlatformKey => Platforms.Mac;
    public override string PlatformLabel => "macOS";
    public override bool SupportsFullDiskAccess => true;
    public override bool SupportsUsbIpShare => false;
    public override bool SupportsUsbIpAttach => false;

    public override string StatusFile => MacPaths.StatusFile;
    public override string HelpdeskFile => MacPaths.HelpdeskFile;
    public override string UserCmdDir => MacPaths.UserCmdDir;
    public override string LogFile => MacPaths.Log;

    public override bool IsAgentInstalled => File.Exists(MacPaths.DaemonPlist);

    public override bool IsAdmin
    {
        get
        {
            var (code, outp) = RunProcessAsync("/usr/bin/id", ["-Gn"], TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            return code == 0 && outp.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains("admin");
        }
    }

    public override async Task<(bool Ok, string? Error)> SendAdminCommandAsync(TrayCommand cmd, string? prompt = null)
    {
        var script = MacInstall.AdminCommandScript(cmd);
        var (code, outp) = await RunProcessAsync("/usr/bin/osascript", MacInstall.Elevated(script, prompt), TimeSpan.FromMinutes(5));
        var exit = MacInstall.ScriptExitCode(code, outp);
        if (exit == 0) return (true, null);
        if (exit == -128) return (false, "Annulleret af brugeren.");
        return (false, MacInstall.CleanOsaOutput(outp));
    }

    public override void OpenUrl(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        _ = RunProcessAsync("/usr/bin/open", [url]);
    }

    public override void OpenSystemSettings(string target) =>
        _ = RunProcessAsync("/usr/bin/open", [target]);

    public override void RevealFile(string path) =>
        _ = RunProcessAsync("/usr/bin/open", ["-R", path]);

    public override void Notify(string text, string? subtitle = null)
    {
        if (!DesktopSettings.Current.Notifications) return;
        var script = $"display notification {MacInstall.AppleScript(text)} with title \"Fleetdeck\"" +
                     (subtitle is { Length: > 0 } ? $" subtitle {MacInstall.AppleScript(subtitle)}" : "");
        _ = RunProcessAsync("/usr/bin/osascript", ["-e", script]);
    }

    public override void SetAutostart(bool enabled)
    {
        base.SetAutostart(enabled);
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var plistPath = Path.Combine(home, "Library", "LaunchAgents", $"{MacPaths.MenuBarLabel}.desktop.plist");
            if (!enabled)
            {
                if (File.Exists(plistPath)) File.Delete(plistPath);
                return;
            }
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var xml = $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0"><dict>
                  <key>Label</key><string>{MacPaths.MenuBarLabel}.desktop</string>
                  <key>ProgramArguments</key><array><string>{SecurityElement.Escape(exe)}</string><string>--tray</string></array>
                  <key>RunAtLoad</key><true/>
                  <key>KeepAlive</key><dict><key>SuccessfulExit</key><false/></dict>
                  <key>LimitLoadToSessionType</key><string>Aqua</string>
                  <key>ProcessType</key><string>Interactive</string>
                </dict></plist>
                """;
            AtomicFile.WriteAllText(plistPath, xml);
        }
        catch { }
    }

    public override async Task<string?> CaptureScreenshotToUserCmdAsync()
    {
        Directory.CreateDirectory(UserCmdDir);
        var tmp = Path.Combine(UserCmdDir, $".shot-{Guid.NewGuid():N}.jpg.tmp");
        var (code, _) = await RunProcessAsync("/usr/sbin/screencapture", ["-x", "-t", "jpg", tmp], TimeSpan.FromSeconds(15));
        if (code != 0)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return null;
        }
        return TryMoveValidScreenshot(tmp, UserCmdDir, "jpg");
    }

    public override void SetMacDockVisibility(bool visible) =>
        MacObjC.EnsurePolicy(visible ? MacDock.Regular : MacDock.Accessory);

    public override void ActivateApp() => MacObjC.Activate();

    public override async Task<(string? Path, string? Error)> ExportDiagnoseAsync(TrayStatus? status)
    {
        var uid = int.TryParse((await RunProcessAsync("/usr/bin/id", ["-u"], TimeSpan.FromSeconds(10))).Output.Trim(), out var u) ? u : -1;
        var menu = RunProcessAsync("/bin/launchctl", MacDiagnose.MenuArgs(uid), TimeSpan.FromSeconds(15));
        var agent = RunProcessAsync("/bin/launchctl", MacDiagnose.AgentArgs, TimeSpan.FromSeconds(15));
        string? log = null, logErr = null;
        try { log = File.Exists(LogFile) ? ReadLogTail(MacDiagnose.LogLines) : null; logErr = log is null ? "findes ikke" : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { logErr = e.Message; }
        var text = MacDiagnose.Build(new MacDiagnose.Input
        {
            At = DateTime.UtcNow,
            AppVersion = AppVersion,
            Os = Environment.OSVersion.VersionString,
            Arch = RuntimeInformation.OSArchitecture.ToString(),
            User = Environment.UserName,
            Uid = uid,
            AgentInstalled = IsAgentInstalled,
            LoginItem = File.Exists(MacPaths.MenuBarPlist),
            NativeMenu = MacMenuStamp.IsCurrent(MacPaths.NativeMenu),
            NativeMenuProcess = Process.GetProcessesByName("FleetdeckMenu").Length > 0,
            AutostartAtLogin = GetAutostart(),
            Status = status,
            MenuLaunchctl = await menu,
            AgentLaunchctl = await agent,
            AgentLog = log,
            AgentLogError = logErr,
        });
        var dir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = Path.Combine(dir, MacDiagnose.FileName(DateTime.Now));
        try
        {
            await File.WriteAllTextAsync(path, text);
            RevealFile(path);
            return (path, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, e.Message);
        }
    }

    private static class MacObjC
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Msg(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern long MsgLong(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool MsgSetLong(IntPtr receiver, IntPtr selector, long value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void MsgBool(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool value);

        private static IntPtr App()
        {
            var cls = objc_getClass("NSApplication");
            return cls == IntPtr.Zero ? IntPtr.Zero : Msg(cls, sel_registerName("sharedApplication"));
        }

        public static void EnsurePolicy(long policy)
        {
            if (!OperatingSystem.IsMacOS()) return;
            try
            {
                var app = App();
                if (app != IntPtr.Zero && MsgLong(app, sel_registerName("activationPolicy")) != policy)
                    MsgSetLong(app, sel_registerName("setActivationPolicy:"), policy);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException) { }
        }

        public static void Activate()
        {
            if (!OperatingSystem.IsMacOS()) return;
            try
            {
                var app = App();
                if (app != IntPtr.Zero) MsgBool(app, sel_registerName("activateIgnoringOtherApps:"), true);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException) { }
        }
    }
}

public sealed class LinuxPlatformHost : PlatformHostBase
{
    public override string PlatformKey => Platforms.Linux;
    public override string PlatformLabel => "Linux";
    public override bool SupportsUsbIpShare => true;
    public override bool SupportsUsbIpAttach => true;

    public override string StatusFile => LinuxApp.StatusFile;
    public override string HelpdeskFile => LinuxApp.HelpdeskFile;
    public override string UserCmdDir => LinuxApp.UserCmdDir;
    public override string LogFile => LinuxApp.Log;

    public override bool IsAgentInstalled =>
        File.Exists(LinuxApp.AgentExe) || File.Exists("/etc/systemd/system/fleetdeck-agent.service");

    public override async Task<(bool Ok, string? Error)> SendAdminCommandAsync(TrayCommand cmd, string? prompt = null)
    {
        var exe = File.Exists(LinuxApp.AgentExe) ? LinuxApp.AgentExe : "/opt/fleetdeck/fleetdeck-agent";
        var (code, outp) = await RunProcessAsync("pkexec", [exe, "tray-cmd", TrayCommands.Encode(cmd)], TimeSpan.FromMinutes(3));
        if (code == 0) return (true, null);
        if (code is 126 or 127) return (false, "Godkendelse blev annulleret (pkexec).");
        var msg = outp.Trim();
        return (false, msg.Length > 0 ? msg : $"pkexec afsluttede med kode {code}.");
    }

    public override void OpenUrl(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        _ = RunProcessAsync("xdg-open", [url]);
    }

    public override void RevealFile(string path)
    {
        var dir = Path.GetDirectoryName(path) ?? "/";
        _ = RunProcessAsync("xdg-open", [dir]);
    }

    public override void Notify(string text, string? subtitle = null)
    {
        if (!DesktopSettings.Current.Notifications) return;
        var title = string.IsNullOrWhiteSpace(subtitle) ? "Fleetdeck" : $"Fleetdeck – {subtitle}";
        _ = RunProcessAsync("notify-send", ["-a", "Fleetdeck", title, text]);
    }

    public override void SetAutostart(bool enabled)
    {
        base.SetAutostart(enabled);
        try
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var cfg = !string.IsNullOrEmpty(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            var desktopFile = Path.Combine(cfg, "autostart", "fleetdeck-desktop.desktop");
            if (enabled)
            {
                var exe = Environment.ProcessPath ?? LinuxApp.DesktopExe;
                var content = $"""
                    [Desktop Entry]
                    Type=Application
                    Name=Fleetdeck
                    Comment=Fleetdeck-status og USB-kontrol i proceslinjen
                    Exec="{exe}" --tray
                    Icon=fleetdeck
                    Terminal=false
                    Hidden=false
                    X-GNOME-Autostart-enabled=true
                    """;
                AtomicFile.WriteAllText(desktopFile, content);
            }
            else if (File.Exists(LinuxApp.AutostartEntry))
            {
                // System-wide autostart findes: overskriv med Hidden=true i brugerens autostart-mappe
                var content = """
                    [Desktop Entry]
                    Type=Application
                    Name=Fleetdeck
                    Hidden=true
                    X-GNOME-Autostart-enabled=false
                    """;
                AtomicFile.WriteAllText(desktopFile, content);
            }
            else if (File.Exists(desktopFile))
            {
                File.Delete(desktopFile);
            }
        }
        catch { }
    }

    public override async Task<string?> CaptureScreenshotToUserCmdAsync()
    {
        Directory.CreateDirectory(UserCmdDir);
        var tmp = Path.Combine(UserCmdDir, $".shot-{Guid.NewGuid():N}.png.tmp");
        (string Tool, string[] Args)[] candidates =
        [
            ("grim", [tmp]),
            ("gnome-screenshot", ["-f", tmp]),
            ("scrot", [tmp]),
            ("import", ["-window", "root", tmp]),
        ];

        foreach (var (tool, args) in candidates)
        {
            var (code, _) = await RunProcessAsync(tool, args, TimeSpan.FromSeconds(15));
            if (code == 0 && File.Exists(tmp))
            {
                var saved = TryMoveValidScreenshot(tmp, UserCmdDir, "png");
                if (saved is not null) return saved;
            }
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
        return null;
    }
}
