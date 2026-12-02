import type { DMXEngine } from './engine.js';
import type { DMXTransport } from './transport.js';

/**
 * Drives one output frame: render, then send the universes that need it.
 * A universe goes out when its bytes change, or when its keep-alive interval
 * has passed (receivers drop sources that go quiet for about 2.5 s).
 * Universes with no fixtures are never sent.
 */
export class OutputScheduler {
  private lastSent: Float64Array;

  constructor(
    readonly engine: DMXEngine,
    public transports: DMXTransport[],
    public keepAliveSeconds = 0.8,
  ) {
    this.lastSent = new Float64Array(engine.universeCount).fill(-Infinity);
  }

  /** Runs one frame at time `now` (seconds). Returns universes sent. */
  tick(now: number): number {
    const due = new Uint8Array(this.engine.universeCount);
    for (const u of this.engine.render()) due[u] = 1;
    let sent = 0;
    for (let u = 0; u < this.engine.universeCount; u++) {
      if (!this.engine.isUniverseInUse(u)) continue;
      if (!due[u] && now - this.lastSent[u] < this.keepAliveSeconds) continue;
      const data = this.engine.universe(u);
      for (const t of this.transports) t.send(u, data);
      this.lastSent[u] = now;
      sent++;
    }
    return sent;
  }
}
