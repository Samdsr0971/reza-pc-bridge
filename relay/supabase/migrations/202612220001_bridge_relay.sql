-- Reza PC Bridge relay queue.
-- RLS is enabled with NO policies on purpose: the publishable/anon key
-- (and any signed-in user) can neither read nor write this table.
-- Only the reza-bridge-relay Edge Function, using the service role key,
-- accesses it. Rows are keyed by SHA-256(bridge id + rotating code);
-- the code itself is never stored.

create table if not exists public.bridge_relay_requests (
  id            uuid primary key default gen_random_uuid(),
  session_hash  text not null,
  path          text not null,
  query         text not null default '',
  body_base64   text not null default '',
  status        text not null default 'pending'
                check (status in ('pending', 'claimed', 'done')),
  result_status int,
  result_base64 text,
  created_at    timestamptz not null default now(),
  claimed_at    timestamptz
);

create index if not exists bridge_relay_session_idx
  on public.bridge_relay_requests (session_hash, status, created_at);

alter table public.bridge_relay_requests enable row level security;
-- Intentionally no policies: deny anon and authenticated roles entirely.
revoke all on public.bridge_relay_requests from anon, authenticated;
