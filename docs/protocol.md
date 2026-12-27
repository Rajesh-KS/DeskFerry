# DeskFerry protocol, version 1

Early draft. It can change until the first release.

## Connection

- TCP, default port 7443, with TLS 1.2 or 1.3. The app keeps one connection open.
- All numbers are big endian.
- Each message is one frame: `u32 length`, `u8 type`, `payload`. The length counts the type and the payload.
- Largest payload: 1,024 bytes before login, 65,536 bytes after login.
- The server closes the connection after a malformed frame, an unknown type, a wrong length or an unknown code.

A **server code** tells the app where the server is and which certificate to trust:
`host:port#fingerprint`. The fingerprint is the SHA-256 of the certificate (DER) in hex.
Without `#fingerprint` the certificate must pass the normal check for that host name.

## Login

1. App sends `Hello` with the protocol version and its public key.
2. Server sends `Challenge`: 32 random bytes.
3. App sends `Proof`: a signature over these bytes, one after the other:
   - the ASCII text `DeskFerry login v1`
   - the challenge
   - SHA-256 of the server certificate that the app sees
   - SHA-256 of the app's public key
4. Server sends `Welcome` with the ID. A new key gets a new random ID; a known key keeps its ID.

The key is ECDSA on P-256. The public key is a 91-byte SubjectPublicKeyInfo with an uncompressed
point. The signature uses SHA-256 and is 64 bytes, `r` then `s` (IEEE P1363). Java and Android
produce DER signatures, so they need a conversion.

If the same key logs in twice, the older connection gets `Error 5` and is closed. An app that
gets this must not reconnect by itself.

## Staying online

The app sends `Ping` every 10 seconds. Both sides treat 30 seconds of silence as a lost connection.

## Sessions

1. Controller sends `Connect`. It gets `ConnectPending`, or `ConnectFailed`.
2. Host gets `Incoming` and sends `Answer`. No answer in 30 seconds means no.
3. After a yes, both get `SessionStarted`. After a no, the controller gets `ConnectFailed`.
4. Both can send `Data`. The server passes it on unchanged and does not look inside.
5. Either side sends `EndSession`; both get `SessionEnded`. The controller can also do this while waiting.

A device can be in one session at a time. Messages for a session that no longer exists are ignored.
If the receiver is slow, the server stops reading from the sender.

In version 0.1 `Data` holds a UTF-8 test message. The server could read it. End-to-end encryption
is the next step and will change this.

## Messages

| Type | Name | From | Payload |
| --- | --- | --- | --- |
| 1 | Hello | app | `u16` version (1), public key |
| 2 | Challenge | server | 32 bytes |
| 3 | Proof | app | 64 bytes |
| 4 | Welcome | server | `u32` ID |
| 5 | Ping | app | empty |
| 6 | Pong | server | empty |
| 7 | Error | server | `u8` code; then the server closes |
| 16 | StatusQuery | app | `u32` ID |
| 17 | StatusReply | server | `u32` ID, `u8`: 0 offline, 1 online, 2 try later |
| 32 | Connect | controller | `u32` ID of the host |
| 33 | ConnectPending | server | `u32` session, `u32` ID of the host |
| 34 | ConnectFailed | server | `u32` ID of the host, `u8` reason |
| 35 | Incoming | server | `u32` session, `u32` ID of the controller |
| 36 | Answer | host | `u32` session, `u8`: 0 no, 1 yes |
| 37 | SessionStarted | server | `u32` session, `u32` ID of the other PC, `u8` your role: 1 controller, 2 host |
| 38 | EndSession | both | `u32` session |
| 39 | SessionEnded | server | `u32` session, `u8` reason: 1 ended, 2 connection lost, 3 timed out |
| 40 | Data | both | `u32` session, up to 65,532 bytes |

Error codes: 1 malformed, 2 wrong version, 3 login failed, 4 too many, 5 replaced, 6 server problem.

ConnectFailed reasons: 1 offline or unknown ID, 2 busy, 3 declined, 4 timed out, 5 too many, 6 own ID.

IDs are from 100000000 to 999999999.
