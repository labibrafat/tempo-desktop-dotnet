using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TempoDesktop.Helpers;
using TempoDesktop.Services;
using Xunit;

namespace TempoDesktop.Tests;

public class SecurityTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;

    public SecurityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tempo_sec_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, "config.json");
    }

    [Fact]
    public void TokenProtector_RoundTrip_EncryptsAndDecrypts()
    {
        const string token = "57e8265540ee1f9ae9a6597a5909162888689ac6a338f440245b8bb6307764bb";
        string protectedVal = TokenProtector.Protect(token);

        Assert.True(TokenProtector.IsProtected(protectedVal));
        Assert.NotEqual(token, protectedVal);
        Assert.DoesNotContain(token, protectedVal);
        Assert.Equal(token, TokenProtector.Unprotect(protectedVal));
    }

    [Fact]
    public void TokenProtector_LegacyPlaintext_PassesThrough()
    {
        const string legacy = "abcdef1234567890abcdef1234567890";
        Assert.False(TokenProtector.IsProtected(legacy));
        Assert.Equal(legacy, TokenProtector.Unprotect(legacy));
    }

    [Fact]
    public void TokenProtector_Empty_ReturnsEmpty()
    {
        Assert.Equal("", TokenProtector.Protect(""));
        Assert.Equal("", TokenProtector.Unprotect(""));
    }

    [Fact]
    public void ConfigService_MigratesPlaintextTokenToDpapiOnLoad()
    {
        const string rawToken = "c8eb1f5ddf25210e9d6a41448cf9a6f6d3292aad4f3f2de15124ce928b5bc504";
        File.WriteAllText(_configPath, JsonSerializer.Serialize(new
        {
            paired = true,
            phone_ip = "192.168.1.50",
            phone_port = 8765,
            auth_token = rawToken
        }));

        var svc = new ConfigService(_configPath);
        // In memory stays plaintext for signing
        Assert.Equal(rawToken, svc.Config.AuthToken);

        // On disk is now DPAPI-encrypted
        string diskJson = File.ReadAllText(_configPath);
        Assert.DoesNotContain(rawToken, diskJson);
        Assert.Contains("dpapi:", diskJson);

        // Reloading returns identical plaintext token
        var reloaded = new ConfigService(_configPath);
        Assert.Equal(rawToken, reloaded.Config.AuthToken);
        Assert.True(reloaded.Config.IsPaired);
    }

    [Fact]
    public void EcdhHelper_TwoPartiesDeriveIdenticalAuthToken()
    {
        using var desktop = EcdhHelper.GenerateKeyPair();
        using var phone = EcdhHelper.GenerateKeyPair();

        string desktopPubB64 = EcdhHelper.ExportPublicKeySec1Base64Url(desktop);
        string phonePubB64 = EcdhHelper.ExportPublicKeySec1Base64Url(phone);

        using var importedDesktopPub = EcdhHelper.ImportPublicKeySec1Base64Url(desktopPubB64);
        using var importedPhonePub = EcdhHelper.ImportPublicKeySec1Base64Url(phonePubB64);

        Assert.NotNull(importedDesktopPub);
        Assert.NotNull(importedPhonePub);

        string desktopToken = EcdhHelper.DeriveAuthToken(desktop, importedPhonePub);
        string phoneToken = EcdhHelper.DeriveAuthToken(phone, importedDesktopPub);

        Assert.Equal(64, desktopToken.Length);
        Assert.Equal(desktopToken, phoneToken);
    }

    [Fact]
    public void HmacSigner_VerifySignature_ValidAndInvalid()
    {
        const string token = "0123456789abcdef0123456789abcdef";
        const string body = "{\"ok\":true}";
        var headers = HmacSigner.SignRequest(token, body);

        string signedMsg = $"{body}\n{headers["X-Tempo-Timestamp"]}\n{headers["X-Tempo-Nonce"]}";
        Assert.True(HmacSigner.VerifySignature(token, signedMsg, headers["X-Tempo-Signature"]));
        Assert.False(HmacSigner.VerifySignature(token, signedMsg + "x", headers["X-Tempo-Signature"]));
        Assert.False(HmacSigner.VerifySignature(token, signedMsg, "deadbeef"));
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("192.168.1.50", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.16.1.10", true)]
    [InlineData("169.254.1.2", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("1.1.1.1", false)]
    [InlineData("203.0.113.5", false)]
    [InlineData("not-an-ip", false)]
    public void LanHelper_IsLocalOrPrivateIpv4(string ip, bool expected)
    {
        Assert.Equal(expected, LanHelper.IsLocalOrPrivateIpv4(ip));
    }

    [Theory]
    [InlineData("192.168.1.50", 8765, true)]
    [InlineData("127.0.0.1", 8765, true)]
    [InlineData("10.0.0.5", 8765, true)]
    [InlineData("172.16.1.10", 8765, true)]
    [InlineData("169.254.1.2", 8765, true)]
    [InlineData("8.8.8.8", 8765, false)]
    [InlineData("169.254.169.254", 80, false)]
    [InlineData("169.254.169.254", 8765, false)]
    [InlineData("evil.com", 8765, false)]
    [InlineData("192.168.1.50", 0, false)]
    [InlineData("192.168.1.50", 70000, false)]
    [InlineData("", 8765, false)]
    [InlineData("0.0.0.0", 8765, false)]
    public void LanHelper_IsSafeSyncTarget(string ip, int port, bool expected)
    {
        Assert.Equal(expected, LanHelper.IsSafeSyncTarget(ip, port));
    }

    private sealed class CountingHttpMessageHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    [Theory]
    [InlineData("8.8.8.8", 8765)]
    [InlineData("169.254.169.254", 80)]
    public async Task SyncClientService_BlocksUnsafePhoneTargets_WithoutSendingHttpRequest(string ip, int port)
    {
        var configService = new ConfigService(_configPath);
        configService.Update(c =>
        {
            c.Paired = true;
            c.PhoneIp = ip;
            c.PhonePort = port;
            c.AuthToken = "0123456789abcdef0123456789abcdef";
            c.AutoDiscover = false;
        });

        string dbPath = Path.Combine(_tempDir, $"queue_{Guid.NewGuid():N}.db");
        var db = new DatabaseService(dbPath);
        db.Enqueue("Test Song", "Test Artist", "Test Album", 180000, 120000, "Spotify");

        using var handler = new CountingHttpMessageHandler();
        using var httpClient = new HttpClient(handler);
        var sync = new SyncClientService(configService, db, new PhoneDiscoveryService(), httpClient);

        var battery = await sync.GetBatteryInfoAsync();
        Assert.Equal((-1, false, false), battery);
        Assert.False(await sync.CheckPhoneAliveAsync());

        var (syncedCount, statusMsg) = await sync.SyncBatchAsync(bypassSettleWindow: true);
        Assert.Equal(0, syncedCount);
        Assert.Contains("Blocked unsafe", statusMsg);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task PairingService_InvalidSignature_DoesNotPolluteNonceCache()
    {
        int port = GetFreePort();
        var configService = new ConfigService(_configPath);
        using var pairing = new PairingService(configService, port);
        pairing.PrepareForPairing(useLegacyV2: false);

        using var phoneKey = EcdhHelper.GenerateKeyPair();
        string phonePubB64 = EcdhHelper.ExportPublicKeySec1Base64Url(phoneKey);
        using var desktopPub = EcdhHelper.ImportPublicKeySec1Base64Url(pairing.CurrentPublicKeyBase64Url)!;
        string sharedToken = EcdhHelper.DeriveAuthToken(phoneKey, desktopPub);

        string body = JsonSerializer.Serialize(new
        {
            phone_ip = "192.168.0.5",
            phone_port = 8765,
            device_name = "Pixel Nonce",
            phone_pub_key = phonePubB64
        });
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        var hdrs = HmacSigner.SignRequest(sharedToken, body);

        // First request: valid nonce/timestamp/bearer, TAMPERED signature -> 401
        string badSigReq =
            "POST /api/pair/confirm HTTP/1.1\r\n" +
            "Host: 127.0.0.1\r\n" +
            "Content-Type: application/json\r\n" +
            $"Authorization: {hdrs["Authorization"]}\r\n" +
            "X-Tempo-Signature: deadbeef\r\n" +
            $"X-Tempo-Timestamp: {hdrs["X-Tempo-Timestamp"]}\r\n" +
            $"X-Tempo-Nonce: {hdrs["X-Tempo-Nonce"]}\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n\r\n" +
            body;

        string badResp = await SendRawHttpAsync(port, badSigReq);
        Assert.StartsWith("HTTP/1.1 401", badResp);
        Assert.False(configService.Config.IsPaired);

        // Second request: SAME nonce/timestamp with VALID signature -> 200
        string goodSigReq =
            "POST /api/pair/confirm HTTP/1.1\r\n" +
            "Host: 127.0.0.1\r\n" +
            "Content-Type: application/json\r\n" +
            $"Authorization: {hdrs["Authorization"]}\r\n" +
            $"X-Tempo-Signature: {hdrs["X-Tempo-Signature"]}\r\n" +
            $"X-Tempo-Timestamp: {hdrs["X-Tempo-Timestamp"]}\r\n" +
            $"X-Tempo-Nonce: {hdrs["X-Tempo-Nonce"]}\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n\r\n" +
            body;

        string okResp = await SendRawHttpAsync(port, goodSigReq);
        Assert.StartsWith("HTTP/1.1 200", okResp);
        Assert.True(configService.Config.IsPaired);
    }

    [Fact]
    public async Task PairingService_RateLimitsExcessiveRequests()
    {
        int port = GetFreePort();
        var configService = new ConfigService(_configPath);
        using var pairing = new PairingService(configService, port);
        pairing.PrepareForPairing(useLegacyV2: false);

        const string unauthBody = "{\"phone_ip\":\"192.168.0.5\",\"phone_port\":8765}";
        string req =
            "POST /api/pair/confirm HTTP/1.1\r\n" +
            "Host: 127.0.0.1\r\n" +
            "Content-Type: application/json\r\n" +
            $"Content-Length: {Encoding.UTF8.GetByteCount(unauthBody)}\r\n\r\n" +
            unauthBody;

        for (int i = 0; i < 20; i++)
        {
            string resp = await SendRawHttpAsync(port, req);
            Assert.False(resp.StartsWith("HTTP/1.1 429"), $"Unexpected 429 on request {i + 1}");
        }

        string limitedResp = await SendRawHttpAsync(port, req);
        Assert.StartsWith("HTTP/1.1 429", limitedResp);
    }

    [Fact]
    public async Task PairingService_ConcurrentValidCallbacks_OnlyOneSucceeds()
    {
        int port = GetFreePort();
        var configService = new ConfigService(_configPath);
        using var pairing = new PairingService(configService, port);
        pairing.PrepareForPairing(useLegacyV2: false);

        int succeededCount = 0;
        pairing.PairingSucceeded += _ => Interlocked.Increment(ref succeededCount);

        using var phoneKey = EcdhHelper.GenerateKeyPair();
        string phonePubB64 = EcdhHelper.ExportPublicKeySec1Base64Url(phoneKey);
        using var desktopPub = EcdhHelper.ImportPublicKeySec1Base64Url(pairing.CurrentPublicKeyBase64Url)!;
        string sharedToken = EcdhHelper.DeriveAuthToken(phoneKey, desktopPub);

        var tasks = new List<Task<string>>();
        for (int i = 0; i < 4; i++)
        {
            string body = JsonSerializer.Serialize(new
            {
                phone_ip = "192.168.0.5",
                phone_port = 8765,
                device_name = $"Pixel Race {i}",
                phone_pub_key = phonePubB64
            });
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            var hdrs = HmacSigner.SignRequest(sharedToken, body);

            string req =
                "POST /api/pair/confirm HTTP/1.1\r\n" +
                "Host: 127.0.0.1\r\n" +
                "Content-Type: application/json\r\n" +
                $"Authorization: {hdrs["Authorization"]}\r\n" +
                $"X-Tempo-Signature: {hdrs["X-Tempo-Signature"]}\r\n" +
                $"X-Tempo-Timestamp: {hdrs["X-Tempo-Timestamp"]}\r\n" +
                $"X-Tempo-Nonce: {hdrs["X-Tempo-Nonce"]}\r\n" +
                $"Content-Length: {bodyBytes.Length}\r\n\r\n" +
                body;

            tasks.Add(SendRawHttpAsync(port, req));
        }

        string[] responses = await Task.WhenAll(tasks);
        Assert.Equal(1, responses.Count(r => r.StartsWith("HTTP/1.1 200")));
        Assert.Equal(1, Volatile.Read(ref succeededCount));
        Assert.All(
            responses.Where(r => !r.StartsWith("HTTP/1.1 200")),
            r => Assert.True(string.IsNullOrEmpty(r) || r.StartsWith("HTTP/1.1 409"), $"Unexpected response: {r}"));
    }

    [Fact]
    public async Task PairingService_V3Callback_RejectsUnauthenticatedAndAcceptsValid()
    {
        int port = GetFreePort();
        var configService = new ConfigService(_configPath);
        using var pairing = new PairingService(configService, port);
        pairing.PrepareForPairing(useLegacyV2: false);

        string? pairedDevice = null;
        pairing.PairingSucceeded += name => pairedDevice = name;

        // 1. Unauthenticated callback -> 401
        const string unauthBody = "{\"phone_ip\":\"192.168.0.5\",\"phone_port\":8765}";
        string unauthResp = await SendRawHttpAsync(port,
            "POST /api/pair/confirm HTTP/1.1\r\n" +
            "Host: 127.0.0.1\r\n" +
            "Content-Type: application/json\r\n" +
            $"Content-Length: {Encoding.UTF8.GetByteCount(unauthBody)}\r\n\r\n" +
            unauthBody);
        Assert.StartsWith("HTTP/1.1 401", unauthResp);
        Assert.False(configService.Config.IsPaired);

        // 2. Oversized Content-Length -> 413
        string tooLargeResp = await SendRawHttpAsync(port,
            "POST /api/pair/confirm HTTP/1.1\r\n" +
            "Host: 127.0.0.1\r\n" +
            "Content-Length: 9999999\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 413", tooLargeResp);

        // 3. Valid v3 ECDH authenticated callback -> 200
        using var phoneKey = EcdhHelper.GenerateKeyPair();
        string phonePubB64 = EcdhHelper.ExportPublicKeySec1Base64Url(phoneKey);
        using var desktopPub = EcdhHelper.ImportPublicKeySec1Base64Url(pairing.CurrentPublicKeyBase64Url)!;
        string sharedToken = EcdhHelper.DeriveAuthToken(phoneKey, desktopPub);

        // Test public IP in phone_ip falls back to loopback remote IP (SSRF prevention)
        string body = JsonSerializer.Serialize(new
        {
            phone_ip = "8.8.8.8",
            phone_port = 8765,
            device_name = "Pixel Test",
            phone_pub_key = phonePubB64
        });
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        var hdrs = HmacSigner.SignRequest(sharedToken, body);

        string validReq =
            "POST /api/pair/confirm HTTP/1.1\r\n" +
            "Host: 127.0.0.1\r\n" +
            "Content-Type: application/json\r\n" +
            $"Authorization: {hdrs["Authorization"]}\r\n" +
            $"X-Tempo-Signature: {hdrs["X-Tempo-Signature"]}\r\n" +
            $"X-Tempo-Timestamp: {hdrs["X-Tempo-Timestamp"]}\r\n" +
            $"X-Tempo-Nonce: {hdrs["X-Tempo-Nonce"]}\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n\r\n" +
            body;

        string okResp = await SendRawHttpAsync(port, validReq);
        Assert.StartsWith("HTTP/1.1 200", okResp);
        Assert.DoesNotContain("Access-Control-Allow-Origin: *", okResp);
        Assert.True(configService.Config.IsPaired);
        Assert.Equal("Pixel Test", pairedDevice);
        Assert.Equal("127.0.0.1", configService.Config.PhoneIp); // public 8.8.8.8 rejected
        Assert.Equal(sharedToken, configService.Config.AuthToken);
    }

    private static int GetFreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private static async Task<string> SendRawHttpAsync(int port, string rawRequest)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var stream = client.GetStream();
        byte[] reqBytes = Encoding.UTF8.GetBytes(rawRequest);
        await stream.WriteAsync(reqBytes);
        await stream.FlushAsync();

        using var ms = new MemoryStream();
        byte[] buf = new byte[4096];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            while (true)
            {
                int n = await stream.ReadAsync(buf, cts.Token);
                if (n <= 0) break;
                ms.Write(buf, 0, n);
            }
        }
        catch { }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }
}
