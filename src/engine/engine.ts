import { type Attribute, type FixtureProfile, footprint, validateProfile } from './fixtures.js';

export const CHANNELS_PER_UNIVERSE = 512;
export const DEFAULT_UNIVERSE_COUNT = 1024;

/** Where a fixture starts: universe (0-based) and DMX channel (1...512). */
export interface DMXAddress {
  universe: number;
  channel: number;
}

export type PatchErrorCode = 'universeOutOfRange' | 'channelOutOfRange' | 'doesNotFit' | 'overlap';

export class PatchError extends Error {
  constructor(public readonly code: PatchErrorCode, message: string, public readonly existing?: number) {
    super(message);
    this.name = 'PatchError';
  }
}

interface FixtureRecord {
  profile: FixtureProfile;
  address: DMXAddress;
  firstValue: number;
  attributeIndex: Map<Attribute, number>;
}

/**
 * Holds the logical state of every patched fixture and renders it to DMX.
 *
 * Sized for large rigs: 1,024 universes (524,288 channels) by default.
 * Patching compiles each fixture into flat render operations, so a frame is
 * one tight loop over plain arrays.
 */
export class DMXEngine {
  readonly universeCount: number;
  /** Rendered DMX bytes for all universes, back to back (512 per universe). */
  readonly output: Uint8Array;

  private values: number[] = [];
  private opValue: number[] = [];
  private opOffset: number[] = [];
  private opWide: boolean[] = [];
  private fixtures: FixtureRecord[] = [];
  /** Fixture id + 1 for each occupied channel, 0 when free. */
  private occupancy: Int32Array;
  private universeInUse: Uint8Array;

  constructor(universeCount = DEFAULT_UNIVERSE_COUNT) {
    if (!Number.isInteger(universeCount) || universeCount <= 0) {
      throw new RangeError('universeCount must be a positive integer');
    }
    this.universeCount = universeCount;
    this.output = new Uint8Array(universeCount * CHANNELS_PER_UNIVERSE);
    this.occupancy = new Int32Array(universeCount * CHANNELS_PER_UNIVERSE);
    this.universeInUse = new Uint8Array(universeCount);
  }

  get fixtureCount(): number {
    return this.fixtures.length;
  }

  isUniverseInUse(universe: number): boolean {
    return this.universeInUse[universe] === 1;
  }

  get universesInUse(): number {
    return this.universeInUse.reduce((n, v) => n + v, 0);
  }

  addressOf(fixture: number): DMXAddress {
    return { ...this.record(fixture).address };
  }

  profileOf(fixture: number): FixtureProfile {
    return this.record(fixture).profile;
  }

  /** Patches a fixture and returns its id. Throws PatchError on bad addresses. */
  patch(profile: FixtureProfile, address: DMXAddress): number {
    validateProfile(profile);
    const { universe, channel } = address;
    if (!Number.isInteger(universe) || universe < 0 || universe >= this.universeCount) {
      throw new PatchError('universeOutOfRange', `Universe ${universe + 1} does not exist`);
    }
    if (!Number.isInteger(channel) || channel < 1 || channel > CHANNELS_PER_UNIVERSE) {
      throw new PatchError('channelOutOfRange', `Channel ${channel} is outside 1-512`);
    }
    const size = footprint(profile);
    if (channel + size - 1 > CHANNELS_PER_UNIVERSE) {
      throw new PatchError('doesNotFit', `${profile.name} needs ${size} channels and does not fit at ${universe + 1}.${channel}`);
    }
    const base = universe * CHANNELS_PER_UNIVERSE + (channel - 1);
    for (let o = base; o < base + size; o++) {
      if (this.occupancy[o] !== 0) {
        const existing = this.occupancy[o] - 1;
        throw new PatchError('overlap', `Channels at ${universe + 1}.${channel} are already used by fixture ${existing}`, existing);
      }
    }

    const id = this.fixtures.length;
    const firstValue = this.values.length;
    const attributeIndex = new Map<Attribute, number>();
    let offset = base;
    profile.channels.forEach((c, i) => {
      const valueIndex = firstValue + i;
      attributeIndex.set(c.attribute, valueIndex);
      this.values.push(clamp(c.default ?? 0));
      this.opValue.push(valueIndex);
      this.opOffset.push(offset);
      this.opWide.push(c.bits === 16);
      offset += c.bits === 16 ? 2 : 1;
    });
    this.occupancy.fill(id + 1, base, base + size);
    this.universeInUse[universe] = 1;
    this.fixtures.push({ profile, address: { universe, channel }, firstValue, attributeIndex });
    return id;
  }

  /** Sets one property (0...1). Properties the fixture lacks are ignored. */
  setValue(fixture: number, attribute: Attribute, value: number): void {
    const index = this.record(fixture).attributeIndex.get(attribute);
    if (index !== undefined) this.values[index] = clamp(value);
  }

  /** Sets properties in the profile's channel order. Fast path for effects. */
  setValues(fixture: number, newValues: ArrayLike<number>): void {
    const r = this.record(fixture);
    const n = Math.min(newValues.length, r.profile.channels.length);
    for (let i = 0; i < n; i++) this.values[r.firstValue + i] = clamp(newValues[i]);
  }

  getValue(fixture: number, attribute: Attribute): number | undefined {
    const index = this.record(fixture).attributeIndex.get(attribute);
    return index === undefined ? undefined : this.values[index];
  }

  hasAttribute(fixture: number, attribute: Attribute): boolean {
    return this.record(fixture).attributeIndex.has(attribute);
  }

  /**
   * Turns logical values into DMX bytes. Returns the universes whose bytes
   * changed since the last render, in ascending order.
   */
  render(): number[] {
    const out = this.output;
    const vals = this.values;
    const vi = this.opValue;
    const off = this.opOffset;
    const wide = this.opWide;
    const changed = new Uint8Array(this.universeCount);
    for (let k = 0; k < vi.length; k++) {
      const v = vals[vi[k]];
      const o = off[k];
      if (wide[k]) {
        const x = Math.round(v * 65535);
        const hi = x >> 8;
        const lo = x & 0xff;
        if (out[o] !== hi || out[o + 1] !== lo) {
          out[o] = hi;
          out[o + 1] = lo;
          changed[(o / CHANNELS_PER_UNIVERSE) | 0] = 1;
        }
      } else {
        const b = Math.round(v * 255);
        if (out[o] !== b) {
          out[o] = b;
          changed[(o / CHANNELS_PER_UNIVERSE) | 0] = 1;
        }
      }
    }
    const result: number[] = [];
    for (let u = 0; u < changed.length; u++) if (changed[u]) result.push(u);
    return result;
  }

  /** View (no copy) of one universe's 512 rendered bytes. */
  universe(universe: number): Uint8Array {
    if (!Number.isInteger(universe) || universe < 0 || universe >= this.universeCount) {
      throw new RangeError('universe out of range');
    }
    const start = universe * CHANNELS_PER_UNIVERSE;
    return this.output.subarray(start, start + CHANNELS_PER_UNIVERSE);
  }

  private record(fixture: number): FixtureRecord {
    const r = this.fixtures[fixture];
    if (!r) throw new RangeError(`No fixture with id ${fixture}`);
    return r;
  }
}

function clamp(v: number): number {
  return Number.isNaN(v) ? 0 : Math.min(Math.max(v, 0), 1);
}
