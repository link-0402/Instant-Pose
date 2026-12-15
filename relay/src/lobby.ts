import { DurableObject } from "cloudflare:workers";

// One lobby per object. Wire protocol v1: docs/research/gpose-together-map.md, section 3.9.
// The relay never decodes `p`; it only checks that it is a string and forwards it.

const MAX_MEMBERS = 8;
const MAX_FRAME_BYTES = 65_536;
const RATE_PER_SECOND = 60;
const RATE_BURST = 120;
const RATE_STRIKES = 10; // more than this many rate-limited errors within the window closes the socket
const RATE_STRIKE_WINDOW_MS = 10_000;
// Clients send a bare `ping` every 30 s. A member with no ping, frame or join for this long is purged.
const STALE_AFTER_MS = 75_000;

const CLOSE_LOBBY_FULL = 4001;
const CLOSE_RATE_LIMITED = 4003;
const CLOSE_TIMED_OUT = 4004;

// Durable storage (SQLite KV). Both keys go when the last member leaves.
const KEY_NEXT_ID = "nextId";
const KEY_CONTROLLER = "controller";

/** Kept in the socket attachment so it survives hibernation. A departed socket's attachment is set to null. */
interface Member {
  id: number;
  order: number;
  /** Join time (ms), so a member that never pinged still goes stale. */
  joinedAt: number;
  /** Has a control request open with the current controller. */
  asking?: boolean;
}

type ErrorCode = "bad-frame" | "too-large" | "rate-limited" | "not-controller" | "no-such-member";

interface Bucket {
  tokens: number;
  at: number;
  strikes: number[];
}

interface Peer {
  ws: WebSocket;
  m: Member;
}

export class Lobby extends DurableObject<Env> {
  // In memory only. A hibernating lobby forgets these, which is acceptable: buckets start full again,
  // seq stays increasing because it is never below Date.now() * 1000, and liveness falls back to the
  // ping timestamp the runtime keeps per socket.
  private lastSeq = 0;
  private readonly buckets = new Map<number, Bucket>();
  private readonly lastFrameAt = new Map<number, number>();

