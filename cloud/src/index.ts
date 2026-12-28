import { DurableObject } from "cloudflare:workers";
import {
  belongsTo, End, ErrorCode, Failure, isProof, isWellFormed, KEY_SIZE, Malformed, MAX_PAYLOAD, MAX_PAYLOAD_BEFORE_LOGIN, message, Reader, Role, Status, Type, u32, VERSION,
} from "./protocol";

// The internet server of DeskFerry for the free plan of Cloudflare. It gives nobody an ID: it only knows which key
// an ID belongs to, who is online, and passes messages on that it cannot read.
//
// Everything is in ONE Durable Object. It sleeps while nobody talks, with all connections open. Even awake all day it
// stays below what is free per day (128 MB for 86,400 seconds are 10,800 GB-s of 13,000).

interface Env {
  /** The password of the server, see docs/server-setup.md. Without it nobody can use the server. */
  SERVER_KEY?: string;
  FERRY: DurableObjectNamespace<Ferry>;
  NEW_IDS_PER_HOUR: string;
  NEW_IDS_PER_DAY: string;
  CONNECTIONS_PER_ADDRESS: string;
}

export default {
  async fetch(request, env): Promise<Response> {
    if (new URL(request.url).pathname !== "/") return new Response("Not found", { status: 404 });
    const problem = keyProblem(env.SERVER_KEY);
    if (request.headers.get("Upgrade")?.toLowerCase() !== "websocket")
      return new Response(`DeskFerry server, protocol ${VERSION}\n${problem ? `Not ready: ${problem}\n` : "Ready.\n"}`);
    if (problem || !(await knowsKey(request, env.SERVER_KEY!))) return new Response("Wrong server password", { status: 401 });
    return env.FERRY.getByName("all").fetch(request);
  },
} satisfies ExportedHandler<Env>;

/** What stands in .dev.vars.example is public, so it must never open a server. */
const EXAMPLE_KEY = "change-me-to-your-own-password";

function keyProblem(key: string | undefined): string | undefined {
  const length = (key ?? "").trim().length;
  return length === 0 ? "the secret SERVER_KEY is missing."
    : key!.trim() === EXAMPLE_KEY ? "SERVER_KEY is still the example. Choose a password of your own."
    : length < 12 || length > 100 ? "SERVER_KEY must have 12 to 100 characters."
    : undefined;
}

/** Checked before the Durable Object wakes up, so strangers cost next to nothing. */
async function knowsKey(request: Request, key: string): Promise<boolean> {
  const hash = async (text: string) => new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text)));
  const wanted = `Bearer ${(await hash("DeskFerry server password v1" + key.trim())).toHex().toUpperCase()}`;
  return crypto.subtle.timingSafeEqual(await hash(request.headers.get("Authorization") ?? ""), await hash(wanted));
}

interface Session {
  number: number;
  peer: number;
  isHost: boolean;
  isOpen: boolean;
  askedAt: number;
}

/** What belongs to a connection. It is attached to it, because the memory is gone after a sleep. */
interface Device {
  address: string;
  host: string;
  since: number;
  challenge?: string;
  key?: string;
  /** Known since Hello, but valid only when `isOnline`. */
  id?: number;
  isOnline?: boolean;
  session?: Session;
}

const ANSWER_TIME = 30_000, LOGIN_TIME = 10_000;
/** Apps say something every 30 seconds. */
const SILENCE_LIMIT = 90_000;
/** Sent just before the connection is closed. The code is only for people who look at it with a browser. */
const CLOSED = 4000;

/** Short bursts are fine, the average is limited. */
class Limit {
  private readonly left = new Map<string, { tokens: number; at: number }>();
  constructor(private readonly perSecond: number, private readonly burst: number) {}

  take(who: string, count = 1): boolean {
    const now = Date.now();
    if (this.left.size > 10_000) this.left.clear();
    const before = this.left.get(who) ?? { tokens: this.burst, at: now };
    const tokens = Math.min(this.burst, before.tokens + ((now - before.at) / 1000) * this.perSecond);
    const isFine = tokens >= count;
    this.left.set(who, { tokens: isFine ? tokens - count : tokens, at: now });
    return isFine;
  }
}

export class Ferry extends DurableObject<Env> {
  private readonly devices = new Map<WebSocket, Device>();
  private readonly online = new Map<number, WebSocket>();
  private readonly checking = new Set<WebSocket>();

  private readonly connections = new Limit(1, 60);
  private readonly queries = new Limit(2, 120);
  private readonly connects = new Limit(20 / 60, 20);
  private readonly newIds = new Limit(Number(this.env.NEW_IDS_PER_HOUR) / 3600, Number(this.env.NEW_IDS_PER_HOUR));
  private readonly bytes = new Limit(5 * 1024 * 1024, 32 * 1024 * 1024);
  private readonly messages = new Limit(300, 2000);

