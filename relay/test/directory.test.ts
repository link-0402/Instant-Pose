import { evictDurableObject, runInDurableObject } from "cloudflare:test";
import { env, exports } from "cloudflare:workers";
import { afterEach, describe, expect, it } from "vitest";
import type { Directory } from "../src/directory";

// Every test shares the single directory object ("v1"), so each uses fresh random tags (never mutual with another
// test's players) and closes its sockets afterwards. The directory's clock is put back after each test.

type Frame = Record<string, unknown> & { t: string };

const open: Client[] = [];

afterEach(async () => {
  for (const c of open.splice(0)) c.close();
  await runInDurableObject(stub(), (instance: Directory) => {
    delete (instance as unknown as { now?: () => number }).now; // back to the prototype's Date.now()
  });
});

function newTag(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  return [...bytes].map((b) => b.toString(16).padStart(2, "0")).join("");
}

/** 91 random bytes in base64 (124 characters), the size of a P-256 SubjectPublicKeyInfo. */
function newKey(): string {
  return btoa(String.fromCharCode(...crypto.getRandomValues(new Uint8Array(91))));
}

function get(path: string, init?: RequestInit): Promise<Response> {
  return exports.default.fetch(new Request(`https://relay.test${path}`, init));
}

function stub() {
  return env.DIRECTORY.get(env.DIRECTORY.idFromName("v1"));
}

class Client {
  private readonly queue: string[] = [];
  private readonly waiters: ((text: string) => void)[] = [];
  readonly closed: Promise<{ code: number; reason: string }>;
  tag = "";
  key = newKey();

  private constructor(readonly ws: WebSocket) {
    ws.accept();
    ws.addEventListener("message", (e) => {
      const text = typeof e.data === "string" ? e.data : "<binary>";
      const waiter = this.waiters.shift();
      if (waiter) waiter(text);
      else this.queue.push(text);
    });
    this.closed = new Promise((resolve) =>
      ws.addEventListener("close", (e) => resolve({ code: e.code, reason: e.reason })),
    );
  }

  static async connect(): Promise<Client> {
    const res = await get("/v1/presence", { headers: { Upgrade: "websocket" } });
    expect(res.status).toBe(101);
    const c = new Client(res.webSocket!);
    open.push(c);
    return c;
  }

  /** Connects and says hello as `tag`, returning the client once its peers frame has come. */
  static async player(tag: string, allow: string[], lobby = false): Promise<{ client: Client; peers: Frame }> {
    const client = await Client.connect();
    const peers = await client.hello(tag, allow, lobby);
    return { client, peers };
  }

  /** Sends a hello and reads the peers frame that answers it. */
  async hello(tag: string, allow: string[], lobby = false): Promise<Frame> {
    this.tag = tag;
    this.send({ t: "hello", tag, key: this.key, allow, lobby });
    const peers = await this.next();
    expect(peers.t).toBe("peers");
    return peers;
  }

  nextRaw(timeoutMs = 2000): Promise<string> {
    const queued = this.queue.shift();
    if (queued !== undefined) return Promise.resolve(queued);
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        const i = this.waiters.indexOf(waiter);
        if (i >= 0) this.waiters.splice(i, 1);
        reject(new Error("timed out waiting for a frame"));
      }, timeoutMs);
      const waiter = (text: string) => {
        clearTimeout(timer);
        resolve(text);
      };
      this.waiters.push(waiter);
    });
  }

  async next(): Promise<Frame> {
    return JSON.parse(await this.nextRaw()) as Frame;
  }

  send(frame: object | string): void {
    this.ws.send(typeof frame === "string" ? frame : JSON.stringify(frame));
  }

  /**
   * Proves nothing else is queued for this client: sends a bad frame and expects its error to be
   * the very next frame. The relay handles frames in order, so anything sent to us earlier would come first.
   */
  async expectNothingPending(): Promise<void> {
    this.send("not json");
    expect(await this.next()).toMatchObject({ t: "error", code: "bad-frame" });
  }

  close(): void {
    try {
      this.ws.close(1000, "bye");
    } catch {
      // already closed
    }
  }
}

