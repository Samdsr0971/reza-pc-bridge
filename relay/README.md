# Reza PC Bridge relay (free, Supabase)

Outbound relay so the Bridge works with NordVPN on: the PC dials OUT over
HTTPS and polls this relay; no inbound port, NAT or firewall rule is needed.

Intended URL (Reza's existing free Supabase project `disng`):

```
https://lbkfmpxuiqyielsitslq.supabase.co/functions/v1/reza-bridge-relay
```

The Bridge client v1.2.1+ uses this as its default relay URL.

## Security

- Only someone who knows the PC's rotating one-time code can enqueue,
  poll, or read results. Rows are keyed by `SHA-256(id + code)`; the code
  is never stored, and a wrong code lands in a session namespace the real
  PC never polls, so the public publishable key cannot inject commands.
- The queue table has RLS enabled with **no policies** and grants revoked
  from `anon`/`authenticated`: only the Edge Function (service role key,
  injected by Supabase, never in this repo) can touch it.
- On the PC, the Accept prompt and permission profile (View/Control/
  Files/Full) still gate every request before anything runs.
- Rows expire after 10 minutes; pending requests are capped per session;
  only the known Bridge paths are accepted.

## Deploy (one time, in the Supabase dashboard or CLI)

This step needs Reza's Supabase account, so it is done from his signed-in
browser / CLI login - no keys are stored in this repo.

1. SQL Editor: run `supabase/migrations/202612220001_bridge_relay.sql`.
2. Edge Functions: create function `reza-bridge-relay` with the code in
   `supabase/functions/reza-bridge-relay/index.ts`, and turn **off**
   "Verify JWT" for it (or deploy with the CLI, which reads
   `supabase/config.toml`):

   ```
   supabase functions deploy reza-bridge-relay --no-verify-jwt
   ```

3. Test: run Bridge, press Connect (Relay checked, profile Control),
   give Muse the Bridge ID + code. Muse enqueues `/status` at
   `{relay}/bridge/enqueue` with `X-Bridge-Id` / `X-Bridge-Code` headers,
   Reza accepts the prompt on the PC, and Muse reads the result from
   `{relay}/bridge/result?req=<id>`.

Until steps 1-2 are done the URL above returns 404 and relay mode simply
keeps polling; direct/Tailscale mode is unaffected.
