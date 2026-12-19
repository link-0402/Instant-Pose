// GPose Together relay, wire protocol v1 (docs/research/gpose-together-map.md, sections 3.9 and 3.15).
// The Worker only routes: GET /v1/lobby/<lobbyId> with a WebSocket upgrade goes to the Durable Object named after
// lobbyId, and GET /v1/presence to the single Directory object named "v1". Nothing here logs requests or payloads.

export { Lobby } from "./lobby";
export { Directory } from "./directory";

const LOBBY_PATH = /^\/v1\/lobby\/([^/]*)$/;
const LOBBY_ID = /^[0-9a-f]{32}$/;
const PRESENCE_PATH = "/v1/presence";

export default {
  async fetch(request: Request, env: Env): Promise<Response> {
    const path = new URL(request.url).pathname;
    if (request.method !== "GET") return new Response("Not found", { status: 404 });

    if (path === PRESENCE_PATH) {
      if (!isUpgrade(request)) return upgradeRequired();
      return env.DIRECTORY.get(env.DIRECTORY.idFromName("v1")).fetch(request);
    }

    const match = LOBBY_PATH.exec(path);
    if (!match) return new Response("Not found", { status: 404 });

    const lobbyId = match[1];
    if (!LOBBY_ID.test(lobbyId)) return new Response("Bad lobby id", { status: 400 });
    if (!isUpgrade(request)) return upgradeRequired();

    return env.LOBBY.get(env.LOBBY.idFromName(lobbyId)).fetch(request);
  },
} satisfies ExportedHandler<Env>;

function isUpgrade(request: Request): boolean {
  return request.headers.get("Upgrade")?.toLowerCase() === "websocket";
}

function upgradeRequired(): Response {
  return new Response("Expected a WebSocket upgrade", { status: 426, headers: { Upgrade: "websocket" } });
}
