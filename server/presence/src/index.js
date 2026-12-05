// Resona presence server : Cloudflare Worker + Durable Object (SQLite, plan gratuit).
//
// Role : presence des amis, relais de signalisation WebRTC (offre / reponse), demandes d'ami, "signes".
// Il ne transporte JAMAIS d'audio ni de fichiers et ne stocke rien (tout l'etat vit dans les WebSockets).
//
// Identite : chaque installation a une paire de cles ECDSA P-256. L'identifiant public = SHA-256 de la cle publique (SPKI),
// 32 premiers caracteres hex. A la connexion le serveur envoie un defi (nonce) que le client signe : impossible de se faire
// passer pour un autre sans sa cle privee. Deux personnes ne se voient que si CHACUNE a l'autre dans sa liste d'amis.

import { DurableObject } from "cloudflare:workers";

const MAX_MSG_CHARS = 32 * 1024;
const MAX_FRIENDS = 40;            // l'attachement WebSocket est limite a 2 Ko
const RATE_MAX = 80;               // messages
const RATE_WINDOW_MS = 10_000;     // par fenetre
const ID_RE = /^[0-9a-f]{32}$/;
const SIGNAL_KINDS = new Set(["offer", "answer", "decline", "nudge", "react"]);

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (url.pathname === "/ws") {
      if (request.headers.get("Upgrade") !== "websocket") {
        return new Response("Expected WebSocket", { status: 426 });
      }
      const stub = env.HUB.get(env.HUB.idFromName("main"));
      return stub.fetch(request);
    }
    return new Response("resona-presence ok", { headers: { "content-type": "text/plain" } });
  },
};

function b64ToBytes(b64) {
  const bin = atob(b64);
  const out = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
  return out;
}

function bytesToB64(bytes) {
  let s = "";
  for (const b of bytes) s += String.fromCharCode(b);
  return btoa(s);
}

async function sha256Hex(bytes) {
  const d = new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));
  return [...d].map((b) => b.toString(16).padStart(2, "0")).join("");
}

function cleanName(s) {
  return String(s ?? "").replace(/[\u0000-\u001f\u007f]/g, "").trim().slice(0, 32) || "?";
}

function safeSend(ws, obj) {
  try { ws.send(JSON.stringify(obj)); } catch { /* socket deja ferme */ }
}