/** The peers frame listing these clients, sorted by tag. */
function peersOf(...entries: (Client | { c: Client; lobby: boolean })[]): Frame {
  const list = entries
    .map((e) => (e instanceof Client ? { tag: e.tag, key: e.key, lobby: false } : { tag: e.c.tag, key: e.c.key, lobby: e.lobby }))
    .sort((a, b) => (a.tag < b.tag ? -1 : a.tag > b.tag ? 1 : 0));
  return { t: "peers", list };
}

const noPeers: Frame = { t: "peers", list: [] };
const errorOf = (code: string) => ({ t: "error", code, message: expect.any(String) });

/** Replaces the directory's clock (Directory.now) on the running instance. */
async function setClock(clock: () => number): Promise<void> {
  await runInDurableObject(stub(), (instance: Directory) => {
    (instance as unknown as { now: () => number }).now = clock;
  });
}

/** Sends n bad frames and returns the error codes they got back. */
async function flood(c: Client, n: number): Promise<string[]> {
  for (let i = 0; i < n; i++) c.send("x");
  const codes: string[] = [];
  for (let i = 0; i < n; i++) codes.push((await c.next()).code as string);
  return codes;
}

describe("routing", () => {
  it("answers 101 for /v1/presence with an upgrade, 426 without, and 404 for anything else", async () => {
    const upgrade = { headers: { Upgrade: "websocket" } };
    const ok = await get("/v1/presence", upgrade);
    expect(ok.status).toBe(101);
    ok.webSocket!.accept();
    ok.webSocket!.close(1000, "bye");
    expect((await get("/v1/presence")).status).toBe(426);
    expect((await get("/v1/presence/", upgrade)).status).toBe(404);
    expect((await get("/v1/presence/x", upgrade)).status).toBe(404);
    expect((await get("/v1/presencex", upgrade)).status).toBe(404);
    expect((await get("/v2/presence", upgrade)).status).toBe(404);
    expect((await get("/v1/presence", { method: "POST" })).status).toBe(404);
  });
});

describe("hello and peers", () => {
  it("answers no-hello to any frame before the hello", async () => {
    const c = await Client.connect();
    c.send({ t: "send", to: newTag(), p: "AAAA" });
    expect(await c.next()).toEqual(errorOf("no-hello"));
    c.send({ t: "whatever" });
    expect(await c.next()).toEqual(errorOf("no-hello"));
    c.send("{not json");
    expect(await c.next()).toEqual(errorOf("bad-frame")); // not a frame at all
    expect(await c.hello(newTag(), [])).toEqual(noPeers);
  });

  it("answers each hello with peers: empty alone, then every mutual player sorted by tag", async () => {
    const [a, b, d] = [newTag(), newTag(), newTag()];
    const { client: A, peers: pa } = await Client.player(a, [b, d]);
    expect(pa).toEqual(noPeers);

    const { client: B, peers: pb } = await Client.player(b, [a]);
    expect(pb).toEqual(peersOf(A));
    expect(await A.next()).toEqual(peersOf(B));

    const { client: D, peers: pd } = await Client.player(d, [a]);
    expect(pd).toEqual(peersOf(A));
    expect(await A.next()).toEqual(peersOf(B, D));
    await B.expectNothingPending(); // B's list didn't change
  });

  it("doesn't pair a one-sided allow", async () => {
    const [a, c] = [newTag(), newTag()];
    const { client: A } = await Client.player(a, [c]);
    const { client: C, peers } = await Client.player(c, []);
    expect(peers).toEqual(noPeers);
    await A.expectNothingPending();

    // Once both list each other they are mutual.
    expect(await C.hello(c, [a])).toEqual(peersOf(A));
    expect(await A.next()).toEqual(peersOf(C));
  });

  it("sends others peers only when their own list changed", async () => {
    const [a, b, x] = [newTag(), newTag(), newTag()];
    const { client: A } = await Client.player(a, [b]);
    const { client: B } = await Client.player(b, [a]);
    expect(await A.next()).toEqual(peersOf(B));

    // Someone A doesn't allow lists A: nothing changes for A.
    await Client.player(x, [a]);
    await A.expectNothingPending();

    // The same hello again, then one with an unrelated tag added: B gets its peers, A nothing.
    expect(await B.hello(b, [a])).toEqual(peersOf(A));
    expect(await B.hello(b, [a, newTag()])).toEqual(peersOf(A));
    await A.expectNothingPending();
  });

  it("pushes peers to the others when a player's lobby flag changes", async () => {
    const [a, b] = [newTag(), newTag()];
    const { client: A } = await Client.player(a, [b]);
    const { client: B } = await Client.player(b, [a]);
    expect(await A.next()).toEqual(peersOf(B));

    expect(await B.hello(b, [a], true)).toEqual(peersOf(A));
    expect(await A.next()).toEqual(peersOf({ c: B, lobby: true }));
    expect(await B.hello(b, [a], false)).toEqual(peersOf(A));
    expect(await A.next()).toEqual(peersOf(B));
  });

  it("drops a player from the others' lists when they leave or stop allowing them", async () => {
    const [a, b] = [newTag(), newTag()];
    const { client: A } = await Client.player(a, [b]);
    const { client: B } = await Client.player(b, [a]);
    expect(await A.next()).toEqual(peersOf(B));

    expect(await B.hello(b, [])).toEqual(noPeers);
    expect(await A.next()).toEqual(noPeers);
    expect(await B.hello(b, [a])).toEqual(peersOf(A));
    expect(await A.next()).toEqual(peersOf(B));

    B.close();
    expect(await A.next()).toEqual(noPeers);
    await A.expectNothingPending();
  });

  it("ignores duplicates and the player's own tag in allow", async () => {
    const [a, b] = [newTag(), newTag()];
    const { client: A } = await Client.player(a, [b, b, a]);
    const { peers } = await Client.player(b, [a, a, b]);
    expect(peers).toEqual(peersOf(A));
  });
});

