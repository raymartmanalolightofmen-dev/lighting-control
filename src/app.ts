import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { DMXEngine, CHANNELS_PER_UNIVERSE } from './engine/engine.js';
import { Profiles } from './engine/fixtures.js';
import { OutputScheduler } from './engine/scheduler.js';
import { ArtNetTransport, NullSender, SACNTransport, UdpSender, type DMXTransport } from './engine/transport.js';
import { ControlServer } from './server/server.js';
import { Show } from './show/show.js';

export interface AppOptions {
  port: number;
  host?: string;
  fps: number;
  protocol: 'sacn' | 'artnet';
  target?: string;
  dryRun: boolean;
  /** Extra universes filled with RGB pixels, to load-test the full rig. */
  loadUniverses: number;
  universeCount: number;
}

export const DEFAULT_OPTIONS: AppOptions = {
  port: 8080,
  fps: 44,
  protocol: 'sacn',
  dryRun: false,
  loadUniverses: 0,
  universeCount: 1024,
};

const here = path.dirname(fileURLToPath(import.meta.url));
// Compiled file lives in dist/src/, the web app in public/ at the repo root.
export const PUBLIC_DIR = path.resolve(here, '..', '..', 'public');

/** Patches a small demo stage: PARs, an LED pixel bar and moving heads. */
export function patchDemoRig(show: Show): void {
  for (let i = 0; i < 12; i++) {
    show.add(Profiles.dimmerRGB, { universe: 0, channel: 1 + i * 4 }, {
      name: `PAR ${i + 1}`, kind: 'par', x: 0.08 + (i * 0.84) / 11, y: 0.78,
    });
  }
  for (let i = 0; i < 24; i++) {
    show.add(Profiles.rgb, { universe: 0, channel: 101 + i * 3 }, {
      name: `Pixel ${i + 1}`, kind: 'pixel', x: 0.12 + (i * 0.76) / 23, y: 0.52,
    });
  }
  for (let i = 0; i < 6; i++) {
    show.add(Profiles.movingHead16, { universe: 1, channel: 1 + i * 16 }, {
      name: `Head ${i + 1}`, kind: 'moving-head', x: 0.15 + (i * 0.7) / 5, y: 0.2,
    });
  }
}

/** Wires engine, show, output and web server together. */
export class ControlApp {
  readonly engine: DMXEngine;
  readonly show: Show;
  readonly scheduler: OutputScheduler;
  readonly server: ControlServer;
  private loadFixtures: number[] = [];
  private timer?: NodeJS.Timeout;
  private udp?: UdpSender;
  private outputLabel = 'none';
  private frameMs = 0;
  private fpsMeasured = 0;
  private packetsPerSecond = 0;

  constructor(readonly options: AppOptions, transports: DMXTransport[] = []) {
    this.engine = new DMXEngine(options.universeCount);
    this.show = new Show(this.engine);
    patchDemoRig(this.show);
    const firstLoad = 2;
    const loadEnd = Math.min(firstLoad + options.loadUniverses, options.universeCount);
    for (let u = firstLoad; u < loadEnd; u++) {
      for (let c = 1; c + 2 <= CHANNELS_PER_UNIVERSE; c += 3) {
        this.loadFixtures.push(this.engine.patch(Profiles.rgb, { universe: u, channel: c }));
      }
    }
    this.scheduler = new OutputScheduler(this.engine, transports);
    if (transports.length) this.outputLabel = transports.map((t) => t.label).join(', ');
    this.server = new ControlServer({
      port: options.port,
      host: options.host,
      publicDir: PUBLIC_DIR,
      getState: () => this.state(),
      onFixtures: (c) => this.show.updateFixtures(c),
      onShow: (c) => this.show.updateShow(c),
    });
  }

  /** Opens network output (unless dry run), starts the server and frame loop. */
  async start(): Promise<number> {
    if (this.scheduler.transports.length === 0) {
      const o = this.options;
      let sender;
      if (o.dryRun) {
        sender = new NullSender();
      } else {
        this.udp = await UdpSender.open({ broadcast: o.protocol === 'artnet' });
        sender = this.udp;
      }
      const transport = o.protocol === 'artnet'
        ? new ArtNetTransport(sender, o.target ?? '255.255.255.255')
        : new SACNTransport(sender, { unicastTarget: o.target });
      this.scheduler.transports = [transport];
      this.outputLabel = transport.label + (o.dryRun ? ' (dry run, nothing sent)' : '');
    }
    const port = await this.server.listen();

    const interval = 1000 / this.options.fps;
    let last = performance.now();
    let windowStart = last;
    let frames = 0;
    let packets = 0;
    let work = 0;
    this.timer = setInterval(() => {
      const now = performance.now();
      const dt = (now - last) / 1000;
      last = now;
      this.show.step(dt);
      this.fillLoad(now / 1000);
      packets += this.scheduler.tick(now / 1000);
      work += performance.now() - now;
      frames++;
      if (frames % 2 === 0) this.server.broadcast();
      if (now - windowStart >= 1000) {
        const secs = (now - windowStart) / 1000;
        this.fpsMeasured = frames / secs;
        this.frameMs = work / frames;
        this.packetsPerSecond = packets / secs;
        windowStart = now;
        frames = packets = work = 0;
      }
    }, interval);
    return port;
  }

  async stop(): Promise<void> {
    if (this.timer) clearInterval(this.timer);
    await this.server.close();
    this.udp?.close();
  }

  /** Snapshot sent to browsers. */
  state() {
    const r = (v: number) => Math.round(v * 1000) / 1000;
    const rgb = (c: { r: number; g: number; b: number }) => ({ r: r(c.r), g: r(c.g), b: r(c.b) });
    return {
      fixtures: this.show.fixtures.map((f) => ({
        id: f.id, name: f.name, kind: f.kind, universe: f.universe + 1, channel: f.channel,
        x: f.x, y: f.y, hasDimmer: f.hasDimmer, hasPosition: f.hasPosition,
        color: rgb(f.color), dimmer: r(f.dimmer), pan: r(f.pan), tilt: r(f.tilt),
        output: rgb(f.output), livePan: r(f.livePan), liveTilt: r(f.liveTilt),
      })),
      show: { master: this.show.master, effect: this.show.effect, speed: this.show.speed, blackout: this.show.blackout },
      stats: {
        fps: r(this.fpsMeasured),
        frameMs: r(this.frameMs),
        packetsPerSecond: Math.round(this.packetsPerSecond),
        universesInUse: this.engine.universesInUse,
        universeCount: this.engine.universeCount,
        fixtures: this.engine.fixtureCount,
        output: this.outputLabel,
        clients: this.server.clientCount,
      },
    };
  }

  private fillLoad(t: number): void {
    const n = this.loadFixtures.length;
    if (n === 0) return;
    const values = [0, 0, 0];
    for (let i = 0; i < n; i++) {
      const h = (t * 0.2 + i / n) % 1;
      values[0] = h;
      values[1] = 1 - h;
      values[2] = 0.5;
      this.engine.setValues(this.loadFixtures[i], values);
    }
  }
}

/** Addresses other devices on the network can use to reach this computer. */
export function lanAddresses(): string[] {
  const result: string[] = [];
  for (const list of Object.values(os.networkInterfaces())) {
    for (const a of list ?? []) {
      if (a.family === 'IPv4' && !a.internal) result.push(a.address);
    }
  }
  return result;
}
