using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Fleetdeck.Server.Data;
using Fleetdeck.Server.Endpoints;
using Fleetdeck.Server.Services;
using Fleetdeck.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fleetdeck.Tests;

/// <summary>HTTP-tests af <see cref="UsbIpEndpoints"/> (/api/usbip og /api/machines/{id}/usbip/*).</summary>
public sealed class UsbIpEndpointsTests : IAsyncLifetime
{
    private readonly SqliteConnection _conn = new("Data Source=:memory:");
    private WebApplication _app = null!;
    private HttpClient _anonHttp = null!;
    private HttpClient _viewerHttp = null!;
    private HttpClient _adminHttp = null!;

    public async Task InitializeAsync()
    {
        _conn.Open();
        var b = WebApplication.CreateBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        b.Services.AddDbContext<AppDb>(o => o.UseSqlite(_conn));
        b.Services.AddScoped<SettingsService>();
        b.Services.AddScoped<AuditService>();
        b.Services.AddScoped<JobService>();
        b.Services.AddSignalR();
        b.Services.AddSingleton<Live>();
        b.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.Name = Csrf.SessionCookie;
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        b.Services.AddAuthorizationBuilder()
            .AddPolicy("admin", p => p.RequireRole(Roles.Admin))
            .AddPolicy("user", p => p.RequireRole(Roles.Admin, Roles.Viewer));

        _app = b.Build();
        using (var scope = _app.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<AppDb>().Database.EnsureCreated();

        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapUsbIpEndpoints();
        _app.MapGet("/test/login/{role}", async (string role, HttpContext ctx) =>
        {
            await ctx.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Name, role + "-bruger"), new Claim(ClaimTypes.Role, role)], "test")));
            return Results.Ok();
        });

        await _app.StartAsync();
        var url = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

        _anonHttp = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = new Uri(url) };
        _viewerHttp = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(url) };
        _adminHttp = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(url) };

        Assert.Equal(HttpStatusCode.OK, (await _viewerHttp.GetAsync("/test/login/" + Roles.Viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _adminHttp.GetAsync("/test/login/" + Roles.Admin)).StatusCode);
    }

    public async Task DisposeAsync()
    {
        _anonHttp.Dispose();
        _viewerHttp.Dispose();
        _adminHttp.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        _conn.Dispose();
    }

    private async Task<Machine> AddMachine(string name, string platform, string? ip, bool online, UsbIpState? usbIp = null)
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        var m = new Machine
        {
            Name = name,
            Platform = platform,
            Ip = ip,
            LastSeen = online ? DateTime.UtcNow : DateTime.UtcNow.AddHours(-2),
            HealthJson = Json.Ser(new HealthReport { UsbIp = usbIp }),
        };
        db.Machines.Add(m);
        await db.SaveChangesAsync();
        return m;
    }

    private T Db<T>(Func<AppDb, T> f)
    {
        using var scope = _app.Services.CreateScope();
        return f(scope.ServiceProvider.GetRequiredService<AppDb>());
    }

    [Fact]
    public async Task Auth_policies_enforce_user_on_get_and_admin_on_mutations()
    {
        var linux = await AddMachine("lin-auth", Platforms.Linux, "10.20.30.10", online: true);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _anonHttp.GetAsync("/api/usbip")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _anonHttp.PostAsJsonAsync($"/api/machines/{linux.Id}/usbip/share", new { busId = "1-2" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await _viewerHttp.GetAsync("/api/usbip")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _viewerHttp.PostAsJsonAsync($"/api/machines/{linux.Id}/usbip/share", new { busId = "1-2" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _viewerHttp.PostAsJsonAsync($"/api/machines/{linux.Id}/usbip/unshare", new { busId = "1-2" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _viewerHttp.PostAsJsonAsync($"/api/machines/{linux.Id}/usbip/attach", new { host = "192.168.1.50", busId = "1-2" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _viewerHttp.PostAsJsonAsync($"/api/machines/{linux.Id}/usbip/detach", new { port = 0 })).StatusCode);
    }

    [Fact]
    public async Task Get_usbip_returns_machines_sorted_online_first_then_name()
    {
        await AddMachine("zebra-offline", Platforms.Linux, "10.20.30.11", online: false, new UsbIpState { Available = true, Tool = "usbip" });
        await AddMachine("beta-online", Platforms.Windows, "192.168.1.20", online: true, new UsbIpState
        {
            Available = true,
            Tool = "usbipd",
            CanShare = true,
            CanAttach = false,
            DaemonRunning = true,
            Note = "Klar",
            Devices = [new UsbIpDevice { BusId = "1-4", VidPid = "10c4:ea60", Description = "ESP UART", State = "shared" }],
        });
        await AddMachine("alpha-online", Platforms.Linux, "10.20.30.12", online: true, new UsbIpState { Available = true, Tool = "usbip", CanShare = true, CanAttach = true });

        var resp = await _viewerHttp.GetAsync("/api/usbip");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var machines = doc.RootElement.GetProperty("machines").EnumerateArray().ToList();
        Assert.Equal(3, machines.Count);
        Assert.Equal(["alpha-online", "beta-online", "zebra-offline"], machines.Select(x => x.GetProperty("name").GetString() ?? "").ToArray());

        var win = machines[1];
        Assert.True(win.GetProperty("online").GetBoolean());
        Assert.True(win.GetProperty("available").GetBoolean());
        Assert.Equal("usbipd", win.GetProperty("tool").GetString());
        Assert.True(win.GetProperty("canShare").GetBoolean());
        Assert.False(win.GetProperty("canAttach").GetBoolean());
        Assert.True(win.GetProperty("daemonRunning").GetBoolean());
        Assert.Equal("Klar", win.GetProperty("note").GetString());
        var dev = Assert.Single(win.GetProperty("devices").EnumerateArray());
        Assert.Equal("1-4", dev.GetProperty("busId").GetString());
    }

    [Fact]
    public async Task Share_creates_bind_job_for_win_and_linux_and_rejects_invalid_busid_and_mac()
    {
        var win = await AddMachine("win-share", Platforms.Windows, "192.168.1.30", online: true);
        var mac = await AddMachine("mac-share", Platforms.Mac, "192.168.1.31", online: true);

        // OK på Windows
        var ok = await _adminHttp.PostAsJsonAsync($"/api/machines/{win.Id}/usbip/share", new { busId = "1-2.3" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using var okJson = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
        var jobId = okJson.RootElement.GetProperty("id").GetInt32();

        var job = Db(db => db.Jobs.Single(j => j.Id == jobId));
        Assert.Equal(JobTypes.UsbIp, job.Type);
        Assert.Equal(RunAs.System, job.RunAs);
        var prm = Json.Des<JobParams>(job.ParamsJson);
        Assert.Equal(UsbIpActions.Bind, prm.Action);
        Assert.Equal("1-2.3", prm.BusId);
        Assert.Equal(2, prm.TimeoutMin);
        Assert.Contains(Db(db => db.Audit.ToList()), a => a.Action == "usbip.share" && a.MachineId == win.Id);

        // Ugyldigt busId → 400
        var badBus = await _adminHttp.PostAsJsonAsync($"/api/machines/{win.Id}/usbip/share", new { busId = "1-2;whoami" });
        Assert.Equal(HttpStatusCode.BadRequest, badBus.StatusCode);
        var emptyBus = await _adminHttp.PostAsJsonAsync($"/api/machines/{win.Id}/usbip/share", new { busId = "" });
        Assert.Equal(HttpStatusCode.BadRequest, emptyBus.StatusCode);

        // Mac afvises → 400 med dansk forklaring
        var macResp = await _adminHttp.PostAsJsonAsync($"/api/machines/{mac.Id}/usbip/share", new { busId = "1-2" });
        Assert.Equal(HttpStatusCode.BadRequest, macResp.StatusCode);
        var macBody = await macResp.Content.ReadAsStringAsync();
        Assert.Contains("macOS", macBody, StringComparison.OrdinalIgnoreCase);

        // Ukendt maskine → 404
        Assert.Equal(HttpStatusCode.NotFound, (await _adminHttp.PostAsJsonAsync("/api/machines/9999/usbip/share", new { busId = "1-2" })).StatusCode);
    }

    [Fact]
    public async Task Unshare_creates_unbind_job_and_validates_input()
    {
        var linux = await AddMachine("lin-unshare", Platforms.Linux, "10.20.30.20", online: true);

        var ok = await _adminHttp.PostAsJsonAsync($"/api/machines/{linux.Id}/usbip/unshare", new { busId = "2-1" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using var okJson = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
        var jobId = okJson.RootElement.GetProperty("id").GetInt32();

        var job = Db(db => db.Jobs.Single(j => j.Id == jobId));
        Assert.Equal(JobTypes.UsbIp, job.Type);
        var prm = Json.Des<JobParams>(job.ParamsJson);
        Assert.Equal(UsbIpActions.Unbind, prm.Action);
        Assert.Equal("2-1", prm.BusId);
        Assert.Contains(Db(db => db.Audit.ToList()), a => a.Action == "usbip.unshare" && a.MachineId == linux.Id);

        Assert.Equal(HttpStatusCode.BadRequest, (await _adminHttp.PostAsJsonAsync($"/api/machines/{linux.Id}/usbip/unshare", new { busId = "bad" })).StatusCode);
    }

    [Fact]
    public async Task Attach_accepts_lan_ip_or_hostMachineId_and_rejects_public_ip_and_non_linux()
    {
        var linuxClient = await AddMachine("lin-client", Platforms.Linux, "10.20.30.30", online: true);
        var lanHost = await AddMachine("win-host", Platforms.Windows, "192.168.1.55", online: true);
        var publicHost = await AddMachine("pub-host", Platforms.Windows, "8.8.8.8", online: true);
        var macClient = await AddMachine("mac-client", Platforms.Mac, "192.168.1.56", online: true);
        var winClient = await AddMachine("win-client", Platforms.Windows, "192.168.1.57", online: true);

        // OK med direkte LAN-IP
        var ok1 = await _adminHttp.PostAsJsonAsync($"/api/machines/{linuxClient.Id}/usbip/attach", new { host = "10.20.30.40", busId = "1-2" });
        Assert.Equal(HttpStatusCode.OK, ok1.StatusCode);
        var id1 = JsonDocument.Parse(await ok1.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();
        var prm1 = Json.Des<JobParams>(Db(db => db.Jobs.Single(j => j.Id == id1)).ParamsJson);
        Assert.Equal(UsbIpActions.Attach, prm1.Action);
        Assert.Equal("10.20.30.40", prm1.Host);
        Assert.Equal("1-2", prm1.BusId);

        // OK med hostMachineId
        var ok2 = await _adminHttp.PostAsJsonAsync($"/api/machines/{linuxClient.Id}/usbip/attach", new { hostMachineId = lanHost.Id, busId = "3-1.2" });
        Assert.Equal(HttpStatusCode.OK, ok2.StatusCode);
        var id2 = JsonDocument.Parse(await ok2.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();
        var prm2 = Json.Des<JobParams>(Db(db => db.Jobs.Single(j => j.Id == id2)).ParamsJson);
        Assert.Equal("192.168.1.55", prm2.Host);
        Assert.Equal("3-1.2", prm2.BusId);

        // Offentlig IP (8.8.8.8) skal ALTID afvises med 400
        Assert.Equal(HttpStatusCode.BadRequest, (await _adminHttp.PostAsJsonAsync($"/api/machines/{linuxClient.Id}/usbip/attach", new { host = "8.8.8.8", busId = "1-2" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _adminHttp.PostAsJsonAsync($"/api/machines/{linuxClient.Id}/usbip/attach", new { hostMachineId = publicHost.Id, busId = "1-2" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _adminHttp.PostAsJsonAsync($"/api/machines/{linuxClient.Id}/usbip/attach", new { host = "evil.example.com", busId = "1-2" })).StatusCode);

        // Ugyldigt busId → 400
        Assert.Equal(HttpStatusCode.BadRequest, (await _adminHttp.PostAsJsonAsync($"/api/machines/{linuxClient.Id}/usbip/attach", new { host = "10.20.30.40", busId = "x" })).StatusCode);

        // Mac og Windows afvises som klient → 400
        Assert.Equal(HttpStatusCode.BadRequest, (await _adminHttp.PostAsJsonAsync($"/api/machines/{macClient.Id}/usbip/attach", new { host = "10.20.30.40", busId = "1-2" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _adminHttp.PostAsJsonAsync($"/api/machines/{winClient.Id}/usbip/attach", new { host = "10.20.30.40", busId = "1-2" })).StatusCode);
    }

    [Fact]
    public async Task Detach_creates_detach_job_and_rejects_invalid_port()
    {
        var linux = await AddMachine("lin-detach", Platforms.Linux, "10.20.30.40", online: true);

        var ok = await _adminHttp.PostAsJsonAsync($"/api/machines/{linux.Id}/usbip/detach", new { port = 4 });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var id = JsonDocument.Parse(await ok.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();
        var job = Db(db => db.Jobs.Single(j => j.Id == id));
        Assert.Equal(JobTypes.UsbIp, job.Type);
        var prm = Json.Des<JobParams>(job.ParamsJson);
        Assert.Equal(UsbIpActions.Detach, prm.Action);
        Assert.Equal(4, prm.UsbPort);
        Assert.Contains(Db(db => db.Audit.ToList()), a => a.Action == "usbip.detach" && a.MachineId == linux.Id);

        Assert.Equal(HttpStatusCode.BadRequest, (await _adminHttp.PostAsJsonAsync($"/api/machines/{linux.Id}/usbip/detach", new { port = -1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _adminHttp.PostAsJsonAsync($"/api/machines/{linux.Id}/usbip/detach", new { port = 32 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _adminHttp.PostAsJsonAsync($"/api/machines/{linux.Id}/usbip/detach", new { })).StatusCode);
    }
}
