# DeskFerry server for Cloudflare

It introduces PCs in different networks to each other and passes their encrypted data on while they cannot connect
directly. It runs on the free plan of Cloudflare Workers, in one SQLite Durable Object.

Only apps that know its password, the secret `SERVER_KEY`, can use it.

It stores which public key an ID belongs to, and how many new IDs there were per day. It writes no log.

How to put it on the internet: [docs/server-setup.md](https://github.com/Rajesh-KS/DeskFerry/blob/main/docs/server-setup.md).
Its messages: [docs/protocol.md](https://github.com/Rajesh-KS/DeskFerry/blob/main/docs/protocol.md).

DeskFerry contains `server.js` and `wrangler.jsonc` and puts them into the Cloudflare account of its user. After a change
in `src`, run `npm run build`, which writes `server.js` again.

    npm install
    npm run check
    npm run build
    npm run dev
