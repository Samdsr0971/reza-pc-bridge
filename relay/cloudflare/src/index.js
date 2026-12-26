// Reza PC Bridge relay - Cloudflare Worker + SQLite Durable Object.
//
// Same HTTP protocol and security model as the Supabase relay
// (relay/supabase/functions/reza-bridge-relay/index.ts), moved because
// 300 ms polling burned through the Supabase free quota
// (589,843 Edge Function invocations). Here poll is a long-poll: the
// Durable Object holds an empty poll for up to ~25 s and wakes it the
// instant a request is enqueued, so an idle connected PC costs
// ~3.5k requests/day instead of ~288k/day, with no added latency.
//
// Security model (no public command injection):
// - The PC shows a rotating one-time code. Only someone who knows that
//   code can enqueue a request, poll for it, or read its result.
// - The code itself is never stored. Each session is one Durable Object
//   named by SHA-256("reza-bridge-v1:<bridge-id>:<code>"), so a wrong
//   or guessed code lands in a different object that the real PC never
//   polls.
// - On the PC, the Accept prompt + permission profile still gate
//   execution. This relay only carries the queue.
//
// Protocol (client v1.2.0+, unchanged):
//   POST {relay}/bridge/enqueue          headers X-Bridge-Id, X-Bridge-Code
//        body JSON {"path":"/status","query":"","bodyBase64":""} -> {"id":...}
//   GET  {relay}/bridge/poll?id=...      headers X-Bridge-Id, X-Bridge-Code
//        -> 204 empty (after holding up to ~25 s), or
//           {"id","path","query","bodyBase64"}
//        Optional &wait=<seconds> (0-30) overrides the hold; wait=0 is
//        the old instant poll.
//   POST {relay}/bridge/result?id=..&req=..&status=200   body = raw bytes,
//        Content-Type header = the result type (image/jpeg, ...)
//   GET  {relay}/bridge/result?id=..&req=..  -> 202 pending, or raw
//        result bytes with the PC's status code and content type.
//        Optional &wait=<seconds> (0-30) long-polls for the result too,
//        so the Muse side does not need a tight retry loop either.
//   GET  {relay}/                        -> plain-text health check.

export const ALLOWED_PATHS = new Set([
  "/status", "/report", "/screenshot", "/audio", "/command",
  "/files", "/file", "/upload", "/clipboard",
]);
export const MAX_B64 = 8 * 1024 * 1024; // request body cap (~6 MB raw)
export const MAX_RESULT = 4 * 1024 * 1024; // result cap; a 960px JPEG is ~100 KB
export const MAX_PENDING = 20;
export const TTL_MS = 10 * 60 * 1000;
export const DEFAULT_WAIT_S = 25;
export const MAX_WAIT_S = 30;
// Durable Object storage values are size-limited, so big base64 payloads
// (request body, result) are stored in chunks well under the limit.
const CHUNK_CHARS = 400 * 1024;

export async function sessionHash(id, code) {
  const data = new TextEncoder().encode(`reza-bridge-v1:${id}:${code}`);
  const digest = await crypto.subtle.digest("SHA-256", data);
  return [...new Uint8Array(digest)]
    .map((b) => b.toString(16).padStart(2, "0")).join("");
}

export function validId(id) {
  return /^REZA-PC-[0-9A-F]{4,16}$/.test(id);
}

export function validCode(code) {
  return /^[0-9A-F]{12}$/.test(code);
}

export function parseWait(raw) {
  if (raw === null || raw === undefined || raw === "") return DEFAULT_WAIT_S;
  const n = Number(raw);
  if (!Number.isFinite(n)) return DEFAULT_WAIT_S;
  return Math.min(MAX_WAIT_S, Math.max(0, Math.floor(n)));
}

// Chunked base64 that cannot blow the call stack (same fix as the
// Supabase relay: spreading a big subarray into String.fromCharCode(...)
// crashed on screenshot/file results).
export function bytesToBase64(bytes) {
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

export function base64ToBytes(b64) {
  const raw = atob(b64);
  const bytes = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
  return bytes;
}

function json(body, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json", "Cache-Control": "no-store" },
  });
}

// One Durable Object per session (named by the session hash). All queue
// state for that session lives in its SQLite storage; the in-memory
// waiter lists are only the long-poll wake-up mechanism, so hibernation
// or eviction between requests loses nothing.
export class RelaySession {
  constructor(ctx, env) {
    this.ctx = ctx;
    this.env = env;
    this.storage = ctx.storage;
    this.pollWaiters = new Set(); // resolve() fns waiting for an enqueue
    this.resultWaiters = new Map(); // reqId -> Set of resolve() fns
  }