describe("send", () => {
  it("delivers to a mutual peer, stamped with from", async () => {
    const [a, b] = [newTag(), newTag()];
    const { client: A } = await Client.player(a, [b]);
    const { client: B } = await Client.player(b, [a]);
    expect(await A.next()).toEqual(peersOf(B));

    A.send({ t: "send", to: b, p: "AAEC", from: newTag() }); // a forged from is ignored
    expect(await B.next()).toEqual({ t: "msg", from: a, p: "AAEC" });
    B.send({ t: "send", to: a, p: "c2Vj" });
    expect(await A.next()).toEqual({ t: "msg", from: b, p: "c2Vj" });
    await A.expectNothingPending();
    await B.expectNothingPending();
  });

  it("answers not-mutual for a one-sided, unknown, own or offline target", async () => {
    const [a, b, c] = [newTag(), newTag(), newTag()];
    const { client: A } = await Client.player(a, [b]);
    const { client: B } = await Client.player(b, [a]);
    expect(await A.next()).toEqual(peersOf(B));
    const { client: C } = await Client.player(c, [a]); // A doesn't allow C

    A.send({ t: "send", to: c, p: "AAAA" });
    expect(await A.next()).toEqual(errorOf("not-mutual"));
    C.send({ t: "send", to: a, p: "AAAA" });
    expect(await C.next()).toEqual(errorOf("not-mutual"));
    A.send({ t: "send", to: newTag(), p: "AAAA" });
    expect(await A.next()).toEqual(errorOf("not-mutual"));
    A.send({ t: "send", to: a, p: "AAAA" });
    expect(await A.next()).toEqual(errorOf("not-mutual"));

    B.close();
    expect(await A.next()).toEqual(noPeers);
    A.send({ t: "send", to: b, p: "AAAA" });
    expect(await A.next()).toEqual(errorOf("not-mutual"));
    await C.expectNothingPending();
  });

  it("answers bad-frame for a bad to or p, and takes p up to 4,096 characters", async () => {
    const [a, b] = [newTag(), newTag()];
    const { client: A } = await Client.player(a, [b]);
    const { client: B } = await Client.player(b, [a]);
    expect(await A.next()).toEqual(peersOf(B));

    for (const bad of [
      { t: "send", p: "AAAA" },
      { t: "send", to: b.toUpperCase(), p: "AAAA" },
      { t: "send", to: 5, p: "AAAA" },
      { t: "send", to: b },
      { t: "send", to: b, p: 5 },
      { t: "send", to: b, p: "" },
      { t: "send", to: b, p: "a!==" },
      { t: "send", to: b, p: "AAA" },
      { t: "send", to: b, p: "A".repeat(4_100) },
    ]) {
      A.send(bad);
      expect(await A.next()).toEqual(errorOf("bad-frame"));
    }
    const longest = "A".repeat(4_096);
    A.send({ t: "send", to: b, p: longest });
    expect(await B.next()).toEqual({ t: "msg", from: a, p: longest });
    await B.expectNothingPending();
  });
});

