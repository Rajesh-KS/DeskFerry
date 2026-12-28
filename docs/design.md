# DeskFerry design

A free, open-source remote desktop app. Windows to Windows first, Android later.

It has two uses:

- **Support:** the other person presses Accept before anything happens.
- **Your own PC:** connect with a password when nobody is there. Off until the owner turns it on.

There will never be a hidden mode. When someone is connected, the host always sees it.

## Decisions

- Written from scratch, without WebRTC: our own protocol, server and relay.
- Encryption algorithms and video codecs are not our own. They come from .NET, Windows and
  well-known libraries.
- C# and .NET 10 for app and server, WPF for the windows.
- A session starts through the server (TCP) and changes to a direct connection (UDP) if there is a way.
  Then the two PCs know the internet address of each other.
- QUIC is not used, because .NET supports it only on newer Windows versions.
- `src/Core` has no Windows code, so that an Android app can use the same protocol.
- No PC ever depends on a third one. In one network, PCs find each other by their ID, and the app of the PC
  that is called contains the small server for that call. Between networks a server on the internet is needed;
  it runs on the free plan of Cloudflare, or on any Linux computer.
- DeskFerry has no server of its own for everybody. Everybody brings his own and gives its code, which contains
  a password, to the people who may use it. So nobody uses up what is free for someone else.
- A PC makes its ID from its key, so it has the same ID with and without the internet.

## Security rules

- TLS between app and server, and separate end-to-end encryption between the two PCs.
- A server stores only IDs and public keys. It must not be able to read screens, files or passwords.
- Nothing is sent before the host agrees and the keys are checked.
- The host enforces every permission itself. Hiding a button on the other side is not enough.
- Five wrong passwords block further tries. The host counts them, not the server.
- The access password is off by default and saved only in a form that Windows encrypts for its user.
- Access to a locked PC needs a Windows service, which the owner installs in a window that asks for an
  administrator. The service is a second host with its own ID and password. It has no channel to the app of
  the user, because every program of that user could use it to press "Yes" in an administrator prompt.
- The service gives only screen, mouse and keyboard. Files would go around the sign-in of Windows.
- Changed, repeated or oversized messages end the connection.
- File names are checked, files stay inside the chosen folder, and no file is opened by itself.
- The controller cannot click or type in DeskFerry's own windows on the host, so it cannot answer for the
  person there. With full control there are other ways to change a PC, so the host has to keep watching.
- No secret or key goes into the repository.

The protocol has not been audited by an expert. See [SECURITY.md](../SECURITY.md).

## Phases

All phases are built. Nobody has tested them on many PCs yet.

| Phase | What |
| --- | --- |
| 0 | Project, CI |
| 1 | Server, IDs, relay, online status |
| 2 | Password check and end-to-end encryption |
| 3 | Accept window and seeing the screen |
| 4 | Mouse and keyboard |
| 5 | Clipboard, chat, files, folder browsing |
| 6 | H.264 video and automatic quality |
| 7 | Voice and system sound |
| 8 | Direct connection (UDP) |
| 9 | Access to your own PC, settings, device list |
| 10 | Windows service: lock screen, UAC, Ctrl+Alt+Del |
| 11 | The server inside the app |
| 12 | Same network without any server; server for the internet at Cloudflare; no server code |

Android comes next.
