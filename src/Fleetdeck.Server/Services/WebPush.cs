using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Fleetdeck.Server.Services;

/// <summary>Standard Web Push kryptografi (RFC 8291 aes128gcm + RFC 8292 VAPID ES256) i ren .NET 10 uden ekstra pakker.</summary>
public static class WebPushCrypto
{
    public static string B64UrlEncode(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] B64UrlDecode(string s)
    {
        var t = (s ?? "").Trim().Replace('-', '+').Replace('_', '/');
        var pad = (4 - t.Length % 4) % 4;
        return Convert.FromBase64String(t + new string('=', pad));
    }

    public static (byte[] PrivatePkcs8, byte[] PublicUncompressed) GenerateVapidKeyPair()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ecdsa.ExportParameters(false);
        return (ecdsa.ExportPkcs8PrivateKey(), EncodeUncompressedPoint(p.Q));
    }

    public static byte[] EncodeUncompressedPoint(ECPoint q)
    {
        var buf = new byte[65];
        buf[0] = 0x04;
        Buffer.BlockCopy(q.X!, 0, buf, 1 + (32 - q.X!.Length), q.X!.Length);
        Buffer.BlockCopy(q.Y!, 0, buf, 33 + (32 - q.Y!.Length), q.Y!.Length);
        return buf;
    }

    public static ECPoint DecodeUncompressedPoint(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != 65 || raw[0] != 0x04)
            throw new ArgumentException("Ugyldig P-256 offentlig nøgle");
        return new ECPoint { X = raw.Slice(1, 32).ToArray(), Y = raw.Slice(33, 32).ToArray() };
    }

    public static byte[] EncryptAes128Gcm(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> uaPublicRaw, ReadOnlySpan<byte> authSecret)
    {
        if (uaPublicRaw.Length != 65 || uaPublicRaw[0] != 0x04)
            throw new ArgumentException("Ugyldig p256dh-nøgle");
        if (authSecret.Length != 16)
            throw new ArgumentException("Ugyldig auth-nøgle");

        using var uaPub = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = DecodeUncompressedPoint(uaPublicRaw) });
        using var asKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var asPubRaw = EncodeUncompressedPoint(asKey.ExportParameters(false).Q);
        var shared = asKey.DeriveRawSecretAgreement(uaPub.PublicKey);

        var salt = RandomNumberGenerator.GetBytes(16);

        var keyInfo = new byte[14 + 65 + 65];
        Encoding.ASCII.GetBytes("WebPush: info\0", keyInfo);
        uaPublicRaw.CopyTo(keyInfo.AsSpan(14));
        asPubRaw.CopyTo(keyInfo.AsSpan(14 + 65));

        var prkKey = HKDF.Extract(HashAlgorithmName.SHA256, shared, authSecret.ToArray());
        var ikm = HKDF.Expand(HashAlgorithmName.SHA256, prkKey, 32, keyInfo);

        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());

        var padded = new byte[plaintext.Length + 1];
        plaintext.CopyTo(padded);
        padded[^1] = 0x02;

        var cipher = new byte[padded.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(cek, 16))
            aes.Encrypt(nonce, padded, cipher, tag);

        var result = new byte[16 + 4 + 1 + 65 + cipher.Length + tag.Length];
        salt.CopyTo(result, 0);
        // Record size 4096 (big-endian)
        result[16] = 0; result[17] = 0; result[18] = 0x10; result[19] = 0;
        result[20] = 65;
        asPubRaw.CopyTo(result, 21);
        cipher.CopyTo(result, 86);
        tag.CopyTo(result, 86 + cipher.Length);
        return result;
    }

    public static string VapidAuthHeader(string endpoint, byte[] privatePkcs8, byte[] publicUncompressed, string subject = "mailto:fleetdeck@localhost")
    {
        var u = new Uri(endpoint);
        var aud = $"{u.Scheme}://{u.Authority}";
        var exp = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds();
        var hdr = B64UrlEncode("""{"typ":"JWT","alg":"ES256"}"""u8);
        var payloadJson = JsonSerializer.SerializeToUtf8Bytes(new { aud, exp, sub = subject });
        var claims = B64UrlEncode(payloadJson);
        var signingInput = Encoding.ASCII.GetBytes($"{hdr}.{claims}");
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(privatePkcs8, out _);
        var rawSig = ecdsa.SignData(signingInput, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"vapid t={hdr}.{claims}.{B64UrlEncode(rawSig)}, k={B64UrlEncode(publicUncompressed)}";
    }

    public static string ValidateEndpoint(string? endpoint)
    {
        var raw = (endpoint ?? "").Trim();
        if (raw.Length == 0 || raw.Length > 2048) throw new ArgumentException("Ugyldigt push-endpoint");
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var u) || !string.Equals(u.Scheme, "https", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(u.Host))
            throw new ArgumentException("Push-endpoint skal bruge HTTPS");
        var host = u.Host.ToLowerInvariant();
        if (host is "localhost" or "localhost.localdomain" || host.EndsWith(".local", StringComparison.Ordinal))
            throw new ArgumentException("Ugyldigt push-endpoint");
        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IsPrivateOrLocal(ip)) throw new ArgumentException("Ugyldigt push-endpoint");
        }
        return raw;
    }

    private static bool IsPrivateOrLocal(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip)) return true;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return b[0] == 10
                || b[0] == 127
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                || b[0] >= 224;
        }
        return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (b[0] & 0xfe) == 0xfc;
    }
}