describe("validation", () => {
  it("refuses a hello with a bad tag, key, allow or lobby, and stays without a hello", async () => {
    const c = await Client.connect();
    const tag = newTag();
    const key = newKey();
    for (const bad of [
      { tag: tag.toUpperCase(), key, allow: [], lobby: false },
      { tag: tag.slice(1), key, allow: [], lobby: false },
      { tag: 5, key, allow: [], lobby: false },
      { tag, allow: [], lobby: false },
      { tag, key: "", allow: [], lobby: false },
      { tag, key: "A".repeat(260), allow: [], lobby: false },
      { tag, key: "not base64!", allow: [], lobby: false },
      { tag, key, allow: "x", lobby: false },
      { tag, key, allow: [newTag(), "zz"], lobby: false },
      { tag, key, allow: Array.from({ length: 301 }, newTag), lobby: false },
      { tag, key, allow: [], lobby: "yes" },
      { tag, key, allow: [] },
    ]) {
      c.send({ t: "hello", ...bad });
      expect(await c.next()).toEqual(errorOf("bad-frame"));
    }
    c.send({ t: "send", to: newTag(), p: "AAAA" });
    expect(await c.next()).toEqual(errorOf("no-hello"));

    // 300 tags and a 256-character key are allowed.
    c.key = "A".repeat(256);
    expect(await c.hello(tag, Array.from({ length: 300 }, newTag))).toEqual(noPeers);
  });

  it("refuses a different tag on a later hello and keeps the first one", async () => {
    const [a, b] = [newTag(), newTag()];
    const { client: A } = await Client.player(a, [b]);
    A.send({ t: "hello", tag: b, key: A.key, allow: [a], lobby: false });
    expect(await A.next()).toEqual(errorOf("bad-frame"));

    const { peers } = await Client.player(b, [a]);
    expect(peers).toEqual(peersOf(A));
    expect(await A.next()).toMatchObject({ t: "peers", list: [{ tag: b }] });
  });

  it("rejects a frame over 32,768 bytes with too-large and keeps the connection", async () => {
    const { client: A } = await Client.player(newTag(), []);
    const frameOf = (bytes: number) => {
      const head = `{"t":"send","to":"${newTag()}","p":"AAAA"}`;
      return head + " ".repeat(bytes - head.length);
    };

    const exact = frameOf(32_768);
    expect(exact.length).toBe(32_768);
    A.send(exact);
    expect(await A.next()).toEqual(errorOf("not-mutual")); // read and handled

    A.send(frameOf(32_769));
    expect(await A.next()).toEqual(errorOf("too-large"));

    // Under 32,768 characters but over 32,768 UTF-8 bytes.
    const wide = '{"t":"send","p":"' + "é".repeat(16_500) + '"}';
    expect(wide.length).toBeLessThan(32_768);
    A.send(wide);
    expect(await A.next()).toEqual(errorOf("too-large"));
    await A.expectNothingPending();
  });

  it("answers bad-frame for bad JSON, binary, non-objects and unknown types after the hello", async () => {
    const { client: A } = await Client.player(newTag(), []);
    for (const bad of ["{not json", "[1,2]", "42", "null", { t: "data", p: "AAAA" }, { t: 5 }]) {
      A.send(bad);
      expect(await A.next()).toEqual(errorOf("bad-frame"));
    }
    A.ws.send(new Uint8Array([1, 2, 3]));
    expect(await A.next()).toEqual(errorOf("bad-frame"));
  });

  it("answers ping with pong", async () => {
    const c = await Client.connect();
    c.send("ping");
    expect(await c.nextRaw()).toBe("pong");
  });
});

