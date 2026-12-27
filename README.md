# Sunder Tunnel

Sunder Tunnel is a self-hostable WebSocket relay for [Sunder](https://github.com/Younics/sunder-core).
It matches an outbound connection from a Host with a connection from a Desktop
or Browser companion. Both ends authenticate each other and encrypt application
traffic inside the WebSockets. The Host owns enrollment and revocation.

**Preview:** local Desktop works offline with remote access disabled. Running
the relay alone does not enable access to a Host.

## Build and test

Use the .NET SDK pinned in [global.json](global.json). The server and its tests
build independently of Sunder Core.

```sh
dotnet restore Sunder.Tunnel.slnx --locked-mode
dotnet test Sunder.Tunnel.slnx -c Release --no-restore
dotnet publish src/Sunder.Tunnel -c Release --no-restore -o artifacts/tunnel
```

The tests use temporary certificates and loopback sockets. They cover HTTP/1.1
upgrade and HTTP/2 extended CONNECT, origin checks, registration, reconnect,
fragmentation, message limits and isolation between connections.

[Tunnel validation](.github/workflows/tunnel-validation.yml) runs on pull
requests to `main`, pushes to `main` and manual dispatch. It checks the locked
restore, runs the tests and verifies a Release publish in temporary storage.
The workflow has read-only access and requires no secrets.

## Self-hosting

1. Choose a single HTTPS origin. Use lower-case ASCII DNS labels and an
   optional non-default port. Omit credentials, trailing slash, path, query and
   fragment. The limit is 115 characters. The default `https://companion.invalid`
   is a reserved example.
2. Set `SUNDER_COMPANION_ORIGIN` to that exact origin for Tunnel, the Supervisor
   and Desktop before startup. Keep the Browser application under the same
   origin and deliver it separately from a trusted source. The relay serves no
   static files. Use a compatible Core build with the same `sunder-relay-v1`
   protocol. Enable remote access and approve device pairing locally.
3. Configure a [Kestrel HTTPS endpoint](https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/endpoints)
   with your certificate. Run `dotnet artifacts/tunnel/Sunder.Tunnel.dll`.
   Accept only secure WebSocket requests on the two paths below. Preserve the
   raw path and `Origin` header. Never expose Host management endpoints.
4. Send both sides of each route to the same process. A restart drops the
   in-memory registrations and pairs. An open Host registers again.

Before allowing shared access, limit registration and connection rates at
ingress. Anyone can generate a fresh route. Disable logging of request paths,
headers and bodies. Keep pairing links and credentials out of logs.

## Wire protocol

Both clients offer just `sunder-relay-v1`. No query parameters are accepted.

| Path | Who connects | Behavior |
| --- | --- | --- |
| `/<route>/listen` | Host, without `Origin` | Send a random 32-byte registration credential as the first binary message. Expect `01` on registration and `02` on a match, each a single binary byte. |
| `/<route>/connect` | Companion | A Browser must send the configured `Origin`. Native clients omit it. Each successful connection consumes one waiting registration. No waiting Host returns HTTP 503. |

`<route>` is the first 16 bytes of SHA-256 of the credential, encoded as
32 lowercase hexadecimal characters. A second waiting socket cannot displace
the first. The Host can register again while earlier pairs stay connected.
Registration has a ten-second deadline and a waiting socket expires after
five minutes. The server allows 512 registrations including active pairs, up
to 73 per route. Matched peers exchange nonempty binary messages of at most
16 KiB. Each direction finishes a write before reading the next message.

The relay sees the route, registration credential, network addresses, message
sizes and timing. It can interrupt or redirect traffic. A registration
credential lets its holder receive connections for one route. Inside the
transport the Host and companion use TLS 1.3 with pinned keys. Only the Host
can approve a new device. Anyone who can replace the Browser application could
read decrypted data, so protect the application publisher independently.

## License

[GNU GPL v3](LICENSE)
