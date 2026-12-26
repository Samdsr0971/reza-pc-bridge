// Local test harness for the Cloudflare relay: mocks the Durable Object
// storage API in memory and drives the real Worker fetch handler, so the
// enqueue -> long-poll wake -> result round-trip, wrong-code isolation and
// allowed-path rejection are exercised without a Cloudflare account.
// Run: node test/relay.test.mjs

import worker, { RelaySession } from "../src/index.js";

class MockStorage {
  constructor() { this.map = new Map(); this.alarmAt = null; }
  async get(key) {
    if (Array.isArray(key)) {
      const out = new Map();
      for (const k of key) if (this.map.has(k)) out.set(k, structuredClone(this.map.get(k)));
      return out;
    }
    const v = this.map.get(key);
    return v === undefined ? undefined : structuredClone(v);
  }
  async put(key, value) {
    if (typeof key === "object") {
      for (const [k, v] of Object.entries(key)) this.map.set(k, structuredClone(v));
    } else this.map.set(key, structuredClone(value));
  }
  async delete(key) {
    for (const k of Array.isArray(key) ? key : [key]) this.map.delete(k);
  }
  async list({ prefix = "" } = {}) {
    const out = new Map();
    for (const [k, v] of [...this.map.entries()].sort()) {
      if (k.startsWith(prefix)) out.set(k, structuredClone(v));
    }
    return out;
  }
  async setAlarm(t) { this.alarmAt = t; }
  async getAlarm() { return this.alarmAt; }
}

const sessions = new Map();
const env = {
  RELAY_SESSION: {
    idFromName: (name) => name,
    get: (name) => {
      if (!sessions.has(name)) {
        sessions.set(name, new RelaySession({ storage: new MockStorage() }, env));
      }
      return sessions.get(name);
    },
  },
};

const ID = "REZA-PC-AB12";
const CODE = "0123456789AB";
const WRONG = "FEDCBA987654";
const BASE = "https://relay.example";
const headers = (code = CODE) => ({ "X-Bridge-Id": ID, "X-Bridge-Code": code });
const call = (path, init = {}) => worker.fetch(new Request(BASE + path, init), env);

let passed = 0;
function check(name, cond) {
  if (!cond) throw new Error("FAILED: " + name);
  passed++;
  console.log("ok -", name);
}

// Health check needs no auth.
{
  const res = await call("/");
  check("health check 200", res.status === 200 && (await res.text()).includes("OK"));
}

// Bad id/code rejected before routing.
{
  const res = await call("/bridge/poll?id=nope", {
    headers: { "X-Bridge-Id": "nope", "X-Bridge-Code": CODE },
  });
  check("bad id -> 401", res.status === 401);
}

// Disallowed path rejected.
{
  const res = await call("/bridge/enqueue", {
    method: "POST",
    headers: { ...headers(), "Content-Type": "application/json" },
    body: JSON.stringify({ path: "/etc/passwd", query: "", bodyBase64: "" }),
  });
  check("disallowed path -> 400", res.status === 400);
}

// Long-poll wakes instantly on enqueue (not after the full wait).
let reqId;
{
  const started = Date.now();
  const pollPromise = call(`/bridge/poll?id=${ID}&wait=25`, { headers: headers() });
  await new Promise((r) => setTimeout(r, 150));
  const enq = await call("/bridge/enqueue", {
    method: "POST",
    headers: { ...headers(), "Content-Type": "application/json" },
    body: JSON.stringify({ path: "/status", query: "", bodyBase64: "" }),
  });
  check("enqueue 200", enq.status === 200);
  reqId = (await enq.json()).id;
  check("enqueue returns id", typeof reqId === "string" && reqId.length > 0);
  const poll = await pollPromise;
  const elapsed = Date.now() - started;
  const body = await poll.json();
  check("poll woke on enqueue (<5s, not 25s)", poll.status === 200 && elapsed < 5000);
  check("poll delivered the request", body.id === reqId && body.path === "/status");
}

// Empty poll holds, then returns 204 (short wait to keep the test fast).
{
  const started = Date.now();
  const res = await call(`/bridge/poll?id=${ID}&wait=1`, { headers: headers() });
  check("empty poll -> 204 after hold", res.status === 204 && Date.now() - started >= 900);
}

// Result round-trip: binary bytes + content type + status preserved,
// and a waiting result GET wakes when the PC posts the result.
{
  const payload = new Uint8Array(600 * 1024); // > one storage chunk
  for (let i = 0; i < payload.length; i++) payload[i] = i % 251;
  const waitPromise = call(`/bridge/result?id=${ID}&req=${reqId}&wait=25`, { headers: headers() });
  await new Promise((r) => setTimeout(r, 150));
  const post = await call(`/bridge/result?id=${ID}&req=${reqId}&status=200`, {
    method: "POST",
    headers: { ...headers(), "Content-Type": "image/jpeg" },
    body: payload,
  });
  check("result POST 200", post.status === 200);
  const got = await waitPromise;
  const bytes = new Uint8Array(await got.arrayBuffer());
  check("result GET woke with 200", got.status === 200);
  check("result content type kept", got.headers.get("Content-Type") === "image/jpeg");
  check("result bytes identical (600KB, chunked)", bytes.length === payload.length &&
    bytes.every((b, i) => b === payload[i]));
}

// Wrong code is a different session: it cannot see the request or result.
{
  const res = await call(`/bridge/result?id=${ID}&req=${reqId}&wait=0`, { headers: headers(WRONG) });
  check("wrong code result -> 404", res.status === 404);
  const enq = await call("/bridge/enqueue", {
    method: "POST",
    headers: { ...headers(WRONG), "Content-Type": "application/json" },
    body: JSON.stringify({ path: "/command", query: "", bodyBase64: "" }),
  });
  check("wrong code enqueue lands elsewhere", enq.status === 200);
  const poll = await call(`/bridge/poll?id=${ID}&wait=0`, { headers: headers() });
  check("real PC never sees wrong-code request", poll.status === 204);
}

// Pending result -> 202; unknown request -> 404.
{
  const enq = await call("/bridge/enqueue", {
    method: "POST",
    headers: { ...headers(), "Content-Type": "application/json" },
    body: JSON.stringify({ path: "/report", query: "", bodyBase64: "" }),
  });
  const { id } = await enq.json();
  const pending = await call(`/bridge/result?id=${ID}&req=${id}&wait=0`, { headers: headers() });
  check("pending result -> 202", pending.status === 202);
  const unknown = await call(`/bridge/result?id=${ID}&req=nope&wait=0`, { headers: headers() });
  check("unknown result -> 404", unknown.status === 404);
}

console.log(`\nAll ${passed} checks passed.`);