describe("supersede", () => {
  it("closes the old socket with 4005 when a new one says hello with its tag, and keeps the new one listed", async () => {
    const [a, b] = [newTag(), newTag()];
    const { client: A1 } = await Client.player(a, [b]);
    const { client: B } = await Client.player(b, [a]);
    expect(await A1.next()).toEqual(peersOf(B));

    const A2 = await Client.connect();
    expect(await A2.hello(a, [b])).toEqual(peersOf(B));
    expect(await A1.closed).toEqual({ code: 4005, reason: "superseded" });
    expect(await B.next()).toEqual(peersOf(A2)); // A2's key replaced A1's

    // The old socket's close handler must not have taken the tag's entry with it.
    await new Promise((r) => setTimeout(r, 50));
    expect(await B.hello(b, [a])).toEqual(peersOf(A2));
    B.send({ t: "send", to: a, p: "bmV3" });
    expect(await A2.next()).toEqual({ t: "msg", from: b, p: "bmV3" });
    await A2.expectNothingPending();
    await B.expectNothingPending();
  });
});

describe("liveness", () => {
  it("closes silent sockets with 4004 on a later hello, keeping those that pinged", async () => {
    const [a, b, c] = [newTag(), newTag(), newTag()];
    await setClock(() => Date.now() - 100_000); // everyone below connects "100 s ago"
    const { client: A } = await Client.player(a, [b]);
    const { client: C } = await Client.player(c, [b]);
    const silent = await Client.connect(); // never says hello
    C.send("ping"); // the runtime stamps the ping with the real time
    expect(await C.nextRaw()).toBe("pong");
    await setClock(() => Date.now());

    const { peers } = await Client.player(b, [a, c]);
    expect(await A.closed).toEqual({ code: 4004, reason: "timed-out" });
    expect(await silent.closed).toEqual({ code: 4004, reason: "timed-out" });
    expect(peers).toEqual(peersOf(C));
    expect(await C.next()).toMatchObject({ t: "peers", list: [{ tag: b }] });
    await C.expectNothingPending();
  });

  it("keeps sockets that connected within the limit", async () => {
    const [a, b] = [newTag(), newTag()];
    await setClock(() => Date.now() - 60_000);
    const { client: A } = await Client.player(a, [b]);
    await setClock(() => Date.now());
    const { peers } = await Client.player(b, [a]);
    expect(peers).toEqual(peersOf(A));
    expect(await A.next()).toMatchObject({ t: "peers", list: [{ tag: b }] });
  });
});

describe("rate limit", () => {
  it("answers rate-limited past the burst of 20 and keeps the connection", async () => {
    const at = Date.now();
    await setClock(() => at); // frozen, so the bucket doesn't refill during the flood
    const c = await Client.connect();
    const codes = await flood(c, 30);
    expect(codes.slice(0, 20)).toEqual(Array(20).fill("bad-frame"));
    expect(codes.slice(20)).toEqual(Array(10).fill("rate-limited"));

    await setClock(() => at + 1_000); // one second later: 10 tokens back
    expect(await c.hello(newTag(), [])).toEqual(noPeers);
  });

  it("closes with 4003 after more than 10 rate-limited errors and drops the player from the others' lists", async () => {
    const [a, b] = [newTag(), newTag()];
    const at = Date.now();
    await setClock(() => at);
    const { client: A } = await Client.player(a, [b]);
    const { client: B } = await Client.player(b, [a]);
    expect(await A.next()).toEqual(peersOf(B));

    const codes = await flood(A, 30); // the hello took one token, so 19 fit and 11 are refused
    expect(codes.filter((c) => c === "rate-limited").length).toBe(11);
    expect((await A.closed).code).toBe(4003);
    expect(await B.next()).toEqual(noPeers);
  });
});

