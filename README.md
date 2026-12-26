# Reza PC Bridge

A small local Windows app by Samdsr0971 for checking his own PC.
One EXE, double-click, nothing else to install (uses the .NET Framework
that already ships with Windows 11).

## What it shows

- CPU model, usage and temperature when the PC reports it
- RAM used / total
- GPU name, disk free space, local network IP
- Top processes by memory
- Screenshot button (saves a PNG on the Desktop)
- File / folder info picker
- Run a command you type yourself and see the output
- Export Report (plain text file)
- Optional "Start with Windows" toggle, off by default
- Log panel + `Reza-PC-Bridge.log` on Desktop: connect/disconnect, requests, commands, errors with timestamps; Open Log File button
- Connect button (v1.1.1): listener binds all interfaces (http://+:8765/), shows the Tailscale IP (100.x) when present else LAN IP:8765 and a one-time code; local HTTP only while connected, token required for /status, /report, /screenshot; /command only if "Allow Commands" is checked (off by default). Disconnect stops it and invalidates the code.

## Privacy

Visible window only. No stealth, no hidden mode. Nothing listens until
Reza presses Connect; then only requests with the shown code are answered
on the local network. Disconnect stops the listener.

## Build

GitHub Actions compiles `Program.cs` with the Windows C# compiler and
publishes `RezaPcBridge.exe` as an artifact and, on a version tag, as a
Release asset.


## v1.2.0 - AnyDesk-style ideas (clean-room)

- Permanent Bridge ID (`REZA-PC-xxxx`, stored in HKCU\Software\RezaPcBridge) + rotating session code on every Connect.
- Accept prompt: first request of a session pops up on Reza's PC - Accept/Reject, with the chosen profile. Nothing runs before Accept.
- Permission profiles: **View** (status/report/screenshot), **Control** (+ /command), **Files** (+ /files /file /upload /clipboard), **Full** (all). Default View.
- Outbound relay mode (works with NordVPN on): the PC dials OUT over HTTPS and polls a relay, so no inbound port/firewall/NAT is needed - this is why AnyDesk works behind VPN. If the direct listener fails, relay-only mode still starts.
- Log panel + Desktop `Reza-PC-Bridge.log`: connect, accept/reject, every request, commands, file transfers, relay errors. The code itself is never logged.

### Relay protocol (server side still to deploy)

The client is implemented; a relay server must be deployed before relay mode can connect end-to-end. Protocol:

- `GET {relay}/bridge/poll?id=REZA-PC-xxxx` with headers `X-Bridge-Id`, `X-Bridge-Code` -> `204`/empty, or JSON `{"id":"req1","path":"/status","query":"","bodyBase64":""}`
- `POST {relay}/bridge/result?id=REZA-PC-xxxx&req=req1&status=200` with same headers, body = raw result bytes.
- Muse side enqueues a request for an ID+code and waits for the result. Relay must be HTTPS (client refuses plain HTTP except localhost).

### Why not Supabase `disng` directly?

The free Supabase project's publishable key is public by design. A command queue readable/writable with that key would let anyone who extracts it inject commands to Reza's PC - the rotating code + Accept prompt reduce but do not remove that risk if the queue itself is open. Safe Supabase route: a table with RLS denying anon access + an Edge Function holding the service key that verifies the rotating code (hashed) before enqueue/poll. That needs dashboard/SQL access to create, so it is documented here rather than hard-coding the publishable key into a command channel. Until then, direct/Tailscale mode works as in v1.1.1 (NordVPN off), and relay mode works against any HTTPS server implementing the protocol above.

## v1.2.3 - Black Gold, AnyDesk-style

- New black & gold design: your Bridge ID big in the middle, the session
  code under it, one gold Connect button - like AnyDesk, but there is no
  remote-address field to fill in; Muse only needs the ID + code shown.
- Responsive scaling: maximizing the window scales the whole menu (cards,
  fonts, buttons, log) together instead of leaving it small in the corner.
- New gold bridge icon (black disc, gold arc, green connection dots).
- Relay URL field hidden (default Supabase relay stays built in).

## v1.2.2 - relay TLS fix

- Root cause of "enqueue pending, PC never sees it": built with the old csc.exe (no target-framework attribute), .NET defaulted to TLS 1.0 and Supabase refuses TLS < 1.2, so every relay poll failed - and the failure was silently swallowed. v1.2.2 forces TLS 1.2 in Main() and logs relay poll errors (throttled) instead of hiding them.

## v1.2.1 - free secure relay (Supabase Edge Function)

- Default relay URL is now Reza's own free Supabase project:
  `https://lbkfmpxuiqyielsitslq.supabase.co/functions/v1/reza-bridge-relay`
- Relay server code lives in `relay/` in this repo: an Edge Function plus
  an RLS-locked queue table (no policies, anon key cannot touch it).
  Requests are keyed by SHA-256(bridge ID + rotating code); the code is
  never stored and a wrong code cannot inject into the PC's session.
- One-time deploy from Reza's signed-in Supabase dashboard (run the SQL,
  create the function, Verify JWT off) - steps in `relay/README.md`.
  Until that deploy is done the relay URL returns 404 and the client
  keeps polling harmlessly; direct/Tailscale mode is unaffected.

