# DeskFerry protocol, version 5

Early draft. It can change until the first release.

## Connection

An app can use three kinds of servers. They speak the same messages:

- the small one inside each app. It leads only to the PC that it runs on, for PCs in the same network;
- the one on the web (folder `cloud`), for PCs in different networks;
- the program for Linux, if someone wants to run a server for other networks himself.

The first and the third:

- TCP, default port 7443, with TLS 1.2 or 1.3.
- All numbers are big endian.
- Each message is one frame: `u32 length`, `u8 type`, `payload`. The length counts the type and the payload.
- Largest payload: 1,024 bytes before login, 65,536 bytes after login.
- The server closes the connection after a malformed frame, an unknown type, a wrong length or an unknown code.

A **server code** tells the app where the server is and which certificate to trust:
`host:port#fingerprint`. The fingerprint is the SHA-256 of the certificate (DER) in hex.
Without `#fingerprint` the certificate must pass the normal check for that host name.

The one on the web has an address like `wss://name/`. It uses a WebSocket. Each binary message is one frame:
`u8 type`, `payload`. The texts `ping` and `pong` take the place of `Ping` and `Pong`, every 30 seconds; both
sides treat a longer silence (75 and 90 seconds) as a lost connection. The app opens it with the header
`Authorization: Bearer PROOF`, where PROOF is SHA-256 over the ASCII text `DeskFerry server password v1` and the
password of the server in UTF-8, as 64 hex digits in capitals. Without it the answer is 401. A normal request for
`/` with this header is answered in the same way, or with a text that contains `Ready.` A server code for people has the
form `https://name/#password`.

## IDs

A PC calculates its ID from its public key and needs no server for it. For a choice *n* from 0 to 15:
SHA-256 over the ASCII text `DeskFerry ID`, the byte *n* and the public key; the first 8 bytes as a number,
modulo 900,000,000, plus 100,000,000. A PC starts with *n* = 0. On each server an ID belongs to the first key
that uses it. If the server for other networks says that another key has the ID, the PC takes the next *n* and
keeps it. An ID is not a secret and not a proof of who someone is; the password is.

## Finding a PC in the same network

All apps listen on UDP port 7444. To find an ID, an app sends 64 bytes to the broadcast address of each of its
networks, several times within 0.7 seconds: `DFfindID`, 16 random bytes, `u32` ID, zero bytes. The PC with that
ID answers with `DFhereme`, the same 16 bytes, the TCP port (`u16`) of the server inside its app and the
SHA-256 of that server's certificate. The certificate is a new one after each start. Anyone in the network
could answer with a lie. He then gets a connection, but he does not know the password, and the password check
notices that.

An app tries the same network first and the server for other networks after that.

## Login

1. App sends `Hello` with the protocol version, its ID and its public key.
2. Server sends `Challenge`: 32 random bytes.
3. App sends `Proof`: a signature over these bytes, one after the other:
   - the ASCII text `DeskFerry login v5`
   - the challenge
   - SHA-256 of the server certificate that the app sees, or on the web of the host name in small letters
   - the ID (`u32`)
   - SHA-256 of the app's public key
4. Server checks that the ID belongs to the key and that no other key has it, and sends `Welcome` with the ID.

The key is ECDSA on P-256. The public key is a 91-byte SubjectPublicKeyInfo with an uncompressed
point. The signature uses SHA-256 and is 64 bytes, `r` then `s` (IEEE P1363). Java and Android
produce DER signatures, so they need a conversion.

If the same key logs in twice, the older connection gets `Error 5` and is closed. An app that
gets this must not reconnect by itself.

## Staying online

The app sends `Ping` every 10 seconds. Both sides treat 30 seconds of silence as a lost connection.

## Sessions

1. Controller sends `Connect`. It gets `ConnectPending`, or `ConnectFailed`.
2. Host gets `Incoming` and sends `Answer`. No answer in 30 seconds means no. A host that is in a session over
   another server answers "busy".
3. After a yes, both get `SessionStarted`. After a no, the controller gets `ConnectFailed`.
4. Both can send `Data`. The server passes it on unchanged and does not look inside.
5. Either side sends `EndSession`; both get `SessionEnded`. The controller can also do this while waiting.

