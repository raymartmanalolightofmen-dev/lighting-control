import type { DMXAddress, DMXEngine } from '../engine/engine.js';
import type { FixtureProfile } from '../engine/fixtures.js';

export interface RGB { r: number; g: number; b: number }

export const EFFECTS = ['none', 'rainbow', 'pulse', 'chase', 'circle'] as const;
export type Effect = (typeof EFFECTS)[number];

export type FixtureKind = 'par' | 'pixel' | 'moving-head';

export interface ShowFixture {
  id: number;
  name: string;
  kind: FixtureKind;
  universe: number;
  channel: number;
  /** Position on the stage preview, 0...1. */
  x: number;
  y: number;
  hasDimmer: boolean;
  hasPosition: boolean;
  color: RGB;
  dimmer: number;
  pan: number;
  tilt: number;
  /** What the fixture shows after effects and master. */
  output: RGB;
  livePan: number;
  liveTilt: number;
}

export interface FixtureChange {
  ids?: number[];
  color?: RGB;
  dimmer?: number;
  pan?: number;
  tilt?: number;
}

export interface ShowChange {
  master?: number;
  effect?: Effect;
  speed?: number;
  blackout?: boolean;
}

const clamp01 = (v: number) => (Number.isFinite(v) ? Math.min(Math.max(v, 0), 1) : 0);
const scale = (c: RGB, k: number): RGB => ({ r: c.r * k, g: c.g * k, b: c.b * k });

export function hueToRGB(h: number): RGB {
  const x6 = (h - Math.floor(h)) * 6;
  const x = 1 - Math.abs((x6 % 2) - 1);
  switch (Math.floor(x6) % 6) {
    case 0: return { r: 1, g: x, b: 0 };
    case 1: return { r: x, g: 1, b: 0 };
    case 2: return { r: 0, g: 1, b: x };
    case 3: return { r: 0, g: x, b: 1 };
    case 4: return { r: x, g: 0, b: 1 };
    default: return { r: 1, g: 0, b: x };
  }
}

/**
 * The show layer: what the operator asked for (colours, levels, positions,
 * effects), turned into logical fixture values in the engine every frame.
 */
export class Show {
  readonly fixtures: ShowFixture[] = [];
  master = 1;
  effect: Effect = 'none';
  speed = 0.4;
  blackout = false;
  private phase = 0;

  constructor(readonly engine: DMXEngine) {}

  add(profile: FixtureProfile, address: DMXAddress, meta: { name: string; kind: FixtureKind; x: number; y: number }): ShowFixture {
    const id = this.engine.patch(profile, address);
    if (id !== this.fixtures.length) throw new Error('Show fixtures must be patched through the show');
    const fixture: ShowFixture = {
      id, ...meta, universe: address.universe, channel: address.channel,
      hasDimmer: this.engine.hasAttribute(id, 'dimmer'),
      hasPosition: this.engine.hasAttribute(id, 'pan'),
      color: { r: 1, g: 1, b: 1 }, dimmer: 1, pan: 0.5, tilt: 0.5,
      output: { r: 0, g: 0, b: 0 }, livePan: 0.5, liveTilt: 0.5,
    };
    this.fixtures.push(fixture);
    return fixture;
  }

  /** Applies a change to the listed fixtures, or to all when `ids` is missing. */
  updateFixtures(change: FixtureChange): void {
    const targets = change.ids ?? this.fixtures.map((f) => f.id);
    for (const id of targets) {
      const f = this.fixtures[id];
      if (!f) continue;
      if (change.color) f.color = { r: clamp01(change.color.r), g: clamp01(change.color.g), b: clamp01(change.color.b) };
      if (change.dimmer !== undefined) f.dimmer = clamp01(change.dimmer);
      if (change.pan !== undefined) f.pan = clamp01(change.pan);
      if (change.tilt !== undefined) f.tilt = clamp01(change.tilt);
    }
  }

  updateShow(change: ShowChange): void {
    if (change.master !== undefined) this.master = clamp01(change.master);
    if (change.speed !== undefined) this.speed = clamp01(change.speed);
    if (change.blackout !== undefined) this.blackout = Boolean(change.blackout);
    if (change.effect !== undefined && (EFFECTS as readonly string[]).includes(change.effect)) this.effect = change.effect;
  }

  /** Advances effects by `dt` seconds and writes values into the engine. */
  step(dt: number): void {
    this.phase += dt * (0.05 + this.speed * 1.5);
    const count = Math.max(this.fixtures.length, 1);
    const m = this.blackout ? 0 : this.master;
    const lit = Math.floor(this.phase * count * 2) % count;
    for (const f of this.fixtures) {
      let color = f.color;
      let level = f.dimmer;
      let pan = f.pan;
      let tilt = f.tilt;
      const offset = f.id / count;
      switch (this.effect) {
        case 'rainbow':
          color = hueToRGB(this.phase + offset);
          break;
        case 'pulse':
          level *= 0.5 + 0.5 * Math.sin(2 * Math.PI * (this.phase * 2 + offset));
          break;
        case 'chase':
          level *= f.id === lit ? 1 : 0.08;
          break;
        case 'circle':
          if (f.hasPosition) {
            const a = 2 * Math.PI * (this.phase + offset);
            pan = 0.5 + 0.2 * Math.cos(a);
            tilt = 0.5 + 0.2 * Math.sin(a);
          }
          break;
        case 'none':
          break;
      }
      const finalLevel = level * m;
      const e = this.engine;
      if (f.hasDimmer) {
        e.setValue(f.id, 'dimmer', finalLevel);
        e.setValue(f.id, 'red', color.r);
        e.setValue(f.id, 'green', color.g);
        e.setValue(f.id, 'blue', color.b);
      } else {
        e.setValue(f.id, 'red', color.r * finalLevel);
        e.setValue(f.id, 'green', color.g * finalLevel);
        e.setValue(f.id, 'blue', color.b * finalLevel);
      }
      if (f.hasPosition) {
        e.setValue(f.id, 'pan', pan);
        e.setValue(f.id, 'tilt', tilt);
      }
      f.output = scale(color, finalLevel);
      f.livePan = pan;
      f.liveTilt = tilt;
    }
  }
}
