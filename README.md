# DeskFerry

A free, open-source remote desktop app, written from scratch in C#.
Windows to Windows first; Android later.

**Status: early development. You cannot connect to another PC yet.**

## Build

Needs Windows 11 and the .NET 10 SDK.

    dotnet test tests/Core.Tests/DeskFerry.Core.Tests.csproj
    dotnet run --project src/App/DeskFerry.App.csproj

## Layout

    src/Core     shared values and, later, protocol and encryption
    src/App      Windows app (WPF)
    src/Server   ID, connection setup and relay server
    tests/       tests

## Use it honestly

Only connect to a PC that you own or that its user has asked you to help with.
DeskFerry will never have a hidden mode.

## License

Apache-2.0. See [LICENSE](LICENSE).
