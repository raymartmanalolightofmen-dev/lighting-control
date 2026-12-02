import { randomBytes } from 'node:crypto';
import dgram from 'node:dgram';
import { ARTNET_MAX_PORT_ADDRESS, ARTNET_PORT, buildArtDmxPacket } from './artnet.js';
import { SACN_DEFAULT_PRIORITY, SACN_MAX_UNIVERSE, SACN_PORT, buildSACNPacket, sacnMulticastAddress } from './sacn.js';

/** Sends raw UDP datagrams. UdpSender is the real one; tests use fakes. */
export interface DatagramSender {
  send(packet: Buffer, address: string, port: number): void;
}

/** Puts one rendered universe on the wire. */
export interface DMXTransport {
  readonly label: string;
  send(universe: number, data: Uint8Array): void;
}

/** Discards everything. Used for dry runs and benchmarks. */
export class NullSender implements DatagramSender {
  datagrams = 0;
  bytes = 0;
  send(packet: Buffer): void {
    this.datagrams++;
    this.bytes += packet.length;
  }
}

/** IPv4 UDP socket for sACN multicast/unicast and Art-Net output. */
export class UdpSender implements DatagramSender {
  errors = 0;
  lastError?: Error;

  private constructor(private readonly socket: dgram.Socket) {
    socket.on('error', (e) => this.recordError(e));
  }

  static async open(options: { multicastTTL?: number; broadcast?: boolean } = {}): Promise<UdpSender> {
    const socket = dgram.createSocket({ type: 'udp4', reuseAddr: true });
    await new Promise<void>((resolve, reject) => {
      socket.once('error', reject);
      socket.bind(0, () => {
        socket.off('error', reject);
        resolve();
      });
    });
    socket.setMulticastTTL(options.multicastTTL ?? 1);
    if (options.broadcast) socket.setBroadcast(true);
    return new UdpSender(socket);
  }

  send(packet: Buffer, address: string, port: number): void {
    this.socket.send(packet, port, address, (e) => {
      if (e) this.recordError(e);
    });
  }

  close(): void {
    this.socket.close();
  }

  private recordError(e: Error): void {
    this.errors++;
    this.lastError = e;
  }
}

export interface SACNTransportOptions {
  cid?: Uint8Array;
  sourceName?: string;
  priority?: number;
  /** Engine universe 0 goes out as sACN universe `universeOffset` (default 1). */
  universeOffset?: number;
  /** Send to this address instead of each universe's multicast group. */
  unicastTarget?: string;
}

export class SACNTransport implements DMXTransport {
  readonly cid: Uint8Array;
  readonly sourceName: string;
  readonly priority: number;
  readonly universeOffset: number;
  readonly unicastTarget?: string;
  private sequences = new Map<number, number>();

  constructor(private readonly sender: DatagramSender, o: SACNTransportOptions = {}) {
    this.cid = o.cid ?? randomCID();
    this.sourceName = o.sourceName ?? 'Lighting Control';
    this.priority = o.priority ?? SACN_DEFAULT_PRIORITY;
    this.universeOffset = o.universeOffset ?? 1;
    this.unicastTarget = o.unicastTarget;
  }

  get label(): string {
    return this.unicastTarget ? `sACN to ${this.unicastTarget}` : 'sACN multicast';
  }

  send(universe: number, data: Uint8Array): void {
    const wire = universe + this.universeOffset;
    if (wire < 1 || wire > SACN_MAX_UNIVERSE) throw new RangeError(`Universe ${universe} is not addressable over sACN`);
    const sequence = this.sequences.get(universe) ?? 0;
    this.sequences.set(universe, (sequence + 1) & 0xff);
    const packet = buildSACNPacket({
      cid: this.cid, sourceName: this.sourceName, priority: this.priority,
      sequence, universe: wire, data,
    });
    this.sender.send(packet, this.unicastTarget ?? sacnMulticastAddress(wire), SACN_PORT);
  }
}

export class ArtNetTransport implements DMXTransport {
  private sequences = new Map<number, number>();

  /** Engine universe 0 goes out as port address `portAddressOffset`. */
  constructor(private readonly sender: DatagramSender, readonly target: string, readonly portAddressOffset = 0) {}

  get label(): string {
    return `Art-Net to ${this.target}`;
  }

  send(universe: number, data: Uint8Array): void {
    const wire = universe + this.portAddressOffset;
    if (wire < 0 || wire > ARTNET_MAX_PORT_ADDRESS) throw new RangeError(`Universe ${universe} is not addressable over Art-Net`);
    // Sequence 0 means "sequencing disabled", so cycle 1...255.
    const previous = this.sequences.get(universe) ?? 0;
    const sequence = previous === 255 ? 1 : previous + 1;
    this.sequences.set(universe, sequence);
    this.sender.send(buildArtDmxPacket({ sequence, portAddress: wire, data }), this.target, ARTNET_PORT);
  }
}

export function randomCID(): Uint8Array {
  const cid = new Uint8Array(randomBytes(16));
  cid[6] = (cid[6] & 0x0f) | 0x40; // RFC 4122 version 4
  cid[8] = (cid[8] & 0x3f) | 0x80; // RFC 4122 variant
  return cid;
}
