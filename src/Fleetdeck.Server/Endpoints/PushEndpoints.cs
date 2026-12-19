using System.Security.Claims;
using Fleetdeck.Server.Services;

namespace Fleetdeck.Server.Endpoints;

public sealed record PushKeysInput(string P256dh, string Auth);
public sealed record PushSubscribeInput(string Endpoint, PushKeysInput Keys, string? Label);
public sealed record PushUnsubscribeInput(string? Id, string? Endpoint);

public static class PushEndpoints
{
    public static void MapPushEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/push").RequireAuthorization("any");

        g.MapGet("/status", (ClaimsPrincipal u, WebPushService push) =>
            Results.Ok(push.Status(u.UserName())));

        g.MapPost("/subscribe", (PushSubscribeInput input, ClaimsPrincipal u, WebPushService push) =>
        {
            try
            {
                return Results.Ok(push.Subscribe(u.UserName(), input.Endpoint, input.Keys.P256dh, input.Keys.Auth, input.Label));
            }
            catch (ArgumentException ex)
            {
                return Results.Problem(ex.Message, statusCode: 400);
            }
        });

        g.MapPost("/unsubscribe", (PushUnsubscribeInput input, ClaimsPrincipal u, WebPushService push) =>
            Results.Ok(push.Unsubscribe(u.UserName(), input.Id, input.Endpoint)));

        g.MapPost("/test", async (ClaimsPrincipal u, WebPushService push, CancellationToken ct) =>
        {
            var res = await push.SendAsync("Fleetdeck · Test", "Push-notifikationer virker på denne enhed.", username: u.UserName(), tag: "fleetdeck-test", ct: ct);
            return Results.Ok(res);
        });
    }
}
