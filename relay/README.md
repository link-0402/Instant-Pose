# GPose Together relay

A Cloudflare Worker and Durable Object that pass GPose Together frames between the members of a lobby.
Each lobby is one Durable Object, named after the `lobbyId` in the URL. The relay forwards the encrypted
payloads (`p`) as they are: it never sees the lobby code or the key, and it never decodes or logs a payload.

The wire protocol is version 1, specified in `docs/research/gpose-together-map.md`, section 3.9
(design notes in section 3.7). The client and this relay must match it exactly.

## Use

Run these in this folder. Node and npm are enough; Wrangler comes in as a development dependency.

```sh
npm install
npm test           # offline tests in the Workers runtime (vitest + @cloudflare/vitest-plugin)
npx tsc --noEmit   # type check (also: npm run typecheck)
npm run dev        # local relay at http://localhost:8787, e.g. ws://localhost:8787/v1/lobby/<32 hex>
```

## Deploy (the user does this, once)

1. Create a Cloudflare account (the free plan is enough).
2. `npx wrangler login`
3. `npx wrangler deploy`

Wrangler prints the relay's `https://instantpose-together.<account>.workers.dev` address. Clients use it as
`wss://instantpose-together.<account>.workers.dev/v1/lobby/<lobbyId>`.

## Free tier

The Durable Object uses the SQLite storage backend (`new_sqlite_classes` in `wrangler.toml`), which is the one the
Workers Free plan offers. Lobbies use the WebSocket Hibernation API, and keep-alive `ping` frames are answered with
`pong` without waking the object, so an idle lobby costs no duration. Past a daily free limit, requests fail until
00:00 UTC instead of being billed.

## What is kept where

- Socket attachment (survives hibernation): each member's `id`, `order` and join time, and whether the member has a
  control request open.
- Durable storage (survives hibernation): the member id counter and the controller id. Deleted when the last member
  leaves, and also when someone joins a lobby with no live sockets (the runtime can drop sockets without close events).
- Memory only (lost when the lobby hibernates): the rate-limit buckets (they start full again), each member's last
  frame time (the runtime's per-socket `ping` time survives instead) and the last `seq` (not needed: `seq` is never
  below `Date.now() * 1000`).

## Liveness

Clients send a bare `ping` text frame every 30 s. A member whose latest ping, frame or join is more than 75 s old is
closed with 4004 `timed-out` and leaves as usual (`left`, and `controller` if it held the role). The check runs on
every join, before members are counted, and on every control `request`, so a dead controller can't hold the role.
4004 is a relay addition to section 3.9; a refused 9th member still gets 4001.
