# Reza PC Bridge relay (free, Cloudflare Workers)

Outbound relay so the Bridge works with NordVPN on: the PC dials OUT over
HTTPS and long-polls this relay; no inbound port, NAT or firewall rule is
needed.

This replaces the Supabase relay (`../supabase/`). The Supabase free plan
counts every Edge Function invocation, and the client's 300 ms polling
reached 589,843 invocations and blew the quota. The protocol is identical,
but here an empty poll is **held open up to ~25 s** by a Durable Object and
woken the instant a request is enqueued:

- Idle connected PC: ~3.5k requests/day instead of ~288k/day.
- A queued request still reaches the PC immediately (the held poll wakes),
  so there is no added latency.
- The Muse side can pass `&wait=25` on `GET /bridge/result` too, instead
  of retrying in a tight loop.

## Security

Same model as the Supabase relay:

- Only someone who knows the PC's rotating one-time code can enqueue,
  poll, or read results. Each session is one Durable Object named by
  `SHA-256("reza-bridge-v1:<bridge-id>:<code>")`; the code is never
  stored, and a wrong code lands in a different object that the real PC
  never polls, so nobody can inject commands into the PC's session.
- On the PC, the Accept prompt and permission profile (View/Control/
  Files/Full) still gate every request before anything runs.
- Rows expire after 10 minutes (swept by a Durable Object alarm);
  pending requests are capped at 20 per session; only the known Bridge
  paths are accepted; request body cap ~6 MB raw, result cap 4 MB.
- No secrets in this repo and none needed at deploy time: the Worker has
  no API keys, tokens or environment variables.

## Free-plan limits (Workers Free, checked 2026-12-27)

- 100,000 Worker requests/day and 100,000 Durable Object requests/day.
  Idle long-polling uses ~3.5k/day, so this is not the binding limit.
- 13,000 GB-seconds/day of Durable Object duration. A held long-poll
  keeps the object awake at 128 MB, so one PC connected and idle for a
  full 24 h uses ~10,800 GB-s — inside the free limit, but do not leave
  several PCs connected around the clock on one account.
- SQLite storage: 5 GB/account. Queue rows are tiny and expire in
  10 minutes, so this never accumulates.
- If a free limit is exceeded, further requests fail with an error until
  the daily reset (00:00 UTC); nothing is billed (no card required).

## Deploy (one time, needs Reza's Cloudflare account)

From this folder (`relay/cloudflare/`):

```
npx wrangler login     # opens the browser, sign in to Cloudflare
npx wrangler deploy
```

`wrangler deploy` prints the relay base URL, e.g.
`https://reza-bridge-relay.<account-subdomain>.workers.dev`.

Then put that exact URL into the client: in `Program.cs`, set
`DefaultRelayUrl` (marked with a TODO) to the printed URL, bump nothing
else, rebuild, and publish the Release. Until that is done the v1.2.7
client has an empty placeholder, logs `RELAY not configured`, and only
direct/Tailscale mode works — it never polls a guessed address.

## Test

```
node test/relay.test.mjs
```

Drives the real Worker handler against an in-memory mock of the Durable
Object storage: health check, bad id/code, disallowed path, long-poll
wake on enqueue, empty-poll 204, chunked 600 KB binary result round-trip
with content type, wrong-code isolation, pending 202 / unknown 404.

For a live local run: `npx wrangler dev --local`, then
`curl http://localhost:8787/` should print the health line.
