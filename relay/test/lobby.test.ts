import { evictDurableObject, runInDurableObject } from "cloudflare:test";
import { env, exports } from "cloudflare:workers";
import { afterEach, describe, expect, it } from "vitest";
import type { Lobby } from "../src/lobby";

// Each test uses a fresh random lobby and closes its sockets afterwards, so tests share no state.

type Frame = Record<string, unknown> & { t: string };

const open: Client[] = [];

afterEach(() => {
  for (const c of open.splice(0)) c.close();
});

function newLobbyId(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  return [...bytes].map((b) => b.toString(16).padStart(2, "0")).join("");
}

function get(path: string, init?: RequestInit): Promise<Response> {
  return exports.default.fetch(new Request(`https://relay.test${path}`, init));
}

class Client {
  private readonly queue: string[] = [];
  private readonly waiters: ((text: string) => void)[] = [];
  readonly closed: Promise<{ code: number; reason: string }>;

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

  static async join(lobby: string): Promise<Client> {
    const res = await get(`/v1/lobby/${lobby}`, { headers: { Upgrade: "websocket" } });
    expect(res.status).toBe(101);
    const c = new Client(res.webSocket!);
    open.push(c);
    return c;
  }

  /** Joins and reads the welcome frame. */
  static async welcome(lobby: string): Promise<{ client: Client; welcome: Frame }> {
    const client = await Client.join(lobby);
    const welcome = await client.next();
    expect(welcome.t).toBe("welcome");
    return { client, welcome };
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

/** Opens n members of one lobby, drains the welcome and joined frames, and returns them in join order. */
async function lobbyOf(n: number, lobby = newLobbyId()): Promise<{ lobby: string; clients: Client[] }> {
  const clients: Client[] = [];
  for (let i = 0; i < n; i++) {
    const { client } = await Client.welcome(lobby);
    for (const earlier of clients) expect(await earlier.next()).toMatchObject({ t: "joined" });
    clients.push(client);
  }
  return { lobby, clients };
}

const anySeq = expect.any(Number);

function stubOf(lobby: string) {
  return env.LOBBY.get(env.LOBBY.idFromName(lobby));
}

/** Replaces the lobby's clock (Lobby.now) on the running instance. */
async function setClock(lobby: string, clock: () => number): Promise<void> {
  await runInDurableObject(stubOf(lobby), (instance: Lobby) => {
    (instance as unknown as { now: () => number }).now = clock;
  });
}

/** Shifts the lobby's clock by offsetMs. */
function shiftClock(lobby: string, offsetMs: number): Promise<void> {
  return setClock(lobby, () => Date.now() + offsetMs);
}

/** Stops the lobby's clock at a fixed time, so rate-limit buckets don't refill while a test floods them. */
function freezeClock(lobby: string, at = Date.now()): Promise<void> {
  return setClock(lobby, () => at);
}

describe("routing", () => {
  it("answers 404, 400 and 426 as the protocol says", async () => {
    const good = newLobbyId();
    const upgrade = { headers: { Upgrade: "websocket" } };
    expect((await get("/", upgrade)).status).toBe(404);
    expect((await get("/v1/lobby", upgrade)).status).toBe(404);
    expect((await get(`/v2/lobby/${good}`, upgrade)).status).toBe(404);
    expect((await get(`/v1/lobby/${good}/extra`, upgrade)).status).toBe(404);
    // A POST that also carries Upgrade: websocket comes back 101 from workerd's test fetch, so only a plain POST is checked.
    expect((await get(`/v1/lobby/${good}`, { method: "POST" })).status).toBe(404);
    expect((await get(`/v1/lobby/${good.toUpperCase()}`, upgrade)).status).toBe(400);
    expect((await get(`/v1/lobby/${good.slice(1)}`, upgrade)).status).toBe(400);
    expect((await get(`/v1/lobby/${good}0`, upgrade)).status).toBe(400);
    expect((await get(`/v1/lobby/${"g".repeat(32)}`, upgrade)).status).toBe(400);
    expect((await get(`/v1/lobby/${good}`)).status).toBe(426);
  });
});

describe("membership", () => {
  it("sends welcome, joined and left with the exact shapes, and makes the first member controller", async () => {
    const lobby = newLobbyId();
    const { client: a, welcome: wa } = await Client.welcome(lobby);
    expect(wa).toEqual({ t: "welcome", you: 1, members: [{ id: 1, order: 1 }], controller: 1, seq: anySeq });

    const { client: b, welcome: wb } = await Client.welcome(lobby);
    expect(wb).toEqual({
      t: "welcome",
      you: 2,
      members: [
        { id: 1, order: 1 },
        { id: 2, order: 2 },
      ],
      controller: 1,
      seq: anySeq,
    });
    expect(await a.next()).toEqual({ t: "joined", id: 2, order: 2, seq: anySeq });

    b.close();
    expect(await a.next()).toEqual({ t: "left", id: 2, seq: anySeq });
    await a.expectNothingPending(); // controller did not move
  });

  it("leaves departed members out of a later welcome", async () => {
    const { lobby, clients } = await lobbyOf(3);
    const [a, b, c] = clients;
    b.close();
    expect(await a.next()).toEqual({ t: "left", id: 2, seq: anySeq });
    expect(await c.next()).toEqual({ t: "left", id: 2, seq: anySeq });

    const { welcome } = await Client.welcome(lobby);
    expect(welcome.members).toEqual([
      { id: 1, order: 1 },
      { id: 3, order: 3 },
      { id: 4, order: 4 },
    ]);
  });

  it("closes a 9th member with 4001 lobby-full", async () => {
    const { lobby, clients } = await lobbyOf(8);
    const ninth = await Client.join(lobby);
    expect(await ninth.closed).toEqual({ code: 4001, reason: "lobby-full" });
    for (const c of clients) await c.expectNothingPending(); // nobody saw a joined
  });

  it("lets a 9th member in once someone has left", async () => {
    const { lobby, clients } = await lobbyOf(8);
    clients[3].close();
    for (const c of clients.filter((_, i) => i !== 3)) expect(await c.next()).toMatchObject({ t: "left", id: 4 });
    const { welcome } = await Client.welcome(lobby);
    expect(welcome).toMatchObject({ you: 9, controller: 1 });
    expect((welcome.members as unknown[]).length).toBe(8);
  });

  it("starts fresh when the runtime dropped every socket without close handlers", async () => {
    const { lobby } = await lobbyOf(2);
    await evictDurableObject(stubOf(lobby), { webSockets: "close" });
    const { welcome } = await Client.welcome(lobby);
    expect(welcome).toEqual({ t: "welcome", you: 1, members: [{ id: 1, order: 1 }], controller: 1, seq: anySeq });
  });

  it("restarts ids once the lobby has emptied", async () => {
    const lobby = newLobbyId();
    const { client: a } = await Client.welcome(lobby);
    a.close();
    await a.closed;
    // The relay handles the close asynchronously; poll until the lobby has reset.
    let welcome: Frame | undefined;
    for (let i = 0; i < 20; i++) {
      const { client, welcome: w } = await Client.welcome(lobby);
      if (w.you === 1) {
        welcome = w;
        break;
      }
      client.close();
      await client.closed;
      await new Promise((r) => setTimeout(r, 25));
    }
    expect(welcome).toEqual({ t: "welcome", you: 1, members: [{ id: 1, order: 1 }], controller: 1, seq: anySeq });
  });
});

describe("data", () => {
  it("broadcasts to everyone but the sender, stamped with from", async () => {
    const { clients } = await lobbyOf(3);
    const [a, b, c] = clients;
    a.send({ t: "data", p: "AAEC", from: 99 }); // a forged from is ignored
    const received = await b.next();
    expect(received).toEqual({ t: "data", from: 1, p: "AAEC", seq: anySeq });
    expect(await c.next()).toEqual(received);
    // The sender gets an ack with the same seq, and nothing else.
    expect(await a.next()).toEqual({ t: "ack", seq: received.seq });
    await a.expectNothingPending();
  });

  it("acks every data frame to its sender with the seq its recipients got, in order, a targeted one too", async () => {
    const { clients } = await lobbyOf(3);
    const [a, b, c] = clients;
    a.send({ t: "data", p: "b25l" });
    a.send({ t: "data", p: "dHdv", to: 3 });
    b.send({ t: "data", p: "dGhyZWU=" });
    const take = async (x: Client, n: number) => Promise.all(Array.from({ length: n }, () => x.next()));
    const [atA, atB, atC] = [await take(a, 3), await take(b, 2), await take(c, 3)];
    const one = atC.find((f) => f.p === "b25l")!;
    const two = atC.find((f) => f.p === "dHdv")!;
    const three = atC.find((f) => f.p === "dGhyZWU=")!;
    expect(one).toMatchObject({ t: "data", from: 1 });
    expect(two).toMatchObject({ t: "data", from: 1 });
    expect(three).toMatchObject({ t: "data", from: 2 });
    expect(atB.find((f) => f.t === "data")).toEqual(one);
    expect(atA.find((f) => f.t === "data")).toEqual(three);
    // Each sender's acks carry the seqs its frames reached the others with, in the order it sent them.
    expect(atA.filter((f) => f.t === "ack")).toEqual([
      { t: "ack", seq: one.seq },
      { t: "ack", seq: two.seq },
    ]);
    expect(atB.filter((f) => f.t === "ack")).toEqual([{ t: "ack", seq: three.seq }]);
    expect(new Set([one.seq, two.seq, three.seq]).size).toBe(3);
    await a.expectNothingPending();
    await b.expectNothingPending();
    await c.expectNothingPending();
  });
  it("echoes a data frame's ref on its ack and on any error answering it, and never on a control frame's error", async () => {
    const { clients } = await lobbyOf(2);
    const [a, b] = clients;
    a.send({ t: "data", p: "b25l", ref: 1 });
    const one = await b.next();
    expect(await a.next()).toEqual({ t: "ack", ref: 1, seq: one.seq });
    a.send({ t: "data", p: "dHdv", to: 2, ref: 2 });
    const two = await b.next();
    expect(await a.next()).toEqual({ t: "ack", ref: 2, seq: two.seq });
    a.send({ t: "data", p: "x", to: 7, ref: 3 });
    expect(await a.next()).toEqual({ t: "error", code: "no-such-member", message: expect.any(String), ref: 3, seq: anySeq });
    a.send({ t: "data", ref: 4 });
    expect(await a.next()).toEqual({ t: "error", code: "bad-frame", message: expect.any(String), ref: 4, seq: anySeq });
    a.send({ t: "data", p: "x", to: "2", ref: 5 });
    expect(await a.next()).toMatchObject({ t: "error", code: "bad-frame", ref: 5 });
    const head = '{"t":"data","ref":6,"p":"';
    a.send(head + "a".repeat(65_537 - head.length - 2) + '"}');
    expect(await a.next()).toMatchObject({ t: "error", code: "too-large", ref: 6 });
    // A control frame's error carries no ref, even with one on the frame.
    a.send({ t: "control", op: "give", to: 42, ref: 7 });
    const control = await a.next();
    expect(control).toMatchObject({ t: "error", code: "no-such-member" });
    expect(control).not.toHaveProperty("ref");
    await b.expectNothingPending();
  });

  it("echoes the ref of a frame over 1 MB on its too-large error, read from the frame's start only", async () => {
    const { clients } = await lobbyOf(2);
    const [a, b] = clients;
    a.send('{"t":"data","ref":12,"p":"' + "a".repeat(1_100_000) + '"}');
    expect(await a.next()).toMatchObject({ t: "error", code: "too-large", ref: 12 });
    // A ref past the first 64 characters isn't looked for.
    a.send('{"t":"data","p":"' + "a".repeat(70_000) + '","ref":13}');
    const late = await a.next();
    expect(late).toMatchObject({ t: "error", code: "too-large" });
    expect(late).not.toHaveProperty("ref");
    await b.expectNothingPending();
  });

  it("answers bad-frame without a ref for a ref that isn't a positive integer", async () => {
    const { clients } = await lobbyOf(2);
    const [a, b] = clients;
    for (const ref of [0, -1, 1.5, "1", null, true, [1], 2 ** 53]) {
      a.send({ t: "data", p: "x", ref });
      expect(await a.next()).toEqual({ t: "error", code: "bad-frame", message: expect.any(String), seq: anySeq });
    }
    await b.expectNothingPending();
  });

  it("acks a member's frame when it is alone in the lobby", async () => {
    const { clients } = await lobbyOf(1);
    clients[0].send({ t: "data", p: "c29sbw==" });
    expect(await clients[0].next()).toEqual({ t: "ack", seq: anySeq });
  });

  it("sends a targeted frame to that member only", async () => {
    const { clients } = await lobbyOf(3);
    const [a, b, c] = clients;
    a.send({ t: "data", p: "c2Vj", to: 3 });
    const sent = await c.next();
    expect(sent).toEqual({ t: "data", from: 1, p: "c2Vj", seq: anySeq });
    expect(await a.next()).toEqual({ t: "ack", seq: sent.seq });
    await b.expectNothingPending();
    await a.expectNothingPending();
  });

  it("answers no-such-member for an unknown or own target", async () => {
    const { clients } = await lobbyOf(2);
    const [a, b] = clients;
    a.send({ t: "data", p: "x", to: 7 });
    expect(await a.next()).toEqual({ t: "error", code: "no-such-member", message: expect.any(String), seq: anySeq });
    a.send({ t: "data", p: "x", to: 1 });
    expect(await a.next()).toMatchObject({ t: "error", code: "no-such-member" });
    await b.expectNothingPending();
  });

  it("keeps seq strictly increasing, also across hibernation", async () => {
    const { lobby, clients } = await lobbyOf(2);
    const [a, b] = clients;
    const seqs: number[] = [];
    for (let i = 0; i < 20; i++) a.send({ t: "data", p: String(i) });
    for (let i = 0; i < 20; i++) seqs.push((await b.next()).seq as number);
    for (let i = 0; i < 20; i++) expect(await a.next()).toEqual({ t: "ack", seq: seqs[i] });

    const stub = env.LOBBY.get(env.LOBBY.idFromName(lobby));
    await evictDurableObject(stub);

    for (let i = 0; i < 5; i++) b.send({ t: "data", p: String(i) });
    for (let i = 0; i < 5; i++) {
      const f = await a.next();
      expect(f).toMatchObject({ t: "data", from: 2 });
      seqs.push(f.seq as number);
    }
    for (let i = 1; i < seqs.length; i++) expect(seqs[i]).toBeGreaterThan(seqs[i - 1]);

    // Members and controller survived the eviction.
    const { welcome } = await Client.welcome(lobby);
    expect(welcome).toMatchObject({
      you: 3,
      controller: 1,
      members: [
        { id: 1, order: 1 },
        { id: 2, order: 2 },
        { id: 3, order: 3 },
      ],
    });
    expect(welcome.seq as number).toBeGreaterThan(seqs[seqs.length - 1]);
  });
});

describe("controller", () => {
  it("forwards a request to the controller and moves the role on accept", async () => {
    const { clients } = await lobbyOf(3);
    const [a, b, c] = clients;
    b.send({ t: "control", op: "request" });
    expect(await a.next()).toEqual({ t: "control-request", from: 2, seq: anySeq });
    await c.expectNothingPending();

    a.send({ t: "control", op: "answer", to: 2, accept: true });
    for (const x of clients) expect(await x.next()).toEqual({ t: "controller", id: 2, seq: anySeq });

    // The old controller can no longer give the role away.
    a.send({ t: "control", op: "give", to: 3 });
    expect(await a.next()).toMatchObject({ t: "error", code: "not-controller" });
  });

  it("keeps an open request across hibernation and out of the welcome", async () => {
    const { lobby, clients } = await lobbyOf(2);
    const [a, b] = clients;
    b.send({ t: "control", op: "request" });
    expect(await a.next()).toMatchObject({ t: "control-request", from: 2 });

    const { client: c, welcome } = await Client.welcome(lobby);
    expect(welcome.members).toEqual([
      { id: 1, order: 1 },
      { id: 2, order: 2 },
      { id: 3, order: 3 },
    ]);
    expect(await a.next()).toMatchObject({ t: "joined", id: 3 });
    expect(await b.next()).toMatchObject({ t: "joined", id: 3 });

    await evictDurableObject(env.LOBBY.get(env.LOBBY.idFromName(lobby)));

    a.send({ t: "control", op: "answer", to: 2, accept: true });
    for (const x of [a, b, c]) expect(await x.next()).toEqual({ t: "controller", id: 2, seq: anySeq });
  });

  it("tells the asker when the controller declines", async () => {
    const { clients } = await lobbyOf(2);
    const [a, b] = clients;
    b.send({ t: "control", op: "request" });
    expect(await a.next()).toMatchObject({ t: "control-request", from: 2 });
    a.send({ t: "control", op: "answer", to: 2, accept: false });
    expect(await b.next()).toEqual({ t: "control-declined", by: 1, seq: anySeq });
    await a.expectNothingPending();

    // The request is closed now; answering it again is refused.
    a.send({ t: "control", op: "answer", to: 2, accept: true });
    expect(await a.next()).toMatchObject({ t: "error", code: "bad-frame" });
  });

  it("lets the controller give the role", async () => {
    const { clients } = await lobbyOf(3);
    clients[0].send({ t: "control", op: "give", to: 3 });
    for (const x of clients) expect(await x.next()).toEqual({ t: "controller", id: 3, seq: anySeq });
  });

  it("does nothing when the controller gives the role to itself", async () => {
    const { clients } = await lobbyOf(2);
    const [a, b] = clients;
    a.send({ t: "control", op: "give", to: 1 });
    await a.expectNothingPending();
    await b.expectNothingPending();
  });

  it("drops open requests when the role moves", async () => {
    const { clients } = await lobbyOf(3);
    const [a, b, c] = clients;
    b.send({ t: "control", op: "request" });
    expect(await a.next()).toMatchObject({ t: "control-request", from: 2 });
    a.send({ t: "control", op: "give", to: 3 });
    for (const x of clients) expect(await x.next()).toMatchObject({ t: "controller", id: 3 });
    c.send({ t: "control", op: "answer", to: 2, accept: true });
    expect(await c.next()).toMatchObject({ t: "error", code: "bad-frame" });
    await b.expectNothingPending();
  });

  it("refuses answer and give from a non-controller, and give to an unknown member", async () => {
    const { clients } = await lobbyOf(2);
    const [a, b] = clients;
    b.send({ t: "control", op: "answer", to: 1, accept: true });
    expect(await b.next()).toEqual({ t: "error", code: "not-controller", message: expect.any(String), seq: anySeq });
    b.send({ t: "control", op: "give", to: 2 });
    expect(await b.next()).toMatchObject({ t: "error", code: "not-controller" });
    a.send({ t: "control", op: "give", to: 42 });
    expect(await a.next()).toEqual({ t: "error", code: "no-such-member", message: expect.any(String), seq: anySeq });
    a.send({ t: "control", op: "answer", to: 42, accept: true });
    expect(await a.next()).toMatchObject({ t: "error", code: "no-such-member" });
  });

  it("hands the role to the lowest remaining order when the controller leaves", async () => {
    const { clients } = await lobbyOf(4);
    const [a, b, c, d] = clients;
    // Make member 3 controller, then let it go: member 1 (lowest order) should take over.
    a.send({ t: "control", op: "give", to: 3 });
    for (const x of clients) expect(await x.next()).toMatchObject({ t: "controller", id: 3 });

    c.close();
    for (const x of [a, b, d]) {
      expect(await x.next()).toEqual({ t: "left", id: 3, seq: anySeq });
      expect(await x.next()).toEqual({ t: "controller", id: 1, seq: anySeq });
    }

    a.close();
    for (const x of [b, d]) {
      expect(await x.next()).toEqual({ t: "left", id: 1, seq: anySeq });
      expect(await x.next()).toEqual({ t: "controller", id: 2, seq: anySeq });
    }
  });
});

describe("limits and errors", () => {
  it("rejects a frame over 65,536 bytes with too-large and keeps the connection", async () => {
    const { clients } = await lobbyOf(2);
    const [a, b] = clients;
    const frameOf = (bytes: number, fill = "a") => {
      const head = '{"t":"data","p":"';
      const tail = '"}';
      return head + fill.repeat(bytes - head.length - tail.length) + tail;
    };

    const exact = frameOf(65_536);
    expect(exact.length).toBe(65_536);
    a.send(exact);
    expect(await b.next()).toMatchObject({ t: "data", from: 1 });
    expect(await a.next()).toMatchObject({ t: "ack" });

    a.send(frameOf(65_537));
    expect(await a.next()).toEqual({ t: "error", code: "too-large", message: expect.any(String), seq: anySeq });

    // Under 65,536 characters but over 65,536 UTF-8 bytes.
    const wide = '{"t":"data","p":"' + "é".repeat(33_000) + '"}';
    expect(wide.length).toBeLessThan(65_536);
    a.send(wide);
    expect(await a.next()).toMatchObject({ t: "error", code: "too-large" });

    await b.expectNothingPending();
    await a.expectNothingPending();
  });

  it("answers bad-frame for bad JSON, unknown types and missing fields", async () => {
    const { clients } = await lobbyOf(2);
    const [a, b] = clients;
    a.send("{not json");
    expect(await a.next()).toEqual({ t: "error", code: "bad-frame", message: expect.any(String), seq: anySeq });
    for (const bad of [
      "[1,2]",
      "42",
      { t: "hello" },
      { t: "data" },
      { t: "data", p: 5 },
      { t: "data", p: "x", to: "2" },
      { t: "control", op: "steal" },
      { t: "control", op: "answer", to: 2 },
      { t: "control", op: "give" },
    ]) {
      a.send(bad);
      expect(await a.next()).toMatchObject({ t: "error", code: "bad-frame" });
    }
    a.ws.send(new Uint8Array([1, 2, 3]));
    expect(await a.next()).toMatchObject({ t: "error", code: "bad-frame" });
    await b.expectNothingPending();
  });

  /** Sends n bad frames and returns the error codes they got back. */
  async function flood(c: Client, n: number): Promise<string[]> {
    for (let i = 0; i < n; i++) c.send("x");
    const codes: string[] = [];
    for (let i = 0; i < n; i++) codes.push((await c.next()).code as string);
    return codes;
  }

  it("answers rate-limited past the burst and keeps the connection", async () => {
    const { lobby, clients } = await lobbyOf(2);
    const [a, b] = clients;
    await freezeClock(lobby);
    // 120 fit the burst; the other 10 are rate-limited, which is not yet more than 10.
    const codes = await flood(a, 130);
    expect(codes.slice(0, 120).every((c) => c === "bad-frame")).toBe(true);
    expect(codes.slice(120)).toEqual(Array(10).fill("rate-limited"));
    await b.expectNothingPending();
  });

  it("lets a rate-limited member send again once the bucket refills", async () => {
    const { lobby, clients } = await lobbyOf(2);
    const [a, b] = clients;
    const t0 = Date.now();
    await freezeClock(lobby, t0);
    expect(await flood(a, 125)).toContain("rate-limited");
    await freezeClock(lobby, t0 + 1000); // one second later: 60 tokens back
    a.send({ t: "data", p: "YWdhaW4=" });
    expect(await b.next()).toEqual({ t: "data", from: 1, p: "YWdhaW4=", seq: anySeq });
  });

  it("echoes a data frame's ref on its rate-limited error, and none for other frames", async () => {
    const { lobby, clients } = await lobbyOf(2);
    const [a, b] = clients;
    await freezeClock(lobby);
    expect(await flood(a, 120)).toEqual(Array(120).fill("bad-frame"));
    a.send({ t: "data", p: "x", ref: 9 });
    expect(await a.next()).toMatchObject({ t: "error", code: "rate-limited", ref: 9 });
    a.send("x");
    const bare = await a.next();
    expect(bare).toMatchObject({ t: "error", code: "rate-limited" });
    expect(bare).not.toHaveProperty("ref");
    await b.expectNothingPending();
  });

  it("closes a member with 4003 after more than 10 rate-limited errors", async () => {
    const { lobby, clients } = await lobbyOf(2);
    const [a, b] = clients;
    await freezeClock(lobby);
    const codes = await flood(a, 131); // the 11th rate-limited error is still sent, then the socket closes
    expect(codes.filter((c) => c === "rate-limited").length).toBe(11);
    expect((await a.closed).code).toBe(4003);
    expect(await b.next()).toEqual({ t: "left", id: 1, seq: anySeq });
    expect(await b.next()).toEqual({ t: "controller", id: 2, seq: anySeq });
  });

  it("answers ping with pong", async () => {
    const { clients } = await lobbyOf(1);
    clients[0].send("ping");
    expect(await clients[0].nextRaw()).toBe("pong");
  });
});

describe("liveness", () => {
  it("purges a silent member on the next join, keeping those who pinged or sent frames", async () => {
    const lobby = newLobbyId();
    await shiftClock(lobby, -100_000); // everyone joins "100 s ago"
    const { clients } = await lobbyOf(3, lobby);
    const [a, b, c] = clients;
    await shiftClock(lobby, 0);

    a.send("ping");
    expect(await a.nextRaw()).toBe("pong");
    await b.expectNothingPending(); // a frame counts as a sign of life

    const { welcome } = await Client.welcome(lobby);
    expect(await c.closed).toEqual({ code: 4004, reason: "timed-out" });
    expect(await a.next()).toEqual({ t: "left", id: 3, seq: anySeq });
    expect(await b.next()).toEqual({ t: "left", id: 3, seq: anySeq });
    expect(welcome).toMatchObject({
      you: 4,
      controller: 1,
      members: [
        { id: 1, order: 1 },
        { id: 2, order: 2 },
        { id: 4, order: 4 },
      ],
    });
  });

  it("purges a dead controller when someone requests the role", async () => {
    const lobby = newLobbyId();
    await shiftClock(lobby, -100_000);
    const { clients } = await lobbyOf(2, lobby);
    const [a, b] = clients;
    await shiftClock(lobby, 0);

    b.send({ t: "control", op: "request" });
    expect(await a.closed).toEqual({ code: 4004, reason: "timed-out" });
    expect(await b.next()).toEqual({ t: "left", id: 1, seq: anySeq });
    expect(await b.next()).toEqual({ t: "controller", id: 2, seq: anySeq });
    await b.expectNothingPending(); // b now holds the role, so its request went nowhere
  });

  it("keeps members who joined within the limit", async () => {
    const lobby = newLobbyId();
    await shiftClock(lobby, -60_000);
    const { clients } = await lobbyOf(2, lobby);
    await shiftClock(lobby, 0);
    const { welcome } = await Client.welcome(lobby);
    expect(welcome).toMatchObject({ you: 3 });
    for (const c of clients) expect(await c.next()).toMatchObject({ t: "joined", id: 3 });
  });
});