## v1.2.4 - fast screenshot through the relay

- Root cause of the relay HTTP 500 on `/screenshot` and `/file`: the Edge
  Function spread a 32 KB byte chunk into `String.fromCharCode(...)` while
  base64-encoding the result, which crashed on binary results while small
  text results (`/status`, `/command`) worked.
- Relay now encodes in safe 8 KB chunks, keeps the result content type
  (`image/jpeg`, `application/octet-stream`, ...) and returns raw bytes
  with that type. Result cap 4 MB. **The Edge Function must be redeployed**
  for this fix to go live (Supabase dashboard -> Edge Functions ->
  reza-bridge-relay -> paste `relay/supabase/functions/reza-bridge-relay/index.ts`,
  Verify JWT off).
- `/screenshot` now returns a small JPEG (default 960 px wide, quality 70;
  `?w=1280&q=80` to change, clamped) instead of a full-screen PNG, so a
  monitoring shot is ~100 KB and arrives in seconds.
- `/file` refuses files over 4 MB with a clear 413 instead of dying in the
  relay. Relay polling tightened from 1 s to 300 ms.

## v1.2.5 - hear the game sound (/audio)

- New `/audio?seconds=5` endpoint (1-15 s, default 5): records what the PC
  itself is playing - game sound, video, music - with WASAPI loopback on
  the default output device. No microphone, nothing extra to install.
- Returns a 16 kHz mono 16-bit WAV (~160 KB for 5 s), small enough for the
  relay's 4 MB result cap. Same gate as `/screenshot`: the session Accept
  prompt must have been approved, and every profile (View and up) may use it.
- Relay: `/audio` added to the allowed paths. **The Edge Function must be
  redeployed** for relay mode to accept it (Supabase dashboard -> Edge
  Functions -> reza-bridge-relay -> paste
  `relay/supabase/functions/reza-bridge-relay/index.ts`, Verify JWT off).
  Direct/Tailscale mode needs no redeploy.
- While the PC is silent, loopback delivers no packets; the clip is padded
  with silence so it still comes back at the requested length.

## v1.2.6 - Copy Code / Copy ID buttons

- **Copy Code** button next to the session code, and clicking the code
  itself copies it too - no screenshot needed to send the code. A short
  green "Copied" note confirms it. The button stays disabled until
  Connect creates a code, and disables again on Disconnect.
- **Copy ID** button next to the Bridge ID; clicking the ID copies it too.
- Everything else unchanged: Accept prompt, profiles, relay,
  screenshot, /audio.

## v1.2.7 - relay moves to Cloudflare (long-poll)

- The Supabase free quota was exceeded (589,843 Edge Function
  invocations): 300 ms polling from this client plus the SkyGold Remote
  Agent on the same relay. The relay now lives in `relay/cloudflare/`:
  a Cloudflare Worker + SQLite Durable Object, same protocol and same
  rotating-code security model, but poll is a long-poll held up to ~25 s
  and woken instantly on enqueue (~3.5k idle requests/day instead of
  ~288k/day, no added latency). Deploy steps and free limits:
  `relay/cloudflare/README.md`.
- Client: version 1.2.7, User-Agent updated. `DefaultRelayUrl` in
  `Program.cs` is an empty, clearly marked placeholder until the Worker
  is deployed and its `workers.dev` URL is known; with it empty the
  client logs `RELAY not configured` and only direct/Tailscale mode
  works. Paste the deployed URL there, rebuild, then release.
- The SkyGold Remote Agent shares this relay protocol, so the same
  Cloudflare URL will be used there too.
