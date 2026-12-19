using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fleetdeck.Server.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Fleetdeck.Tests;

public sealed class TailscaleAndPushTests
{
    [Theory]
    [InlineData("Fleetdeck", "fleetdeck")]
    [InlineData("My Fleetdeck!!", "my-fleetdeck")]
    [InlineData("   ", "fleetdeck")]
    [InlineData("--host--", "host")]
    public void Tailscale_NormalizesHostname(string input, string expected)
    {
        Assert.Equal(expected, TailscaleAccess.NormalizeHostname(input));
    }

    [Fact]
    public void Tailscale_InspectRequest_OnlyTrustsLoopbackWhenActive()
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Loopback;
        ctx.Request.Headers["Tailscale-User-Login"] = "alice@example.com";
        ctx.Request.Headers["X-Forwarded-Proto"] = "https";

        Assert.Equal((false, ""), TailscaleAccess.InspectRequest(ctx, active: false));
        Assert.Equal((true, "alice@example.com"), TailscaleAccess.InspectRequest(ctx, active: true));

        ctx.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.50");
        Assert.Equal((false, ""), TailscaleAccess.InspectRequest(ctx, active: true));
    }

    [Fact]
    public void WebPushCrypto_RejectsNonHttpsAndPrivateEndpoints()
    {
        Assert.Throws<ArgumentException>(() => WebPushCrypto.ValidateEndpoint("http://fcm.googleapis.com/send/1"));
        Assert.Throws<ArgumentException>(() => WebPushCrypto.ValidateEndpoint("https://localhost/sub"));
        Assert.Throws<ArgumentException>(() => WebPushCrypto.ValidateEndpoint("https://127.0.0.1/sub"));
        Assert.Throws<ArgumentException>(() => WebPushCrypto.ValidateEndpoint("https://10.0.0.5/sub"));
        Assert.Throws<ArgumentException>(() => WebPushCrypto.ValidateEndpoint("https://192.168.1.10/sub"));
        Assert.Throws<ArgumentException>(() => WebPushCrypto.ValidateEndpoint("https://100.64.1.2/sub"));
        Assert.Equal(
            "https://fcm.googleapis.com/fcm/send/abc",
            WebPushCrypto.ValidateEndpoint("https://fcm.googleapis.com/fcm/send/abc"));
    }

    [Fact]
    public void WebPushCrypto_EncryptsAes128GcmAndSignsVapidJwt()
    {
        var (priv, pub) = WebPushCrypto.GenerateVapidKeyPair();
        Assert.Equal(65, pub.Length);
        Assert.Equal(0x04, pub[0]);

        using var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var uaPub = WebPushCrypto.EncodeUncompressedPoint(ua.ExportParameters(false).Q);
        var auth = RandomNumberGenerator.GetBytes(16);

        var body = WebPushCrypto.EncryptAes128Gcm("{\"title\":\"Test\"}"u8, uaPub, auth);
        // Header (16 salt + 4 rs + 1 keylen + 65 key = 86) + payload + delimiter + 16-byte GCM tag
        Assert.True(body.Length > 100);
        Assert.Equal(65, body[20]);
        Assert.Equal(0x04, body[21]);

        var hdr = WebPushCrypto.VapidAuthHeader("https://fcm.googleapis.com/fcm/send/abc", priv, pub);
        Assert.StartsWith("vapid t=", hdr);
        Assert.Contains(", k=", hdr);
        var token = hdr["vapid t=".Length..hdr.IndexOf(", k=", StringComparison.Ordinal)];
        Assert.Equal(3, token.Split('.').Length);
    }

    [Fact]
    public void WebPushService_SubscribesAndUnsubscribes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fd-push-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var paths = new Paths(dir, dir);
            var dp = new EphemeralDataProtectionProvider();
            var svc = new WebPushService(paths, dp, new DummyHttpFactory(), NullLogger<WebPushService>.Instance);

            var initial = svc.Status("admin");
            Assert.NotEmpty(initial.PublicKey);
            Assert.Empty(initial.Devices);

            using var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var p256dh = WebPushCrypto.B64UrlEncode(WebPushCrypto.EncodeUncompressedPoint(ua.ExportParameters(false).Q));
            var auth = WebPushCrypto.B64UrlEncode(RandomNumberGenerator.GetBytes(16));

            var afterSub = svc.Subscribe("admin", "https://fcm.googleapis.com/fcm/send/dev1", p256dh, auth, "iPhone");
            Assert.Single(afterSub.Devices);
            Assert.Equal("iPhone", afterSub.Devices[0].Label);
            Assert.Equal("fcm.googleapis.com", afterSub.Devices[0].Host);

            var afterUnsub = svc.Unsubscribe("admin", afterSub.Devices[0].Id, null);
            Assert.Empty(afterUnsub.Devices);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class DummyHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
