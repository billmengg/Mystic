// Drives a running dev relay with three test users:  npx wrangler dev  (with DEV_LOGIN=1 in .dev.vars), then
//   node test.mjs [http://127.0.0.1:8787]
// With RELAY_SECRET and SITE_URL in .dev.vars too, the sign-in through the website is checked as well.
import { createHash, createHmac, randomBytes } from "node:crypto";
import { readFileSync } from "node:fs";
import { deflateSync, crc32 } from "node:zlib";

const base = process.argv[2] ?? "http://127.0.0.1:8787";
let failed = 0;
const check = (name, ok, detail = "") => {
  if (!ok) failed++;
  console.log(`${ok ? "PASS" : "FAIL"}  ${name}${ok ? "" : "  " + detail}`);
};

function png(width, height, shade) {
  const chunk = (type, data) => {
    const body = Buffer.concat([Buffer.from(type), data]);
    const out = Buffer.alloc(body.length + 8);
    out.writeUInt32BE(data.length, 0);
    body.copy(out, 4);
    out.writeUInt32BE(crc32(body), body.length + 4);
    return out;
  };
  const head = Buffer.alloc(13);
  head.writeUInt32BE(width, 0);
  head.writeUInt32BE(height, 4);
  head.set([8, 6, 0, 0, 0], 8);
  const rows = Buffer.alloc((width * 4 + 1) * height, shade);
  for (let y = 0; y < height; y++) rows[y * (width * 4 + 1)] = 0;
  return Buffer.concat([Buffer.from("89504e470d0a1a0a", "hex"), chunk("IHDR", head), chunk("IDAT", deflateSync(rows)),
    chunk("IEND", Buffer.alloc(0))]);
}

async function signIn(name) {
  const verifier = randomBytes(32).toString("base64url");
  const challenge = createHash("sha256").update(verifier).digest("base64url");
  const start = await fetch(`${base}/auth/dev?port=5000&challenge=${challenge}&name=${name}`, { redirect: "manual" });
  const code = new URL(start.headers.get("location")).searchParams.get("code");
  const wrong = await fetch(`${base}/auth/token`, { method: "POST", body: JSON.stringify({ code, verifier: "x".repeat(43) }) });
  // A wrong verifier uses the code up, so ask again for the real one.
  const again = await fetch(`${base}/auth/dev?port=5000&challenge=${challenge}&name=${name}`, { redirect: "manual" });
  const code2 = new URL(again.headers.get("location")).searchParams.get("code");
  const { token } = await (await fetch(`${base}/auth/token`, { method: "POST", body: JSON.stringify({ code: code2, verifier }) })).json();
  const call = async (method, path, body) => {
    const response = await fetch(base + path, {
      method, headers: { authorization: "Bearer " + token },
      body: body === undefined || Buffer.isBuffer(body) ? body : JSON.stringify(body),
    });
    const type = response.headers.get("content-type") ?? "";
    const data = type.includes("json") ? await response.json() : Buffer.from(await response.arrayBuffer());
    return { status: response.status, data };
  };
  return { token, call, wrongStatus: wrong.status };
}

function connect(user) {
  return new Promise((resolve, reject) => {
    // Node's WebSocket takes headers as a non-standard option.
    const ws = new WebSocket(base.replace(/^http/, "ws") + "/live", { headers: { authorization: "Bearer " + user.token } });
    const got = [];
    ws.onmessage = (e) => got.push(e.data === "pong" ? { t: "pong" } : JSON.parse(e.data));
    ws.onerror = () => reject(new Error("websocket failed"));
    ws.onopen = () => resolve({
      got, ws, send: (m) => ws.send(typeof m === "string" ? m : JSON.stringify(m)),
      states: (id) => got.filter((m) => m.t === "state" && m.id === id),
      clear: () => (got.length = 0),
    });
  });
}
const settle = () => new Promise((r) => setTimeout(r, 400));

const alice = await signIn("Alice"), bob = await signIn("Bob"), eve = await signIn("Eve");
for (const u of [alice, bob, eve]) await u.call("DELETE", "/me");
const a = await signIn("Alice"), b = await signIn("Bob"), e = await signIn("Eve");
check("a wrong verifier gets nothing", a.wrongStatus === 403, a.wrongStatus);
check("no token, no access", (await fetch(base + "/me")).status === 401);

