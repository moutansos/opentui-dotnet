# Bbt.OpenTui.Ssh

Host an OpenTUI application for interactive SSH clients. Install
`Bbt.OpenTui.Ssh` **0.2.0** and the matching `Bbt.OpenTui` **0.2.0** from the
same feed. The SSH package has no native assets of its own; it uses the core
package's pinned OpenTUI **0.8.4**, checked ABI **2**, on the same Linux targets.
Use .NET 10 with the JIT. Trimming and NativeAOT are unsupported: the SSH
dependency discovers services and constructs protocol messages by reflection.

## Mount an application

```csharp
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Ssh;

await using var server = SshApplicationServer.Listen(new()
{
    HostKeyPem = File.ReadAllText("host.pem"),
    AuthorizedKeys = File.ReadLines("client.pub"),
    IdleTimeout = TimeSpan.FromMinutes(10),
}, session =>
{
    var renderer = session.Renderer;
    renderer.Root.Add(new TextRenderable(renderer.Context) { Content = "Hello over SSH. Press q to exit." });
    renderer.KeyDown += (_, key) => { if (key.Key == "q") session.End(); };
});

Console.WriteLine($"[{server.LocalEndPoint.Address}]:{server.LocalEndPoint.Port} {server.HostPublicKey}");
await server.Completion;
```

The default endpoint is `127.0.0.1:2222` (port `0` requests an ephemeral port).
`HostKeyPem` is required: provide an unencrypted RSA private key (2048 bits or
larger) or an ECDSA NIST P-256/P-384 private key in SEC1, PKCS#1 (RSA) or PKCS#8
PEM, as appropriate for the key. `HostPublicKey` is the public entry to pin in
`known_hosts`; `HostKeyFingerprint` is its OpenSSH-style `SHA256:` fingerprint.
`Logger` receives listener and application lifecycle messages and failures. Set
`StartupBanner = false` to suppress the startup log with the endpoint and
fingerprint. The package does not emit a pre-authentication SSH message banner.

`AuthenticatePassword(username, password)` and `AuthorizePublicKey(key)` are
synchronous policies that run on the connection's SSH worker. At least one
authentication policy or a nonempty `AuthorizedKeys` allowlist is required.
Keep policy callbacks bounded: a timeout or shutdown stops further admissions
and closes the waiting transport, but the connection slot and `StopAsync` wait
for an already-admitted callback to return.
Exceptions in a policy reject the attempt without logging credential material.
The public-key policy runs only after proof of possession. A plain authorized-key
line (`ssh-rsa` or `ecdsa-sha2-nistp256/384`, base64 blob, optional comment) is
snapshotted when the listener starts; blank lines and `#` comments are ignored,
and key options are rejected. An allowlist match admits the key for any SSH
username. For a username-to-key policy, use only `AuthorizePublicKey` and check
both fields. The username is a client claim, and no system account is involved.

## Terminal and lifetime

- Only one `session` channel per connection may enter the application, through
  the SSH `shell` request. Command execution, subsystems, agent/X11 forwarding and
  TCP forwarding are unavailable. A Context is created only when the authenticated
  channel starts the application. `MaxConnections` (32 by default) also counts
  connections waiting to authenticate or start the application. `StartupTimeout`
  bounds that wait (15 seconds by default).
- The mount callback runs on a dedicated Context owner before client input is
  delivered. It configures the app and returns. Use the normal `CliRenderer`
  events and `Post`/`InvokeAsync` to access the tree. `Closing` lets the app release
  its own resources on the owner. Keep synchronous policies, mount and owner
  callbacks short. `Completion` and `StopAsync` are awaited outside owner callbacks.
- Remote mode is explicit. Raw channel bytes go through the checked native input
  parser. The native viewport applies cell resizes in presentation order. No-PTY
  clients start at 80×24; columns/rows are independently capped at 500×200. Only
  `TERM` (from PTY) and the optional `COLORTERM`, `TERM_PROGRAM`, and
  `TERM_PROGRAM_VERSION` hints go to capability detection. They never set the
  process environment. Pixel dimensions and PTY modes are unused.
- Input is buffered up to the SSH receive window (1 MiB) and 256 queued packets.
  Input acknowledgements follow owner handoff; a peer that overruns the queue
  loses the channel. Adjacent pending resizes coalesce; input between two resize
  requests stays between their handoffs. A resize that did not reach the owner
  before suspend is handed off again before later input on resume. The renderer
  retains resizes it already accepted, including any still waiting to apply.
- The checked Session owns terminal setup, frames, raw writes through
  `Renderer.Context.Session.Write`, and terminal restoration. They share its
  default 1 MiB output budget with 4 KiB reserved for terminal control. A copied
  ticket (at most 16 KiB) is acknowledged on the Context owner after it clears
  the SSH send window and its packets have reached the local TCP transport. There is no application
  output queue. An oversized raw write or a full queue is rejected by the
  checked Session without admitting a partial write.
- The input half-close (SSH EOF) drains admitted input then ends the run, keeping
  the channel writable through restoration. When the peer sends SSH channel close,
  the server cancels the pending output and replies with channel close. A packet already
  being written can finish so the transport can carry the reply. `End` and server shutdown attempt
  restoration before closing; a stuck send fails within `OutputTimeout` (five
  seconds by default and at most five seconds). Shutdown joins renderer, Context
  and transport teardown. `IdleTimeout` (input inactivity) and `SessionLifetime`
  (absolute) are off unless configured.