describe("storage", () => {
  const stored = (tag: string) =>
    runInDurableObject(stub(), (_: Directory, state) => state.storage.kv.get<{ allow: string[]; lobby: boolean }>(`m:${tag}`));

  /** Runs `action` and returns the tags whose entry was stored meanwhile, in order. */
  async function storesDuring(action: () => Promise<void>): Promise<string[]> {
    const tags: string[] = [];
    let restore = () => {};
    await runInDurableObject(stub(), (instance: Directory) => {
      const target = instance as unknown as { storeNow(tag: string): void };
      const real = target.storeNow;
      target.storeNow = function (tag: string) {
        tags.push(tag);
        real.call(instance, tag);
      };
      restore = () => delete (target as { storeNow?: unknown }).storeNow;
    });
    await action();
    await runInDurableObject(stub(), () => restore());
    return tags;
  }

  it("stores nothing for hellos that change nothing", async () => {
    const [a, b, c] = [newTag(), newTag(), newTag()];
    const at = Date.now();
    await setClock(() => at);
    const { client: A } = await Client.player(a, [b, c]);
    await setClock(() => at + 60_000); // long enough after the first to be stored if it counted as a change
    const tags = await storesDuring(async () => {
      for (let i = 0; i < 5; i++) await A.hello(a, [c, b, b, a]); // the same players in another order
    });
    expect(tags).toEqual([]);
    expect(await stored(a)).toEqual({ key: A.key, allow: [b, c], lobby: false });
  });

  it("stores a player's changes at most once every 10 s, while the lists change at once", async () => {
    const [a, b] = [newTag(), newTag()];
    const at = Date.now();
    await setClock(() => at);
    const { client: A } = await Client.player(a, [b]);
    const { client: B } = await Client.player(b, [a]);
    expect(await A.next()).toEqual(peersOf(B));

    const soon = await storesDuring(async () => {
      for (const lobby of [true, false, true]) {
        await A.hello(a, [b], lobby);
        expect(await B.next()).toMatchObject({ t: "peers", list: [{ tag: a, lobby }] });
      }
    });
    expect(soon).toEqual([]);
    expect(await stored(a)).toMatchObject({ lobby: false });

    await setClock(() => at + 10_000);
    const later = await storesDuring(async () => {
      await A.hello(a, [], true);
    });
    expect(later).toEqual([a]);
    expect(await stored(a)).toMatchObject({ allow: [], lobby: true });
  });

  it("stores the newest of the changes made too soon once the 10 s have passed", async () => {
    const [a, b] = [newTag(), newTag()];
    const at = Date.now();
    await setClock(() => at);
    const { client: A } = await Client.player(a, [b]);
    await setClock(() => at + 9_900);
    await A.hello(a, [b], true);
    await A.hello(a, [], true);
    expect(await stored(a)).toMatchObject({ allow: [b], lobby: false });
    await new Promise((r) => setTimeout(r, 300));
    expect(await stored(a)).toMatchObject({ allow: [], lobby: true });
  });

  it("stores nothing for a player who left before the 10 s had passed", async () => {
    const [a, b] = [newTag(), newTag()];
    await Client.player(b, []); // keeps the directory from emptying
    const at = Date.now();
    await setClock(() => at);
    const { client: A } = await Client.player(a, [b]);
    await setClock(() => at + 9_800);
    await A.hello(a, [b], true);
    A.close();
    await new Promise((r) => setTimeout(r, 400));
    expect(await stored(a)).toBeUndefined();
  });
});

describe("hibernation", () => {
  it("keeps players, entries and lists across hibernation", async () => {
    const [a, b, c] = [newTag(), newTag(), newTag()];
    const { client: A } = await Client.player(a, [b]);
    const { client: B } = await Client.player(b, [a]);
    expect(await A.next()).toEqual(peersOf(B));

    await evictDurableObject(stub());

    A.send({ t: "send", to: b, p: "YWdhaW4=" });
    expect(await B.next()).toEqual({ t: "msg", from: a, p: "YWdhaW4=" });
    expect(await B.hello(b, [a])).toEqual(peersOf(A));

    const { client: C, peers } = await Client.player(c, [a]);
    expect(peers).toEqual(noPeers);
    expect(await A.hello(a, [b, c])).toEqual(peersOf(B, C));
    expect(await C.next()).toEqual(peersOf(A));
    await B.expectNothingPending();
  });
});
