# DeskFerry

A free, open-source remote desktop app, written from scratch in C#.
Windows to Windows first; Android later.

**Status: early development.** Two PCs can find each other by ID and exchange test messages.
You cannot see or control a screen yet, and there is no end-to-end encryption yet, so do not
send anything private.

## Try it

1. Start a server: see [docs/server-setup.md](docs/server-setup.md).
2. Start DeskFerry on two PCs and paste the same server code into both.
3. Type the ID of one PC into the other and press Connect. Press Accept on the first PC.

## Build

Needs Windows 11 and the .NET 10 SDK.

    dotnet test tests/Core.Tests/DeskFerry.Core.Tests.csproj
    dotnet test tests/Server.Tests/DeskFerry.Server.Tests.csproj
    dotnet test tests/App.Tests/DeskFerry.App.Tests.csproj
    dotnet run --project src/App/DeskFerry.App.csproj

The server and its tests also build on Linux.

## Layout

    src/Core     protocol, login and the connection to the server
    src/App      Windows app (WPF)
    src/Server   IDs, connection setup and relay server
    tests/       tests
    docs/        design, protocol and server setup

## Use it honestly

Only connect to a PC that you own or that its user has asked you to help with.
DeskFerry will never have a hidden mode.

## License

Apache-2.0. See [LICENSE](LICENSE).