A device can be in one session at a time. Messages for a session that no longer exists are ignored.
If the receiver is slow, the server stops reading from the sender.

## Password check and encryption

This runs inside `Data`, so the server carries it without being part of it. The first byte of every
`Data` message says what follows:

| Byte | From | Content |
| --- | --- | --- |
| 1 | controller | round 1 (1,600 bytes) |
| 2 | host | round 1, round 2 (2,400 bytes) |
| 3 | controller | round 2, controller tag (832 bytes) |
| 4 | host | host tag (32 bytes) |
| 5 | host | wrong password; `u8` tries left |
| 6 | both | encrypted data |
| 7 | both | the direct connection is dead, see below |

Anything else, or a message at the wrong time, ends the session.

The password check is J-PAKE (RFC 8236, three passes) as in BouncyCastle, with SHA-256 and the
3072-bit group of NIST (`JPakePrimeOrderGroups.NIST_3072`: `p` 384 bytes, `q` 32 bytes).

- Names in the proofs: `controller 111111111` and `host 222222222`, with the IDs.
- The password as a number: its UTF-8 bytes, big endian, modulo `q`.
- Round 1: `g^x1`, `g^x2`, proof of `x1`, proof of `x2`. Round 2: `A`, proof of `x2*s`.
- A proof is `g^v` and `r = v - x*h mod q`. `h` is SHA-256 over the generator, `g^v`, `g^x` and the
  name of the sender. Each has a `u32` length in front; numbers have no leading zero bytes.
  `h` is read as a signed big endian number.
- On the wire, numbers modulo `p` have 384 bytes and numbers modulo `q` have 32 bytes.

Keys: HKDF-SHA256 with the J-PAKE key (384 bytes) as input, the info text `DeskFerry session keys`, and
as salt the SHA-256 of all this in a row:

- the ASCII text `DeskFerry session v4`
- `u32` session, `u32` controller ID, `u32` host ID, `u8` mode, `u8` access
- message 1, message 2, and message 3 without its tag (all without the first byte)

The 128 bytes of output are: controller tag, host tag, key for data from the controller, key for data
from the host.

The password is the one-time password, or for access 2 the access password after PBKDF2-SHA256 with 600,000
rounds: salt `DeskFerry access ` and the ID of the host as a number, 32 bytes, written as 64 capital hex
digits. A host without an access password answers no. With one, it answers yes without asking anybody.

The host checks the controller tag first. If it is wrong, the host counts a wrong password and sends
only message 5. It must never send its own tag before that, or a caller could test guesses without
being counted. After five wrong passwords the host refuses everything for five minutes. The access
password is counted separately, and each further block is three times longer, up to four hours.

Encrypted data is AES-256-GCM: ciphertext, then a 16-byte tag. The nonce is 12 bytes: four zero bytes
and a `u64` that counts the messages in this direction from 0. It is not sent. A message that does not
decrypt ends the session.

## Inside the encrypted session

The first decrypted byte is the kind. Unknown kinds are ignored; a broken message ends the session.