  // ---- storage helpers -------------------------------------------------
  // Keys: req:<id>            -> metadata object (no big payloads)
  //       req:<id>:body:<n>   -> request bodyBase64 chunk n
  //       req:<id>:result:<n> -> result base64 chunk n

  async putChunks(reqId, kind, text) {
    const puts = {};
    let n = 0;
    for (let i = 0; i < text.length; i += CHUNK_CHARS, n++) {
      puts[`req:${reqId}:${kind}:${n}`] = text.slice(i, i + CHUNK_CHARS);
    }
    if (n > 0) await this.storage.put(puts);
    return n;
  }

  async getChunks(reqId, kind, count) {
    if (!count) return "";
    const keys = [];
    for (let n = 0; n < count; n++) keys.push(`req:${reqId}:${kind}:${n}`);
    const map = await this.storage.get(keys);
    let out = "";
    for (const k of keys) out += map.get(k) ?? "";
    return out;
  }

  async deleteRequest(reqId, meta) {
    const keys = [`req:${reqId}`];
    for (let n = 0; n < (meta?.bodyChunks ?? 0); n++) keys.push(`req:${reqId}:body:${n}`);
    for (let n = 0; n < (meta?.resultChunks ?? 0); n++) keys.push(`req:${reqId}:result:${n}`);
    await this.storage.delete(keys);
  }

  async listMetas() {
    const map = await this.storage.list({ prefix: "req:" });
    const metas = [];
    for (const [key, value] of map) {
      // Metadata keys are exactly req:<id>; chunk keys have more parts.
      if (key.split(":").length === 2 && value && typeof value === "object") {
        metas.push(value);
      }
    }
    metas.sort((a, b) => a.createdAt - b.createdAt);
    return metas;
  }

  async cleanup(metas) {
    const cutoff = Date.now() - TTL_MS;
    const live = [];
    for (const meta of metas) {
      if (meta.createdAt < cutoff) await this.deleteRequest(meta.id, meta);
      else live.push(meta);
    }
    return live;
  }

  async ensureAlarm() {
    // One alarm per object sweeps expired rows even if nobody polls again.
    if (this.storage.setAlarm && this.storage.getAlarm) {
      const current = await this.storage.getAlarm();
      if (!current) await this.storage.setAlarm(Date.now() + TTL_MS);
    }
  }

  async alarm() {
    await this.cleanup(await this.listMetas());
    const remaining = await this.listMetas();
    if (remaining.length && this.storage.setAlarm) {
      await this.storage.setAlarm(remaining[0].createdAt + TTL_MS);
    }
  }

  // ---- long-poll waiters ------------------------------------------------

  wakePollers() {
    for (const resolve of this.pollWaiters) resolve();
    this.pollWaiters.clear();
  }

  wakeResultWaiters(reqId) {
    const set = this.resultWaiters.get(reqId);
    if (!set) return;
    for (const resolve of set) resolve();
    this.resultWaiters.delete(reqId);
  }

  waitForPoll(waitS) {
    if (waitS <= 0) return Promise.resolve();
    return new Promise((resolve) => {
      const timer = setTimeout(() => {
        this.pollWaiters.delete(done);
        resolve();
      }, waitS * 1000);
      const done = () => {
        clearTimeout(timer);
        resolve();
      };
      this.pollWaiters.add(done);
    });
  }

  waitForResult(reqId, waitS) {
    if (waitS <= 0) return Promise.resolve();
    return new Promise((resolve) => {
      const timer = setTimeout(() => {
        this.resultWaiters.get(reqId)?.delete(done);
        resolve();
      }, waitS * 1000);
      const done = () => {
        clearTimeout(timer);
        resolve();
      };
      if (!this.resultWaiters.has(reqId)) this.resultWaiters.set(reqId, new Set());
      this.resultWaiters.get(reqId).add(done);
    });
  }

  // ---- routes ------------------------------------------------------------

