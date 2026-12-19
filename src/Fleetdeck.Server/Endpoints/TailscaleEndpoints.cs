using System.Security.Claims;
using Fleetdeck.Server.Services;

namespace Fleetdeck.Server.Endpoints;

public sealed record TailscaleEnableInput(string? Hostname);

public static class TailscaleEndpoints
{
    public static void MapTailscaleEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/tailscale").RequireAuthorization("admin");

        g.MapGet("/status", (HttpContext ctx, TailscaleAccess ts) => Results.Ok(ts.Status(ctx)));

        g.MapPost("/enable", async (TailscaleEnableInput? input, TailscaleAccess ts, AuditService audit, ClaimsPrincipal u, CancellationToken ct) =>
        {
            var st = await ts.Enable(input?.Hostname, ct);
            await audit.Log(u.UserName(), "settings.tailscale", $"slået til ({st.Hostname})");
            return Results.Ok(st);
        });

        g.MapPost("/disable", async (TailscaleAccess ts, AuditService audit, ClaimsPrincipal u, CancellationToken ct) =>
        {
            var st = await ts.Disable(remember: true, ct);
            await audit.Log(u.UserName(), "settings.tailscale", "slået fra");
            return Results.Ok(st);
        });

        g.MapPost("/logout", async (TailscaleAccess ts, AuditService audit, ClaimsPrincipal u, CancellationToken ct) =>
        {
            var st = await ts.Logout(ct);
            await audit.Log(u.UserName(), "settings.tailscale", "logget ud og glemt");
            return Results.Ok(st);
        });
    }
}
