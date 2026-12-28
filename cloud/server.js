// Built from src by "npm run build". Do not change it by hand.
var __defProp = Object.defineProperty;
var __name = (target, value) => __defProp(target, "name", { value, configurable: true });

// src/index.ts
import { DurableObject } from "cloudflare:workers";

// src/protocol.ts
var VERSION = 5;
var MAX_PAYLOAD = 65536;
var MAX_PAYLOAD_BEFORE_LOGIN = 1024;
var Type = {
  Hello: 1,
  Challenge: 2,
  Proof: 3,
  Welcome: 4,
  Error: 7,
  StatusQuery: 16,
  StatusReply: 17,
  Connect: 32,
  ConnectPending: 33,
  ConnectFailed: 34,
  Incoming: 35,
  Answer: 36,
  SessionStarted: 37,
  EndSession: 38,
  SessionEnded: 39,
  Data: 40
};
var ErrorCode = { Malformed: 1, WrongVersion: 2, LoginFailed: 3, TooMany: 4, Replaced: 5, ServerProblem: 6, IdTaken: 7 };
var Failure = { Offline: 1, Busy: 2, Declined: 3, TimedOut: 4, TooMany: 5, OwnId: 6 };
var End = { Ended: 1, ConnectionLost: 2, TimedOut: 3 };
var Status = { Offline: 0, Online: 1, TryLater: 2 };
var Role = { Controller: 1, Host: 2 };
var MIN_ID = 1e8;
var MAX_ID = 999999999;
var CHOICES = 16;
var Malformed = class extends Error {
  static {
    __name(this, "Malformed");
  }
};
var Reader = class {
  constructor(bytes) {
    this.bytes = bytes;
  }
  bytes;
  static {
    __name(this, "Reader");
  }
  at = 0;
  take(count) {
    if (this.at + count > this.bytes.length) throw new Malformed();
    this.at += count;
    return this.bytes.subarray(this.at - count, this.at);
  }
  rest = /* @__PURE__ */ __name(() => this.take(this.bytes.length - this.at), "rest");
  u8 = /* @__PURE__ */ __name(() => this.take(1)[0], "u8");
  u16 = /* @__PURE__ */ __name(() => this.u8() * 256 + this.u8(), "u16");
  u32 = /* @__PURE__ */ __name(() => this.u16() * 65536 + this.u16(), "u32");
  /** One of the numbers from 0 or `first` to `last`. */
  code(first, last) {
    const value = this.u8();
    if (value < first || value > last) throw new Malformed();
    return value;
  }
  id() {
    const id = this.u32();
    if (id < MIN_ID || id > MAX_ID) throw new Malformed();
    return id;
  }
  end() {
    if (this.at !== this.bytes.length) throw new Malformed();
  }
};
var u32 = /* @__PURE__ */ __name((value) => Uint8Array.of(value >>> 24, value >>> 16, value >>> 8, value), "u32");
function message(type, ...parts) {
  const pieces = parts.map((p) => typeof p === "number" ? Uint8Array.of(p) : p);
  const all = new Uint8Array(1 + pieces.reduce((sum, p) => sum + p.length, 0));
  all[0] = type;
  let at = 1;
  for (const piece of pieces) {
    all.set(piece, at);
    at += piece.length;
  }
  return all;
}
__name(message, "message");
var KEY_HEADER = Uint8Array.fromHex("3059301306072A8648CE3D020106082A8648CE3D03010703420004");
var KEY_SIZE = KEY_HEADER.length + 64;
var isWellFormed = /* @__PURE__ */ __name((key) => key.length === KEY_SIZE && KEY_HEADER.every((b, i) => key[i] === b), "isWellFormed");
var text = /* @__PURE__ */ __name((value) => new TextEncoder().encode(value), "text");
var sha256 = /* @__PURE__ */ __name(async (...parts) => new Uint8Array(await crypto.subtle.digest("SHA-256", join(...parts))), "sha256");
function join(...parts) {
  const all = new Uint8Array(parts.reduce((sum, p) => sum + p.length, 0));
  let at = 0;
  for (const part of parts) {
    all.set(part, at);
    at += part.length;
  }
  return all;
}
__name(join, "join");
async function belongsTo(id, key) {
  for (let choice = 0; choice < CHOICES; choice++) {
    const hash = await sha256(text("DeskFerry ID"), Uint8Array.of(choice), key);
    const number = new DataView(hash.buffer).getBigUint64(0);
    if (Number(number % BigInt(MAX_ID - MIN_ID + 1)) + MIN_ID === id) return true;
  }
  return false;
}
__name(belongsTo, "belongsTo");
async function isProof(key, id, challenge, host, signature) {
  try {
    const algorithm = { name: "ECDSA", namedCurve: "P-256" };
    const imported = await crypto.subtle.importKey("spki", join(key), algorithm, false, ["verify"]);
    const content = join(text("DeskFerry login v5"), challenge, await sha256(text(host.toLowerCase())), u32(id), await sha256(key));
    return await crypto.subtle.verify({ name: "ECDSA", hash: "SHA-256" }, imported, join(signature), content);
  } catch {
    return false;
  }
}
__name(isProof, "isProof");