export class Hub extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env);
    this.rate = new Map();
    // Keepalive sans reveiller l'objet : le client envoie "ping", le runtime repond "pong".
    this.ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair("ping", "pong"));
  }

  async fetch(request) {
    const pair = new WebSocketPair();
    const [client, server] = Object.values(pair);
    this.ctx.acceptWebSocket(server);
    const nonce = bytesToB64(crypto.getRandomValues(new Uint8Array(16)));
    server.serializeAttachment({ nonce, id: null, name: "", friends: [], status: "online" });
    safeSend(server, { t: "challenge", nonce });
    return new Response(null, { status: 101, webSocket: client });
  }

  allow(ws) {
    const now = Date.now();
    let r = this.rate.get(ws);
    if (!r || now - r.t > RATE_WINDOW_MS) { r = { t: now, n: 0 }; this.rate.set(ws, r); }
    r.n++;
    return r.n <= RATE_MAX;
  }

  findById(id, except) {
    for (const o of this.ctx.getWebSockets()) {
      if (o === except) continue;
      const a = o.deserializeAttachment();
      if (a && a.id === id) return { ws: o, att: a };
    }
    return null;
  }

  async webSocketMessage(ws, message) {
    if (typeof message !== "string" || message.length > MAX_MSG_CHARS) return;
    if (!this.allow(ws)) { try { ws.close(1008, "rate limit"); } catch {} return; }
    let m;
    try { m = JSON.parse(message); } catch { return; }
    if (!m || typeof m.t !== "string") return;

    const att = ws.deserializeAttachment() || {};
    if (!att.id) {
      if (m.t === "auth") await this.auth(ws, att, m);
      return;
    }

    switch (m.t) {
      case "friends": return this.setFriends(ws, att, m);
      case "req":
      case "ok": return this.forwardFriendMsg(ws, att, m);
      case "signal": return this.forwardSignal(ws, att, m);
    }
  }

  async auth(ws, att, m) {
    try {
      const spki = b64ToBytes(String(m.pub ?? ""));
      if (spki.length < 60 || spki.length > 200) throw new Error("pub");
      const key = await crypto.subtle.importKey("spki", spki, { name: "ECDSA", namedCurve: "P-256" }, false, ["verify"]);
      const ok = await crypto.subtle.verify(
        { name: "ECDSA", hash: "SHA-256" }, key, b64ToBytes(String(m.sig ?? "")), b64ToBytes(att.nonce));
      if (!ok) throw new Error("sig");
      const id = (await sha256Hex(spki)).slice(0, 32);

      // Une seule connexion par identite : la plus recente remplace l'ancienne.
      const old = this.findById(id, ws);
      if (old) { try { old.ws.close(1000, "replaced"); } catch {} }

      att.id = id;
      att.name = cleanName(m.name);
      att.nonce = null;
      ws.serializeAttachment(att);
      safeSend(ws, { t: "ready", id });
    } catch {
      safeSend(ws, { t: "error", reason: "auth" });
      try { ws.close(1008, "auth"); } catch {}
    }
  }

  setFriends(ws, att, m) {
    const ids = Array.isArray(m.ids) ? m.ids.filter((x) => typeof x === "string" && ID_RE.test(x) && x !== att.id) : [];
    att.friends = [...new Set(ids)].slice(0, MAX_FRIENDS);
    att.status = m.status === "listening" ? "listening" : "online";
    if (typeof m.name === "string") att.name = cleanName(m.name);
    ws.serializeAttachment(att);
    this.refresh(ws, att);
  }

  // Recalcule la visibilite mutuelle entre `me` et tous les autres connectes.
  refresh(ws, att) {
    for (const o of this.ctx.getWebSockets()) {
      if (o === ws) continue;
      const a = o.deserializeAttachment();
      if (!a || !a.id) continue;
      const iListThem = att.friends.includes(a.id);
      const theyListMe = a.friends.includes(att.id);
      const mutual = iListThem && theyListMe;
      if (iListThem) safeSend(ws, { t: "presence", id: a.id, name: a.name, online: mutual, status: a.status });
      if (theyListMe) safeSend(o, { t: "presence", id: att.id, name: att.name, online: mutual, status: att.status });
    }
  }

  // Demande d'ami / acceptation : transmises a la cible si elle est en ligne (pas de controle mutuel, c'est le but).
  forwardFriendMsg(ws, att, m) {
    const to = String(m.to ?? "");
    if (!ID_RE.test(to) || to === att.id) return;
    const target = this.findById(to, ws);
    if (!target) return;
    safeSend(target.ws, { t: m.t, from: att.id, name: att.name });
  }

  // Signalisation / signes : uniquement entre amis mutuels.
  forwardSignal(ws, att, m) {
    const to = String(m.to ?? "");
    if (!ID_RE.test(to) || !SIGNAL_KINDS.has(m.kind)) return;
    const data = typeof m.data === "string" ? m.data.slice(0, 24 * 1024) : "";
    const target = this.findById(to, ws);
    if (!target) return;
    if (!att.friends.includes(to) || !target.att.friends.includes(att.id)) return;
    safeSend(target.ws, { t: "signal", from: att.id, name: att.name, kind: m.kind, data });
  }

  async webSocketClose(ws) { this.onGone(ws); }
  async webSocketError(ws) { this.onGone(ws); }

  onGone(ws) {
    this.rate.delete(ws);
    const att = ws.deserializeAttachment();
    if (!att || !att.id) return;
    if (this.findById(att.id, ws)) return;    // remplace par une connexion plus recente : pas de "hors ligne"
    for (const o of this.ctx.getWebSockets()) {
      if (o === ws) continue;
      const a = o.deserializeAttachment();
      if (a && a.id && a.friends.includes(att.id)) {
        safeSend(o, { t: "presence", id: att.id, name: att.name, online: false, status: "online" });
      }
    }
  }
}
