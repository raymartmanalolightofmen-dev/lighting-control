/** ANSI E1.31 (sACN) data packets carrying a full 512-slot universe. */
export const SACN_PORT = 5568;
export const SACN_PACKET_SIZE = 638;
export const SACN_DEFAULT_PRIORITY = 100;
export const SACN_MAX_UNIVERSE = 63999;

const ACN_IDENTIFIER = [0x41, 0x53, 0x43, 0x2d, 0x45, 0x31, 0x2e, 0x31, 0x37, 0x00, 0x00, 0x00];

/** Multicast group for a universe: 239.255.<high byte>.<low byte>. */
export function sacnMulticastAddress(universe: number): string {
  return `239.255.${(universe >> 8) & 0xff}.${universe & 0xff}`;
}

export interface SACNPacketOptions {
  cid: Uint8Array;
  sourceName: string;
  priority?: number;
  sequence: number;
  universe: number;
  data: Uint8Array;
}

export function buildSACNPacket(o: SACNPacketOptions): Buffer {
  if (o.cid.length !== 16) throw new Error('CID must be 16 bytes');
  if (!Number.isInteger(o.universe) || o.universe < 1 || o.universe > SACN_MAX_UNIVERSE) {
    throw new RangeError('sACN universe must be 1-63999');
  }
  const p = Buffer.alloc(SACN_PACKET_SIZE);
  // Root layer
  p.writeUInt16BE(0x0010, 0);                              // preamble size
  p.writeUInt16BE(0x0000, 2);                              // postamble size
  p.set(ACN_IDENTIFIER, 4);
  p.writeUInt16BE(0x7000 | (SACN_PACKET_SIZE - 16), 16);   // flags & length
  p.writeUInt32BE(0x00000004, 18);                         // VECTOR_ROOT_E131_DATA
  p.set(o.cid, 22);
  // Framing layer
  p.writeUInt16BE(0x7000 | (SACN_PACKET_SIZE - 38), 38);
  p.writeUInt32BE(0x00000002, 40);                         // VECTOR_E131_DATA_PACKET
  const name = Buffer.from(o.sourceName, 'utf8').subarray(0, 63);
  p.set(name, 44);                                         // rest stays 0 (null-terminated)
  p[108] = o.priority ?? SACN_DEFAULT_PRIORITY;
  p.writeUInt16BE(0, 109);                                 // synchronization address
  p[111] = o.sequence & 0xff;
  p[112] = 0;                                              // options
  p.writeUInt16BE(o.universe, 113);
  // DMP layer
  p.writeUInt16BE(0x7000 | (SACN_PACKET_SIZE - 115), 115);
  p[117] = 0x02;                                           // VECTOR_DMP_SET_PROPERTY
  p[118] = 0xa1;                                           // address & data type
  p.writeUInt16BE(0x0000, 119);                            // first property address
  p.writeUInt16BE(0x0001, 121);                            // address increment
  p.writeUInt16BE(513, 123);                               // start code + 512 slots
  p[125] = 0x00;                                           // DMX start code
  p.set(o.data.subarray(0, 512), 126);
  return p;
}
