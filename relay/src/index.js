// Mystic PNG relay: sign-in with a Mystic account, friends, PNGtuber pictures and the live "who is talking" signal.
// No audio ever reaches it. Everything lives in one Durable Object with SQLite storage.
import { DurableObject } from "cloudflare:workers";

const isLocal = (host) => host === "127.0.0.1" || host === "localhost";

/** Websites allowed to use the relay from a browser: WEB_ORIGINS, plus pages on this PC while testing. */
function allowedOrigin(origin, env) {
  if (!origin) return false;
  if ((env.WEB_ORIGINS ?? "").split(",").map((o) => o.trim()).includes(origin)) return true;
  try { return env.DEV_LOGIN === "1" && isLocal(new URL(origin).hostname); } catch { return false; }
}

export default {
  async fetch(request, env) {
    const origin = request.headers.get("origin");
    const cors = allowedOrigin(origin, env) ? {
      "access-control-allow-origin": origin, "access-control-allow-headers": "authorization, content-type",
      "access-control-allow-methods": "GET, POST, PUT, DELETE", "access-control-max-age": "86400", vary: "origin",
    } : null;
    if (request.method === "OPTIONS") return new Response(null, { status: cors ? 204 : 403, headers: cors ?? {} });
    const response = await this.forward(request, env);
    if (!cors || response.webSocket || response.status >= 300 && response.status < 400) return response;
    const out = new Response(response.body, response);
    for (const [name, value] of Object.entries(cors)) out.headers.set(name, value);
    return out;
  },

  async forward(request, env) {
    // The whole body is read here: answering while it is still arriving (e.g. "too big") breaks the connection.
    if (request.body) {
      const body = await request.arrayBuffer();
      if (body.byteLength > MAX_PICTURE_BYTES) return Response.json({ error: "That is too big." }, { status: 413 });
      request = new Request(request, { body });
    }
    return env.HUB.get(env.HUB.idFromName("main")).fetch(request);
  },
};

const SESSION_DAYS = 90;
const MAX_FRIENDS = 50;
const MAX_WATCH = 8;
const MAX_EXPRESSIONS = 9;
const MAX_PICTURE_BYTES = 512 * 1024;
const MAX_PICTURE_SIDE = 1024;
const MAX_PICTURES = MAX_EXPRESSIONS * 4 * 2; // room for a full replacement before the old ones are pruned
const CODE_LETTERS = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
const HASH = /^[0-9a-f]{64}$/;
const BASE64URL = /^[A-Za-z0-9_-]{43}$/;

const json = (body, status = 200) => Response.json(body, { status, headers: { "cache-control": "no-store" } });
const fail = (status, error) => json({ error }, status);
const now = () => Math.floor(Date.now() / 1000);

