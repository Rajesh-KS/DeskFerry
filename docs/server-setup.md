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

The server runs in **your own** account. Nobody else can see your account, and this repository contains no account and
no server of anybody. The names on the pages of Cloudflare may differ a little from the ones here.

1. Make a free account at [Cloudflare](https://dash.cloudflare.com/sign-up) and one at
   [GitHub](https://github.com/signup), if you have none. The free plan is enough.
2. Press this button, sign in to Cloudflare and connect your GitHub account when it asks. In DeskFerry, the button
   "Open the setup page" does the same. It copies the folder `cloud` into a new repository of yours and starts it:

   [![Deploy to Cloudflare](https://deploy.workers.cloudflare.com/button)](https://deploy.workers.cloudflare.com/?url=https://github.com/Rajesh-KS/DeskFerry/tree/main/cloud)
3. The page asks for `SERVER_KEY`. That is the password of your server: 12 to 100 characters that you make up.
   The example that may stand there does not work, because everybody knows it. Leave the other fields as they are
   and finish the setup. It takes a few minutes.
4. Open the address that you get, for example `https://deskferry.NAME.workers.dev`. It must say "Ready."
   If it says "Not ready", set the password as described below.
5. In DeskFerry: **Settings**, "Internet server", **Set up**, type the address and the password, **Save**.
   The bottom left then says "Online".
6. Press **Copy code for a friend** and send it to the person with the other PC. There: **Settings**,
   "Internet server", **Set up**, paste it, **Save**. That is needed only once.

The code contains the password of the server. It does not open any PC: for that, the password of the PC is needed.

**Set or change the password:** in the Cloudflare dashboard, open **Workers & Pages**, your server, **Settings**. Under
"Variables and Secrets", add or edit `SERVER_KEY` with the type **Secret**, and press **Deploy**. Everybody with the old
code is then locked out. Type the new password in DeskFerry and give the new code to those who may stay.

**Update the server:** your copy does not follow this repository. If a new version of DeskFerry needs a newer server,
copy the new files of the folder `cloud` into your repository. Cloudflare then builds it again.

**Without a GitHub account:** install [Node.js](https://nodejs.org), download this repository, and run this in its
folder `cloud`. The second line opens the sign-in page of Cloudflare, the last one asks for the password:

    npm install
    npx wrangler login
    npx wrangler deploy
    npx wrangler secret put SERVER_KEY

`NAME` is the same for everything in your account and everyone who uses your server can see it. You can change it
on the page "Workers & Pages".

What is free there per day (December 2026): 100,000 requests and 13,000 GB-seconds. DeskFerry uses one object
that sleeps when nobody talks, and 20 messages count as one request. An open app needs about 150 requests a day at
most, because of its pings. A session counts only while the two PCs cannot connect directly; then the limit is
reached after very roughly 3 to 9 hours a day for all sessions together. That is a calculation, not a measurement.
If a limit is reached, the server stops until midnight UTC; nothing is charged. PCs in the same network do not notice.
Strangers without the password are refused before they cost more than one request each.

The numbers in `cloud/wrangler.jsonc` limit how many new IDs and connections one internet address can have.

## A Linux computer

The program is `DeskFerry-server-linux-x64` (Intel or AMD) or `DeskFerry-server-linux-arm64`, from the latest CI run of the main branch:
**Actions**, pick a run, then **Artifacts**. It needs no .NET. You need a VM with a public address, for example Ubuntu 24.04. Replace `VM-ADDRESS` below.

1. In the control panel of the cloud company, allow incoming **TCP port 7443** and **UDP port 7443**.
   UDP is only used to tell a PC its public address, so that two PCs can connect directly. Without it
   everything still works, but more data goes through the server.
2. Unzip the Linux artifact and copy the program to the VM:

       scp -i KEY-FILE DeskFerry.Server ubuntu@VM-ADDRESS:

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
