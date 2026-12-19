import type { Directory } from "./directory";
import type { Lobby } from "./lobby";

declare global {
  namespace Cloudflare {
    interface Env {
      LOBBY: DurableObjectNamespace<Lobby>;
      DIRECTORY: DurableObjectNamespace<Directory>;
    }
    interface GlobalProps {
      mainModule: typeof import("./index");
      durableNamespaces: "Lobby" | "Directory";
    }
  }
  interface Env extends Cloudflare.Env {}
}
