import type { Lobby } from "./lobby";

declare global {
  namespace Cloudflare {
    interface Env {
      LOBBY: DurableObjectNamespace<Lobby>;
    }
    interface GlobalProps {
      mainModule: typeof import("./index");
      durableNamespaces: "Lobby";
    }
  }
  interface Env extends Cloudflare.Env {}
}
