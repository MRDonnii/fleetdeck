using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;
using System.Text;
using Fleetdeck.Shared;

namespace Fleetdeck.Agent.Windows;

/// <summary>USB/IP pass-through på Windows via <c>usbipd-win</c> (deling af lokale USB-enheder fra Windows).</summary>
public static class UsbIpWin
{
    private const string MissingToolNote = "Installér usbipd-win (winget install dorssel.usbipd-win) for USB/IP-deling fra Windows.";

    /// <summary>Finder <c>usbipd.exe</c> i standardstier eller i PATH (null hvis ikke installeret).</summary>
    public static string? FindUsbipd()
    {
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetEnvironmentVariable("ProgramW6432"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var candidate = Path.Combine(root, "usbipd-win", "usbipd.exe");
            if (File.Exists(candidate)) return candidate;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), "usbipd.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
        }

        return null;
    }

    /// <summary>Indsamler aktuel USB/IP-tilstand og lokale/delte USB-enheder fra <c>usbipd list</c>.</summary>
    public static UsbIpState Collect()
    {
        var exe = FindUsbipd();
        if (exe is null)
        {
            return new UsbIpState
            {
                Available = false,
                Tool = "none",
                CanShare = false,
                CanAttach = false,
                Note = MissingToolNote,
            };
        }

        var (exitCode, stdout, stderr) = RunProcess(exe, ["list"], TimeSpan.FromSeconds(10));
        var devices = UsbIpParsers.ParseWindowsUsbipd(stdout);
        var daemonRunning = CheckServiceRunning() ?? (exitCode == 0);

        string? note = null;
        if (!daemonRunning)
            note = "usbipd-tjenesten kører ikke.";
        else if (exitCode != 0)
            note = FirstLine(stderr, stdout) ?? $"usbipd list returnerede kode {exitCode}.";

        return new UsbIpState
        {
            Available = true,
            Tool = "usbipd",
            CanShare = true,
            CanAttach = false,
            DaemonRunning = daemonRunning,
            Note = note,
            Devices = devices,
        };
    }

    /// <summary>Udfører en USB/IP-handling (<c>bind</c>, <c>unbind</c>, <c>list</c>, <c>attach</c>, <c>detach</c>).</summary>
    public static async Task<(bool Ok, string Output)> RunAction(string action, string? busId, CancellationToken ct)
    {
        var act = (action ?? "").Trim().ToLowerInvariant();

        switch (act)
        {
            case UsbIpActions.List:
            {
                var state = await Task.Run(Collect, ct);
                if (!state.Available) return (false, state.Note ?? MissingToolNote);
                if (state.Devices.Count == 0) return (true, "Ingen USB-enheder fundet.");
                var lines = state.Devices.Select(d =>
                {
                    var flags = new List<string> { d.State };
                    if (d.Host is { Length: > 0 } h) flags.Add($"vært {h}");
                    if (d.IsBlocked) flags.Add($"blokeret: {d.BlockReason ?? "sikkerhedsregel"}");
                    return $"{d.BusId}  {d.VidPid}  {d.Description}  [{string.Join(", ", flags)}]";
                });
                return (true, string.Join('\n', lines));
            }

            case UsbIpActions.Attach or UsbIpActions.Detach:
                return (false, "Windows-agenten kan dele lokale USB-enheder som vært via usbipd-win, men tilkobling som klient (usbip-win2) er endnu ikke understøttet.");

            case UsbIpActions.Bind or UsbIpActions.Unbind:
            {
                if (!UsbIpPolicy.IsValidBusId(busId))
                    return (false, $"Ugyldigt bus-id: '{busId ?? ""}'.");

                var exe = FindUsbipd();
                if (exe is null)
                    return (false, MissingToolNote);

                if (act == UsbIpActions.Bind)
                {
                    var state = await Task.Run(Collect, ct);
                    var dev = state.Devices.FirstOrDefault(d => string.Equals(d.BusId, busId, StringComparison.OrdinalIgnoreCase));
                    if (dev is null)
                        return (false, $"USB-enhed med bus-id '{busId}' blev ikke fundet.");

                    var (blocked, reason) = UsbIpPolicy.CheckShareSafety(dev.VidPid, dev.Description);
                    if (blocked || dev.IsBlocked)
                        return (false, reason ?? dev.BlockReason ?? "Enheden må ikke deles over USB/IP.");
                }

                var (code, stdout, stderr) = await RunProcessAsync(exe, [act, "--busid", busId!], TimeSpan.FromSeconds(30), ct);
                var combined = string.Join('\n', new[] { stdout.Trim(), stderr.Trim() }.Where(s => s.Length > 0));
                if (combined.Length == 0)
                {
                    combined = code == 0
                        ? (act == UsbIpActions.Bind ? $"Enheden {busId} er nu delt via USB/IP." : $"Deling af enheden {busId} er nu stoppet.")
                        : $"usbipd {act} fejlede (kode {code}).";
                }
                return (code == 0, combined);
            }

            default:
                return (false, $"Ukendt USB/IP-handling: '{action}'.");
        }
    }

    /// <summary>Bygger samlet USB-enhedsliste og USB/IP-oversigt til <see cref="TrayStatus"/>.</summary>
    public static (List<TrayUsbDevice> Devices, TrayUsbIpSummary Summary) BuildTrayUsbList(UsbIpState? usbIp, IReadOnlyList<IosDeviceInfo>? ipads)
    {
        var list = new List<TrayUsbDevice>();

        if (ipads is not null)
        {
            foreach (var pad in ipads)
            {
                var name = !string.IsNullOrWhiteSpace(pad.Name) ? pad.Name!
                    : !string.IsNullOrWhiteSpace(pad.DeviceType) ? pad.DeviceType!
                    : "iPad";
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(pad.Firmware)) parts.Add($"iPadOS {pad.Firmware}");
                if (pad.Battery is int bat) parts.Add($"{bat}%");
                if (pad.Supervised == true) parts.Add("Overvåget");
                if (pad.Paired == false) parts.Add("Ikke parret");
                var detail = parts.Count > 0 ? string.Join(" · ", parts) : pad.Udid;

                list.Add(new TrayUsbDevice
                {
                    Kind = "ipad",
                    Name = name,
                    Detail = detail,
                    State = pad.Paired == false ? "unpaired" : "local",
                    CanShare = false,
                    Shared = false,
                });
            }
        }

        if (usbIp is not null)
        {
            foreach (var d in usbIp.Devices)
            {
                if (d.IsHub && d.IsBlocked) continue;
                var espChip = LinuxEspUdev.DescribeChip(d.VidPid);
                list.Add(new TrayUsbDevice
                {
                    Kind = espChip is not null ? "esp" : "usbip",
                    Name = string.IsNullOrWhiteSpace(d.Description) ? d.VidPid : d.Description,
                    Detail = espChip ?? (d.IsBlocked ? d.BlockReason : d.VidPid),
                    State = d.State,
                    BusId = d.BusId,
                    VidPid = d.VidPid,
                    CanShare = usbIp.CanShare && !d.IsBlocked,
                    Shared = d.State is "shared" or "attached",
                    Host = d.Host,
                    Port = d.Port,
                });
            }
        }

        var summary = new TrayUsbIpSummary
        {
            Available = usbIp?.Available ?? false,
            Tool = usbIp?.Tool ?? "none",
            CanShare = usbIp?.CanShare ?? false,
            CanAttach = usbIp?.CanAttach ?? false,
            SharedCount = usbIp?.Devices.Count(d => d.State == "shared") ?? 0,
            AttachedCount = usbIp?.Devices.Count(d => d.State == "attached") ?? 0,
            Note = usbIp?.Note,
        };

        return (list, summary);
    }

    private static bool? CheckServiceRunning()
    {
        try
        {
            using var sc = new ServiceController("usbipd");
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private static ProcessStartInfo CreateStartInfo(string exe, string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private static (int ExitCode, string Stdout, string Stderr) RunProcess(string exe, string[] args, TimeSpan timeout)
    {
        try
        {
            using var p = Process.Start(CreateStartInfo(exe, args));
            if (p is null) return (-1, "", "Kunne ikke starte usbipd.");
            var errTask = p.StandardError.ReadToEndAsync();
            var stdout = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return (-1, stdout, "usbipd svarede ikke inden for tidsfristen.");
            }
            var stderr = errTask.GetAwaiter().GetResult();
            return (p.ExitCode, stdout, stderr);
        }
        catch (Exception e) when (e is Win32Exception or IOException)
        {
            return (-1, "", e.Message);
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessAsync(string exe, string[] args, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var p = Process.Start(CreateStartInfo(exe, args));
            if (p is null) return (-1, "", "Kunne ikke starte usbipd.");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try
            {
                var outTask = p.StandardOutput.ReadToEndAsync(cts.Token);
                var errTask = p.StandardError.ReadToEndAsync(cts.Token);
                await p.WaitForExitAsync(cts.Token);
                return (p.ExitCode, await outTask, await errTask);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return (-1, "", "usbipd svarede ikke inden for tidsfristen.");
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                throw;
            }
        }
        catch (Exception e) when (e is Win32Exception or IOException)
        {
            return (-1, "", e.Message);
        }
    }

    private static string? FirstLine(params string?[] texts)
    {
        foreach (var t in texts)
        {
            if (string.IsNullOrWhiteSpace(t)) continue;
            var line = t.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (!string.IsNullOrEmpty(line)) return line;
        }
        return null;
    }
}