const me = (u) => u.call("GET", "/me").then((r) => r.data);
const A = await me(a), B = await me(b);
check("everyone gets an 8 letter friend code", /^[A-Z2-9]{8}$/.test(A.code) && A.code !== B.code, A.code);
check("sharing is off to begin with", A.share === false);
check("unknown code is refused", (await a.call("POST", "/friends/request", { code: "AAAAAAAA" })).status === 404);
check("own code is refused", (await a.call("POST", "/friends/request", { code: A.code })).status === 400);
check("request sent", (await a.call("POST", "/friends/request", { code: B.code.toLowerCase() })).data.outgoing?.[0]?.id === B.id);
check("it arrives", (await me(b)).incoming[0]?.name === "Alice");
check("the asker can't accept it", (await a.call("POST", "/friends/accept", { id: B.id })).status === 400);
check("accepted", (await b.call("POST", "/friends/accept", { id: A.id })).data.friends?.[0]?.id === A.id);

const idle = png(64, 64, 200), talk = png(64, 64, 90);
const hash = (x) => createHash("sha256").update(x).digest("hex");
check("picture uploads", (await a.call("PUT", `/me/pictures/${hash(idle)}`, idle)).status === 200);
await a.call("PUT", `/me/pictures/${hash(talk)}`, talk);
check("wrong hash is refused", (await a.call("PUT", `/me/pictures/${hash(talk)}`, idle)).status === 400);
check("not a picture is refused", (await a.call("PUT", `/me/pictures/${hash("hi")}`, Buffer.from("hi"))).status === 400);
const huge = png(2048, 8, 1);
check("too many pixels is refused", (await a.call("PUT", `/me/pictures/${hash(huge)}`, huge)).status === 400);
const heavy = Buffer.alloc(600 * 1024);
check("too many bytes is refused", (await a.call("PUT", `/me/pictures/${hash(heavy)}`, heavy)).status === 413);
check("look can't use a missing picture",
  (await a.call("PUT", "/me/look", { expressions: [{ name: "x", idle: "0".repeat(64) }] })).status === 400);
const look = { expressions: [{ name: "<size=90>Normal", idle: hash(idle), talk: hash(talk) }] };
check("look saved", (await a.call("PUT", "/me/look", look)).data.version === 1);

check("not visible until shared", (await b.call("GET", `/users/${A.id}/look`)).status === 403);
const bLive = await connect(b), aLive = await connect(a), eLive = await connect(e);
await a.call("PUT", "/me/share", { share: true });
const seen = (await b.call("GET", `/users/${A.id}/look`)).data;
check("a friend sees the shared look", seen.expressions?.[0]?.talk === hash(talk), JSON.stringify(seen));
check("formatting tags are removed from names", seen.expressions[0].name === "size=90Normal", seen.expressions[0].name);
check("a friend gets the picture bytes", (await b.call("GET", `/users/${A.id}/pictures/${hash(talk)}`)).data.equals(talk));
check("a stranger gets neither", (await e.call("GET", `/users/${A.id}/look`)).status === 403 &&
  (await e.call("GET", `/users/${A.id}/pictures/${hash(talk)}`)).status === 403);

bLive.send({ t: "watch", ids: [A.id] });
eLive.send({ t: "watch", ids: [A.id] });
await settle();
check("watching sends the current state", bLive.states(A.id).at(-1)?.online === true);
check("the sharer is told who is watching", aLive.got.filter((m) => m.t === "watchers").at(-1)?.names.join() === "Bob",
  JSON.stringify(aLive.got));
bLive.clear();
aLive.send({ t: "state", talking: true, expr: 0 });
await settle();
check("talking reaches the friend", bLive.states(A.id).at(-1)?.talking === true);
check("and nobody else", eLive.states(A.id).length === 0, JSON.stringify(eLive.got));
aLive.send({ t: "state", talking: false, expr: 3 });
await settle();
check("quiet and expression arrive", bLive.states(A.id).at(-1)?.talking === false && bLive.states(A.id).at(-1)?.expr === 3);
bLive.send("ping");
await settle();
check("ping is answered", bLive.got.some((m) => m.t === "pong"));

bLive.clear();
await a.call("PUT", "/me/share", { share: false });
aLive.send({ t: "state", talking: true, expr: 0 });
await settle();
check("turning sharing off removes the avatar at once", bLive.states(A.id).at(-1)?.online === false &&
  !bLive.states(A.id).some((m) => m.talking), JSON.stringify(bLive.got));

await a.call("PUT", "/me/share", { share: true });
bLive.send({ t: "watch", ids: [A.id] });
await settle();
bLive.clear();
aLive.ws.close();
await settle();
check("closing the app shows them offline", bLive.states(A.id).at(-1)?.online === false, JSON.stringify(bLive.got));

