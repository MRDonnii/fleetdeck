using System.Diagnostics;
using System.Text.Json;
using Fleetdeck.Shared;

namespace Fleetdeck.Agent.Unix;

/// <summary>
/// Linux: "Hold vågen på strøm". Læser AC-strøm fra /sys/class/power_supply/*/online (stationær uden batteri = på strøm)
/// og holder en child-proces <c>systemd-inhibit --what=sleep:idle</c>, mens indstillingen er slået til og maskinen er på strøm.
/// </summary>
public static class KeepAwakeLinux
{
    public const string StateFile = AgentConfig.Dir + "/keepawake.json";
    private const string PowerSupplyDir = "/sys/class/power_supply";

    private static readonly Lock L = new(), T = new();
    private static MacKeepAwake.Local _local = new();
    private static KeepAwakeState _state = new();
    private static Process? _proc;
    private static bool _started;
    private static DateTime? _sentAt;
    private static Action? _changed;

    private static bool Active => OperatingSystem.IsLinux() && !Mac.Is && !Unraid.Is;

    /// <summary>Tilstanden lige nu (null på andet end almindelig Linux).</summary>
    public static KeepAwakeState? Status()
    {
        if (!Active) return null;
        lock (L) return Copy(_state);
    }

    public static void Start(Action changed, CancellationToken stop)
    {
        if (!Active || _started) return;
        _started = true;
        _changed = changed;
        lock (L) _local = Load();
        Tick();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Dispose();
        _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try { await Task.Delay(MacKeepAwake.Poll, stop); }
                catch (OperationCanceledException) { break; }
                try { Tick(); }
                catch (Exception e) { Log.Warn($"Hold vågen: {e.Message}"); }
            }
            Dispose();
        }, CancellationToken.None);
    }

    public static void Set(bool on)
    {
        if (!Active) return;
        lock (L)
        {
            _local = new MacKeepAwake.Local { On = on, At = DateTime.UtcNow, Source = "linux", Pending = true };
            Save(_local);
        }
        Log.Info($"Hold vågen på strøm slået {(on ? "til" : "fra")} på Linux");
        Tick();
    }

    public static KeepAwakeChange? Outgoing()
    {
        if (!Active) return null;
        lock (L)
        {
            var c = MacKeepAwake.Outgoing(_local, DateTime.UtcNow);
            _sentAt = c?.At;
            return c;
        }
    }

    public static void FromServer(KeepAwakeSetting? s)
    {
        if (!Active) return;
        bool changed;
        lock (L)
        {
            var merged = MacKeepAwake.Merge(_local, s, _sentAt);
            changed = merged.On != _local.On || merged.Pending != _local.Pending || merged.At != _local.At || merged.Source != _local.Source;
            if (changed)
            {
                if (merged.On != _local.On) Log.Info($"Hold vågen på strøm slået {(merged.On ? "til" : "fra")} fra Fleetdeck");
                _local = merged;
                Save(_local);
            }
        }
        if (changed) Tick();
    }

    public static void Tick()
    {
        if (!Active) return;
        KeepAwakeState? notify = null;
        lock (T)
        {
            var ac = ReadIsAc();
            bool setting;
            DateTime? changedAt;
            string? changedFrom;
            lock (L)
            {
                setting = _local.On;
                changedAt = _local.At;
                changedFrom = _local.Source;
            }

            var want = setting && ac;
            string state;
            string? error = null;

            if (want)
            {
                if (EnsureInhibitor(out var err))
                    state = MacKeepAwake.States.Held;
                else
                {
                    state = MacKeepAwake.States.Error;
                    error = err;
                }
            }
            else
            {
                StopInhibitor();
                state = setting ? MacKeepAwake.States.Battery : MacKeepAwake.States.Off;
            }

            var next = new KeepAwakeState
            {
                Setting = setting,
                OnAc = ac,
                State = state,
                Error = error,
                ChangedAt = changedAt,
                ChangedFrom = changedFrom,
            };

            lock (L)
            {
                if (!Same(next, _state))
                {
                    _state = next;
                    notify = Copy(next);
                }
            }
        }

        if (notify is not null)
        {
            MacTray.KeepAwake(notify);
            _changed?.Invoke();
        }
    }

    public static void Dispose()
    {
        lock (T) StopInhibitor();
    }

    private static bool EnsureInhibitor(out string? error)
    {
        if (_proc is { HasExited: false }) { error = null; return true; }
        StopInhibitor();

        if (!Shell.Has("systemd-inhibit"))
        {
            error = "systemd-inhibit findes ikke på dette system";
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo("systemd-inhibit")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("--what=sleep:idle");
            psi.ArgumentList.Add("--who=Fleetdeck");
            psi.ArgumentList.Add("--why=Holdes vågen på strøm af Fleetdeck");
            psi.ArgumentList.Add("sleep");
            psi.ArgumentList.Add("infinity");

            _proc = Process.Start(psi);
            if (_proc is null || _proc.HasExited)
            {
                StopInhibitor();
                error = "systemd-inhibit kunne ikke startes";
                return false;
            }
            try { _proc.StandardInput.Close(); } catch (IOException) { }
            Log.Info("Strøm: holdes vågen (systemd-inhibit)");
            error = null;
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            StopInhibitor();
            error = $"systemd-inhibit fejlede: {e.Message}";
            return false;
        }
    }

    private static void StopInhibitor()
    {
        if (_proc is null) return;
        try
        {
            if (!_proc.HasExited)
            {
                _proc.Kill(entireProcessTree: true);
                _proc.WaitForExit(2000);
                Log.Info("Hold vågen: systemd-inhibit stoppet");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally
        {
            _proc.Dispose();
            _proc = null;
        }
    }

    private static bool ReadIsAc()
    {
        if (!Directory.Exists(PowerSupplyDir)) return true;
        var hasBattery = false;
        var anyOnlineFile = false;
        var anyOnline = false;
        var batteryChargingOrFull = false;

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(PowerSupplyDir))
            {
                var type = ReadTrimmed(Path.Combine(dir, "type"));
                var scope = ReadTrimmed(Path.Combine(dir, "scope"));

                if (string.Equals(type, "Battery", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(scope, "Device", StringComparison.OrdinalIgnoreCase))
                {
                    hasBattery = true;
                    var st = ReadTrimmed(Path.Combine(dir, "status"));
                    if (string.Equals(st, "Charging", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(st, "Full", StringComparison.OrdinalIgnoreCase))
                        batteryChargingOrFull = true;
                    continue;
                }

                var online = ReadTrimmed(Path.Combine(dir, "online"));
                if (online.Length > 0)
                {
                    anyOnlineFile = true;
                    if (online == "1") anyOnline = true;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }

        if (!hasBattery) return true;   // stationær pc uden batteri
        if (anyOnlineFile) return anyOnline;
        return batteryChargingOrFull;
    }

    private static string ReadTrimmed(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static MacKeepAwake.Local Load()
    {
        try
        {
            return File.Exists(StateFile)
                ? JsonSerializer.Deserialize<MacKeepAwake.Local>(File.ReadAllText(StateFile), Api.Json) ?? new()
                : new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warn($"Hold vågen: indstillingen kunne ikke læses ({e.Message}) – regnes som fra");
            return new();
        }
    }

    private static void Save(MacKeepAwake.Local l)
    {
        try
        {
            Directory.CreateDirectory(AgentConfig.Dir);
            File.SetUnixFileMode(AgentConfig.Dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            AtomicFile.WriteAllText(StateFile, JsonSerializer.Serialize(l, Api.Json));
            File.SetUnixFileMode(StateFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Hold vågen: indstillingen kunne ikke gemmes: {e.Message}");
        }
    }

    private static bool Same(KeepAwakeState a, KeepAwakeState b) =>
        a.Setting == b.Setting && a.OnAc == b.OnAc && a.State == b.State && a.Error == b.Error && a.ChangedAt == b.ChangedAt && a.ChangedFrom == b.ChangedFrom;

    private static KeepAwakeState Copy(KeepAwakeState s) =>
        new() { Setting = s.Setting, OnAc = s.OnAc, State = s.State, Error = s.Error, ChangedAt = s.ChangedAt, ChangedFrom = s.ChangedFrom };
}
