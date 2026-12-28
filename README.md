# DeskFerry

A free, open-source remote desktop app, written from scratch in C#.
Windows to Windows first; Android later.

**Status: early development.** You can see and control another Windows PC after its user accepts and
tells you a one-time password. Text that you copy appears on both PCs, and you can send files, look
into folders if the host allows it, chat and talk. The connection is encrypted from PC to PC. The encryption has not
been checked by an expert, so do not rely on it for sensitive data.

## Try it

You need only `DeskFerry.exe` on both PCs.

1. Start it on both. If Windows asks about the firewall, allow **private networks**.
2. Type the ID of one PC into the other and press Connect. Press Accept on the first PC.
3. Type the one-time password that the first PC shows.

PCs in the same network need nothing else, not even the internet. PCs in different networks need a server on the
internet. One of the two people starts his own, which costs nothing, and gives its code to the other one: see
[docs/server-setup.md](docs/server-setup.md).

To reach your own PC while nobody is there, turn on "Unattended access" in its settings and choose an access
password. It works while you are signed in to Windows on that PC.

For the lock screen, signing in and administrator prompts, choose "Access while this PC is locked" in the settings.
It installs a Windows service with an ID and a password of its own. The same window removes it completely.
If you change the internet server or update DeskFerry, open that window and save it again.

## Build

Needs Windows 11 and the .NET 10 SDK.

    dotnet test tests/Core.Tests/DeskFerry.Core.Tests.csproj
    dotnet test tests/Server.Tests/DeskFerry.Server.Tests.csproj
    dotnet test tests/App.Tests/DeskFerry.App.Tests.csproj
    dotnet run --project src/App/DeskFerry.App.csproj

The server and its tests also build on Linux. The one for Cloudflare can run on your own computer:

    cd cloud && npm install && npx wrangler dev --var SERVER_KEY:test-server-password
    DESKFERRY_CLOUD='ws://127.0.0.1:8787/#test-server-password' dotnet test ../tests/Server.Tests/DeskFerry.Server.Tests.csproj

## Layout

    src/Core     protocol, login, password check and encryption
    src/App      Windows app (WPF)
    src/Windows  screen, mouse, keyboard, clipboard, sound and service of Windows
    src/Server   the server: connection setup and relay. The app contains it for its own network
    src/ServerProgram  the same server as a program of its own, for Linux
    cloud/       the server for the internet, for the free plan of Cloudflare (TypeScript)
    tests/       tests
    docs/        design, protocol and server setup

## Use it honestly

Only connect to a PC that you own or that its user has asked you to help with.
DeskFerry will never have a hidden mode.

## License

Apache-2.0. See [LICENSE](LICENSE). DeskFerry uses
[BouncyCastle](https://www.bouncycastle.org) (MIT license) for the password check and
[Concentus](https://github.com/lostromb/concentus) (BSD license) for sound. Their licenses are in
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
