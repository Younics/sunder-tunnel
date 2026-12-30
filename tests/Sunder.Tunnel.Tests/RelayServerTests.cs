using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Sunder.Tunnel.Tests;

// Exercise the public wire contract without referencing the server's codec or a Host.
public sealed class RelayServerTests
{
    private const string Protocol = "sunder-relay-v1";
    private const string Origin = "https://self.companion.invalid:7443";
    private const int BlockBytes = 16 * 1024;

    [Fact]
    public async Task Configuration_RejectsNonCanonicalOriginsBeforeAcceptingRequests()
    {
        await using var app = WebApplication.CreateBuilder().Build();
        var maximum = $"https://{new string('a', 63)}.{new string('b', 35)}.invalid";
        foreach (var invalid in new[]
                 {
                     "", "http://companion.invalid", "https://user@companion.invalid", "https://Companion.invalid",
                     "https://127.1", "https://*.invalid", "https://a_b.invalid", "https://café.invalid", "https://a..invalid",
                     "https://companion.invalid:0", "https://companion.invalid:443", "https://companion.invalid:0080",
                     Origin + "/", Origin + "?", Origin + "#fragment", Origin + "/route", Origin + "\n", maximum + "x",
                 })
            Assert.Throws<InvalidDataException>(() => RelayServer.Map(app, invalid));
        RelayServer.Map(app, maximum);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Registration_RequiresCredentialAndExactOriginAndBoundsBothDirections(bool http2)
        => WithRelayAsync(async (relay, token) =>
        {
            var credential = RandomNumberGenerator.GetBytes(32);
            var route = Convert.ToHexStringLower(SHA256.HashData(credential).AsSpan(0, 16));
            var listen = $"/{route}/listen";
            var dial = $"/{route}/connect";
            await relay.RejectAsync(dial, HttpStatusCode.ServiceUnavailable, token);
            await relay.RejectAsync(listen, HttpStatusCode.Forbidden, token, Origin);
            using var wrong = await relay.OpenAsync(listen, token);
            await SendAsync(wrong, RandomNumberGenerator.GetBytes(32), token);
            await DisconnectedAsync(wrong, token);
            await relay.RejectAsync(dial, HttpStatusCode.ServiceUnavailable, token);

            using var registered = await relay.OpenAsync(listen, token);
            await SendAsync(registered, credential, token);
            Assert.Equal(new byte[] { 1 }, await ReadAsync(registered, token));
            using var duplicate = await relay.OpenAsync(listen, token);
            await SendAsync(duplicate, credential, token);
            await DisconnectedAsync(duplicate, token);
            await relay.RejectAsync(dial, HttpStatusCode.Forbidden, token, "https://other.invalid");
            await relay.RejectAsync(dial + "?test", HttpStatusCode.BadRequest, token);
            await relay.RejectAsync(dial + "/", HttpStatusCode.BadRequest, token);
            await relay.RejectAsync(dial, HttpStatusCode.BadRequest, token, protocol: "unsupported");
            using var client = await relay.OpenAsync(dial, token, Origin, http2);
            Assert.Equal(new byte[] { 2 }, await ReadAsync(registered, token));
            await relay.RejectAsync(dial, HttpStatusCode.ServiceUnavailable, token);

            var data = RandomNumberGenerator.GetBytes(BlockBytes);
            await client.SendAsync(data.AsMemory(0, 17), WebSocketMessageType.Binary, false, token);
            await SendAsync(client, data.AsMemory(17), token);
            Assert.Equal(data, await ReadAsync(registered, token));
            await SendAsync(registered, data, token);
            Assert.Equal(data, await ReadAsync(client, token));
            await SendAsync(http2 ? registered : client, new byte[BlockBytes + 1], token);
            await DisconnectedAsync(registered, token);
            await DisconnectedAsync(client, token);
        });

    [Fact]
    public Task InvalidMessage_ClosesOnlyItsPairAndLeavesNewRegistrationUsable()
        => WithRelayAsync(async (relay, token) =>
        {
            // Fixed public test vector for the 32-byte all-zero registration.
            const string route = "/66687aadf862bd776c8fc18b8e9f8e20";
            using var first = await relay.OpenAsync(route + "/listen", token);
            await SendAsync(first, new byte[32], token);
            Assert.Equal(new byte[] { 1 }, await ReadAsync(first, token));
            using var peer = await relay.OpenAsync(route + "/connect", token);
            Assert.Equal(new byte[] { 2 }, await ReadAsync(first, token));
            using var next = await relay.OpenAsync(route + "/listen", token);
            await SendAsync(next, new byte[32], token);
            Assert.Equal(new byte[] { 1 }, await ReadAsync(next, token));
            await peer.SendAsync("text"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, token);
            await DisconnectedAsync(first, token);
            using var second = await relay.OpenAsync(route + "/connect", token);
            Assert.Equal(new byte[] { 2 }, await ReadAsync(next, token));
            await SendAsync(second, new byte[] { 42 }, token);
            Assert.Equal(new byte[] { 42 }, await ReadAsync(next, token));
        });

    private static ValueTask SendAsync(WebSocket socket, ReadOnlyMemory<byte> data, CancellationToken token)
        => socket.SendAsync(data, WebSocketMessageType.Binary, true, token);

    private static async Task<byte[]> ReadAsync(WebSocket socket, CancellationToken token)
    {
        var buffer = new byte[BlockBytes];
        var length = 0;
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(length), token);
            if (result.MessageType == WebSocketMessageType.Close) throw new EndOfStreamException();
            Assert.Equal(WebSocketMessageType.Binary, result.MessageType);
            length += result.Count;
            if (result.EndOfMessage) return buffer[..length];
            Assert.InRange(length, 1, BlockBytes - 1);
        }
    }

    private static async Task DisconnectedAsync(WebSocket socket, CancellationToken token)
    {
        var error = await Record.ExceptionAsync(() => ReadAsync(socket, token));
        Assert.True(error is WebSocketException or EndOfStreamException, $"Unexpected read result: {error}");
    }

    private sealed class Relay(Uri address, HttpMessageInvoker transport)
    {
        public async Task<ClientWebSocket> OpenAsync(string path, CancellationToken token,
            string? origin = null, bool http2 = false)
        {
            var socket = new ClientWebSocket();
            socket.Options.AddSubProtocol(Protocol);
            if (origin is not null) socket.Options.SetRequestHeader("Origin", origin);
            if (http2)
            {
                socket.Options.HttpVersion = HttpVersion.Version20;
                socket.Options.HttpVersionPolicy = HttpVersionPolicy.RequestVersionExact;
            }
            try
            {
                await socket.ConnectAsync(new Uri(address, path), transport, token);
                Assert.Equal(Protocol, socket.SubProtocol);
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        public async Task RejectAsync(string path, HttpStatusCode status, CancellationToken token,
            string? origin = null, string protocol = Protocol)
        {
            using var socket = new ClientWebSocket();
            socket.Options.CollectHttpResponseDetails = true;
            socket.Options.AddSubProtocol(protocol);
            if (origin is not null) socket.Options.SetRequestHeader("Origin", origin);
            await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(new Uri(address, path), transport, token));
            Assert.Equal(status, socket.HttpStatusCode);
        }
    }

    private static async Task WithRelayAsync(Func<Relay, CancellationToken, Task> test)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        var now = DateTimeOffset.UtcNow;
        using var generated = request.CreateSelfSigned(now.AddMinutes(-1), now.AddMinutes(10));
        // Schannel needs a named key for the loopback HTTPS server. The default
        // import gives it a temporary key that is deleted on disposal.
        using var windows = OperatingSystem.IsWindows()
            ? X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null)
            : null;
        var certificate = windows ?? generated;
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(certificate)));
        await using var app = builder.Build();
        RelayServer.Map(app, Origin);
        using var pinned = new HttpMessageInvoker(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            SslOptions = { RemoteCertificateValidationCallback = (_, peer, _, _) => certificate.Equals(peer) },
        });
        await app.StartAsync(timeout.Token);
        try
        {
            var address = new UriBuilder(Assert.Single(app.Urls)) { Scheme = "wss" }.Uri;
            await test(new(address, pinned), timeout.Token);
        }
        finally
        {
            using var drain = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await app.StopAsync(drain.Token);
        }
    }
}