public sealed record PushDeviceDto(string Id, string Label, string Host, DateTimeOffset CreatedAt, DateTimeOffset? LastOkAt);
public sealed record PushStatusDto(string PublicKey, List<PushDeviceDto> Devices, int TotalDevices);
public sealed record PushSendResult(int Sent, int Failed, int Removed);

public sealed class WebPushService
{
    private sealed class Store
    {
        public string ProtectedPrivateKey { get; set; } = "";
        public string PublicKeyB64 { get; set; } = "";
        public List<SubEntry> Subscriptions { get; set; } = [];
    }

    private sealed class SubEntry
    {
        public string Id { get; set; } = "";
        public string User { get; set; } = "";
        public string Label { get; set; } = "";
        public string Endpoint { get; set; } = "";
        public string P256dh { get; set; } = "";
        public string Auth { get; set; } = "";
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset? LastOkAt { get; set; }
    }

    private const int MaxPerUser = 12;
    private readonly string filePath;
    private readonly IDataProtector protector;
    private readonly IHttpClientFactory http;
    private readonly ILogger<WebPushService> log;
    private readonly Lock sync = new();

    public WebPushService(Paths paths, IDataProtectionProvider dp, IHttpClientFactory http, ILogger<WebPushService> log)
    {
        filePath = Path.Combine(paths.Data, "webpush.json");
        protector = dp.CreateProtector("Fleetdeck.WebPush.Vapid");
        this.http = http;
        this.log = log;
    }

    public PushStatusDto Status(string username)
    {
        lock (sync)
        {
            var store = LoadOrCreateKeys();
            var mine = store.Subscriptions
                .Where(s => string.Equals(s.User, username, StringComparison.OrdinalIgnoreCase))
                .Select(s => new PushDeviceDto(s.Id, s.Label, EndpointHost(s.Endpoint), s.CreatedAt, s.LastOkAt))
                .ToList();
            return new PushStatusDto(store.PublicKeyB64, mine, store.Subscriptions.Count);
        }
    }