const aAgain = await connect(a);
bLive.send({ t: "watch", ids: [A.id] });
await settle();
bLive.clear();
await b.call("POST", "/friends/remove", { id: A.id });
aAgain.send({ t: "state", talking: true, expr: 0 });
await settle();
check("unfriending stops the signal", !bLive.states(A.id).some((m) => m.talking), JSON.stringify(bLive.got));
check("and the pictures", (await b.call("GET", `/users/${A.id}/look`)).status === 403);

// The same account open twice: the one with the microphone is heard.
await b.call("POST", "/friends/request", { code: (await me(a)).code });
await a.call("POST", "/friends/accept", { id: B.id });
const idleTab = await connect(a);
bLive.send({ t: "watch", ids: [A.id] });
await settle();
bLive.clear();
idleTab.send({ t: "state", talking: false, expr: 0, mic: false });
aAgain.send({ t: "state", talking: false, expr: 0 });
aAgain.send({ t: "state", talking: true, expr: 0 });
await settle();
idleTab.send({ t: "state", talking: false, expr: 2, mic: false });
await settle();
check("a second window without a microphone doesn't take over", bLive.states(A.id).at(-1)?.talking === true,
  JSON.stringify(bLive.got));
idleTab.ws.close();
await b.call("POST", "/friends/remove", { id: A.id });

const oldCode = (await me(a)).code;
const fresh = (await a.call("POST", "/me/newcode", {})).data.code;
check("a new friend code replaces the old one", fresh !== oldCode &&
  (await b.call("POST", "/friends/request", { code: oldCode })).status === 404);
await a.call("POST", "/me/signout", {});
check("signing out ends the session", (await a.call("GET", "/me")).status === 401);
check("account deletes", (await b.call("DELETE", "/me")).status === 200 && (await b.call("GET", "/me")).status === 401);

for (const live of [bLive, aAgain, eLive]) live.ws.close();
await e.call("DELETE", "/me");

// ---- signing in with a Mystic account: the website's ticket
const vars = Object.fromEntries(readFileSync(new URL(".dev.vars", import.meta.url), "utf8").split(/\r?\n/)
  .filter((l) => l.includes("=")).map((l) => [l.slice(0, l.indexOf("=")), l.slice(l.indexOf("=") + 1)]));
if (vars.RELAY_SECRET && vars.SITE_URL) {
  const verifier = randomBytes(32).toString("base64url");
  const challenge = createHash("sha256").update(verifier).digest("base64url");
  const begin = async () => {
    const start = await fetch(`${base}/auth/start?port=5000&challenge=${challenge}`, { redirect: "manual" });
    return new URL(start.headers.get("location") ?? "http://none/");
  };
  const ticket = (state, { secret = vars.RELAY_SECRET, expires = Math.floor(Date.now() / 1000) + 60, id = "u0123456789abcdef" } = {}) => {
    const body = Buffer.from(JSON.stringify({ id, name: "<b>Site Sam", state, expires })).toString("base64url");
    return `${body}.${createHmac("sha256", secret).update("relay|" + body).digest("base64url")}`;
  };
  const back = (t) => fetch(`${base}/auth/callback?ticket=${t}`, { redirect: "manual" });
  const site = await begin();
  check("sign-in asks the website", site.href.startsWith(vars.SITE_URL + "/api/auth/account?relay_state="), site.href);
  const state = site.searchParams.get("relay_state");
  check("a ticket signed with another secret is refused", (await back(ticket(state, { secret: "wrong" }))).status === 400);
  check("an old ticket is refused", (await back(ticket(state, { expires: 1000 }))).status === 400);
  check("a made-up state is refused", (await back(ticket("x".repeat(43)))).status === 400);
  const good = ticket(state);
  const landed = await back(good);
  const target = new URL(landed.headers.get("location") ?? "http://none/");
  check("a good ticket comes back to the app", landed.status === 302 && target.host === "127.0.0.1:5000", landed.status);
  check("a ticket works once", (await back(good)).status === 400);
  const { token } = await (await fetch(`${base}/auth/token`, { method: "POST",
    body: JSON.stringify({ code: target.searchParams.get("code"), verifier }) })).json();
  const mine = await (await fetch(`${base}/me`, { headers: { authorization: "Bearer " + token } })).json();
  check("signed in as that Mystic account", mine.id === "mu0123456789abcdef" && mine.name === "bSite Sam", JSON.stringify(mine));
  await fetch(`${base}/me`, { method: "DELETE", headers: { authorization: "Bearer " + token } });
}
console.log(failed ? `${failed} FAILED` : "all passed");
process.exit(failed ? 1 : 0);