  async fetch(req) {
    const url = new URL(req.url);
    const route = url.pathname;

    if (route === "/bridge/enqueue" && req.method === "POST") {
      let body;
      try { body = await req.json(); } catch { return json({ error: "bad json" }, 400); }
      const path = String(body.path ?? "");
      if (!ALLOWED_PATHS.has(path)) return json({ error: "path not allowed" }, 400);
      const b64 = String(body.bodyBase64 ?? "");
      if (b64.length > MAX_B64) return json({ error: "body too large" }, 413);

      const metas = await this.cleanup(await this.listMetas());
      const pending = metas.filter((m) => m.status === "pending" || m.status === "claimed");
      if (pending.length >= MAX_PENDING) {
        return json({ error: "too many pending requests" }, 429);
      }

      const reqId = crypto.randomUUID();
      const bodyChunks = await this.putChunks(reqId, "body", b64);
      await this.storage.put(`req:${reqId}`, {
        id: reqId,
        path,
        query: String(body.query ?? "").slice(0, 4096),
        bodyChunks,
        status: "pending",
        createdAt: Date.now(),
        resultStatus: 0,
        resultCt: "",
        resultChunks: 0,
      });
      await this.ensureAlarm();
      this.wakePollers();
      return json({ id: reqId });
    }

    if (route === "/bridge/poll" && req.method === "GET") {
      const waitS = parseWait(url.searchParams.get("wait"));
      const deadline = Date.now() + waitS * 1000;
      for (;;) {
        const metas = await this.cleanup(await this.listMetas());
        const next = metas.find((m) => m.status === "pending");
        if (next) {
          // Single-threaded object: claiming here cannot race another poll.
          next.status = "claimed";
          next.claimedAt = Date.now();
          await this.storage.put(`req:${next.id}`, next);
          const bodyBase64 = await this.getChunks(next.id, "body", next.bodyChunks);
          return json({ id: next.id, path: next.path, query: next.query ?? "", bodyBase64 });
        }
        const remainingMs = deadline - Date.now();
        if (remainingMs <= 0) return new Response(null, { status: 204 });
        await this.waitForPoll(remainingMs / 1000);
      }
    }

    if (route === "/bridge/result" && req.method === "POST") {
      const reqId = url.searchParams.get("req") ?? "";
      const status = parseInt(url.searchParams.get("status") ?? "200", 10) || 200;
      const bytes = new Uint8Array(await req.arrayBuffer());
      if (bytes.length > MAX_RESULT) return json({ error: "result too large" }, 413);
      const meta = await this.storage.get(`req:${reqId}`);
      if (!meta) return json({ error: "unknown request" }, 404);
      const ctRaw = (req.headers.get("Content-Type") ?? "").split(";")[0].trim();
      meta.resultCt = /^[\w.+-]+\/[\w.+-]+$/.test(ctRaw) ? ctRaw : "application/octet-stream";
      meta.resultChunks = await this.putChunks(reqId, "result", bytesToBase64(bytes));
      meta.resultStatus = status;
      meta.status = "done";
      await this.storage.put(`req:${reqId}`, meta);
      this.wakeResultWaiters(reqId);
      return json({ ok: true });
    }

    if (route === "/bridge/result" && req.method === "GET") {
      const reqId = url.searchParams.get("req") ?? "";
      const waitS = parseWait(url.searchParams.get("wait"));
      const deadline = Date.now() + waitS * 1000;
      for (;;) {
        const meta = await this.storage.get(`req:${reqId}`);
        if (!meta) return json({ error: "unknown request" }, 404);
        if (meta.status === "done") {
          const b64 = await this.getChunks(reqId, "result", meta.resultChunks);
          return new Response(base64ToBytes(b64), {
            status: meta.resultStatus || 200,
            headers: {
              "Content-Type": meta.resultCt || "application/octet-stream",
              "Cache-Control": "no-store",
            },
          });
        }
        const remainingMs = deadline - Date.now();
        if (remainingMs <= 0) return json({ status: meta.status }, 202);
        await this.waitForResult(reqId, remainingMs / 1000);
      }
    }

    return json({ error: "not found" }, 404);
  }
}

export default {
  async fetch(req, env) {
    const url = new URL(req.url);
    if (url.pathname === "/" && req.method === "GET") {
      return new Response("Reza PC Bridge relay (Cloudflare) OK\n", {
        headers: { "Content-Type": "text/plain", "Cache-Control": "no-store" },
      });
    }
    const id = req.headers.get("X-Bridge-Id") ?? url.searchParams.get("id") ?? "";
    const code = req.headers.get("X-Bridge-Code") ?? "";
    if (!validId(id) || !validCode(code)) return json({ error: "bad id or code" }, 401);
    const hash = await sessionHash(id, code);
    const stub = env.RELAY_SESSION.get(env.RELAY_SESSION.idFromName(hash));
    return stub.fetch(req);
  },
};