| Kind | Name | From | Content |
| --- | --- | --- | --- |
| 1 | Chat | both | UTF-8 text |
| 2 | Allowed | host | `u16` permissions |
| 3 | Echo | both | `u32` number; the other side answers with kind 4 |
| 4 | EchoReply | both | `u32` number |
| 10 | Monitors | host | `u8` count; for each: `i32` x, `i32` y, `u16` width, `u16` height, `u8` primary |
| 11 | View | controller | `u8` monitor, `u8` quality: 1 auto, 2 fast, 3 sharp, `u8` can show video |
| 12 | FramePart | host | `u32` frame, `u8` last part, bytes |
| 13 | FrameShown | controller | `u32` frame |
| 14 | ScreenState | host | `u8`: 0 Windows hides the screen, 1 visible |
| 15 | Cursor | host | `u8` shape |
| 20 | MouseMove | controller | `u8` monitor, `u16` x, `u16` y in real pixels |
| 21 | MouseButton | controller | `u8`: 1 left, 2 right, 3 middle, 4 back, 5 forward; `u8` down |
| 22 | MouseWheel | controller | `i16` delta (120 is one step), `u8` sideways |
| 23 | Key | controller | `u16` scan code, `u16` Windows key code, `u8` extended, `u8` down |
| 24 | ReleaseAll | controller | empty: let go of all keys and buttons |
| 25 | CtrlAltDel | controller | empty |
| 30 | ClipboardPart | both | `u8` last part, part of the UTF-8 text |
| 40 | FileOffer | both | `u32` file, `i64` size, `u32` request or 0, name (`u16` length, UTF-8), folder or empty |
| 41 | FileAnswer | receiver | `u32` file, `u8`: 0 no, 1 yes |
| 42 | FilePart | sender | `u32` file, bytes |
| 43 | FileEnd | sender | `u32` file, SHA-256 of the whole file |
| 44 | FileResult | receiver | `u32` file, `u8`: 0 failed, 1 saved |
| 45 | FileCancel | both | `u32` file, `u8`: 1 from the sender of the file, 0 from its receiver |
| 46 | FileProgress | receiver | `u32` file, `i64` bytes written so far |
| 50 | ListFolder | controller | `u32` request, path; an empty path asks for drives and usual folders |
| 51 | FolderListing | host | `u32` request, `u8` status, `u8` last part, entries |
| 52 | GetFile | controller | `u32` request, path |
| 53 | GetFileRefused | host | `u32` request |
| 60 | Voice | both | one Opus packet, one channel |
| 61 | MicState | both | `u8` on; only information for the other side |
| 62 | WantSound | controller | `u8` on: it wants to hear the host PC |
| 63 | PcSound | host | one Opus packet, two channels |
| 70 | DirectOffer | both | 32 random bytes, `u8` count, for each address 16 bytes IPv6 (or IPv4 as `::ffff:`) and `u16` port |
| 71 | DirectSwitch | both | empty: my next messages come directly |

Permissions: 1 screen, 2 control, 4 clipboard, 8 files, 16 chat, 32 voice, 64 system sound,
128 browse folders, 256 Ctrl+Alt+Del. The host enforces them; what the controller asks for does not matter.

**Screen.** The host sends nothing until `View` arrives. The parts of a frame in a row are: `u8` monitor,
`u16` width, `u16` height, `u16` count, and for each changed area `u8` kind, `u16` x, y, width, height,
`u32` length and the data. Kinds: 1 a JPEG image, 2 the first picture of a new video, 3 the next picture
of that video in the same place. The host never has more than two frames on the way that were not confirmed
with `FrameShown`, or four while a video runs.

**Video.** H.264 with NV12 pictures, BT.709, brightness 16 to 235, at most one area at a time. Its position
and size are even numbers, from 64 x 64 to 4096 x 2304. Every picture gives one picture back at once. The
host uses video only if `View` said that the controller can show it, for areas that change a lot. When they
stop, it sends them again as images. If the controller cannot decode the video, it sends `View` again
without video.

**Clipboard.** Only text, at most 2 MB, and only what is copied during the session. Text that a password
manager marks as private is not sent.

**Files.** Each side numbers the files it sends, from 1. The user of the receiving PC allows every file,
except one that this side asked for with `GetFile`; the host's user allows that one before `FileOffer`
comes. Never more than 1 MB is on the way without `FileProgress`. The receiver writes to a temporary name,
compares size and hash, and only then gives the file its name. It cleans the name and never replaces a file.

**Folders.** Only with the permission 128. A name is a `u16` length and UTF-8; an entry is `u8` folder,
`i64` size, `i64` seconds since 1970, and the name. Status: 1 fine, 2 not allowed, 3 not found. Only paths
like `C:\Folder` are accepted, never network paths.

**Sound.** Opus with 48,000 samples a second, 20 ms in each packet. Silence is not sent. A microphone is
turned on only by the user of that PC. The host sends what it plays only with the permission 64, after
`WantSound`, and not while the voice of the controller plays, because that would come back.

## Direct connection

