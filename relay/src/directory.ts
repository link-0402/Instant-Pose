import { DurableObject } from "cloudflare:workers";

// The party and friends directory: one object for every player, named "v1".
// Protocol: docs/research/gpose-together-map.md, section 3.15.
// The relay never decodes `p`, and nothing here logs tags or payloads.

const MAX_FRAME_BYTES = 32_768;
const MAX_ALLOW = 300;
const MAX_KEY_CHARS = 256;
const MAX_P_CHARS = 4_096;
const RATE_PER_SECOND = 10;
const RATE_BURST = 20;
const RATE_STRIKES = 10; // more than this many rate-limited errors within the window closes the socket
const RATE_STRIKE_WINDOW_MS = 10_000;
// Clients send a bare `ping` every 30 s. A socket with no ping, frame or connect for this long is purged.
const STALE_AFTER_MS = 75_000;
// A player's entry is stored at most this often: every stored row counts towards the free plan's daily limit.
const STORE_EVERY_MS = 10_000;

const CLOSE_RATE_LIMITED = 4003;
const CLOSE_TIMED_OUT = 4004;
const CLOSE_SUPERSEDED = 4005;

const TAG = /^[0-9a-f]{32}$/;
const BASE64 = /^(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$/;

/**
 * Kept in the socket attachment so it survives hibernation. Attachments are capped at 2 KB, so it holds only the tag
 * (once a hello has named it) and the connect time (so a socket that never pinged still goes stale).
 * A departed or superseded socket's attachment is set to null.
 */
interface Seat {
  tag?: string;
  at: number;
}

/** Durable KV `m:<tag>` (for hibernation), deleted when that tag's socket leaves. */
interface Entry {
  key: string;
  allow: string[];
  lobby: boolean;
}

interface Held extends Entry {
  allowSet: Set<string>;
}

type ErrorCode = "bad-frame" | "too-large" | "rate-limited" | "not-mutual" | "no-hello";

interface Bucket {
  tokens: number;
  at: number;
  strikes: number[];
}

export class Directory extends DurableObject<Env> {
  // In memory only, rebuilt after hibernation: the tag to socket index from getWebSockets(), entries from KV.
  // Buckets start full again and liveness falls back to the ping timestamp the runtime keeps per socket.
  private index?: Map<string, WebSocket>;
  private readonly entries = new Map<string, Held>();
  // When each connected tag's entry was last stored, and the timer that stores a change made too soon after it.
  // A pending timer keeps the object from hibernating, so the change isn't lost.
  private readonly storedAt = new Map<string, number>();
  private readonly storing = new Map<string, ReturnType<typeof setTimeout>>();
  private readonly buckets = new WeakMap<WebSocket, Bucket>();
  private readonly lastFrameAt = new WeakMap<WebSocket, number>();

  constructor(ctx: DurableObjectState, env: Env) {
    super(ctx, env);
    ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair("ping", "pong"));
  }

  async fetch(_request: Request): Promise<Response> {
    const pair = new WebSocketPair();
    this.ctx.acceptWebSocket(pair[1]);
    pair[1].serializeAttachment({ at: this.now() } satisfies Seat);
    return new Response(null, { status: 101, webSocket: pair[0] });
  }

  async webSocketMessage(ws: WebSocket, message: string | ArrayBuffer): Promise<void> {
    const seat = seatOf(ws);
    if (!seat) return;
    this.lastFrameAt.set(ws, this.now());
    const verdict = this.takeToken(ws);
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
      return this.error(ws, "too-large", `Frames are limited to ${MAX_FRAME_BYTES} bytes.`);

    let frame: unknown;
    try {
      frame = JSON.parse(message);
    } catch {
      return this.error(ws, "bad-frame", "Frame is not valid JSON.");
    }
    if (typeof frame !== "object" || frame === null || Array.isArray(frame))
      return this.error(ws, "bad-frame", "Frame must be a JSON object.");
    const f = frame as Record<string, unknown>;

    if (f.t === "hello") return await this.onHello(ws, seat, f);
    if (seat.tag === undefined) return this.error(ws, "no-hello", "The first frame must be hello.");
    if (f.t === "send") return this.onSend(ws, seat.tag, f);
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

  private async onHello(ws: WebSocket, seat: Seat, f: Record<string, unknown>): Promise<void> {
    const tag = f.tag;
    if (typeof tag !== "string" || !TAG.test(tag)) return this.error(ws, "bad-frame", "tag must be 32 lowercase hex characters.");
    if (seat.tag !== undefined && seat.tag !== tag) return this.error(ws, "bad-frame", "tag can't change on this connection.");
    if (!isBase64(f.key, MAX_KEY_CHARS)) return this.error(ws, "bad-frame", `key must be base64, at most ${MAX_KEY_CHARS} characters.`);
    if (!Array.isArray(f.allow) || f.allow.length > MAX_ALLOW || !f.allow.every(isTag))
      return this.error(ws, "bad-frame", `allow must be a list of at most ${MAX_ALLOW} tags.`);
    if (typeof f.lobby !== "boolean") return this.error(ws, "bad-frame", "lobby must be true or false.");
    const entry: Entry = { key: f.key, allow: [...new Set(f.allow as string[])].filter((t) => t !== tag), lobby: f.lobby };

    await this.purgeStale();
    const index = this.sockets();
    const holder = seat.tag === undefined ? index.get(tag) : undefined;
    if (holder) {
      // A plugin reload or a second game: the new socket takes the tag. The old one's attachment goes first,
      // so its close handler leaves this tag's entry and index slot alone.
      try {
        holder.serializeAttachment(null);
      } catch {
        // closing already; it is replaced in the index below either way
      }
      try {
        holder.close(CLOSE_SUPERSEDED, "superseded");
      } catch {
        // already closing
      }
    } else if (index.size === 0) {
      // Sockets the runtime dropped without close handlers (eviction, deploy) can leave entries behind.
      await this.ctx.storage.deleteAll();
      this.entries.clear();
    }

    // Only players on this tag's old or new allow list can have it as a mutual peer, so only their lists can change.
    const old = index.has(tag) ? this.entry(tag) : undefined;
    const before = this.listsOf([...(old?.allow ?? []), ...entry.allow], tag);

    if (!old || !sameEntry(old, entry)) {
      this.entries.set(tag, held(entry));
      this.store(tag);
    }
    index.set(tag, ws);
    if (seat.tag === undefined) ws.serializeAttachment({ tag, at: seat.at } satisfies Seat);

    this.sendText(ws, this.peersText(tag));
    this.notify(before);
  }

  private onSend(ws: WebSocket, me: string, f: Record<string, unknown>): void {
    if (!isTag(f.to)) return this.error(ws, "bad-frame", "to must be a tag.");
    if (!isBase64(f.p, MAX_P_CHARS)) return this.error(ws, "bad-frame", `p must be base64, at most ${MAX_P_CHARS} characters.`);
    const target = f.to === me ? undefined : this.sockets().get(f.to);
    if (!target || !this.mutual(me, f.to))
      return this.error(ws, "not-mutual", "That player isn't connected or isn't mutual with you.");
    this.send(target, { t: "msg", from: me, p: f.p });
  }

  /** Handles a socket going away. Safe to call more than once for the same socket. */
  private async leave(ws: WebSocket): Promise<void> {
    const seat = seatOf(ws);
    if (!seat) return;
    try {
      ws.serializeAttachment(null);
    } catch {
      // A closed socket may refuse; it is dropped from the index by tag below anyway.
    }
    if (seat.tag === undefined) return;

    const tag = seat.tag;
    const index = this.sockets();
    // A superseded socket whose attachment couldn't be cleared still names the tag: the new socket owns it now.
    if (index.get(tag) !== ws) return;
    const before = this.listsOf(this.entry(tag)?.allow ?? [], tag);
    index.delete(tag);
    this.entries.delete(tag);
    clearTimeout(this.storing.get(tag) ?? null);
    this.storing.delete(tag);
    this.storedAt.delete(tag);
    if (index.size === 0) {
      await this.ctx.storage.deleteAll();
      return;
    }
    this.ctx.storage.kv.delete(entryKey(tag));
    this.notify(before);
  }

  /** Closes (4004) and removes sockets with no ping, frame or connect within STALE_AFTER_MS. */
  private async purgeStale(): Promise<void> {
    const now = this.now();
    for (const ws of this.ctx.getWebSockets()) {
      const seat = seatOf(ws);
      if (!seat) continue;
      const ping = this.ctx.getWebSocketAutoResponseTimestamp(ws)?.getTime() ?? 0;
      const seen = Math.max(ping, seat.at, this.lastFrameAt.get(ws) ?? 0);
      if (now - seen <= STALE_AFTER_MS) continue;
      try {
        ws.close(CLOSE_TIMED_OUT, "timed-out");
      } catch {
        // already closing
      }
      await this.leave(ws);
    }
  }

  /** Clock for liveness and rate limits. Tests replace it on the instance to age sockets or freeze time. */
  protected now(): number {
    return Date.now();
  }

  /** Connected tags (a hello received) to their sockets, rebuilt from the attachments after hibernation. */
  private sockets(): Map<string, WebSocket> {
    if (!this.index) {
      this.index = new Map();
      for (const ws of this.ctx.getWebSockets()) {
        const tag = seatOf(ws)?.tag;
        if (tag !== undefined) this.index.set(tag, ws);
      }
    }
    return this.index;
  }

  private entry(tag: string): Held | undefined {
    let e = this.entries.get(tag);
    if (!e) {
      const stored = this.ctx.storage.kv.get<Entry>(entryKey(tag));
      if (!stored) return undefined;
      e = held(stored);
      this.entries.set(tag, e);
    }
    return e;
  }

  /** Stores the tag's entry now, or once STORE_EVERY_MS has passed since it was last stored (then as it is by that time). */
  private store(tag: string): void {
    const wait = (this.storedAt.get(tag) ?? -Infinity) + STORE_EVERY_MS - this.now();
    if (wait > 0) {
      if (!this.storing.has(tag)) this.storing.set(tag, setTimeout(() => this.storeNow(tag), wait));
      return;
    }
    clearTimeout(this.storing.get(tag) ?? null);
    this.storeNow(tag);
  }

  private storeNow(tag: string): void {
    this.storing.delete(tag);
    const e = this.entries.get(tag);
    if (!e) return;
    this.storedAt.set(tag, this.now());
    this.ctx.storage.kv.put(entryKey(tag), { key: e.key, allow: e.allow, lobby: e.lobby } satisfies Entry);
  }

  private mutual(a: string, b: string): boolean {
    const sockets = this.sockets();
    if (!sockets.has(a) || !sockets.has(b)) return false;
    return (this.entry(a)?.allowSet.has(b) ?? false) && (this.entry(b)?.allowSet.has(a) ?? false);
  }

  /** The peers frame for a connected tag: every connected tag mutual with it, sorted by tag. */
  private peersText(tag: string): string {
    const list: { tag: string; key: string; lobby: boolean }[] = [];
    for (const t of this.entry(tag)?.allow ?? []) {
      if (!this.mutual(tag, t)) continue;
      const e = this.entry(t)!;
      list.push({ tag: t, key: e.key, lobby: e.lobby });
    }
    list.sort((a, b) => (a.tag < b.tag ? -1 : a.tag > b.tag ? 1 : 0));
    return JSON.stringify({ t: "peers", list });
  }

  /** The current peers frame of each connected tag in `tags` but `except`, to compare after a change. */
  private listsOf(tags: string[], except: string): Map<string, string> {
    const out = new Map<string, string>();
    const sockets = this.sockets();
    for (const t of tags) if (t !== except && sockets.has(t) && !out.has(t)) out.set(t, this.peersText(t));
    return out;
  }

  /** Sends a new peers frame to each tag in `before` that is still connected and whose list changed. */
  private notify(before: Map<string, string>): void {
    const sockets = this.sockets();
    for (const [t, was] of before) {
      const ws = sockets.get(t);
      if (!ws) continue;
      const now = this.peersText(t);
      if (now !== was) this.sendText(ws, now);
    }
  }

  /** Token bucket per socket. Every frame that reaches the relay costs a token, valid or not. */
  private takeToken(ws: WebSocket): "ok" | "drop" | "close" {
    const now = this.now();
    let b = this.buckets.get(ws);
    if (!b) {
      b = { tokens: RATE_BURST, at: now, strikes: [] };
      this.buckets.set(ws, b);
    }
    b.tokens = Math.min(RATE_BURST, b.tokens + ((now - b.at) * RATE_PER_SECOND) / 1000);
    b.at = now;
    if (b.tokens >= 1) {
      b.tokens -= 1;
      return "ok";
    }

    b.strikes = b.strikes.filter((t) => now - t < RATE_STRIKE_WINDOW_MS);
    b.strikes.push(now);
    this.error(ws, "rate-limited", `Over ${RATE_PER_SECOND} frames a second.`);
    return b.strikes.length > RATE_STRIKES ? "close" : "drop";
  }

  private error(ws: WebSocket, code: ErrorCode, message: string): void {
    this.send(ws, { t: "error", code, message });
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

function seatOf(ws: WebSocket): Seat | null {
  return (ws.deserializeAttachment() as Seat | null) ?? null;
}

function entryKey(tag: string): string {
  return `m:${tag}`;
}

function held(e: Entry): Held {
  return { ...e, allowSet: new Set(e.allow) };
}

function sameEntry(old: Held, e: Entry): boolean {
  return (
    old.key === e.key && old.lobby === e.lobby && old.allow.length === e.allow.length && e.allow.every((t) => old.allowSet.has(t))
  );
}

function isTag(v: unknown): v is string {
  return typeof v === "string" && TAG.test(v);
}

function isBase64(v: unknown, maxChars: number): v is string {
  return typeof v === "string" && v.length > 0 && v.length <= maxChars && BASE64.test(v);
}

function utf8Length(s: string): number {
  // UTF-8 is at least one byte and at most three bytes per UTF-16 unit.
  if (s.length > MAX_FRAME_BYTES) return s.length;
  if (s.length * 3 <= MAX_FRAME_BYTES) return s.length;
  return new TextEncoder().encode(s).byteLength;
}
