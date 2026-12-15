// GPose Together relay, wire protocol v1 (docs/research/gpose-together-map.md, section 3.9).
// The Worker only routes: GET /v1/lobby/<lobbyId> with a WebSocket upgrade goes to the
// Durable Object named after lobbyId. Nothing here logs requests or payloads.

export { Lobby } from "./lobby";

const LOBBY_PATH = /^\/v1\/lobby\/([^/]*)$/;
const LOBBY_ID = /^[0-9a-f]{32}$/;

export default {
  async fetch(request: Request, env: Env): Promise<Response> {
    const match = LOBBY_PATH.exec(new URL(request.url).pathname);
    if (!match || request.method !== "GET") return new Response("Not found", { status: 404 });

    const lobbyId = match[1];
    if (!LOBBY_ID.test(lobbyId)) return new Response("Bad lobby id", { status: 400 });
    if (request.headers.get("Upgrade")?.toLowerCase() !== "websocket")
      return new Response("Expected a WebSocket upgrade", { status: 426, headers: { Upgrade: "websocket" } });

    return env.LOBBY.get(env.LOBBY.idFromName(lobbyId)).fetch(request);
  },
} satisfies ExportedHandler<Env>;
