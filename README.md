# DeskFerry

A free, open-source remote desktop app for Windows, written from scratch in C#. Android comes later.

You can see and control another Windows PC after its user accepts and tells you a one-time password. Text that you
copy appears on both PCs, and you can send files, look into folders if the host allows it, chat and talk.

**Status: early test version.** The connection is encrypted from PC to PC, but the encryption has not been checked by
an expert, so do not rely on it for sensitive data.

## How to use it

### 1. Get the program

Both PCs need Windows 10 or 11 (64-bit) and the same version of DeskFerry.

1. Download `DeskFerry.exe` from the [Releases](https://github.com/Rajesh-KS/DeskFerry/releases) page.
   It is one file, and there is nothing to install.
2. Start it on both PCs. The program is not signed, so Windows may say "Windows protected your PC". If your file is
   from the page above, choose **More info**, then **Run anyway**.
3. If Windows asks about the firewall, allow **private networks**.

### 2. Connect two PCs in the same network

This needs no account, no server and no internet.

1. Both PCs must say **Ready to connect**.
2. On your PC, type the ID of the other PC and press **Connect**.
3. On the other PC, press **Accept**.
4. On your PC, type the one-time password that the other PC shows.

### 3. Connect two PCs in different networks

Here a server on the internet has to introduce the two PCs to each other. **DeskFerry comes without a server, and
nobody's account is in it.** One of the two people needs a free account at Cloudflare, without a credit card, and
DeskFerry puts a server into it. The other person needs no account, only a code. Nobody needs a GitHub account.

**The person with the server does this once:**

1. Make a free account at [Cloudflare](https://dash.cloudflare.com/sign-up) and confirm your email address.
2. In DeskFerry, open **Settings**, "Internet server", **Set up**, and press **Open the Cloudflare page**.
   It is [this page](https://dash.cloudflare.com/profile/api-tokens?permissionGroupKeys=%5B%7B%22key%22%3A%22workers_scripts%22%2C%22type%22%3A%22edit%22%7D%2C%7B%22key%22%3A%22account_settings%22%2C%22type%22%3A%22read%22%7D%5D&accountId=%2A&zoneId=all&name=DeskFerry).
3. Everything is filled in there. Press **Continue to summary**, then **Create token**, and copy the token.
4. Paste the token in DeskFerry and press **Set up my server**. After a few minutes at most, the bottom left says
   **Online**.
5. Press **Copy code for a friend** and send the code to the other person.

**The other person does this once:**

1. In DeskFerry, open **Settings**, "Internet server", **Set up**.
2. Paste the code and press **Save**. The bottom left then says **Online**.

From then on, connect as in part 2. The code contains the password of the server, so give it only to people who may use
it. It does not open any PC.

More about this, for example what the token may do, how to lock somebody out and what is free per day: [docs/server-setup.md](docs/server-setup.md).

### 4. Reach your own PC while nobody is there

Turn on "Unattended access" in the settings of that PC and choose an access password. It works while you are signed in
to Windows there.

For the lock screen, signing in and administrator prompts, choose "Access while this PC is locked" in the settings.
It installs a Windows service with an ID and a password of its own. The same window removes it completely.
If you change the internet server or update DeskFerry, open that window and save it again.

### If something does not work

| What happens | What to do |
| --- | --- |
| Two PCs in the same network do not find each other | Allow DeskFerry for private networks in the Windows firewall, and set the network to "Private" in the Windows settings. A guest Wi-Fi often keeps PCs apart; then use an internet server. |
| The other PC is offline | DeskFerry must be running there. In different networks, both PCs need the same internet server and must say "Online". |
| "Wrong password for the internet server" | The owner gave the server a new password. Ask for the new code and paste it. |
| Cloudflare does not accept the token | Copy it again, or make a new one with the button in the settings. Cloudflare shows a token only once. |
| Cloudflare says that your email address is not verified | Open the mail from Cloudflare, confirm the address, and press **Set up my server** again. |
| The internet server stops working during the day | What is free per day may be used up. It starts again at midnight UTC, which is 5:30 in the morning in India. |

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
