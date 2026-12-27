// The same messages as in src/Core/Protocol/Message.cs, see docs/protocol.md. Over a WebSocket each binary
// message is one byte with the type, then the payload. All numbers are big endian.

export const VERSION = 5;
export const MAX_PAYLOAD = 65_536;
export const MAX_PAYLOAD_BEFORE_LOGIN = 1_024;

export const Type = {
  Hello: 1, Challenge: 2, Proof: 3, Welcome: 4, Error: 7,
  StatusQuery: 16, StatusReply: 17,
  Connect: 32, ConnectPending: 33, ConnectFailed: 34, Incoming: 35, Answer: 36,
  SessionStarted: 37, EndSession: 38, SessionEnded: 39, Data: 40,
} as const;

export const ErrorCode = { Malformed: 1, WrongVersion: 2, LoginFailed: 3, TooMany: 4, Replaced: 5, ServerProblem: 6, IdTaken: 7 } as const;
export const Failure = { Offline: 1, Busy: 2, Declined: 3, TimedOut: 4, TooMany: 5, OwnId: 6 } as const;
export const End = { Ended: 1, ConnectionLost: 2, TimedOut: 3 } as const;
export const Status = { Offline: 0, Online: 1, TryLater: 2 } as const;
export const Role = { Controller: 1, Host: 2 } as const;

const MIN_ID = 100_000_000, MAX_ID = 999_999_999, CHOICES = 16;

/** The other side sent something that the protocol does not allow. */
export class Malformed extends Error {}

/** Reads the fields of a message and refuses anything that does not fit exactly. */
export class Reader {
  private at = 0;
  constructor(private readonly bytes: Uint8Array) {}

  take(count: number): Uint8Array {
    if (this.at + count > this.bytes.length) throw new Malformed();
    this.at += count;
    return this.bytes.subarray(this.at - count, this.at);
  }

  rest = () => this.take(this.bytes.length - this.at);
  u8 = () => this.take(1)[0]!;
  u16 = () => this.u8() * 0x100 + this.u8();
  u32 = () => this.u16() * 0x10000 + this.u16();

  /** One of the numbers from 0 or `first` to `last`. */
  code(first: number, last: number): number {
    const value = this.u8();
    if (value < first || value > last) throw new Malformed();
    return value;
  }

  id(): number {
    const id = this.u32();
    if (id < MIN_ID || id > MAX_ID) throw new Malformed();
    return id;
  }

  end(): void {
    if (this.at !== this.bytes.length) throw new Malformed();
  }
}

export const u16 = (value: number) => Uint8Array.of(value >>> 8, value);
export const u32 = (value: number) => Uint8Array.of(value >>> 24, value >>> 16, value >>> 8, value);

export function message(type: number, ...parts: (Uint8Array | number)[]): Uint8Array {
  const pieces = parts.map(p => (typeof p === "number" ? Uint8Array.of(p) : p));
  const all = new Uint8Array(1 + pieces.reduce((sum, p) => sum + p.length, 0));
  all[0] = type;
  let at = 1;
  for (const piece of pieces) {
    all.set(piece, at);
    at += piece.length;
  }
  return all;
}

// Keys and IDs

/** Every P-256 SubjectPublicKeyInfo with an uncompressed point starts like this, so each key has one spelling. */
const KEY_HEADER = Uint8Array.fromHex("3059301306072A8648CE3D020106082A8648CE3D03010703420004");
export const KEY_SIZE = KEY_HEADER.length + 64;

export const isWellFormed = (key: Uint8Array) => key.length === KEY_SIZE && KEY_HEADER.every((b, i) => key[i] === b);

const text = (value: string) => new TextEncoder().encode(value);
const sha256 = async (...parts: Uint8Array[]) => new Uint8Array(await crypto.subtle.digest("SHA-256", join(...parts)));

function join(...parts: Uint8Array[]): Uint8Array<ArrayBuffer> {
  const all = new Uint8Array(parts.reduce((sum, p) => sum + p.length, 0));
  let at = 0;
  for (const part of parts) {
    all.set(part, at);
    at += part.length;
  }
  return all;
}

/** A PC calculates its ID from its key and has 16 choices. */
export async function belongsTo(id: number, key: Uint8Array): Promise<boolean> {
  for (let choice = 0; choice < CHOICES; choice++) {
    const hash = await sha256(text("DeskFerry ID"), Uint8Array.of(choice), key);
    const number = new DataView(hash.buffer).getBigUint64(0);
    if (Number(number % BigInt(MAX_ID - MIN_ID + 1)) + MIN_ID === id) return true;
  }
  return false;
}

/** The device signs our challenge together with our name, so another server cannot use its answer here. */
export async function isProof(key: Uint8Array, id: number, challenge: Uint8Array, host: string, signature: Uint8Array): Promise<boolean> {
  try {
    const algorithm = { name: "ECDSA", namedCurve: "P-256" };
    const imported = await crypto.subtle.importKey("spki", join(key), algorithm, false, ["verify"]);
    const content = join(text("DeskFerry login v5"), challenge, await sha256(text(host.toLowerCase())), u32(id), await sha256(key));
    return await crypto.subtle.verify({ name: "ECDSA", hash: "SHA-256" }, imported, join(signature), content);
  } catch {
    return false; // for example a point that is not on the curve
  }
}
