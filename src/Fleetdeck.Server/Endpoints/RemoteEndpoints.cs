using Microsoft.EntityFrameworkCore;
using Fleetdeck.Server.Data;
using Fleetdeck.Server.Services;
using Fleetdeck.Shared;

namespace Fleetdeck.Server.Endpoints;

public sealed record RemoteRun(int MachineId, int? ScriptId, string? Name, string? Body, string? RunAs, int? TimeoutMin);

/// <summary>
/// Fjernstyring med API-nøgle (scripts, automatisering, AI-assistenter): se maskiner og scripts, start et script
/// på en maskine og læs resultatet. At køre kode kræver en administrator-nøgle; hvert kørsel står i revisionsloggen
/// med nøglens navn.
/// </summary>
public static class RemoteEndpoints
{
    public const int MaxBody = 100_000, MaxTimeoutMin = 240;

    public static void MapRemoteEndpoints(this WebApplication app)
    {
        app.MapGet("/api/remote/machines", async (AppDb db, SettingsService s) =>
        {
            var poll = await s.GetNum("poll_seconds", 30);
            var machines = await db.Machines.AsNoTracking().Include(m => m.Profile).ToListAsync();
            return Results.Ok(machines.OrderBy(m => m.Label).Select(m => new { m.Id, name = m.Label, m.Platform, online = MachineViews.Online(m, poll) }));
        }).RequireApiKey(ApiScopes.Read, "Liste over maskiner med id, styresystem og om de er online");

        app.MapGet("/api/remote/scripts", async (AppDb db) =>
            Results.Ok(await db.Scripts.AsNoTracking().OrderBy(s => s.Name).Select(s => new { s.Id, s.Name, s.RunAs }).ToListAsync()))
            .RequireApiKey(ApiScopes.Control, "Liste over gemte scripts (uden indholdet)");

        app.MapGet("/api/remote/jobs/{id:int}", async (int id, AppDb db) =>
        {
            var j = await db.Jobs.AsNoTracking().Include(x => x.Machine).FirstOrDefaultAsync(x => x.Id == id);
            // Kun scripts: andre jobtyper kan rumme adgangskoder og private data
            return j is null || j.Type != JobTypes.Script ? Results.NotFound() : Results.Ok(new
            {
                j.Id, j.MachineId, machine = j.Machine!.DisplayName ?? j.Machine.Name, j.Title, j.Status, j.ExitCode, j.Progress, j.Step,
                j.Created, j.Started, j.Finished, j.Output,
            });
        }).RequireApiKey(ApiScopes.Admin, "Status og udskrift fra et script-job");

        app.MapPost("/api/remote/run", async (RemoteRun r, AppDb db, JobService jobs, HttpContext ctx) =>
        {
            var m = await db.Machines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == r.MachineId);
            if (m is null) return Results.NotFound(new { error = "unknown_machine" });
            string name, body, runAs;
            if (r.ScriptId is int sid)
            {
                var s = await db.Scripts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == sid);
                if (s is null) return Results.NotFound(new { error = "unknown_script" });
                (name, body, runAs) = (s.Name, s.Body, r.RunAs ?? s.RunAs);
            }
            else (name, body, runAs) = (string.IsNullOrWhiteSpace(r.Name) ? "Ad hoc-script" : r.Name.Trim(), r.Body ?? "", r.RunAs ?? RunAs.System);
            if (string.IsNullOrWhiteSpace(body) || body.Length > MaxBody || name.Length > 100) return Results.BadRequest(new { error = "invalid_script" });
            if (!RunAs.All.Contains(runAs)) return Results.BadRequest(new { error = "invalid_run_as" });
            var key = (ApiCaller)ctx.Items[typeof(ApiCaller)]!;
            var job = await jobs.Create(m.Id, JobTypes.Script, $"Script: {name}",
                new JobParams { Body = body, TimeoutMin = Math.Clamp(r.TimeoutMin ?? 30, 1, MaxTimeoutMin) }, runAs, null, "api", $"api:{key.Name}");
            return Results.Ok(new { jobId = job.Id });
        }).RequireApiKey(ApiScopes.Admin, "Kør et gemt eller medsendt script på en maskine");
    }
}
