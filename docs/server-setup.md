# Servers

**PCs in the same network need no server.** DeskFerry finds them by their ID.

PCs in different networks need one computer on the internet that introduces them to each other and, if they
cannot connect directly, passes their data on. It cannot read screens, files or chat. There are two ways to have one:

| | Cloudflare | Your own Linux computer |
| --- | --- | --- |
| Costs | Free plan, no credit card | What the computer costs |
| Always on | Yes | If you keep it on |
| Needs | An account at Cloudflare | A public address, TCP and UDP port 7443 |

DeskFerry comes without such a server, because what is free is limited: everybody brings his own, and gives its code
only to people who may use it. Both PCs must use the same server, so one of the two people needs one. The other one
needs no account, only the code.

## Cloudflare, free

DeskFerry does this for you. You need a free account at Cloudflare and nothing else.

The server runs in **your own** account. Nobody else can see your account, and this repository contains no account and
no server of anybody. The names on the pages of Cloudflare may differ a little from the ones here.

1. Make a free account at [Cloudflare](https://dash.cloudflare.com/sign-up) and confirm your email address.
2. In DeskFerry, open **Settings**, "Internet server", **Set up**, and press **Open the Cloudflare page**. If you had to
   sign in first and another page opened, press the button again. It leads to
   [this page](https://dash.cloudflare.com/profile/api-tokens?permissionGroupKeys=%5B%7B%22key%22%3A%22workers_scripts%22%2C%22type%22%3A%22edit%22%7D%2C%7B%22key%22%3A%22account_settings%22%2C%22type%22%3A%22read%22%7D%5D&accountId=%2A&zoneId=all&name=DeskFerry).
3. The page makes a token: a key with which DeskFerry may set up the server. Its permissions are filled in already.
   Press **Continue to summary**, then **Create token**, and copy the token. Cloudflare shows it only once.
4. Paste the token in DeskFerry and press **Set up my server**. DeskFerry puts the server into your account, makes up a
   password for it and waits until it answers. A new account needs a few minutes. The bottom left then says "Online".
5. Press **Copy code for a friend** and send it to the person with the other PC. There: **Settings**,
   "Internet server", **Set up**, paste it, **Save**. That is needed only once.

The code contains the password of the server. It does not open any PC: for that, the password of the PC is needed.

**The token** may change the Workers of your account and read its settings, nothing else. DeskFerry sends it only to
Cloudflare, uses it for this one setup and does not save it. Do not give it to anybody. You can delete it
afterwards on the page [API tokens](https://dash.cloudflare.com/profile/api-tokens); the server keeps running.

**Lock somebody out:** make a new token, and in DeskFerry under "Internet server", **Change**, choose "Give my server a
new password" and press **Set up my server**. Everybody with the old code is then locked out. Give the new code to those
who may stay.

**Update the server:** if a new version of DeskFerry needs a newer server, do steps 2 to 4 again. The server keeps its
address and password.

**A second PC of your own** needs only the code, like a friend.

**Remove the server:** in the Cloudflare dashboard, open **Workers & Pages**, `deskferry`, **Settings**, and delete it.

**Without a token in DeskFerry:** you can also do it with [Node.js](https://nodejs.org). Download this repository and
run this in its folder `cloud`. The second line opens the sign-in page of Cloudflare. The last one asks for a password;
use 12 to 100 letters and digits:

    npm install
    npx wrangler login
    npx wrangler deploy
    npx wrangler secret put SERVER_KEY

The page of the server then says "Ready." Its code is `https://deskferry.NAME.workers.dev/#PASSWORD`.

The address of the server is `https://deskferry.NAME.workers.dev`. `NAME` is the same for everything in your account, and
everyone who uses your server can see it. If your account has no such name yet, DeskFerry makes one up.

What is free there per day (December 2026): 100,000 requests and 13,000 GB-seconds. DeskFerry uses one object
that sleeps when nobody talks, and 20 messages count as one request. An open app needs about 150 requests a day at
most, because of its pings. A session counts only while the two PCs cannot connect directly; then the limit is
reached after very roughly 3 to 9 hours a day for all sessions together. That is a calculation, not a measurement.
If a limit is reached, the server stops until midnight UTC; nothing is charged. PCs in the same network do not notice.
Strangers without the password are refused before they cost more than one request each.

The numbers in `cloud/wrangler.jsonc` limit how many new IDs and connections one internet address can have.

## A Linux computer

You need a VM with a public address, for example Ubuntu 24.04, and on your PC the
[.NET 10 SDK](https://dotnet.microsoft.com/download) to build the program. The VM needs no .NET. Download this
repository and run this in its folder; use `linux-arm64` for a VM with an ARM processor:

    dotnet publish src/ServerProgram/DeskFerry.ServerProgram.csproj -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o publish

Replace `VM-ADDRESS` below.

1. In the control panel of the cloud company, allow incoming **TCP port 7443** and **UDP port 7443**.
   UDP is only used to tell a PC its public address, so that two PCs can connect directly. Without it
   everything still works, but more data goes through the server.
2. Copy the program to the VM:

       scp -i KEY-FILE publish/DeskFerry.Server ubuntu@VM-ADDRESS:

   `KEY-FILE` is the private SSH key that you got when you made the VM.

3. On the VM:

       sudo install -D -m 755 DeskFerry.Server /opt/deskferry/DeskFerry.Server
       sudo nano /etc/systemd/system/deskferry.service

4. Put this in the file:

       [Unit]
       Description=DeskFerry server
       After=network-online.target
       Wants=network-online.target

       [Service]
       ExecStart=/opt/deskferry/DeskFerry.Server --port 7443 --data /var/lib/deskferry
       DynamicUser=yes
       StateDirectory=deskferry
       ProtectHome=yes
       Restart=on-failure
       RestartSec=5
       LimitNOFILE=8192

       [Install]
       WantedBy=multi-user.target

5. Start it and read the server code:

       sudo systemctl daemon-reload
       sudo systemctl enable --now deskferry
       sudo journalctl -u deskferry | grep PUBLIC-ADDRESS

6. Replace `PUBLIC-ADDRESS` in that line with the address of the VM. That is the server code: in DeskFerry on both PCs,
   **Settings**, "Internet server", **Set up**, paste it, **Save**.

The Ubuntu images of Oracle Cloud have a second firewall inside the VM. Open the port there too:

    sudo iptables -I INPUT -p tcp --dport 7443 -j ACCEPT
    sudo iptables -I INPUT -p udp --dport 7443 -j ACCEPT
    sudo netfilter-persistent save

## Good to know

- Back up the data folder (`/var/lib/deskferry` above). `server.pfx` is the server's secret key: never share it or put it on GitHub.
  Without this folder every PC needs a new server code.
- The log shows IDs going online and offline. It does not contain internet addresses or messages.
- Limits per internet address: 20 connections, 10 new IDs an hour, 120 status checks and
  20 connection requests a minute, 4 MB of data a second.