    public PushStatusDto Subscribe(string username, string endpoint, string p256dh, string auth, string? label)
    {
        var cleanEndpoint = WebPushCrypto.ValidateEndpoint(endpoint);
        var pubBytes = WebPushCrypto.B64UrlDecode(p256dh);
        var authBytes = WebPushCrypto.B64UrlDecode(auth);
        if (pubBytes.Length != 65 || pubBytes[0] != 0x04 || authBytes.Length != 16)
            throw new ArgumentException("Ugyldige push-nøgler");
        var cleanLabel = string.IsNullOrWhiteSpace(label) ? "Telefon / Browser" : label.Trim();
        if (cleanLabel.Length > 80) cleanLabel = cleanLabel[..80];

        lock (sync)
        {
            var store = LoadOrCreateKeys();
            store.Subscriptions.RemoveAll(s => string.Equals(s.Endpoint, cleanEndpoint, StringComparison.Ordinal));
            var mine = store.Subscriptions.Where(s => string.Equals(s.User, username, StringComparison.OrdinalIgnoreCase)).ToList();
            if (mine.Count >= MaxPerUser)
                store.Subscriptions.Remove(mine[0]);
            store.Subscriptions.Add(new SubEntry
            {
                Id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)),
                User = username,
                Label = cleanLabel,
                Endpoint = cleanEndpoint,
                P256dh = p256dh.Trim(),
                Auth = auth.Trim(),
                CreatedAt = DateTimeOffset.UtcNow,
            });
            SaveStore(store);
        }
        return Status(username);
    }

    public PushStatusDto Unsubscribe(string username, string? id, string? endpoint)
    {
        lock (sync)
        {
            var store = LoadOrCreateKeys();
            store.Subscriptions.RemoveAll(s =>
                string.Equals(s.User, username, StringComparison.OrdinalIgnoreCase) &&
                ((!string.IsNullOrEmpty(id) && s.Id == id) || (!string.IsNullOrEmpty(endpoint) && s.Endpoint == endpoint)));
            SaveStore(store);
        }
        return Status(username);
    }

    public void SendBackground(string title, string body, string tag = "fleetdeck") =>
        _ = Task.Run(async () =>
        {
            try { await SendAsync(title, body, tag: tag); }
            catch (Exception ex) { log.LogWarning("Web Push fejlede: {Type}", ex.GetType().Name); }
        });

    public async Task<PushSendResult> SendAsync(string title, string body, string? username = null, string tag = "fleetdeck", CancellationToken ct = default)
    {
        List<SubEntry> targets;
        byte[] privPkcs8;
        byte[] pubRaw;
        lock (sync)
        {
            var store = LoadOrCreateKeys();
            targets = store.Subscriptions
                .Where(s => username is null || string.Equals(s.User, username, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (targets.Count == 0) return new PushSendResult(0, 0, 0);
            privPkcs8 = Convert.FromBase64String(protector.Unprotect(store.ProtectedPrivateKey));
            pubRaw = WebPushCrypto.B64UrlDecode(store.PublicKeyB64);
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            title = title.Length > 120 ? title[..120] : title,
            body = body.Length > 300 ? body[..300] : body,
            url = "/",
            tag,
        });

        int sent = 0, failed = 0;
        var dead = new HashSet<string>();
        var okIds = new HashSet<string>();
        var client = http.CreateClient("webhook");

        foreach (var sub in targets)
        {
            try
            {
                var encrypted = WebPushCrypto.EncryptAes128Gcm(payload, WebPushCrypto.B64UrlDecode(sub.P256dh), WebPushCrypto.B64UrlDecode(sub.Auth));
                using var req = new HttpRequestMessage(HttpMethod.Post, sub.Endpoint);
                req.Content = new ByteArrayContent(encrypted);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                req.Content.Headers.ContentEncoding.Add("aes128gcm");
                req.Headers.TryAddWithoutValidation("TTL", "86400");
                req.Headers.TryAddWithoutValidation("Urgency", "normal");
                req.Headers.TryAddWithoutValidation("Authorization", WebPushCrypto.VapidAuthHeader(sub.Endpoint, privPkcs8, pubRaw));
                using var resp = await client.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode) { sent++; okIds.Add(sub.Id); }
                else
                {
                    failed++;
                    if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) dead.Add(sub.Id);
                }
            }
            catch (Exception ex)
            {
                failed++;
                log.LogWarning("Push til {Host} fejlede: {Type}", EndpointHost(sub.Endpoint), ex.GetType().Name);
            }
        }

        if (okIds.Count > 0 || dead.Count > 0)
        {
            var now = DateTimeOffset.UtcNow;
            lock (sync)
            {
                var store = LoadOrCreateKeys();
                store.Subscriptions.RemoveAll(s => dead.Contains(s.Id));
                foreach (var s in store.Subscriptions.Where(s => okIds.Contains(s.Id))) s.LastOkAt = now;
                SaveStore(store);
            }
        }
        return new PushSendResult(sent, failed, dead.Count);
    }

    private Store LoadOrCreateKeys()
    {
        Store? store = null;
        if (File.Exists(filePath))
        {
            try { store = JsonSerializer.Deserialize<Store>(File.ReadAllText(filePath)); } catch { }
        }
        store ??= new Store();
        if (string.IsNullOrEmpty(store.ProtectedPrivateKey) || string.IsNullOrEmpty(store.PublicKeyB64))
        {
            var (priv, pub) = WebPushCrypto.GenerateVapidKeyPair();
            store.ProtectedPrivateKey = protector.Protect(Convert.ToBase64String(priv));
            store.PublicKeyB64 = WebPushCrypto.B64UrlEncode(pub);
            SaveStore(store);
        }
        return store;
    }

    private void SaveStore(Store store)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var tmp = filePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(store, new JsonSerializerOptions { WriteIndented = true }));
        if (!OperatingSystem.IsWindows())
            try { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
        File.Move(tmp, filePath, overwrite: true);
    }

    private static string EndpointHost(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var u) ? u.Host : "ukendt";
}
