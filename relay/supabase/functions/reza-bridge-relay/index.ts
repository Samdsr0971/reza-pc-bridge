// Reza PC Bridge relay - Supabase Edge Function.
//
// Security model (no public command injection):
// - The PC shows a rotating one-time code. Only someone who knows that code
//   can enqueue a request, poll for it, or read its result.
// - The code itself is never stored. Every row is keyed by
//   SHA-256("reza-bridge-v1:<bridge-id>:<code>"), so a leaked database row
//   does not reveal the code, and a request enqueued with a wrong/guessed
//   code lands in a different session namespace that the real PC never polls.
// - The table has RLS enabled with no policies: the publishable/anon key
//   cannot read or write it at all. Only this function, using the service
//   role key injected by Supabase, touches the table.
// - Deploy with verify_jwt = false (see relay/supabase/config.toml); the
//   rotating-code check above replaces JWT auth for this endpoint.
// - On the PC, the Accept prompt + permission profile still gate execution.
//
// Protocol (client v1.2.0+):
//   POST {relay}/bridge/enqueue          headers X-Bridge-Id, X-Bridge-Code
//        body JSON {"path":"/status","query":"","bodyBase64":""} -> {"id":...}
//   GET  {relay}/bridge/poll?id=...      headers X-Bridge-Id, X-Bridge-Code
//        -> 204 empty, or {"id","path","query","bodyBase64"}
//   POST {relay}/bridge/result?id=..&req=..&status=200   body = raw bytes,
//        Content-Type header = the result type (image/jpeg, text/plain, ...)
//   GET  {relay}/bridge/result?id=..&req=..  -> 202 pending, or raw result
//        bytes with the PC's status code and content type once done.
//        The content type rides in front of the stored base64 as
//        "ct:<type>\n<base64>" so no extra DB column is needed; older rows
//        without the prefix still decode as application/octet-stream.

const SUPABASE_URL = Deno.env.get("SUPABASE_URL") ?? "";
const SERVICE_KEY = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY") ?? "";
const TABLE = "bridge_relay_requests";
const ALLOWED_PATHS = new Set([
  "/status", "/report", "/screenshot", "/audio", "/command",
  "/files", "/file", "/upload", "/clipboard",
]);
const MAX_B64 = 8 * 1024 * 1024; // request body cap (~6 MB raw)
const MAX_RESULT = 4 * 1024 * 1024; // result cap; a 960px JPEG is ~100 KB
const MAX_PENDING = 20;
const TTL_MS = 10 * 60 * 1000;

export async function sessionHash(id: string, code: string): Promise<string> {
  const data = new TextEncoder().encode(`reza-bridge-v1:${id}:${code}`);
  const digest = await crypto.subtle.digest("SHA-256", data);
  return [...new Uint8Array(digest)]
    .map((b) => b.toString(16).padStart(2, "0")).join("");
}

export function validId(id: string): boolean {
  return /^REZA-PC-[0-9A-F]{4,16}$/.test(id);
}

export function validCode(code: string): boolean {
  return /^[0-9A-F]{12}$/.test(code);
}

// Route is the part after the function name, e.g. /bridge/poll.
export function parseRoute(pathname: string): string {
  const i = pathname.indexOf("/bridge/");
  return i >= 0 ? pathname.slice(i) : pathname;
}

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json" },
  });
}

// Chunked base64 that cannot blow the call stack. The old code spread a
// 32 KB subarray into String.fromCharCode(...), which crashed the function
// (HTTP 500) on screenshot/file results while small text results worked.
export function bytesToBase64(bytes: Uint8Array): string {
  let bin = "";
  const CHUNK = 8192;
  for (let i = 0; i < bytes.length; i += CHUNK) {
    const part = bytes.subarray(i, i + CHUNK);
    let s = "";
    for (let j = 0; j < part.length; j++) s += String.fromCharCode(part[j]);
    bin += s;
  }
  return btoa(bin);
}

export function base64ToBytes(b64: string): Uint8Array {
  const raw = atob(b64);
  const bytes = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
  return bytes;
}

async function db(path: string, init: RequestInit = {}): Promise<Response> {
  return fetch(`${SUPABASE_URL}/rest/v1/${TABLE}${path}`, {
    ...init,
    headers: {
      apikey: SERVICE_KEY,
      Authorization: `Bearer ${SERVICE_KEY}`,
      "Content-Type": "application/json",
      ...(init.headers ?? {}),
    },
  });
}