// src/index.ts
var index_default = {
  async fetch(request, env) {
    if (new URL(request.url).pathname !== "/") return new Response("Not found", { status: 404 });
    const problem = keyProblem(env.SERVER_KEY);
    const isApp = request.headers.get("Upgrade")?.toLowerCase() === "websocket";
    if ((isApp || request.headers.has("Authorization")) && (problem || !await knowsKey(request, env.SERVER_KEY)))
      return new Response("Wrong server password", { status: 401 });
    if (!isApp) return new Response(`DeskFerry server, protocol ${VERSION}
${problem ? `Not ready: ${problem}
` : "Ready.\n"}`);
    return env.FERRY.getByName("all").fetch(request);
  }
};
function keyProblem(key) {
  const length = (key ?? "").trim().length;
  return length === 0 ? "the secret SERVER_KEY is missing." : length < 12 || length > 100 ? "SERVER_KEY must have 12 to 100 characters." : void 0;
}
__name(keyProblem, "keyProblem");
async function knowsKey(request, key) {
  const hash = /* @__PURE__ */ __name(async (text2) => new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text2))), "hash");
  const wanted = `Bearer ${(await hash("DeskFerry server password v1" + key.trim())).toHex().toUpperCase()}`;
  return crypto.subtle.timingSafeEqual(await hash(request.headers.get("Authorization") ?? ""), await hash(wanted));
}
__name(knowsKey, "knowsKey");
var ANSWER_TIME = 3e4;
var LOGIN_TIME = 1e4;
var SILENCE_LIMIT = 9e4;
var CLOSED = 4e3;
var Limit = class {
  constructor(perSecond, burst) {
    this.perSecond = perSecond;
    this.burst = burst;
  }
  perSecond;
  burst;
  static {
    __name(this, "Limit");
  }
  left = /* @__PURE__ */ new Map();
  take(who, count = 1) {
    const now = Date.now();
    if (this.left.size > 1e4) this.left.clear();
    const before = this.left.get(who) ?? { tokens: this.burst, at: now };
    const tokens = Math.min(this.burst, before.tokens + (now - before.at) / 1e3 * this.perSecond);
    const isFine = tokens >= count;
    this.left.set(who, { tokens: isFine ? tokens - count : tokens, at: now });
    return isFine;
  }
};
var Ferry = class extends DurableObject {
  static {
    __name(this, "Ferry");
  }
  devices = /* @__PURE__ */ new Map();
  online = /* @__PURE__ */ new Map();
  checking = /* @__PURE__ */ new Set();
  connections = new Limit(1, 60);
  queries = new Limit(2, 120);
  connects = new Limit(20 / 60, 20);
  newIds = new Limit(Number(this.env.NEW_IDS_PER_HOUR) / 3600, Number(this.env.NEW_IDS_PER_HOUR));
  bytes = new Limit(5 * 1024 * 1024, 32 * 1024 * 1024);
  messages = new Limit(300, 2e3);
  constructor(ctx, env) {
    super(ctx, env);
    ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair("ping", "pong"));
    ctx.storage.sql.exec("CREATE TABLE IF NOT EXISTS owners (id INTEGER PRIMARY KEY, key TEXT NOT NULL) STRICT");
    ctx.storage.sql.exec("CREATE TABLE IF NOT EXISTS joined (day INTEGER PRIMARY KEY, count INTEGER NOT NULL) STRICT");
    for (const socket of ctx.getWebSockets()) {
      const device = socket.deserializeAttachment();
      if (!device) continue;
      this.devices.set(socket, device);
      if (device.isOnline) this.online.set(device.id, socket);
    }
  }
  async fetch(request) {
    const address = groupOf(request.headers.get("CF-Connecting-IP") ?? "unknown");
    const isOpen = /* @__PURE__ */ __name((d) => d.address === address, "isOpen");
    if (!this.connections.take(address) || [...this.devices.values()].filter(isOpen).length >= Number(this.env.CONNECTIONS_PER_ADDRESS))
      return new Response("Too many connections", { status: 429 });
    const { 0: app, 1: socket } = new WebSocketPair();
    this.ctx.acceptWebSocket(socket);
    this.set(socket, { address, host: new URL(request.url).hostname, since: Date.now() });
    await this.wakeIn(LOGIN_TIME);
    return new Response(null, { status: 101, webSocket: app });
  }
  async webSocketMessage(socket, data) {
    const device = this.devices.get(socket);
    if (!device) return;
    try {
      if (typeof data === "string") throw new Malformed();
      const bytes = new Uint8Array(data);
      if (bytes.length === 0 || bytes.length - 1 > (device.isOnline ? MAX_PAYLOAD : MAX_PAYLOAD_BEFORE_LOGIN)) throw new Malformed();
      if (!device.isOnline) await this.logIn(socket, device, bytes);
      else if (!this.messages.take(String(device.id)) || !this.bytes.take(String(device.id), bytes.length)) this.refuse(socket, ErrorCode.TooMany);
      else this.handle(socket, device, bytes);
    } catch (e) {
      this.refuse(socket, e instanceof Malformed ? ErrorCode.Malformed : ErrorCode.ServerProblem);
    }
  }
  webSocketClose(socket) {
    this.leave(socket);
  }
  webSocketError(socket) {
    this.leave(socket);
  }
  /** For requests that nobody answered, and connections that never logged in. */
  async alarm() {
    const now = Date.now();
    let next = Infinity;
    for (const [socket, device] of [...this.devices]) {
      if (!device.isOnline) {
        if (now - device.since >= LOGIN_TIME) {
          this.leave(socket);
          socket.close(CLOSED, "No login");
        } else next = Math.min(next, device.since + LOGIN_TIME);
      }
      const session = device.session;
      if (!session || session.isOpen || !session.isHost) continue;
      if (now - session.askedAt < ANSWER_TIME) {
        next = Math.min(next, session.askedAt + ANSWER_TIME);
        continue;
      }
      const controller = this.free(socket, device);
      if (controller) send(controller, message(Type.ConnectFailed, u32(device.id), Failure.TimedOut));
      send(socket, message(Type.SessionEnded, u32(session.number), End.TimedOut));
    }
    if (next < Infinity) await this.ctx.storage.setAlarm(next);
  }
  // Login
  async logIn(socket, device, bytes) {
    if (this.checking.has(socket)) throw new Malformed();
    const reader = new Reader(bytes);
    const type = reader.u8();
    if (type === Type.Hello && !device.challenge) {
      if (reader.u16() !== VERSION) return this.refuse(socket, ErrorCode.WrongVersion);
      const id2 = reader.id(), key2 = reader.take(KEY_SIZE);
      reader.end();
      const challenge = crypto.getRandomValues(new Uint8Array(32));
      this.set(socket, { ...device, id: id2, key: key2.toBase64(), challenge: challenge.toBase64() });
      send(socket, message(Type.Challenge, challenge));
      return;
    }
    if (type !== Type.Proof || !device.challenge) throw new Malformed();
    const signature = reader.take(64), id = device.id, key = Uint8Array.fromBase64(device.key);
    reader.end();
    this.checking.add(socket);
    try {
      const isRight = isWellFormed(key) && await isProof(key, id, Uint8Array.fromBase64(device.challenge), device.host, signature) && await belongsTo(id, key);
      if (!this.devices.has(socket)) return;
      const refused = isRight ? this.claim(id, device) : ErrorCode.LoginFailed;
      if (refused) return this.refuse(socket, refused);
    } finally {
      this.checking.delete(socket);
    }
    const old = this.online.get(id);
    if (old) this.refuse(old, ErrorCode.Replaced);
    this.set(socket, { address: device.address, host: device.host, since: device.since, id, isOnline: true });
    this.online.set(id, socket);
    send(socket, message(Type.Welcome, u32(id)));
  }
  /** An ID belongs to the first key that uses it. */
  claim(id, device) {
    const sql = this.ctx.storage.sql;
    const owner = sql.exec("SELECT key FROM owners WHERE id = ?", id).toArray()[0];
    if (owner) return owner.key === device.key ? void 0 : ErrorCode.IdTaken;
    const day = Math.floor(Date.now() / 864e5);
    const today = sql.exec("SELECT count FROM joined WHERE day = ?", day).toArray()[0]?.count ?? 0;
    if (today >= Number(this.env.NEW_IDS_PER_DAY) || !this.newIds.take(device.address)) return ErrorCode.TooMany;
    sql.exec("INSERT INTO joined (day, count) VALUES (?, 1) ON CONFLICT (day) DO UPDATE SET count = count + 1", day);
    sql.exec("INSERT INTO owners (id, key) VALUES (?, ?)", id, device.key);
    return void 0;
  }
  // Everything after login. Nothing here waits, so the order of messages stays.
  handle(socket, device, bytes) {
    const reader = new Reader(bytes);
    const id = device.id;
    switch (reader.u8()) {
      case Type.Data: {
        const session = device.session;
        if (reader.u32() !== session?.number || !session.isOpen) return;
        const peer = this.online.get(session.peer);
        if (peer) send(peer, bytes);
        return;
      }
      case Type.StatusQuery: {
        const other = reader.id();
        reader.end();
        send(socket, message(Type.StatusReply, u32(other), !this.queries.take(device.address) ? Status.TryLater : this.find(other) ? Status.Online : Status.Offline));
        return;
      }
      case Type.Connect:
        return this.call(socket, device, reader);
      case Type.Answer: {
        const number = reader.u32(), answer = reader.code(0, 2);
        reader.end();
        const session = device.session;
        if (session?.number !== number || session.isOpen || !session.isHost) return;
        if (answer !== 1) {
          const controller2 = this.free(socket, device);
          if (controller2) send(controller2, message(Type.ConnectFailed, u32(id), answer === 2 ? Failure.Busy : Failure.Declined));
          return;
        }
        const controller = this.online.get(session.peer), other = this.devices.get(controller);
        this.set(socket, { ...device, session: { ...session, isOpen: true } });
        this.set(controller, { ...other, session: { ...other.session, isOpen: true } });
        send(socket, message(Type.SessionStarted, u32(number), u32(other.id), Role.Host));
        send(controller, message(Type.SessionStarted, u32(number), u32(id), Role.Controller));
        return;
      }
      case Type.EndSession: {
        const number = reader.u32();
        reader.end();
        if (device.session?.number !== number) return;
        const peer = this.free(socket, device);
        for (const one of [socket, peer]) if (one) send(one, message(Type.SessionEnded, u32(number), End.Ended));
        return;
      }
      default:
        throw new Malformed();
    }
  }
  call(socket, device, reader) {
    const target = reader.id(), mode = reader.code(1, 4), access = reader.code(1, 2), name = reader.rest();
    if (name.length > 64) throw new Malformed();
    const id = device.id;
    const host = this.find(target);
    const failure = !this.connects.take(device.address) ? Failure.TooMany : target === id ? Failure.OwnId : !host ? Failure.Offline : device.session || this.devices.get(host).session ? Failure.Busy : void 0;
    if (failure || !host) return send(socket, message(Type.ConnectFailed, u32(target), failure ?? Failure.Offline));
    const number = crypto.getRandomValues(new Uint32Array(1))[0];
    const session = { number, isOpen: false, askedAt: Date.now() };
    this.set(socket, { ...device, session: { ...session, peer: target, isHost: false } });
    this.set(host, { ...this.devices.get(host), session: { ...session, peer: id, isHost: true } });
    send(socket, message(Type.ConnectPending, u32(number), u32(target)));
    send(host, message(Type.Incoming, u32(number), u32(id), mode, access, name));
    this.ctx.waitUntil(this.wakeIn(ANSWER_TIME));
  }
  /** An app whose PC went to sleep or lost its network stays connected for us. Its pings tell. */
  find(id) {
    const socket = this.online.get(id);
    if (!socket) return void 0;
    const heard = Math.max(this.devices.get(socket).since, this.ctx.getWebSocketAutoResponseTimestamp(socket)?.getTime() ?? 0);
    if (Date.now() - heard < SILENCE_LIMIT) return socket;
    this.leave(socket);
    socket.close(CLOSED, "Silent");
    return void 0;
  }
  /** Ends the session of a device and returns the other one. */
  free(socket, device) {
    const peer = this.online.get(device.session.peer);
    this.set(socket, { ...device, session: void 0 });
    if (peer) this.set(peer, { ...this.devices.get(peer), session: void 0 });
    return peer;
  }
  leave(socket) {
    const device = this.devices.get(socket);
    if (!device) return;
    const session = device.session;
    const peer = session && this.free(socket, device);
    this.devices.delete(socket);
    if (device.isOnline && this.online.get(device.id) === socket) this.online.delete(device.id);
    if (peer)
      send(peer, !session.isOpen && session.isHost ? message(Type.ConnectFailed, u32(device.id), Failure.Offline) : message(Type.SessionEnded, u32(session.number), End.ConnectionLost));
  }
  refuse(socket, code) {
    this.leave(socket);
    send(socket, message(Type.Error, code));
    socket.close(CLOSED + code);
  }
  set(socket, device) {
    this.devices.set(socket, device);
    socket.serializeAttachment(device);
  }
  async wakeIn(time) {
    const at = Date.now() + time, planned = await this.ctx.storage.getAlarm();
    if (planned === null || planned > at) await this.ctx.storage.setAlarm(at);
  }
};
function send(socket, bytes) {
  try {
    socket.send(bytes);
  } catch {
  }
}
__name(send, "send");
function groupOf(address) {
  if (!address.includes(":")) return address;
  const [head = "", tail] = address.toLowerCase().split("::");
  const start = head ? head.split(":") : [], end = tail ? tail.split(":") : [];
  const all = tail === void 0 ? start : [...start, ...Array(Math.max(0, 8 - start.length - end.length)).fill("0"), ...end];
  return all.slice(0, 4).map((part) => part.replace(/^0+(?=.)/, "")).join(":");
}
__name(groupOf, "groupOf");
export {
  Ferry,
  index_default as default
};
