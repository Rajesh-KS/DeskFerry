# Running a DeskFerry server

Both PCs need the same server. It gives out IDs and passes the data on. It cannot read screens, files or chat.

| Where | What you need |
| --- | --- |
| On one of your Windows PCs | Nothing more: the server is inside DeskFerry |
| On a Linux computer that is always on | `DeskFerry-server-linux-x64` (Intel or AMD) or `DeskFerry-server-linux-arm64` |

Both come from the latest CI run: **Actions**, pick a run, then **Artifacts**. Neither needs .NET.

## On a Windows PC, inside DeskFerry

1. Press **Make this PC the server**. When Windows asks about the firewall, allow **private networks**.
2. Press **Copy server code** and send the code to the user of the other PC.
3. There: paste it under "Which server should this PC use?" and press **Save**.

To see the code again, press **Server code** at the bottom left.

- The server runs as long as DeskFerry does. DeskFerry then stays next to the clock when you close its window.
  While the PC is off or asleep, or its user is signed out, the other PCs cannot connect to each other.
- If the router gives the PC another address, the old code stops working. Send the new one.
- **Stop the server** keeps the key and the IDs, so that the same code works again later.
- The key is in `%LOCALAPPDATA%\DeskFerry\server`. Never share that folder.
- Another server on the same PC uses the same port. Close it first.

### From other places

The code works only where the other PC can reach this one. For the internet there are two ways:

- **Tailscale** (or another private network) on both PCs. Use the server code that is shown for it.
- **Your router** passes TCP and UDP port 7443 on to this PC. In the server code, replace the address before
  `:7443` with the public address of your router. This cannot work if your internet provider does not give you
  a public address of your own, which is common.

## Over the internet, on a Linux VM

You need a VM with a public address, for example Ubuntu 24.04. Replace `VM-ADDRESS` below.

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

6. Replace `PUBLIC-ADDRESS` in that line with the address of the VM. That is the server code for the app.

The Ubuntu images of Oracle Cloud have a second firewall inside the VM. Open the port there too:

    sudo iptables -I INPUT -p tcp --dport 7443 -j ACCEPT
    sudo iptables -I INPUT -p udp --dport 7443 -j ACCEPT
    sudo netfilter-persistent save

## Good to know

- Back up the data folder (`/var/lib/deskferry` above). `server.pfx` is the server's secret key: never share it or put it on GitHub.
  Without this folder every PC gets a new ID and needs a new server code.
- The log shows IDs going online and offline. It does not contain internet addresses or messages.
- Limits per internet address: 20 connections, 10 new IDs an hour, 120 status checks and
  20 connection requests a minute, 4 MB of data a second.