export async function handle(req: Request): Promise<Response> {
  if (!SUPABASE_URL || !SERVICE_KEY) return json({ error: "relay not configured" }, 500);
  const url = new URL(req.url);
  const route = parseRoute(url.pathname);
  const id = req.headers.get("X-Bridge-Id") ?? url.searchParams.get("id") ?? "";
  const code = req.headers.get("X-Bridge-Code") ?? "";
  if (!validId(id) || !validCode(code)) return json({ error: "bad id or code" }, 401);
  const hash = await sessionHash(id, code);
  const enc = encodeURIComponent;

  if (route === "/bridge/enqueue" && req.method === "POST") {
    let body: { path?: string; query?: string; bodyBase64?: string };
    try { body = await req.json(); } catch { return json({ error: "bad json" }, 400); }
    const path = String(body.path ?? "");
    if (!ALLOWED_PATHS.has(path)) return json({ error: "path not allowed" }, 400);
    const b64 = String(body.bodyBase64 ?? "");
    if (b64.length > MAX_B64) return json({ error: "body too large" }, 413);

    // Opportunistic cleanup of expired rows, then pending cap per session.
    const cutoff = new Date(Date.now() - TTL_MS).toISOString();
    await db(`?created_at=lt.${enc(cutoff)}`, { method: "DELETE" });
    const pending = await db(
      `?session_hash=eq.${hash}&status=in.(pending,claimed)&select=id`,
    );
    const rows = pending.ok ? await pending.json() : [];
    if (Array.isArray(rows) && rows.length >= MAX_PENDING) {
      return json({ error: "too many pending requests" }, 429);
    }

    const res = await db("?select=id", {
      method: "POST",
      headers: { Prefer: "return=representation" },
      body: JSON.stringify({
        session_hash: hash,
        path,
        query: String(body.query ?? "").slice(0, 4096),
        body_base64: b64,
      }),
    });
    if (!res.ok) return json({ error: "enqueue failed" }, 502);
    const inserted = await res.json();
    return json({ id: inserted[0].id });
  }

  if (route === "/bridge/poll" && req.method === "GET") {
    const res = await db(
      `?session_hash=eq.${hash}&status=eq.pending` +
      `&select=id,path,query,body_base64&order=created_at.asc&limit=1`,
    );
    if (!res.ok) return json({ error: "poll failed" }, 502);
    const rows = await res.json();
    if (!rows.length) return new Response(null, { status: 204 });
    // Claim atomically: only succeeds while still pending.
    const claim = await db(`?id=eq.${enc(rows[0].id)}&status=eq.pending`, {
      method: "PATCH",
      headers: { Prefer: "return=representation" },
      body: JSON.stringify({ status: "claimed", claimed_at: new Date().toISOString() }),
    });
    const claimed = claim.ok ? await claim.json() : [];
    if (!claimed.length) return new Response(null, { status: 204 });
    const r = claimed[0];
    return json({ id: r.id, path: r.path, query: r.query ?? "", bodyBase64: r.body_base64 ?? "" });
  }

  if (route === "/bridge/result" && req.method === "POST") {
    const reqId = url.searchParams.get("req") ?? "";
    const status = parseInt(url.searchParams.get("status") ?? "200", 10) || 200;
    const bytes = new Uint8Array(await req.arrayBuffer());
    if (bytes.length > MAX_RESULT) return json({ error: "result too large" }, 413);
    const ctRaw = (req.headers.get("Content-Type") ?? "").split(";")[0].trim();
    const ct = /^[\w.+-]+\/[\w.+-]+$/.test(ctRaw) ? ctRaw : "application/octet-stream";
    const stored = `ct:${ct}\n${bytesToBase64(bytes)}`;
    const res = await db(`?id=eq.${enc(reqId)}&session_hash=eq.${hash}&select=id`, {
      method: "PATCH",
      headers: { Prefer: "return=representation" },
      body: JSON.stringify({ status: "done", result_status: status, result_base64: stored }),
    });
    const updated = res.ok ? await res.json() : [];
    if (!updated.length) return json({ error: "unknown request" }, 404);
    return json({ ok: true });
  }

  if (route === "/bridge/result" && req.method === "GET") {
    const reqId = url.searchParams.get("req") ?? "";
    const res = await db(
      `?id=eq.${enc(reqId)}&session_hash=eq.${hash}` +
      `&select=status,result_status,result_base64`,
    );
    if (!res.ok) return json({ error: "result lookup failed" }, 502);
    const rows = await res.json();
    if (!rows.length) return json({ error: "unknown request" }, 404);
    if (rows[0].status !== "done") return json({ status: rows[0].status }, 202);
    let stored = String(rows[0].result_base64 ?? "");
    let ct = "application/octet-stream";
    if (stored.startsWith("ct:")) {
      const nl = stored.indexOf("\n");
      if (nl > 3) { ct = stored.slice(3, nl); stored = stored.slice(nl + 1); }
    }
    const bytes = base64ToBytes(stored);
    return new Response(bytes, {
      status: rows[0].result_status || 200,
      headers: { "Content-Type": ct, "Cache-Control": "no-store" },
    });
  }

  return json({ error: "not found" }, 404);
}

if (typeof Deno !== "undefined" && Deno.serve) {
  Deno.serve(handle);
}
