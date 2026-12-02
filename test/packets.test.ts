import assert from 'node:assert/strict';
import { test } from 'node:test';
import { buildArtDmxPacket } from '../src/engine/artnet.js';
import { buildSACNPacket, sacnMulticastAddress } from '../src/engine/sacn.js';

const universe = (fill: (i: number) => number) => Uint8Array.from({ length: 512 }, (_, i) => fill(i));

test('sACN packet layout', () => {
  const data = universe((i) => i % 256);
  const cid = Uint8Array.from({ length: 16 }, (_, i) => i);
  const p = buildSACNPacket({ cid, sourceName: 'Test', priority: 150, sequence: 42, universe: 1024, data });
  assert.equal(p.length, 638);
  assert.deepEqual([...p.subarray(0, 4)], [0x00, 0x10, 0x00, 0x00]);
  assert.equal(p.subarray(4, 13).toString('latin1'), 'ASC-E1.17');
  assert.deepEqual([...p.subarray(13, 16)], [0, 0, 0]);
  assert.deepEqual([...p.subarray(16, 18)], [0x72, 0x6e]);
  assert.deepEqual([...p.subarray(18, 22)], [0, 0, 0, 4]);
  assert.deepEqual([...p.subarray(22, 38)], [...cid]);
  assert.deepEqual([...p.subarray(38, 40)], [0x72, 0x58]);
  assert.deepEqual([...p.subarray(40, 44)], [0, 0, 0, 2]);
  assert.equal(p.subarray(44, 48).toString(), 'Test');
  assert.equal(p[48], 0);
  assert.equal(p[108], 150);
  assert.equal(p[111], 42);
  assert.deepEqual([...p.subarray(113, 115)], [0x04, 0x00]);
  assert.deepEqual([...p.subarray(115, 117)], [0x72, 0x0b]);
  assert.equal(p[117], 0x02);
  assert.equal(p[118], 0xa1);
  assert.deepEqual([...p.subarray(121, 123)], [0x00, 0x01]);
  assert.deepEqual([...p.subarray(123, 125)], [0x02, 0x01]);
  assert.equal(p[125], 0);
  assert.deepEqual([...p.subarray(126)], [...data]);
});

test('sACN multicast addresses', () => {
  assert.equal(sacnMulticastAddress(1), '239.255.0.1');
  assert.equal(sacnMulticastAddress(1024), '239.255.4.0');
});

test('Art-Net ArtDmx layout', () => {
  const data = universe(() => 7);
  const p = buildArtDmxPacket({ sequence: 9, portAddress: 0x0123, data });
  assert.equal(p.length, 530);
  assert.equal(p.subarray(0, 8).toString('latin1'), 'Art-Net\0');
  assert.deepEqual([...p.subarray(8, 10)], [0x00, 0x50]);
  assert.deepEqual([...p.subarray(10, 12)], [0x00, 0x0e]);
  assert.equal(p[12], 9);
  assert.equal(p[14], 0x23);
  assert.equal(p[15], 0x01);
  assert.deepEqual([...p.subarray(16, 18)], [0x02, 0x00]);
  assert.deepEqual([...p.subarray(18)], [...data]);
});
