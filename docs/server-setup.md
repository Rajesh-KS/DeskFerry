# Running a DeskFerry server

Both PCs need the same server. It gives out IDs and passes the data on. It needs no .NET
installation; the program contains everything.

Get the server from the latest CI run: **Actions**, pick a run, then **Artifacts**.

| Computer | Artifact |
| --- | --- |
| Windows PC | `DeskFerry-server-win-x64` |
| Linux, Intel or AMD | `DeskFerry-server-linux-x64` |
| Linux, ARM | `DeskFerry-server-linux-arm64` |

## Try it on your own network

1. Unzip the Windows artifact and start `DeskFerry.Server.exe`.
2. When Windows asks about the firewall, allow **private networks**.
3. Copy the server code under "PCs on the same network".
4. Paste it into DeskFerry on both PCs.

This works only while both PCs are on this network.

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

- Back up the data folder. `server.pfx` is the server's secret key: never share it or put it on GitHub.
  Without this folder every PC gets a new ID and needs a new server code.
- The log shows IDs going online and offline. It does not contain internet addresses or messages.
- Limits per internet address: 20 connections, 10 new IDs an hour, 120 status checks and
  20 connection requests a minute, 4 MB of data a second.