  constructor(ctx: DurableObjectState, env: Env) {
    super(ctx, env);
    ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair("ping", "pong"));
    ctx.storage.sql.exec("CREATE TABLE IF NOT EXISTS owners (id INTEGER PRIMARY KEY, key TEXT NOT NULL) STRICT");
    ctx.storage.sql.exec("CREATE TABLE IF NOT EXISTS joined (day INTEGER PRIMARY KEY, count INTEGER NOT NULL) STRICT");
    for (const socket of ctx.getWebSockets()) {
      const device = socket.deserializeAttachment() as Device | null;
      if (!device) continue;
      this.devices.set(socket, device);
      if (device.isOnline) this.online.set(device.id!, socket);
    }
  }

  override async fetch(request: Request): Promise<Response> {
    const address = groupOf(request.headers.get("CF-Connecting-IP") ?? "unknown");
    const isOpen = (d: Device) => d.address === address;
    if (!this.connections.take(address) || [...this.devices.values()].filter(isOpen).length >= Number(this.env.CONNECTIONS_PER_ADDRESS))
      return new Response("Too many connections", { status: 429 });

    const { 0: app, 1: socket } = new WebSocketPair();
    this.ctx.acceptWebSocket(socket);
    this.set(socket, { address, host: new URL(request.url).hostname, since: Date.now() });
    await this.wakeIn(LOGIN_TIME);
    return new Response(null, { status: 101, webSocket: app });
  }

  override async webSocketMessage(socket: WebSocket, data: string | ArrayBuffer): Promise<void> {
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

  override webSocketClose(socket: WebSocket): void {
    this.leave(socket);
  }

  override webSocketError(socket: WebSocket): void {
    this.leave(socket);
  }

  /** For requests that nobody answered, and connections that never logged in. */
  override async alarm(): Promise<void> {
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
      if (controller) send(controller, message(Type.ConnectFailed, u32(device.id!), Failure.TimedOut));
      send(socket, message(Type.SessionEnded, u32(session.number), End.TimedOut));
    }
    if (next < Infinity) await this.ctx.storage.setAlarm(next);
  }

  // Login

  private async logIn(socket: WebSocket, device: Device, bytes: Uint8Array): Promise<void> {
    if (this.checking.has(socket)) throw new Malformed(); // did not wait for our answer
    const reader = new Reader(bytes);
    const type = reader.u8();
    if (type === Type.Hello && !device.challenge) {
      if (reader.u16() !== VERSION) return this.refuse(socket, ErrorCode.WrongVersion);
      const id = reader.id(), key = reader.take(KEY_SIZE);
      reader.end();
      const challenge = crypto.getRandomValues(new Uint8Array(32));
      this.set(socket, { ...device, id, key: key.toBase64(), challenge: challenge.toBase64() });
      send(socket, message(Type.Challenge, challenge));
      return;
    }
    if (type !== Type.Proof || !device.challenge) throw new Malformed();
    const signature = reader.take(64), id = device.id!, key = Uint8Array.fromBase64(device.key!);
    reader.end();

    this.checking.add(socket);
    try {
      const isRight = isWellFormed(key) && (await isProof(key, id, Uint8Array.fromBase64(device.challenge), device.host, signature)) && (await belongsTo(id, key));
      if (!this.devices.has(socket)) return; // left meanwhile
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
  private claim(id: number, device: Device): number | undefined {
    const sql = this.ctx.storage.sql;
    const owner = sql.exec<{ key: string }>("SELECT key FROM owners WHERE id = ?", id).toArray()[0];
    if (owner) return owner.key === device.key ? undefined : ErrorCode.IdTaken;
    const day = Math.floor(Date.now() / 86_400_000);
    const today = sql.exec<{ count: number }>("SELECT count FROM joined WHERE day = ?", day).toArray()[0]?.count ?? 0;
    if (today >= Number(this.env.NEW_IDS_PER_DAY) || !this.newIds.take(device.address)) return ErrorCode.TooMany;
    sql.exec("INSERT INTO joined (day, count) VALUES (?, 1) ON CONFLICT (day) DO UPDATE SET count = count + 1", day);
    sql.exec("INSERT INTO owners (id, key) VALUES (?, ?)", id, device.key!);
    return undefined;
  }

  // Everything after login. Nothing here waits, so the order of messages stays.

  private handle(socket: WebSocket, device: Device, bytes: Uint8Array): void {
    const reader = new Reader(bytes);
    const id = device.id!;
    switch (reader.u8()) {
      case Type.Data: {
        const session = device.session;
        if (reader.u32() !== session?.number || !session.isOpen) return; // it ended a moment ago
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
          const controller = this.free(socket, device);
          if (controller) send(controller, message(Type.ConnectFailed, u32(id), answer === 2 ? Failure.Busy : Failure.Declined));
          return;
        }
        const controller = this.online.get(session.peer)!, other = this.devices.get(controller)!;
        this.set(socket, { ...device, session: { ...session, isOpen: true } });
        this.set(controller, { ...other, session: { ...other.session!, isOpen: true } });
        send(socket, message(Type.SessionStarted, u32(number), u32(other.id!), Role.Host));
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

  private call(socket: WebSocket, device: Device, reader: Reader): void {
    const target = reader.id(), mode = reader.code(1, 4), access = reader.code(1, 2), name = reader.rest();
    if (name.length > 64) throw new Malformed();
    const id = device.id!;
    const host = this.find(target);
    const failure = !this.connects.take(device.address) ? Failure.TooMany
      : target === id ? Failure.OwnId
      : !host ? Failure.Offline
      : device.session || this.devices.get(host)!.session ? Failure.Busy
      : undefined;
    if (failure || !host) return send(socket, message(Type.ConnectFailed, u32(target), failure ?? Failure.Offline));

    const number = crypto.getRandomValues(new Uint32Array(1))[0]!;
    const session = { number, isOpen: false, askedAt: Date.now() };
    this.set(socket, { ...device, session: { ...session, peer: target, isHost: false } });
    this.set(host, { ...this.devices.get(host)!, session: { ...session, peer: id, isHost: true } });
    send(socket, message(Type.ConnectPending, u32(number), u32(target)));
    send(host, message(Type.Incoming, u32(number), u32(id), mode, access, name));
    this.ctx.waitUntil(this.wakeIn(ANSWER_TIME));
  }

  /** An app whose PC went to sleep or lost its network stays connected for us. Its pings tell. */
  private find(id: number): WebSocket | undefined {
    const socket = this.online.get(id);
    if (!socket) return undefined;
    const heard = Math.max(this.devices.get(socket)!.since, this.ctx.getWebSocketAutoResponseTimestamp(socket)?.getTime() ?? 0);
    if (Date.now() - heard < SILENCE_LIMIT) return socket;
    this.leave(socket);
    socket.close(CLOSED, "Silent");
    return undefined;
  }

  /** Ends the session of a device and returns the other one. */
  private free(socket: WebSocket, device: Device): WebSocket | undefined {
    const peer = this.online.get(device.session!.peer);
    this.set(socket, { ...device, session: undefined });
    if (peer) this.set(peer, { ...this.devices.get(peer)!, session: undefined });
    return peer;
  }

  private leave(socket: WebSocket): void {
    const device = this.devices.get(socket);
    if (!device) return;
    const session = device.session;
    const peer = session && this.free(socket, device);
    this.devices.delete(socket);
    if (device.isOnline && this.online.get(device.id!) === socket) this.online.delete(device.id!);
    if (peer)
      send(peer, !session.isOpen && session.isHost ? message(Type.ConnectFailed, u32(device.id!), Failure.Offline)
        : message(Type.SessionEnded, u32(session.number), End.ConnectionLost));
  }

  private refuse(socket: WebSocket, code: number): void {
    this.leave(socket);
    send(socket, message(Type.Error, code));
    socket.close(CLOSED + code);
  }

  private set(socket: WebSocket, device: Device): void {
    this.devices.set(socket, device);
    socket.serializeAttachment(device);
  }

  private async wakeIn(time: number): Promise<void> {
    const at = Date.now() + time, planned = await this.ctx.storage.getAlarm();
    if (planned === null || planned > at) await this.ctx.storage.setAlarm(at);
  }
}

function send(socket: WebSocket, bytes: Uint8Array): void {
  try {
    socket.send(bytes);
  } catch {
    // It is closed, and webSocketClose comes for it.
  }
}

/** An IPv6 customer usually controls a whole /64, so those count as one. */
function groupOf(address: string): string {
  if (!address.includes(":")) return address;
  const [head = "", tail] = address.toLowerCase().split("::");
  const start = head ? head.split(":") : [], end = tail ? tail.split(":") : [];
  const all = tail === undefined ? start : [...start, ...Array<string>(Math.max(0, 8 - start.length - end.length)).fill("0"), ...end];
  return all.slice(0, 4).map(part => part.replace(/^0+(?=.)/, "")).join(":");
}
