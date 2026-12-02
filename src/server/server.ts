import { readFile } from 'node:fs/promises';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import path from 'node:path';
import { WebSocket, WebSocketServer } from 'ws';
import { EFFECTS, type Effect, type FixtureChange, type RGB, type ShowChange } from '../show/show.js';

const CONTENT_TYPES: Record<string, string> = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.json': 'application/json',
  '.webmanifest': 'application/manifest+json',
};

export interface ControlServerOptions {
  port: number;
  host?: string;
  publicDir: string;
  /** Current state, sent to clients and served at /api/state. */
  getState: () => unknown;
  onFixtures: (change: FixtureChange) => void;
  onShow: (change: ShowChange) => void;
}

/** Serves the web app and keeps every connected browser in sync over WebSocket. */
export class ControlServer {
  readonly http: http.Server;
  private readonly wss: WebSocketServer;

  constructor(private readonly o: ControlServerOptions) {
    this.http = http.createServer((req, res) => {
      this.handleHttp(req, res).catch(() => {
        res.writeHead(500).end('Internal error');
      });
    });
    this.wss = new WebSocketServer({ server: this.http, path: '/ws' });
    this.wss.on('connection', (ws) => {
      ws.send(JSON.stringify({ type: 'state', ...(this.o.getState() as object) }));
      ws.on('message', (raw) => this.handleMessage(raw.toString()));
    });
  }

  async listen(): Promise<number> {
    await new Promise<void>((resolve, reject) => {
      this.http.once('error', reject);
      this.http.listen(this.o.port, this.o.host ?? '0.0.0.0', () => {
        this.http.off('error', reject);
        resolve();
      });
    });
    return (this.http.address() as AddressInfo).port;
  }

  get clientCount(): number {
    return this.wss.clients.size;
  }

  /** Pushes the current state to all connected browsers. */
  broadcast(): void {
    if (this.wss.clients.size === 0) return;
    const message = JSON.stringify({ type: 'state', ...(this.o.getState() as object) });
    for (const client of this.wss.clients) {
      if (client.readyState === WebSocket.OPEN && client.bufferedAmount < 1_000_000) client.send(message);
    }
  }

  async close(): Promise<void> {
    for (const client of this.wss.clients) client.terminate();
    await new Promise<void>((resolve) => this.wss.close(() => resolve()));
    await new Promise<void>((resolve) => this.http.close(() => resolve()));
  }

  /** Parses and applies one command from a browser. Invalid input is ignored. */
  handleMessage(text: string): void {
    let msg: unknown;
    try {
      msg = JSON.parse(text);
    } catch {
      return;
    }
    if (!isObject(msg)) return;
    if (msg.type === 'fixtures') {
      const change: FixtureChange = {};
      if (Array.isArray(msg.ids)) change.ids = msg.ids.filter((n): n is number => Number.isInteger(n));
      if (isRGB(msg.color)) change.color = msg.color;
      for (const key of ['dimmer', 'pan', 'tilt'] as const) {
        if (typeof msg[key] === 'number') change[key] = msg[key] as number;
      }
      this.o.onFixtures(change);
    } else if (msg.type === 'show') {
      const change: ShowChange = {};
      if (typeof msg.master === 'number') change.master = msg.master;
      if (typeof msg.speed === 'number') change.speed = msg.speed;
      if (typeof msg.blackout === 'boolean') change.blackout = msg.blackout;
      if (typeof msg.effect === 'string' && (EFFECTS as readonly string[]).includes(msg.effect)) change.effect = msg.effect as Effect;
      this.o.onShow(change);
    }
  }

  private async handleHttp(req: http.IncomingMessage, res: http.ServerResponse): Promise<void> {
    const url = new URL(req.url ?? '/', 'http://localhost');
    if (req.method !== 'GET' && req.method !== 'HEAD') {
      res.writeHead(405).end();
      return;
    }
    if (url.pathname === '/api/state') {
      res.writeHead(200, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' });
      res.end(JSON.stringify(this.o.getState()));
      return;
    }
    const root = path.resolve(this.o.publicDir);
    const relative = url.pathname === '/' ? 'index.html' : decodeURIComponent(url.pathname).replace(/^\/+/, '');
    const file = path.resolve(root, relative);
    if (!file.startsWith(root + path.sep)) {
      res.writeHead(403).end();
      return;
    }
    try {
      const body = await readFile(file);
      res.writeHead(200, {
        'Content-Type': CONTENT_TYPES[path.extname(file)] ?? 'application/octet-stream',
        'Cache-Control': 'no-cache',
      });
      res.end(req.method === 'HEAD' ? undefined : body);
    } catch {
      res.writeHead(404, { 'Content-Type': 'text/plain' }).end('Not found');
    }
  }
}

function isObject(v: unknown): v is Record<string, unknown> {
  return typeof v === 'object' && v !== null && !Array.isArray(v);
}

function isRGB(v: unknown): v is RGB {
  return isObject(v) && typeof v.r === 'number' && typeof v.g === 'number' && typeof v.b === 'number';
}
