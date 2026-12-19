using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Fleetdeck.Server.Services;

public sealed record TailscaleStatus(
    bool Enabled,
    bool Available,
    string Hostname,
    string State,
    bool LoggedIn,
    string LoginUrl,
    string DnsName,
    string Tailnet,
    string Url,
    bool? HttpsOk,
    string HttpsHint,
    string HttpsUrl,
    bool Served,
    string Message,
    bool RequestViaTailscale = false,
    string RequestTailscaleUser = "");

/// <summary>Indbygget userspace-Tailscale til sikker HTTPS-fjernadgang uden port-åbning (samme model som EV Ledger).</summary>
public sealed class TailscaleAccess(
    IServiceScopeFactory scopes,
    Paths paths,
    ILogger<TailscaleAccess> log) : BackgroundService
{
    public const string EnabledKey = "tailscale_enabled";
    public const string HostnameKey = "tailscale_hostname";
    public const string PublicUrlKey = "tailscale_public_url";
    public const string DefaultHostname = "fleetdeck";

    private const string HttpsHint =
        "Slå \"HTTPS Certificates\" til i Tailscale: åbn login.tailscale.com → DNS → HTTPS Certificates → Enable. Så får adressen et gyldigt certifikat.";
    private const string HttpsLinkHint =
        "HTTPS mangler at blive slået til på dit Tailscale-netværk. Brug linket herunder til at slå det til med ét klik.";
    private const string ApprovalHint =
        "Enheden venter på at blive godkendt i Tailscale (login.tailscale.com → Machines).";
    private const string MissingHint =
        "Tailscale er ikke med i denne Fleetdeck-installation. Opdatér til det nyeste Docker-billede (eller installér tailscale/tailscaled i PATH).";

    private static readonly Regex HostCleanRx = new(@"[^a-z0-9-]+", RegexOptions.Compiled);
    private static readonly Regex UrlRx = new(@"https://[^\s""'<>]+", RegexOptions.Compiled);

    private readonly SemaphoreSlim opLock = new(1, 1);
    private readonly SemaphoreSlim refreshLock = new(1, 1);

    private Process? daemon;
    private Process? upProc;
    private Process? consentProc;
    private DateTimeOffset nextDaemonStart = DateTimeOffset.MinValue;
    private DateTimeOffset nextConsent = DateTimeOffset.MinValue;
    private int restarts;

    private volatile bool cachedEnabled;
    private volatile string cachedHostname = DefaultHostname;
    private volatile string state = "off";
    private volatile string authUrl = "";
    private volatile string dnsName = "";
    private volatile string tailnet = "";
    private bool? httpsOk;
    private volatile string httpsUrl = "";
    private volatile bool served;
    private volatile string errorMsg = "";

    private string Dir => Path.Combine(paths.Data, "tailscale");
    private string StateFile => Path.Combine(Dir, "tailscaled.state");
    private string SocketPath => Path.Combine(Dir, "tailscaled.sock");
    private static int AppPort => int.TryParse(Environment.GetEnvironmentVariable("PORT"), out var p) && p is > 0 and < 65536 ? p : 8585;

    public static string NormalizeHostname(string? raw)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        s = HostCleanRx.Replace(s, "-").Trim('-');
        if (s.Length > 63) s = s[..63].Trim('-');
        return string.IsNullOrEmpty(s) ? DefaultHostname : s;
    }

    public static string? FindBinary(string name)
    {
        var envDir = Environment.GetEnvironmentVariable("FLEETDECK_TAILSCALE_BIN_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            var p = Path.Combine(envDir, name);
            if (File.Exists(p)) return p;
        }
        foreach (var dir in new[] { "/usr/local/bin", "/usr/bin", "/bin" })
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static bool Available => FindBinary("tailscaled") is not null && FindBinary("tailscale") is not null;

    public bool Active => cachedEnabled && (DaemonAlive() || served || state == "running");

    public static (bool ViaTailscale, string User) InspectRequest(HttpContext ctx, bool active)
    {
        if (!active) return (false, "");
        var ip = ctx.Connection.RemoteIpAddress;
        if (ip is null) return (false, "");
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (!IPAddress.IsLoopback(ip)) return (false, "");
        var tsLogin = ctx.Request.Headers["Tailscale-User-Login"].ToString().Trim();
        var tsName = ctx.Request.Headers["Tailscale-User-Name"].ToString().Trim();
        if (tsLogin.Length > 0 || tsName.Length > 0)
            return (true, (tsLogin.Length > 0 ? tsLogin : tsName)[..Math.Min(254, (tsLogin.Length > 0 ? tsLogin : tsName).Length)]);
        if (ctx.Request.Headers.ContainsKey("X-Forwarded-Proto") || ctx.Request.Headers.ContainsKey("X-Forwarded-Host"))
            return (true, "");
        return (false, "");
    }

    public TailscaleStatus Status(HttpContext? ctx = null)
    {
        var avail = Available;
        var st = !avail ? "missing" : (cachedEnabled ? state : "off");
        var (viaTs, tsUser) = ctx is not null ? InspectRequest(ctx, Active) : (false, "");
        var url = st == "running" && httpsOk == true && dnsName.Length > 0 ? $"https://{dnsName}" : "";
        var hint = st == "running" && httpsOk == false ? (httpsUrl.Length > 0 ? HttpsLinkHint : HttpsHint) : "";
        return new TailscaleStatus(
            Enabled: cachedEnabled,
            Available: avail,
            Hostname: cachedHostname,
            State: st,
            LoggedIn: st == "running",
            LoginUrl: st == "needs_login" ? authUrl : "",
            DnsName: st == "running" ? dnsName : "",
            Tailnet: st == "running" ? tailnet : "",
            Url: url,
            HttpsOk: httpsOk,
            HttpsHint: hint,
            HttpsUrl: st == "running" && httpsOk == false ? httpsUrl : "",
            Served: served,
            Message: StatusMessage(st),
            RequestViaTailscale: viaTs,
            RequestTailscaleUser: tsUser);
    }

    private string StatusMessage(string st) => st switch
    {
        "off" => "Indbygget Tailscale HTTPS er slået fra.",
        "starting" => "Starter Tailscale …",
        "needs_login" => "Log på Tailscale for at give Fleetdeck en sikker HTTPS-adresse.",
        "needs_approval" => ApprovalHint,
        "running" => httpsOk == true
            ? "Klar. Åbn HTTPS-adressen på en enhed med Tailscale tændt – så virker 2FA og push-notifikationer."
            : "Logget på, men adressen mangler et HTTPS-certifikat.",
        "missing" => MissingHint,
        _ => string.IsNullOrEmpty(errorMsg) ? "Tailscale svarer ikke lige nu." : errorMsg,
    };

    public async Task<TailscaleStatus> Enable(string? hostname, CancellationToken ct = default)
    {
        if (!Available)
        {
            state = "missing";
            return Status();
        }
        await opLock.WaitAsync(ct);
        try
        {
            var old = cachedHostname;
            var h = string.IsNullOrWhiteSpace(hostname) ? old : NormalizeHostname(hostname);
            await SaveSettings(enabled: true, hostname: h);
            cachedEnabled = true;
            cachedHostname = h;
            if (h != old && DaemonAlive() && state == "running")
                await RunCliAsync(["set", $"--hostname={h}"], TimeSpan.FromSeconds(15), ct);
            if (h != old) StopProc(ref upProc);
            state = "starting";
        }
        finally { opLock.Release(); }
        await RefreshAsync(ct);
        return Status();
    }

    public async Task<TailscaleStatus> Disable(bool remember = true, CancellationToken ct = default)
    {
        await opLock.WaitAsync(ct);
        try
        {
            if (remember)
            {
                await SaveSettings(enabled: false, hostname: cachedHostname, publicUrl: "");
                cachedEnabled = false;
            }
            await refreshLock.WaitAsync(ct);
            try
            {
                if (DaemonAlive() && served)
                    await RunCliAsync(["serve", "reset"], TimeSpan.FromSeconds(10), CancellationToken.None);
                StopProc(ref upProc);
                StopProc(ref consentProc);
                StopProc(ref daemon);
                ResetRuntime("off");
            }
            finally { refreshLock.Release(); }
        }
        finally { opLock.Release(); }
        return Status();
    }

    public async Task<TailscaleStatus> Logout(CancellationToken ct = default)
    {
        await opLock.WaitAsync(ct);
        try
        {
            await refreshLock.WaitAsync(ct);
            try
            {
                if (DaemonAlive())
                {
                    if (served) await RunCliAsync(["serve", "reset"], TimeSpan.FromSeconds(10), CancellationToken.None);
                    await RunCliAsync(["logout"], TimeSpan.FromSeconds(15), CancellationToken.None);
                }
                StopProc(ref upProc);
                StopProc(ref consentProc);
                StopProc(ref daemon);
                await SaveSettings(enabled: false, hostname: cachedHostname, publicUrl: "");
                cachedEnabled = false;
                try { if (Directory.Exists(Dir)) Directory.Delete(Dir, recursive: true); } catch { }
                ResetRuntime("off");
            }
            finally { refreshLock.Release(); }
        }
        finally { opLock.Release(); }
        return Status();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await LoadSettingsAsync();
        if (cachedEnabled && Available) state = "starting";
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (cachedEnabled && Available)
                    await RefreshAsync(stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                state = "error";
                errorMsg = "Tailscale svarer ikke lige nu.";
                log.LogWarning("Tailscale-overvågning fejlede: {Type}", ex.GetType().Name);
            }
            var delay = state == "running" && served ? TimeSpan.FromSeconds(20) : TimeSpan.FromSeconds(4);
            try { await Task.Delay(delay, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await Disable(remember: false, CancellationToken.None);
    }

    internal async Task RefreshAsync(CancellationToken ct)
    {
        await refreshLock.WaitAsync(ct);
        try
        {
            if (!cachedEnabled || !Available) return;
            if (!DaemonAlive())
            {
                if (daemon is not null) { daemon.Dispose(); daemon = null; served = false; }
                StartDaemon();
                if (!DaemonAlive()) return;
            }
            var (rc, output) = await RunCliAsync(["status", "--json"], TimeSpan.FromSeconds(10), ct);
            if (rc != 0 && !output.TrimStart().StartsWith('{'))
            {
                if (state != "needs_login" && restarts <= 3) state = "starting";
                return;
            }
            try
            {
                using var doc = JsonDocument.Parse(output);
                await ApplyStatusAsync(doc.RootElement, ct);
            }
            catch (JsonException) { state = "starting"; }
        }
        finally { refreshLock.Release(); }
    }

    internal async Task ApplyStatusAsync(JsonElement root, CancellationToken ct)
    {
        var backend = root.TryGetProperty("BackendState", out var bs) ? bs.GetString() ?? "" : "";
        if (root.TryGetProperty("AuthURL", out var au) && au.GetString() is { Length: > 0 } aUrl)
            authUrl = aUrl;

        if (backend == "Running")
        {
            StopProc(ref upProc);
            restarts = 0;
            authUrl = "";
            dnsName = root.TryGetProperty("Self", out var self) && self.TryGetProperty("DNSName", out var dn)
                ? (dn.GetString() ?? "").TrimEnd('.')
                : "";
            tailnet = root.TryGetProperty("CurrentTailnet", out var tn)
                ? (tn.TryGetProperty("Name", out var n) ? n.GetString() : null)
                  ?? (tn.TryGetProperty("MagicDNSSuffix", out var s) ? s.GetString() : null) ?? ""
                : "";
            httpsOk = root.TryGetProperty("CertDomains", out var cd) && cd.ValueKind == JsonValueKind.Array && cd.GetArrayLength() > 0;
            state = "running";

            if (httpsOk == false)
            {
                StartConsent();
            }
            else
            {
                StopProc(ref consentProc);
                httpsUrl = "";
                if (!served)
                {
                    var (rc, outStr) = await RunCliAsync(["serve", "--bg", "--https=443", $"http://127.0.0.1:{AppPort}"], TimeSpan.FromSeconds(25), ct);
                    if (rc == 0)
                    {
                        served = true;
                        log.LogInformation("Tailscale HTTPS klar");
                    }
                    else
                    {
                        log.LogWarning("tailscale serve fejlede: {Out}", UrlRx.Replace(outStr.Trim(), "<link>")[..Math.Min(160, outStr.Trim().Length)]);
                    }
                }
                if (dnsName.Length > 0)
                    await SaveSettings(enabled: true, hostname: cachedHostname, publicUrl: $"https://{dnsName}");
            }
        }
        else if (backend == "NeedsMachineAuth")
        {
            state = "needs_approval";
        }
        else if (backend is "NeedsLogin" or "NoState" or "Stopped" or "")
        {
            served = false;
            StartUp();
            state = "needs_login";
        }
        else if (state != "needs_login")
        {
            state = "starting";
        }
    }

    private void StartDaemon()
    {
        var now = DateTimeOffset.UtcNow;
        if (now < nextDaemonStart) return;
        var bin = FindBinary("tailscaled");
        if (bin is null) { state = "missing"; return; }
        Directory.CreateDirectory(Dir);
        if (!OperatingSystem.IsWindows())
            try { File.SetUnixFileMode(Dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
        try { if (File.Exists(SocketPath)) File.Delete(SocketPath); } catch { }
        try
        {
            var psi = new ProcessStartInfo(bin)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            psi.ArgumentList.Add("--tun=userspace-networking");
            psi.ArgumentList.Add($"--state={StateFile}");
            psi.ArgumentList.Add($"--statedir={Dir}");
            psi.ArgumentList.Add($"--socket={SocketPath}");
            psi.ArgumentList.Add("--port=0");
            daemon = Process.Start(psi);
            if (daemon is not null)
            {
                daemon.StandardInput.Close();
                _ = DrainAsync(daemon.StandardOutput);
                _ = DrainAsync(daemon.StandardError);
            }
        }
        catch (Exception ex)
        {
            state = "error";
            errorMsg = "Tailscale kunne ikke startes.";
            log.LogWarning("tailscaled start fejlede: {Msg}", ex.Message);
            return;
        }
        restarts++;
        nextDaemonStart = now.AddSeconds(Math.Min(300, Math.Pow(2, Math.Min(restarts, 9))));
        state = restarts > 3 ? "error" : "starting";
        if (restarts > 3) errorMsg = "Tailscale stopper med det samme. Fleetdeck prøver selv igen.";
    }

    private void StartUp()
    {
        if (upProc is { HasExited: false }) return;
        var bin = FindBinary("tailscale");
        if (bin is null) return;
        try
        {
            var psi = new ProcessStartInfo(bin)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            psi.ArgumentList.Add($"--socket={SocketPath}");
            psi.ArgumentList.Add("up");
            psi.ArgumentList.Add($"--hostname={cachedHostname}");
            psi.ArgumentList.Add("--accept-dns=false");
            psi.ArgumentList.Add("--accept-routes=false");
            psi.ArgumentList.Add("--reset");
            upProc = Process.Start(psi);
            if (upProc is not null)
            {
                upProc.StandardInput.Close();
                _ = ReadLoginUrlAsync(upProc.StandardOutput);
                _ = ReadLoginUrlAsync(upProc.StandardError);
            }
        }
        catch { }
    }

    private void StartConsent()
    {
        if (consentProc is { HasExited: false }) return;
        var now = DateTimeOffset.UtcNow;
        if (now < nextConsent) return;
        nextConsent = now.AddSeconds(60);
        StopProc(ref consentProc);
        var bin = FindBinary("tailscale");
        if (bin is null) return;
        try
        {
            var psi = new ProcessStartInfo(bin)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            psi.ArgumentList.Add($"--socket={SocketPath}");
            psi.ArgumentList.Add("serve");
            psi.ArgumentList.Add("--bg");
            psi.ArgumentList.Add("--https=443");
            psi.ArgumentList.Add($"http://127.0.0.1:{AppPort}");
            consentProc = Process.Start(psi);
            if (consentProc is not null)
            {
                consentProc.StandardInput.Close();
                _ = ReadConsentUrlAsync(consentProc.StandardOutput);
                _ = ReadConsentUrlAsync(consentProc.StandardError);
            }
        }
        catch { }
    }

    private async Task ReadLoginUrlAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                var m = UrlRx.Match(line);
                if (m.Success)
                {
                    authUrl = m.Value;
                    if (state is "starting" or "needs_login" or "error") state = "needs_login";
                }
            }
        }
        catch { }
    }

    private async Task ReadConsentUrlAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                var m = UrlRx.Match(line);
                if (m.Success && m.Value.StartsWith("https://login.tailscale.com/", StringComparison.OrdinalIgnoreCase))
                    httpsUrl = m.Value;
            }
        }
        catch { }
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        try { while (await reader.ReadLineAsync() is not null) { } } catch { }
    }

    private async Task<(int ExitCode, string Output)> RunCliAsync(string[] args, TimeSpan timeout, CancellationToken ct)
    {
        var bin = FindBinary("tailscale");
        if (bin is null) return (1, "tailscale missing");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var psi = new ProcessStartInfo(bin)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        psi.ArgumentList.Add($"--socket={SocketPath}");
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return (1, "failed to start");
            p.StandardInput.Close();
            var stdoutTask = p.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = p.StandardError.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            var outStr = (await stdoutTask) + (await stderrTask);
            return (p.ExitCode, outStr);
        }
        catch (OperationCanceledException) { return (1, "timeout"); }
        catch (Exception ex) { return (1, ex.Message); }
    }

    private bool DaemonAlive() => daemon is { HasExited: false };

    private static void StopProc(ref Process? p)
    {
        var proc = Interlocked.Exchange(ref p, null);
        if (proc is null) return;
        try
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            proc.WaitForExit(3000);
        }
        catch { }
        finally { proc.Dispose(); }
    }

    private void ResetRuntime(string nextState)
    {
        state = nextState;
        authUrl = "";
        dnsName = "";
        tailnet = "";
        httpsOk = null;
        httpsUrl = "";
        served = false;
        errorMsg = "";
        restarts = 0;
        nextDaemonStart = DateTimeOffset.MinValue;
    }

    private async Task LoadSettingsAsync()
    {
        try
        {
            using var scope = scopes.CreateScope();
            var s = scope.ServiceProvider.GetRequiredService<SettingsService>();
            cachedEnabled = await s.Get(EnabledKey) == "1";
            cachedHostname = NormalizeHostname(await s.Get(HostnameKey));
        }
        catch { }
    }

    private async Task SaveSettings(bool enabled, string hostname, string? publicUrl = null)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider.GetRequiredService<SettingsService>();
        await s.Set(EnabledKey, enabled ? "1" : "0");
        await s.Set(HostnameKey, hostname);
        if (publicUrl is not null) await s.Set(PublicUrlKey, publicUrl);
    }
}