## Run the sandbox with OpenSSH

Use throwaway keys in a private temporary directory:

```sh
work=$(mktemp -d)
ssh-keygen -q -t ecdsa -b 256 -m PEM -N '' -f "$work/host.pem"
ssh-keygen -q -t ecdsa -b 256 -N '' -f "$work/client"
awk '{ print "[127.0.0.1]:2222", $1, $2 }' "$work/host.pem.pub" > "$work/known_hosts"
dotnet run --project Bbt.OpenTui.Sandbox -- --ssh "$work/host.pem" "$work/client.pub"
```

Connect from another terminal with `work` set to the same directory:

```sh
ssh -F /dev/null -tt -i "$work/client" -o IdentitiesOnly=yes -o StrictHostKeyChecking=yes \
    -o UserKnownHostsFile="$work/known_hosts" -o GlobalKnownHostsFile=/dev/null -p 2222 demo@127.0.0.1
```

Type a key or resize the terminal to see it update. Open a second client to see
independent state. Press `q` to end one session or Ctrl+C at the sandbox prompt
to stop the listener.

## Runtime and dependency choices

The behavioral reference is [`@opentui/ssh` at `d4a2af24`][pin]. The .NET API
mounts a C# application on the native Context owner and uses the existing
managed Session's output and shutdown limits. It requires authentication and
an explicit host key; upstream also supports SSH `none`, keyboard-interactive,
automatic Ed25519 key generation, middleware, and multiple channels per
connection. This package does not expose those features. The remote host uses
the alternate screen without process stdio capture or signal interception.

- [`Microsoft.DevTunnels.Ssh` 3.12.42][nuget] is an MIT-licensed managed SSH
  server/client library. The published package declares `netstandard2.1` and
  `net48` and no NuGet dependencies; .NET 10 selects `netstandard2.1`. Its
  August 24, 2026 package points to [`e65278d`][release], which verifies public-key
  signatures before the signed-attempt callback. The repository is active:
  November 2026 changes include C# send-window synchronization and CI updates.
  The optional OpenTUI package also uses the repo's existing
  `Microsoft.Extensions.Logging.Abstractions` dependency.
- The released SSH library can queue channel messages during rekey, before
  `SendAsync` completes. Each copied ticket is followed by an ordered no-reply
  `keepalive@openssh.com` request. The host waits until the outgoing serializer
  reaches that marker and the socket flush follows the packet and authentication
  tag writes. This uses the same rekey FIFO as the data. It costs one SSH packet
  per ticket and measures local socket delivery, without a peer response. The package does not
  enable reconnect, forwarding services, or CBC ciphers.
- The pinned library sends a stray channel-close message when its default
  channel-open hook rejects a request, and does not reply to a peer channel close.
  The host uses the public session message handler to reject unsupported opens
  before channel construction and sends one reciprocal close while the TCP
  transport is still open. These paths are covered by the SSH loopback tests.
- The published version predates upstream's [send-window synchronization fix][window]:
  its sender and receive loop update one counter without a lock, so a concurrent
  window update can lose or invent send credit. The host keeps the credit itself.
  The receive loop only queues updates, and the single sender applies them to the
  library between writes. Delivery deadlines remain for peers that stop reading.
- This version also rejects a key exchange that the peer starts first, and so does
  upstream `main` as of January 2027. OpenSSH with a small `RekeyLimit` triggers it
  (`Key exchange not started`). When the peer's request arrives, the host makes the
  library start its own half first. There is no public API for that, so
  `PeerKeyExchange.cs` uses four private members of 3.12.42. The exact package pin
  keeps them valid; recheck or delete that file when changing the pin. The tests
  cover peer-initiated exchanges, including OpenSSH with `RekeyLimit=16K`.
  Only authenticated peers can start an exchange, and the session ends if they
  don't finish it within `OutputTimeout`.
- `SSH.NET` is a client. `FxSsh` is an active MIT server alternative, but its
  1.5.0 package targets .NET 11, and its 1.4.0 package targets .NET 8 and runs
  public-key policy before verification. Dev Tunnels exposes separate probe and
  verified-attempt events and cancellable channel sends on the repository's
  runtime.

`dotnet test Bbt.OpenTui.Tests -c Release --filter FullyQualifiedName~SshApplicationServerTests`
exercises loopback SSH with pinned ephemeral keys. The package verifier's
`--ssh-only <exact.nupkg> <root>` mode checks the archive and runs an isolated
JIT loopback consumer.

[pin]: https://github.com/anomalyco/opentui/tree/d4a2af24ba50636da5f222367f91746a1bf89644/packages/ssh
[nuget]: https://www.nuget.org/packages/Microsoft.DevTunnels.Ssh/3.12.42
[release]: https://github.com/microsoft/dev-tunnels-ssh/commit/e65278de0bf73b7730d82a9469714677f5fc496a
[window]: https://github.com/microsoft/dev-tunnels-ssh/commit/e092a143bc196f9d4cbbcb26cafb15fee15cac4b