  constructor(ctx: DurableObjectState, env: Env) {
    super(ctx, env);
    ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair("ping", "pong"));
  }

  async fetch(_request: Request): Promise<Response> {
    const pair = new WebSocketPair();
    const client = pair[0];
    const server = pair[1];

    await this.purgeStale(); // ghosts free their slots before the count
    const peers = this.peers();
    if (peers.length >= MAX_MEMBERS) {
      // Hibernatable but without an attachment, so it is never a member and can't keep the lobby awake.
      this.ctx.acceptWebSocket(server);
      server.close(CLOSE_LOBBY_FULL, "lobby-full");
      return new Response(null, { status: 101, webSocket: client });
    }
    if (peers.length === 0) {
      // Sockets the runtime dropped without close handlers (eviction, deploy) can leave storage behind.
      await this.ctx.storage.deleteAll();
      this.buckets.clear();
      this.lastFrameAt.clear();
    }

    const kv = this.ctx.storage.kv;
    const id = (kv.get<number>(KEY_NEXT_ID) ?? 0) + 1;
    kv.put(KEY_NEXT_ID, id);
    if (peers.length === 0) kv.put(KEY_CONTROLLER, id);
    const me: Member = { id, order: id, joinedAt: this.now() };

    this.ctx.acceptWebSocket(server);
    server.serializeAttachment(me);

    const seq = this.nextSeq();
    this.send(server, {
      t: "welcome",
      you: id,
      members: [...peers.map((p) => p.m), me].map((m) => ({ id: m.id, order: m.order })),
      controller: this.controller(),
      seq,
    });
    const joined = JSON.stringify({ t: "joined", id, order: me.order, seq });
    for (const p of peers) this.sendText(p.ws, joined);

    return new Response(null, { status: 101, webSocket: client });
  }

  async webSocketMessage(ws: WebSocket, message: string | ArrayBuffer): Promise<void> {
    const me = member(ws);
    if (!me) return;
    this.lastFrameAt.set(me.id, this.now());
    const verdict = this.takeToken(ws, me, message);
    if (verdict === "close") {
      try {
        ws.close(CLOSE_RATE_LIMITED, "rate-limited");
      } catch {
        // already closing
      }
      return this.leave(ws);
    }
    if (verdict === "drop") return;

    if (typeof message !== "string") return this.error(ws, "bad-frame", "Frames must be JSON text.");
    if (utf8Length(message) > MAX_FRAME_BYTES)
      return this.error(ws, "too-large", `Frames are limited to ${MAX_FRAME_BYTES} bytes.`, dataRef(message));

    let frame: unknown;
    try {
      frame = JSON.parse(message);
    } catch {
      return this.error(ws, "bad-frame", "Frame is not valid JSON.");
    }
    if (typeof frame !== "object" || frame === null || Array.isArray(frame))
      return this.error(ws, "bad-frame", "Frame must be a JSON object.");
    const f = frame as Record<string, unknown>;

    if (f.t === "data") {
      // A data frame's ref comes back on its ack or its error; one that isn't a positive integer is bad-frame, with no ref.
      if (f.ref !== undefined && !isRef(f.ref)) return this.error(ws, "bad-frame", "ref must be a positive integer.");
      return this.onData(ws, me, f, f.ref as number | undefined);
    }
    if (f.t === "control") return await this.onControl(ws, me, f);
    return this.error(ws, "bad-frame", "Unknown frame type.");
  }

  async webSocketClose(ws: WebSocket, code: number, reason: string, _wasClean: boolean): Promise<void> {
    await this.leave(ws);
    try {
      ws.close(code, reason);
    } catch {
      // Already closed, or a code (1005, 1006) that can't be sent back.
    }
  }

  async webSocketError(ws: WebSocket, _error: unknown): Promise<void> {
    await this.leave(ws);
  }

  private onData(ws: WebSocket, me: Member, f: Record<string, unknown>, ref: number | undefined): void {
    if (typeof f.p !== "string") return this.error(ws, "bad-frame", "data needs a string p.", ref);
    if (f.to !== undefined && !isId(f.to)) return this.error(ws, "bad-frame", "to must be a member id.", ref);

    // Every data frame forwarded is answered to its sender with an ack carrying the seq its recipients got (and the frame's ref), so clients
    // can order their own changes against everyone else's. A refused data frame gets its error instead, with the same ref.
    const peers = this.peers();
    if (f.to !== undefined) {
      const target = peers.find((p) => p.m.id === f.to && p.m.id !== me.id);
      if (!target) return this.error(ws, "no-such-member", "No other member has that id.", ref);
      const seq = this.nextSeq();
      this.send(target.ws, { t: "data", from: me.id, p: f.p, seq });
      this.send(ws, { t: "ack", ref, seq });
      return;
    }
    const seq = this.nextSeq();
    const text = JSON.stringify({ t: "data", from: me.id, p: f.p, seq });
    for (const p of peers) if (p.m.id !== me.id) this.sendText(p.ws, text);
    this.send(ws, { t: "ack", ref, seq });
  }

  private async onControl(ws: WebSocket, me: Member, f: Record<string, unknown>): Promise<void> {
    if (f.op === "request") await this.purgeStale(); // a dead controller can't freeze the role
    const controller = this.controller();
    switch (f.op) {
      case "request": {
        if (me.id === controller) return; // already holds the role
        const holder = this.peers().find((p) => p.m.id === controller);
        if (!holder) return;
        ws.serializeAttachment({ ...me, asking: true } satisfies Member);
        this.send(holder.ws, { t: "control-request", from: me.id, seq: this.nextSeq() });
        return;
      }
      case "answer": {
        if (!isId(f.to) || typeof f.accept !== "boolean")
          return this.error(ws, "bad-frame", "answer needs to (member id) and accept (bool).");
        if (me.id !== controller) return this.error(ws, "not-controller", "Only the controller can answer.");
        const asker = this.peers().find((p) => p.m.id === f.to);
        if (!asker) return this.error(ws, "no-such-member", "No member has that id.");
        if (!asker.m.asking) return this.error(ws, "bad-frame", "That member has no open control request.");
        clearRequest(asker);
        if (f.accept) this.moveController(asker.m.id);
        else this.send(asker.ws, { t: "control-declined", by: me.id, seq: this.nextSeq() });
        return;
      }
      case "give": {
        if (!isId(f.to)) return this.error(ws, "bad-frame", "give needs to (member id).");
        if (me.id !== controller) return this.error(ws, "not-controller", "Only the controller can give the role.");
        if (!this.peers().some((p) => p.m.id === f.to)) return this.error(ws, "no-such-member", "No member has that id.");
        if (f.to !== me.id) this.moveController(f.to);
        return;
      }
      default:
        return this.error(ws, "bad-frame", "Unknown control op.");
    }
  }

  /** Handles a member's socket going away. Safe to call more than once for the same socket. */
  private async leave(ws: WebSocket): Promise<void> {
    const me = member(ws);
    if (!me) return;
    try {
      ws.serializeAttachment(null);
    } catch {
      // A closed socket may refuse; `rest` below skips it by id anyway.
    }
    this.buckets.delete(me.id);
    this.lastFrameAt.delete(me.id);

    const rest = this.peers().filter((p) => p.m.id !== me.id);
    if (rest.length === 0) {
      this.buckets.clear();
      this.lastFrameAt.clear();
      await this.ctx.storage.deleteAll();
      return;
    }

    const left = JSON.stringify({ t: "left", id: me.id, seq: this.nextSeq() });
    for (const p of rest) this.sendText(p.ws, left);
    if (this.controller() === me.id) this.moveController(rest[0].m.id); // rest is sorted by order
  }

  private moveController(id: number): void {
    this.ctx.storage.kv.put(KEY_CONTROLLER, id);
    const text = JSON.stringify({ t: "controller", id, seq: this.nextSeq() });
    for (const p of this.peers()) {
      if (p.m.asking) clearRequest(p); // requests were made to the previous holder
      this.sendText(p.ws, text);
    }
  }

  /** Closes (4004) and removes members with no ping, frame or join within STALE_AFTER_MS. */
  private async purgeStale(): Promise<void> {
    const now = this.now();
    for (const p of this.peers()) {
      const ping = this.ctx.getWebSocketAutoResponseTimestamp(p.ws)?.getTime() ?? 0;
      const seen = Math.max(ping, p.m.joinedAt, this.lastFrameAt.get(p.m.id) ?? 0);
      if (now - seen <= STALE_AFTER_MS) continue;
      try {
        p.ws.close(CLOSE_TIMED_OUT, "timed-out");
      } catch {
        // already closing
      }
      await this.leave(p.ws);
    }
  }

  /** Clock for liveness and rate limits. Tests replace it on the instance to age members or freeze time. */
  protected now(): number {
    return Date.now();
  }

  private controller(): number | undefined {
    return this.ctx.storage.kv.get<number>(KEY_CONTROLLER);
  }

  /** Current members, sorted by join order. */
  private peers(): Peer[] {
    const out: Peer[] = [];
    for (const ws of this.ctx.getWebSockets()) {
      const m = member(ws);
      if (m) out.push({ ws, m });
    }
    return out.sort((a, b) => a.m.order - b.m.order);
  }

  /** Token bucket per member. Every frame that reaches the relay costs a token, valid or not. */
  private takeToken(ws: WebSocket, me: Member, message: string | ArrayBuffer): "ok" | "drop" | "close" {
    const now = this.now();
    let b = this.buckets.get(me.id);
    if (!b) {
      b = { tokens: RATE_BURST, at: now, strikes: [] };
      this.buckets.set(me.id, b);
    }
    b.tokens = Math.min(RATE_BURST, b.tokens + ((now - b.at) * RATE_PER_SECOND) / 1000);
    b.at = now;
    if (b.tokens >= 1) {
      b.tokens -= 1;
      return "ok";
    }

    b.strikes = b.strikes.filter((t) => now - t < RATE_STRIKE_WINDOW_MS);
    b.strikes.push(now);
    this.error(ws, "rate-limited", `Over ${RATE_PER_SECOND} frames a second.`, typeof message === "string" ? dataRef(message) : undefined);
    return b.strikes.length > RATE_STRIKES ? "close" : "drop";
  }

  /** seq = max(lastSeq + 1, Date.now() * 1000): increasing across hibernation without a storage write. */
  private nextSeq(): number {
    this.lastSeq = Math.max(this.lastSeq + 1, Date.now() * 1000);
    return this.lastSeq;
  }

  /** An error frame; `ref` (a data frame's own) is left out when undefined, as JSON.stringify drops it. */
  private error(ws: WebSocket, code: ErrorCode, message: string, ref?: number): void {
    this.send(ws, { t: "error", code, message, ref, seq: this.nextSeq() });
  }

  private send(ws: WebSocket, frame: object): void {
    this.sendText(ws, JSON.stringify(frame));
  }

  private sendText(ws: WebSocket, text: string): void {
    try {
      ws.send(text);
    } catch {
      // The socket is closing; its webSocketClose will clean up.
    }
  }
}

