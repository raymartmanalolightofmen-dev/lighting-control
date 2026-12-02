/** Art-Net ArtDmx packets carrying a full 512-channel universe. */
export const ARTNET_PORT = 6454;
export const ARTNET_PACKET_SIZE = 18 + 512;
export const ARTNET_PROTOCOL_VERSION = 14;
/** Port addresses are 15 bits: Net (7) / Sub-Net (4) / Universe (4). */
export const ARTNET_MAX_PORT_ADDRESS = 0x7fff;

export interface ArtDmxOptions {
  sequence: number;
  physical?: number;
  portAddress: number;
  data: Uint8Array;
}

export function buildArtDmxPacket(o: ArtDmxOptions): Buffer {
  if (!Number.isInteger(o.portAddress) || o.portAddress < 0 || o.portAddress > ARTNET_MAX_PORT_ADDRESS) {
    throw new RangeError('Art-Net port address must be 0-32767');
  }
  const p = Buffer.alloc(ARTNET_PACKET_SIZE);
  p.write('Art-Net\0', 0, 'latin1');
  p.writeUInt16LE(0x5000, 8);                    // OpDmx, little-endian
  p.writeUInt16BE(ARTNET_PROTOCOL_VERSION, 10);
  p[12] = o.sequence & 0xff;
  p[13] = o.physical ?? 0;
  p[14] = o.portAddress & 0xff;                  // SubUni
  p[15] = (o.portAddress >> 8) & 0x7f;           // Net
  p.writeUInt16BE(512, 16);                      // data length
  p.set(o.data.subarray(0, 512), 18);
  return p;
}