const base64url = (bytes) => btoa(String.fromCharCode(...bytes)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
const randomToken = () => base64url(crypto.getRandomValues(new Uint8Array(32)));
const digest = async (data) => new Uint8Array(await crypto.subtle.digest("SHA-256", data));
const hex = (bytes) => [...bytes].map((b) => b.toString(16).padStart(2, "0")).join("");
const hashText = async (text) => base64url(await digest(new TextEncoder().encode(text)));
const friendCode = () => [...crypto.getRandomValues(new Uint8Array(8))].map((b) => CODE_LETTERS[b % 32]).join("");

// Names are drawn by the app's UI, which reads <tags> as formatting.
const cleanName = (name, fallback) =>
  String(name ?? "").replace(/[<>\u0000-\u001f\u007f]/g, "").trim().slice(0, 32) || fallback;

const number = (value, min, max, fallback) =>
  Number.isFinite(value) ? Math.min(max, Math.max(min, value)) : fallback;
const placement = (p, scale) => ({
  x: number(p?.x, -3, 3, 0), y: number(p?.y, -1, 1, 0), scale: number(p?.scale, 0.1, 3, scale), mirror: p?.mirror === true,
});

/** Where everyone sits on the website's stage and OBS page, and how they move. */
function cleanScene(body) {
  const friends = Array.isArray(body?.friends) ? body.friends : [];
  return {
    self: placement(body?.self, 1),
    friends: friends.filter((p) => /^[a-z0-9]{1,40}$/.test(p?.id)).slice(0, MAX_WATCH)
      .map((p) => ({ id: p.id, ...placement(p, 0.7) })),
    bounce: number(body?.bounce, 0, 1, 0.5),
    dim: number(body?.dim, 0, 0.8, 0),
    blink: body?.blink !== false,
    blinkEvery: number(body?.blinkEvery, 1, 12, 4),
  };
}

/** Width and height of a PNG or JPEG, or null if it is neither. */
function pictureSize(b) {
  const view = new DataView(b.buffer, b.byteOffset, b.byteLength);
  if (b.length > 24 && view.getUint32(0) === 0x89504e47 && view.getUint32(4) === 0x0d0a1a0a)
    return { width: view.getUint32(16), height: view.getUint32(20) };
  if (b.length > 4 && b[0] === 0xff && b[1] === 0xd8) {
    for (let i = 2; i + 9 < b.length; ) {
      if (b[i] !== 0xff) return null;
      const marker = b[i + 1];
      if (marker >= 0xc0 && marker <= 0xcf && marker !== 0xc4 && marker !== 0xc8 && marker !== 0xcc)
        return { height: view.getUint16(i + 5), width: view.getUint16(i + 7) };
      i += 2 + view.getUint16(i + 2);
    }
  }
  return null;
}

export class Hub extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env);
    this.sql = ctx.storage.sql;
    this.sql.exec(`
      CREATE TABLE IF NOT EXISTS users (id TEXT PRIMARY KEY, name TEXT, code TEXT UNIQUE, share INTEGER DEFAULT 0,
        look TEXT DEFAULT '[]', version INTEGER DEFAULT 0, created INTEGER);
      CREATE TABLE IF NOT EXISTS sessions (token TEXT PRIMARY KEY, user TEXT, expires INTEGER);
      CREATE TABLE IF NOT EXISTS signins (key TEXT PRIMARY KEY, target TEXT, challenge TEXT, user TEXT, expires INTEGER);
      CREATE TABLE IF NOT EXISTS views (user TEXT PRIMARY KEY, key TEXT UNIQUE);
      CREATE TABLE IF NOT EXISTS scenes (user TEXT PRIMARY KEY, data TEXT);
      CREATE TABLE IF NOT EXISTS friends (a TEXT, b TEXT, accepted INTEGER DEFAULT 0, PRIMARY KEY (a, b));
      CREATE TABLE IF NOT EXISTS pictures (user TEXT, hash TEXT, type TEXT, data BLOB, PRIMARY KEY (user, hash));
    `);
    ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair("ping", "pong"));
  }

  all(query, ...values) { return this.sql.exec(query, ...values).toArray(); }
  one(query, ...values) { return this.all(query, ...values)[0] ?? null; }

  async fetch(request) {
    const url = new URL(request.url);
    const path = url.pathname;
    try {
      if (request.method === "GET" && path === "/auth/start") return this.authStart(url);
      if (request.method === "GET" && path === "/auth/callback") return await this.authCallback(url);
      if (request.method === "GET" && path === "/auth/dev") return this.authDev(url);
      if (request.method === "POST" && path === "/auth/token") return await this.authToken(request);

      const session = await this.session(request);
      if (!session) return fail(401, "Sign in first.");
      if (session.view) return this.viewApi(request, path, session.user);
      return await this.api(request, path, session.user, session.token);
    } catch (error) {
      if (error instanceof SyntaxError) return fail(400, "That request couldn't be read.");
      console.error(error);
      return fail(500, "Something went wrong on the server.");
    }
  }

  // ------------------------------------------------------------------ sign-in
  // The app listens on 127.0.0.1, or the website's /pngtuber page is returned to; either sends a challenge, and only
  // whoever holds the matching verifier can turn the one-time code into a session.

  loginRequest(url) {
    const challenge = url.searchParams.get("challenge") ?? "";
    if (!BASE64URL.test(challenge)) return null;
    let target;
    const web = url.searchParams.get("web");
    if (web) {
      let back;
      try { back = new URL(web); } catch { return null; }
      if (!allowedOrigin(back.origin, this.env) || back.pathname !== "/pngtuber") return null;
      target = back.origin + back.pathname;
    } else {
      const port = Number(url.searchParams.get("port"));
      if (!Number.isInteger(port) || port < 1024 || port > 65535) return null;
      target = `http://127.0.0.1:${port}/`;
    }
    this.sql.exec("DELETE FROM signins WHERE expires < ?", now());
    return { target, challenge };
  }

  // Who you are comes from your Mystic account: the website is asked, and answers with a short signed ticket. So only
  // people with an account (which takes an invite) can use the relay.
  authStart(url) {
    const login = this.loginRequest(url);
    if (!login) return fail(400, "Start signing in from Mystic PNG.");

    if (!this.env.SITE_URL || !this.env.RELAY_SECRET) return fail(503, "Mystic sign-in isn't set up yet.");
    const state = randomToken();
    this.sql.exec("INSERT INTO signins VALUES (?, ?, ?, NULL, ?)", "state:" + state, login.target, login.challenge, now() + 600);
    const site = new URL("/api/auth/account", this.env.SITE_URL);
    site.searchParams.set("relay_state", state);
    return Response.redirect(site.toString(), 302);
  }

  async authCallback(url) {
    const ticket = await this.readTicket(url.searchParams.get("ticket") ?? "");
    const key = "state:" + (ticket?.state ?? "");
    const login = ticket && this.one("SELECT * FROM signins WHERE key = ? AND expires >= ?", key, now());
    if (!login) return new Response("Sign-in was cancelled or took too long. Try again from Mystic PNG.", { status: 400 });
    this.sql.exec("DELETE FROM signins WHERE key = ?", key);
    this.saveUser("m" + ticket.id, cleanName(ticket.name, "Mystic user"));
    return this.finishLogin(login.target, login.challenge, "m" + ticket.id);
  }

  /** What the website signed (base64url JSON, a dot, its HMAC), or null if it didn't or it is too old. */
  async readTicket(text) {
    const [body, signature, extra] = text.split(".");
    if (!this.env.RELAY_SECRET || !body || !BASE64URL.test(signature ?? "") || extra !== undefined) return null;
    const encode = (s) => new TextEncoder().encode(s);
    const decode = (s) => Uint8Array.from(atob(s.replace(/-/g, "+").replace(/_/g, "/")), (c) => c.charCodeAt(0));
    try {
      const secret = await crypto.subtle.importKey("raw", encode(this.env.RELAY_SECRET), { name: "HMAC", hash: "SHA-256" },
        false, ["verify"]);
      if (!(await crypto.subtle.verify("HMAC", secret, decode(signature), encode("relay|" + body)))) return null;
      const ticket = JSON.parse(new TextDecoder().decode(decode(body)));
      return /^[a-z0-9]{1,39}$/.test(ticket.id) && ticket.expires >= now() ? ticket : null;
    } catch {
      return null;
    }
  }

  /** Sign-in without the website, for testing on your own PC. */
  authDev(url) {
    if (this.env.DEV_LOGIN !== "1" || !isLocal(url.hostname)) return fail(404, "Not found.");
    const login = this.loginRequest(url);
    const name = cleanName(url.searchParams.get("name"), "");
    if (!login || !name) return fail(400, "Bad test sign-in.");
    const id = "t" + name.toLowerCase().replace(/[^a-z0-9]/g, "");
    this.saveUser(id, name);
    return this.finishLogin(login.target, login.challenge, id);
  }

  saveUser(id, name) {
    if (this.one("SELECT id FROM users WHERE id = ?", id)) this.sql.exec("UPDATE users SET name = ? WHERE id = ?", name, id);
    else this.sql.exec("INSERT INTO users (id, name, code, created) VALUES (?, ?, ?, ?)", id, name, friendCode(), now());
  }

  finishLogin(target, challenge, user) {
    const code = randomToken();
    this.sql.exec("INSERT INTO signins VALUES (?, ?, ?, ?, ?)", "code:" + code, target, challenge, user, now() + 120);
    return Response.redirect(`${target}?code=${code}`, 302);
  }

  async authToken(request) {
    const { code, verifier } = await request.json();
    const key = "code:" + code;
    const login = this.one("SELECT * FROM signins WHERE key = ? AND expires >= ?", key, now());
    this.sql.exec("DELETE FROM signins WHERE key = ?", key);
    if (!login || typeof verifier !== "string" || (await hashText(verifier)) !== login.challenge)
      return fail(403, "That sign-in has expired. Try again.");
    const token = randomToken();
    this.sql.exec("DELETE FROM sessions WHERE expires < ?", now());
    this.sql.exec("INSERT INTO sessions VALUES (?, ?, ?)", await hashText(token), login.user, now() + SESSION_DAYS * 86400);
    return json({ token });
  }

  async session(request) {
    // Browsers can't set headers on a websocket, so there the token comes as the second "subprotocol".
    const bearer = /^Bearer ([A-Za-z0-9_-]{43})$/.exec(request.headers.get("authorization") ?? "") ??
      /^mystic, ?([A-Za-z0-9_-]{43})$/.exec(request.headers.get("sec-websocket-protocol") ?? "");
    if (!bearer) return null;
    const token = await hashText(bearer[1]);
    const row = this.one("SELECT user, expires FROM sessions WHERE token = ? AND expires >= ?", token, now());
    if (!row) {
      const view = this.one("SELECT user FROM views WHERE key = ?", bearer[1]);
      return view ? { user: view.user, view: true } : null;
    }
    if (row.expires < now() + (SESSION_DAYS - 1) * 86400)
      this.sql.exec("UPDATE sessions SET expires = ? WHERE token = ?", now() + SESSION_DAYS * 86400, token);
    return { user: row.user, token };
  }

  // ------------------------------------------------------------------ signed-in API

  async api(request, path, me, token) {
    const method = request.method;
    if (method === "GET" && path === "/live") return this.live(request, me, false);
    if (method === "GET" && path === "/me") return json(this.view(me));
    if (path === "/me/viewkey" && (method === "GET" || method === "POST")) return this.viewKey(me, method === "POST");
    if (method === "PUT" && path === "/me/scene") return this.saveScene(me, await request.json());
    if (method === "DELETE" && path === "/me") return this.deleteAccount(me);
    if (method === "POST" && path === "/me/signout") {
      this.sql.exec("DELETE FROM sessions WHERE token = ?", token);
      return json({});
    }
    if (method === "POST" && path === "/me/newcode") {
      this.sql.exec("UPDATE users SET code = ? WHERE id = ?", friendCode(), me);
      return json(this.view(me));
    }
    if (method === "PUT" && path === "/me/share") {
      const { share } = await request.json();
      this.sql.exec("UPDATE users SET share = ? WHERE id = ?", share === true ? 1 : 0, me);
      if (share !== true) this.stopWatching(me, () => true);
      this.refresh([...this.friendIds(me), me]);
      return json(this.view(me));
    }
    if (method === "POST" && path.startsWith("/friends/")) return this.friendAction(path.slice(9), me, await request.json());
    if (method === "PUT" && path === "/me/look") return this.saveLook(me, await request.json());

    const upload = /^\/me\/pictures\/([0-9a-f]{64})$/.exec(path);
    if (method === "PUT" && upload) return this.savePicture(me, upload[1], request);

    if (method === "GET") return this.person(path, me);
    return fail(404, "Not found.");
  }

  /** Someone's look or one of its pictures: your own, or a friend's who is sharing. */
  person(path, me) {
    const theirs = /^\/users\/([a-z0-9]+)\/(look|pictures\/([0-9a-f]{64}))$/.exec(path);
    if (theirs) {
      const owner = theirs[1];
      if (!this.maySee(me, owner)) return fail(403, "They aren't sharing their PNGtuber with you.");
      if (theirs[2] === "look") {
        const row = this.one("SELECT name, look, version FROM users WHERE id = ?", owner);
        return json({ name: row.name, version: row.version, expressions: JSON.parse(row.look) });
      }
      const picture = this.one("SELECT type, data FROM pictures WHERE user = ? AND hash = ?", owner, theirs[3]);
      if (!picture) return fail(404, "No such picture.");
      return new Response(picture.data, { headers: { "content-type": picture.type } });
    }
    return fail(404, "Not found.");
  }

  // ------------------------------------------------------------------ the OBS page
  // Its address carries a view key: it can show your scene and nothing else.

  viewApi(request, path, me) {
    if (request.method !== "GET") return fail(403, "This link can only show your scene.");
    if (path === "/live") return this.live(request, me, true);
    if (path === "/view") {
      const user = this.one("SELECT id, name, version FROM users WHERE id = ?", me);
      const scene = this.scene(me);
      const friends = this.view(me).friends.filter((f) => scene.friends.some((p) => p.id === f.id));
      return json({ id: user.id, name: user.name, version: user.version, scene, friends });
    }
    return this.person(path, me);
  }

  viewKey(me, replace) {
    if (replace) {
      this.sql.exec("DELETE FROM views WHERE user = ?", me);
      for (const ws of this.ctx.getWebSockets(me)) if (ws.deserializeAttachment().view) ws.close(4002, "Link replaced");
    }
    let key = this.one("SELECT key FROM views WHERE user = ?", me)?.key;
    if (!key) this.sql.exec("INSERT INTO views VALUES (?, ?)", me, (key = randomToken()));
    return json({ key });
  }

  scene(me) {
    const row = this.one("SELECT data FROM scenes WHERE user = ?", me);
    return row ? JSON.parse(row.data) : cleanScene({});
  }

  saveScene(me, body) {
    const scene = cleanScene(body);
    this.sql.exec("INSERT OR REPLACE INTO scenes VALUES (?, ?)", me, JSON.stringify(scene));
    for (const ws of this.ctx.getWebSockets(me)) if (ws.deserializeAttachment().view) this.send(ws, { t: "refresh" });
    return json({ scene });
  }

  view(me) {
    const user = this.one("SELECT * FROM users WHERE id = ?", me);
    const rows = this.all(
      `SELECT u.id, u.name, u.share, u.version, f.accepted, f.a = ?1 AS mine FROM friends f
       JOIN users u ON u.id = CASE WHEN f.a = ?1 THEN f.b ELSE f.a END WHERE f.a = ?1 OR f.b = ?1 ORDER BY u.name`, me);
    const person = (r) => ({ id: r.id, name: r.name });
    return {
      id: user.id, name: user.name, code: user.code, share: !!user.share, version: user.version,
      pictures: this.all("SELECT hash FROM pictures WHERE user = ?", me).map((r) => r.hash),
      friends: rows.filter((r) => r.accepted).map((r) => ({
        ...person(r), sharing: !!r.share, version: r.version,
        online: this.ctx.getWebSockets(r.id).some((ws) => !ws.deserializeAttachment().view),
      })),
      incoming: rows.filter((r) => !r.accepted && !r.mine).map(person),
      outgoing: rows.filter((r) => !r.accepted && r.mine).map(person),
      watchers: this.watchers(me), scene: this.scene(me), look: JSON.parse(user.look),
    };
  }

  link(x, y) { return this.one("SELECT * FROM friends WHERE (a = ?1 AND b = ?2) OR (a = ?2 AND b = ?1)", x, y); }
  maySee(me, owner) {
    if (me === owner) return true;
    return !!this.link(me, owner)?.accepted && !!this.one("SELECT 1 FROM users WHERE id = ? AND share = 1", owner);
  }
  friendIds(me) {
    return this.all("SELECT CASE WHEN a = ?1 THEN b ELSE a END AS id FROM friends WHERE (a = ?1 OR b = ?1) AND accepted = 1", me)
      .map((r) => r.id);
  }
  count(me) { return this.one("SELECT COUNT(*) AS n FROM friends WHERE a = ?1 OR b = ?1", me).n; }

  friendAction(action, me, body) {
    if (action === "request") {
      const code = String(body.code ?? "").toUpperCase().replace(/[^A-Z0-9]/g, "");
      const other = this.one("SELECT id FROM users WHERE code = ?", code)?.id;
      if (!other) return fail(404, "Nobody has that friend code.");
      if (other === me) return fail(400, "That is your own code.");
      const existing = this.link(me, other);
      if (existing?.accepted) return fail(409, "You're already friends.");
      if (existing?.a === me) return fail(409, "You already asked them.");
      if (existing) this.sql.exec("UPDATE friends SET accepted = 1 WHERE a = ? AND b = ?", other, me); // they asked first
      else {
        if (this.count(me) >= MAX_FRIENDS || this.count(other) >= MAX_FRIENDS) return fail(409, "That friend list is full.");
        this.sql.exec("INSERT INTO friends (a, b) VALUES (?, ?)", me, other);
      }
      this.refresh([other, me]);
      return json(this.view(me));
    }

    const other = String(body.id ?? "");
    const existing = this.link(me, other);
    if (!existing) return fail(404, "No such friend.");
    if (action === "accept") {
      if (existing.b !== me) return fail(400, "Only they can accept this one.");
      this.sql.exec("UPDATE friends SET accepted = 1 WHERE a = ? AND b = ?", other, me);
    } else if (action === "remove") {
      this.sql.exec("DELETE FROM friends WHERE (a = ?1 AND b = ?2) OR (a = ?2 AND b = ?1)", me, other);
      this.stopWatching(me, (id) => id === other);
      this.stopWatching(other, (id) => id === me);
    } else return fail(404, "Not found.");
    this.refresh([other, me]);
    return json(this.view(me));
  }

  async savePicture(me, hash, request) {
    if (Number(request.headers.get("content-length") ?? 0) > MAX_PICTURE_BYTES) return fail(413, "That picture is too big.");
    const bytes = new Uint8Array(await request.arrayBuffer());
    if (bytes.length > MAX_PICTURE_BYTES) return fail(413, "That picture is too big.");
    const size = pictureSize(bytes);
    if (!size || size.width < 1 || size.height < 1 || size.width > MAX_PICTURE_SIDE || size.height > MAX_PICTURE_SIDE)
      return fail(400, "Pictures must be PNG or JPEG, up to 1024 pixels a side.");
    if (hex(await digest(bytes)) !== hash) return fail(400, "The picture didn't arrive intact.");
    if (this.one("SELECT COUNT(*) AS n FROM pictures WHERE user = ?", me).n >= MAX_PICTURES)
      return fail(409, "Too many pictures.");
    this.sql.exec("INSERT OR REPLACE INTO pictures VALUES (?, ?, ?, ?)",
      me, hash, bytes[0] === 0x89 ? "image/png" : "image/jpeg", bytes);
    return json({});
  }

  saveLook(me, body) {
    if (!Array.isArray(body.expressions) || body.expressions.length > MAX_EXPRESSIONS) return fail(400, "Too many expressions.");
    const have = new Set(this.all("SELECT hash FROM pictures WHERE user = ?", me).map((r) => r.hash));
    const used = new Set();
    const expressions = [];
    for (const e of body.expressions) {
      const out = { name: cleanName(e?.name, "Expression") };
      for (const slot of ["idle", "talk", "blink", "talkBlink"]) {
        const hash = e?.[slot] ?? "";
        if (hash !== "" && (!HASH.test(hash) || !have.has(hash))) return fail(400, "Upload the pictures first.");
        out[slot] = hash;
        if (hash) used.add(hash);
      }
      expressions.push(out);
    }
    for (const hash of have)
      if (!used.has(hash)) this.sql.exec("DELETE FROM pictures WHERE user = ? AND hash = ?", me, hash);
    this.sql.exec("UPDATE users SET look = ?, version = version + 1 WHERE id = ?", JSON.stringify(expressions), me);
    this.refresh([...this.friendIds(me), me]);
    return json(this.view(me));
  }

  deleteAccount(me) {
    const friends = this.all("SELECT CASE WHEN a = ?1 THEN b ELSE a END AS id FROM friends WHERE a = ?1 OR b = ?1", me)
      .map((r) => r.id);
    this.stopWatching(me, () => true);
    for (const id of friends) this.stopWatching(id, (watched) => watched === me);
    for (const ws of this.ctx.getWebSockets(me)) ws.close(4001, "Account deleted");
    this.sql.exec("DELETE FROM users WHERE id = ?", me);
    this.sql.exec("DELETE FROM sessions WHERE user = ?", me);
    this.sql.exec("DELETE FROM pictures WHERE user = ?", me);
    this.sql.exec("DELETE FROM signins WHERE user = ?", me);
    this.sql.exec("DELETE FROM views WHERE user = ?", me);
    this.sql.exec("DELETE FROM scenes WHERE user = ?", me);
    this.sql.exec("DELETE FROM friends WHERE a = ?1 OR b = ?1", me);
    this.refresh(friends);
    return json({});
  }

  // ------------------------------------------------------------------ live signal
  // Each socket remembers whose PNGtuber it has on screen; only those people's states are sent to it.

  live(request, me, view) {
    if (request.headers.get("upgrade") !== "websocket") return fail(426, "Expected a websocket.");
    const same = this.ctx.getWebSockets(me).filter((ws) => ws.deserializeAttachment().view === view);
    for (const old of same.slice(0, -2)) old.close(4000, "Opened elsewhere");
    const [client, server] = Object.values(new WebSocketPair());
    this.ctx.acceptWebSocket(server, [me]);
    server.serializeAttachment({ user: me, view, mic: false, watch: [], talking: false, expr: 0 });
    if (view) this.send(server, this.stateOf(me));
    else this.refresh(this.friendIds(me));
    const headers = request.headers.has("sec-websocket-protocol") ? { "sec-websocket-protocol": "mystic" } : {};
    return new Response(null, { status: 101, webSocket: client, headers });
  }

  send(ws, message) {
    try { ws.send(JSON.stringify(message)); } catch { /* closing */ }
  }

  refresh(userIds) {
    for (const id of userIds) for (const ws of this.ctx.getWebSockets(id)) this.send(ws, { t: "refresh" });
  }

  /** The state of one person as their watchers see it. */
  stateOf(id, except) {
    // The OBS page only listens. Of the rest, one that has sent a state has the microphone.
    const open = this.ctx.getWebSockets(id)
      .filter((ws) => ws !== except && ws.readyState === 1 && !ws.deserializeAttachment().view);
    const socket = open.filter((ws) => ws.deserializeAttachment().mic).at(-1) ?? open.at(-1);
    if (!socket) return { t: "state", id, online: false, talking: false, expr: 0 };
    const { talking, expr } = socket.deserializeAttachment();
    return { t: "state", id, online: true, talking, expr };
  }

  broadcast(id, except) {
    const shared = !!this.one("SELECT 1 FROM users WHERE id = ? AND share = 1", id);
    const state = this.stateOf(id, except);
    for (const ws of this.ctx.getWebSockets()) {
      const to = ws.deserializeAttachment();
      // Your own OBS page always hears you; friends only while you share.
      if (ws !== except && (to.user === id ? to.view : shared && to.watch.includes(id))) this.send(ws, state);
    }
  }

  /** Names of the people who currently have `me` on their screen. */
  watchers(me, except) {
    const ids = new Set(this.ctx.getWebSockets()
      .filter((ws) => ws !== except && ws.deserializeAttachment().user !== me &&
        ws.deserializeAttachment().watch.includes(me))
      .map((ws) => ws.deserializeAttachment().user));
    return [...ids].map((id) => this.one("SELECT name FROM users WHERE id = ?", id)?.name).filter(Boolean).sort();
  }

  tellWatchers(id, except) {
    const names = this.watchers(id, except);
    for (const ws of this.ctx.getWebSockets(id)) this.send(ws, { t: "watchers", names });
  }

  /** Takes `watched` off the screens of the viewers `drop` picks. */
  stopWatching(watched, drop) {
    for (const ws of this.ctx.getWebSockets()) {
      const state = ws.deserializeAttachment();
      if (state.user === watched || !state.watch.includes(watched) || !drop(state.user)) continue;
      state.watch = state.watch.filter((id) => id !== watched);
      ws.serializeAttachment(state);
      this.send(ws, { t: "state", id: watched, online: false, talking: false, expr: 0 });
    }
    this.tellWatchers(watched);
  }

  webSocketMessage(ws, text) {
    if (typeof text !== "string" || text.length > 1000) return;
    let message;
    try { message = JSON.parse(text); } catch { return; }
    const state = ws.deserializeAttachment();

    if (message.t === "state" && !state.view) {
      const talking = message.talking === true;
      const expr = Number.isInteger(message.expr) && message.expr >= 0 && message.expr < MAX_EXPRESSIONS ? message.expr : 0;
      const mic = message.mic !== false; // the website says false while its microphone is off
      if (mic === state.mic && talking === state.talking && expr === state.expr) return;
      ws.serializeAttachment({ ...state, mic, talking, expr });
      this.broadcast(state.user);
    } else if (message.t === "watch" && Array.isArray(message.ids)) {
      const watch = [...new Set(message.ids)].filter((id) => typeof id === "string" && this.maySee(state.user, id))
        .slice(0, MAX_WATCH);
      const changed = [...new Set([...state.watch, ...watch])].filter((id) => state.watch.includes(id) !== watch.includes(id));
      ws.serializeAttachment({ ...state, watch });
      for (const id of watch) this.send(ws, this.stateOf(id));
      for (const id of changed) this.tellWatchers(id);
    }
  }

  webSocketClose(ws) { this.gone(ws); }
  webSocketError(ws) { this.gone(ws); }

  gone(ws) {
    const { user, view, watch } = ws.deserializeAttachment();
    ws.serializeAttachment({ user, view, mic: false, watch: [], talking: false, expr: 0 });
    if (!view) this.broadcast(user, ws);
    for (const id of watch) this.tellWatchers(id, ws);
    if (!view) this.refresh(this.friendIds(user));
    try { ws.close(1000, "bye"); } catch { /* already closed */ }
  }
}