function member(ws: WebSocket): Member | null {
  return (ws.deserializeAttachment() as Member | null) ?? null;
}

function clearRequest(p: Peer): void {
  p.ws.serializeAttachment({ id: p.m.id, order: p.m.order, joinedAt: p.m.joinedAt } satisfies Member);
}

function isId(v: unknown): v is number {
  return typeof v === "number" && Number.isInteger(v) && v > 0;
}

function isRef(v: unknown): v is number {
  return typeof v === "number" && Number.isSafeInteger(v) && v > 0;
}

const REF_PREFIX = 64;
const DATA_HEAD = /^\{\s*"t"\s*:\s*"data"/;
const REF_HEAD = /"ref"\s*:\s*(\d{1,16})\s*[,}]/;

/**
 * The ref of a data frame the relay refuses before reading it (too large, rate-limited), from its first REF_PREFIX characters only (clients write
 * ref before p), so a huge frame is never parsed; undefined when it isn't there or isn't a positive safe integer.
 */
function dataRef(message: string): number | undefined {
  const head = message.slice(0, REF_PREFIX);
  if (!DATA_HEAD.test(head)) return undefined;
  const found = REF_HEAD.exec(head);
  const ref = found ? Number(found[1]) : undefined;
  return isRef(ref) ? ref : undefined;
}

function utf8Length(s: string): number {
  // UTF-8 is at least one byte and at most three bytes per UTF-16 unit.
  if (s.length > MAX_FRAME_BYTES) return s.length;
  if (s.length * 3 <= MAX_FRAME_BYTES) return s.length;
  return new TextEncoder().encode(s).byteLength;
}
