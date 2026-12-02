/**
 * A logical fixture property. The engine stores every property as a
 * normalized value from 0 to 1 and only turns it into DMX bytes at the very
 * end of each frame.
 */
export type Attribute =
  | 'dimmer'
  | 'red' | 'green' | 'blue' | 'white' | 'amber' | 'uv'
  | 'cyan' | 'magenta' | 'yellow'
  | 'colorTemperature'
  | 'pan' | 'tilt'
  | 'focus' | 'zoom' | 'iris'
  | 'strobe'
  | `custom:${string}`;

/** One property in a fixture profile, in DMX channel order. */
export interface ProfileChannel {
  attribute: Attribute;
  /** 8-bit uses one channel; 16-bit uses two (coarse, then fine). */
  bits: 8 | 16;
  /** Normalized value (0...1) the property starts at when patched. */
  default?: number;
}

/** DMX layout of one fixture mode. */
export interface FixtureProfile {
  name: string;
  channels: ProfileChannel[];
}

export function footprint(profile: FixtureProfile): number {
  return profile.channels.reduce((sum, c) => sum + (c.bits === 16 ? 2 : 1), 0);
}

export function validateProfile(profile: FixtureProfile): void {
  if (profile.channels.length === 0) {
    throw new Error(`Profile "${profile.name}" needs at least one channel`);
  }
  const seen = new Set<Attribute>();
  for (const c of profile.channels) {
    if (seen.has(c.attribute)) {
      throw new Error(`Profile "${profile.name}" lists ${c.attribute} twice`);
    }
    seen.add(c.attribute);
  }
}

const ch = (attribute: Attribute, bits: 8 | 16 = 8, def = 0): ProfileChannel => ({ attribute, bits, default: def });

/** Built-in generic profiles. A real fixture library comes later. */
export const Profiles = {
  rgb: { name: 'Generic RGB', channels: [ch('red'), ch('green'), ch('blue')] },
  dimmerRGB: {
    name: 'Generic Dimmer RGB',
    channels: [ch('dimmer'), ch('red'), ch('green'), ch('blue')],
  },
  movingHead16: {
    name: 'Generic Moving Head 16-bit',
    channels: [
      ch('pan', 16, 0.5), ch('tilt', 16, 0.5), ch('dimmer', 16),
      ch('red'), ch('green'), ch('blue'), ch('white'), ch('strobe'),
    ],
  },
} satisfies Record<string, FixtureProfile>;