After the session is open, both PCs try to reach each other without the server. If that fails, nothing changes.

**Public address.** An app sends a UDP datagram to the port of the server: `DFwhoami`, 16 random bytes and
24 zero bytes. The server replies with `DFyouare`, the same 16 bytes, the address (16 bytes) and the port
(`u16`) that it sees. With a server on the web the app asks `stun.cloudflare.com` on port 3478 instead, with a
Binding request (RFC 8489).

**Keys.** HKDF-SHA256 without salt over the 32 bytes of the controller and the 32 bytes of the host from
`DirectOffer`, info `DeskFerry direct v4`, 128 bytes: datagrams from the controller, datagrams from the
host, report of the controller, report of the host.

**Datagrams** have at most 1,200 bytes: `u64` number, then AES-256-GCM of the content with a 16-byte tag.
The nonce is four zero bytes and the number. A number is never used twice; the receiver ignores numbers
that it knows. Anything that does not decrypt is ignored. The content is one of these, or an Ack followed
by Data:

| Byte | Name | Content |
| --- | --- | --- |
| 1 | Probe | `u64` random, then zero bytes up to the full size |
| 2 | ProbeReply | the same `u64`, then zero bytes up to the full size |
| 3 | Ack | `u32` microseconds since the newest datagram came, `u64` place in the stream up to which the sender may go, `u8` count (1 to 32), ranges of received numbers: `u64` first, `u64` last + 1, highest range first |
| 4 | Data | `u64` place in the stream, `u16` length, bytes |

Both sides send a Probe to all addresses every 0.2 seconds, for up to 10 seconds. A reply proves that a way
works in both directions. After that something is sent at least every 2 seconds.

**Stream.** Each `Data` payload that would go through the server becomes `u32` length and the bytes. Lost
bytes are sent again in new datagrams.

**Changing.** `DirectSwitch` is the last message of a side through the server; the encryption counts on
without a gap. If nothing arrives for 8 seconds, a side sends through the server: byte 7, `u64` number of
complete messages that came directly, HMAC-SHA256 over these nine bytes. The other side does the same and
sends all later messages again through the server. There is no second attempt in that session.

## Messages

| Type | Name | From | Payload |
| --- | --- | --- | --- |
| 1 | Hello | app | `u16` version (5), `u32` ID, public key |
| 2 | Challenge | server | 32 bytes |
| 3 | Proof | app | 64 bytes |
| 4 | Welcome | server | `u32` ID |
| 5 | Ping | app | empty |
| 6 | Pong | server | empty |
| 7 | Error | server | `u8` code; then the server closes |
| 16 | StatusQuery | app | `u32` ID |
| 17 | StatusReply | server | `u32` ID, `u8`: 0 offline, 1 online, 2 try later |
| 32 | Connect | controller | `u32` ID of the host, `u8` mode, `u8` access, name of the PC (UTF-8, up to 64 bytes) |
| 33 | ConnectPending | server | `u32` session, `u32` ID of the host |
| 34 | ConnectFailed | server | `u32` ID of the host, `u8` reason |
| 35 | Incoming | server | `u32` session, `u32` ID of the controller, `u8` mode, `u8` access, name |
| 36 | Answer | host | `u32` session, `u8`: 0 no, 1 yes, 2 busy |
| 37 | SessionStarted | server | `u32` session, `u32` ID of the other PC, `u8` your role: 1 controller, 2 host |
| 38 | EndSession | both | `u32` session |
| 39 | SessionEnded | server | `u32` session, `u8` reason: 1 ended, 2 connection lost, 3 timed out |
| 40 | Data | both | `u32` session, up to 65,532 bytes |

Error codes: 1 malformed, 2 wrong version, 3 login failed, 4 too many, 5 replaced, 6 server problem, 7 another key has the ID.

ConnectFailed reasons: 1 offline or unknown ID, 2 busy, 3 declined, 4 timed out, 5 too many, 6 own ID.

Modes: 1 remote control, 2 view only, 3 files only, 4 chat only. Nobody checks the name.

Access: 1 the user of the host has to accept, 2 with the access password of the host.

IDs are from 100000000 to 999999999.
