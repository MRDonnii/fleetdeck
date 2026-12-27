using System.Security.Claims;
using Fleetdeck.Server.Data;
using Fleetdeck.Server.Services;
using Fleetdeck.Shared;
using Microsoft.EntityFrameworkCore;

namespace Fleetdeck.Server.Endpoints;

public sealed record UsbIpBusIdInput(string? BusId);
public sealed record UsbIpAttachInput(int? HostMachineId, string? Host, string? BusId);
public sealed record UsbIpDetachInput(int? Port);

/// <summary>
/// USB/IP pass-through på tværs af maskiner: statusoversigt samt share/unshare (Windows og Linux) og attach/detach (Linux-klienter).
/// </summary>
public static class UsbIpEndpoints
{
    public static void MapUsbIpEndpoints(this WebApplication app)
    {
        var usr = app.MapGroup("/api").RequireAuthorization("user");
        var adm = app.MapGroup("/api").RequireAuthorization("admin");

        usr.MapGet("/usbip", async (AppDb db, SettingsService settings) =>
        {
            var poll = await settings.GetNum("poll_seconds", 30);
            var machines = await db.Machines.AsNoTracking().ToListAsync();
            var rows = machines
                .Select(m =>
                {
                    var online = MachineViews.Online(m, poll);
                    var state = Json.Des<HealthReport>(m.HealthJson).UsbIp ?? new UsbIpState();
                    return new
                    {
                        machineId = m.Id,
                        name = m.Label,
                        platform = m.Platform,
                        ip = m.Ip,
                        online,
                        available = state.Available,
                        tool = state.Tool,
                        canShare = state.CanShare,
                        canAttach = state.CanAttach,
                        daemonRunning = state.DaemonRunning,
                        note = state.Note,
                        devices = state.Devices,
                    };
                })
                .OrderByDescending(x => x.online)
                .ThenBy(x => x.name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return Results.Ok(new { machines = rows });
        });

        adm.MapPost("/machines/{id:int}/usbip/share", async (int id, UsbIpBusIdInput r, ClaimsPrincipal u, AppDb db, JobService jobs, AuditService audit) =>
        {
            var busId = r.BusId?.Trim();
            if (!UsbIpPolicy.IsValidBusId(busId))
                return Results.Problem("Ugyldigt bus-id (forventede format som 1-2 eller 1-2.3)", statusCode: 400);

            var m = await db.Machines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (m is null) return Results.NotFound();
            if (m.Platform is not (Platforms.Windows or Platforms.Linux))
                return Results.Problem("USB/IP-deling understøttes kun på Windows og Linux (ikke macOS)", statusCode: 400);

            var j = await jobs.Create(
                m.Id,
                JobTypes.UsbIp,
                $"USB/IP: del {busId}",
                new JobParams { Action = UsbIpActions.Bind, BusId = busId, TimeoutMin = 2 },
                RunAs.System,
                null,
                "manual",
                u.UserName());
            await audit.Log(u.UserName(), "usbip.share", $"{m.Label}: {busId}", m.Id);
            return Results.Ok(new { id = j.Id });
        });

        adm.MapPost("/machines/{id:int}/usbip/unshare", async (int id, UsbIpBusIdInput r, ClaimsPrincipal u, AppDb db, JobService jobs, AuditService audit) =>
        {
            var busId = r.BusId?.Trim();
            if (!UsbIpPolicy.IsValidBusId(busId))
                return Results.Problem("Ugyldigt bus-id (forventede format som 1-2 eller 1-2.3)", statusCode: 400);

            var m = await db.Machines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (m is null) return Results.NotFound();
            if (m.Platform is not (Platforms.Windows or Platforms.Linux))
                return Results.Problem("USB/IP-deling understøttes kun på Windows og Linux (ikke macOS)", statusCode: 400);

            var j = await jobs.Create(
                m.Id,
                JobTypes.UsbIp,
                $"USB/IP: stop deling af {busId}",
                new JobParams { Action = UsbIpActions.Unbind, BusId = busId, TimeoutMin = 2 },
                RunAs.System,
                null,
                "manual",
                u.UserName());
            await audit.Log(u.UserName(), "usbip.unshare", $"{m.Label}: {busId}", m.Id);
            return Results.Ok(new { id = j.Id });
        });

        adm.MapPost("/machines/{id:int}/usbip/attach", async (int id, UsbIpAttachInput r, ClaimsPrincipal u, AppDb db, JobService jobs, AuditService audit) =>
        {
            var busId = r.BusId?.Trim();
            if (!UsbIpPolicy.IsValidBusId(busId))
                return Results.Problem("Ugyldigt bus-id (forventede format som 1-2 eller 1-2.3)", statusCode: 400);

            var m = await db.Machines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (m is null) return Results.NotFound();
            if (m.Platform != Platforms.Linux)
                return Results.Problem("USB/IP-tilslutning (attach) understøttes kun på Linux-klienter (ikke macOS eller Windows)", statusCode: 400);

            string? targetHost;
            if (r.HostMachineId is int hostMachineId)
            {
                var hostMachine = await db.Machines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == hostMachineId);
                if (hostMachine is null)
                    return Results.Problem("Værtsmaskinen findes ikke", statusCode: 404);
                targetHost = hostMachine.Ip?.Trim();
            }
            else
            {
                targetHost = r.Host?.Trim();
            }

            if (!UsbIpPolicy.IsAllowedLanHost(targetHost))
                return Results.Problem("Kun lokale LAN- eller VPN-adresser er tilladt som USB/IP-vært", statusCode: 400);

            var j = await jobs.Create(
                m.Id,
                JobTypes.UsbIp,
                $"USB/IP: tilslut {busId} fra {targetHost}",
                new JobParams { Action = UsbIpActions.Attach, Host = targetHost, BusId = busId, TimeoutMin = 2 },
                RunAs.System,
                null,
                "manual",
                u.UserName());
            await audit.Log(u.UserName(), "usbip.attach", $"{m.Label} ← {targetHost} ({busId})", m.Id);
            return Results.Ok(new { id = j.Id });
        });

        adm.MapPost("/machines/{id:int}/usbip/detach", async (int id, UsbIpDetachInput r, ClaimsPrincipal u, AppDb db, JobService jobs, AuditService audit) =>
        {
            if (r.Port is not int port || !UsbIpPolicy.IsValidPort(port))
                return Results.Problem("Ugyldig USB/IP-port (skal være mellem 0 og 31)", statusCode: 400);

            var m = await db.Machines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            if (m is null) return Results.NotFound();
            if (m.Platform != Platforms.Linux)
                return Results.Problem("USB/IP-afkobling (detach) understøttes kun på Linux-klienter", statusCode: 400);

            var j = await jobs.Create(
                m.Id,
                JobTypes.UsbIp,
                $"USB/IP: frakobl port {port}",
                new JobParams { Action = UsbIpActions.Detach, UsbPort = port, TimeoutMin = 2 },
                RunAs.System,
                null,
                "manual",
                u.UserName());
            await audit.Log(u.UserName(), "usbip.detach", $"{m.Label}: port {port}", m.Id);
            return Results.Ok(new { id = j.Id });
        });
    }
}
