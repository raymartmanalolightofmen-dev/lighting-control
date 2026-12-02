import assert from 'node:assert/strict';
import { test } from 'node:test';
import { DMXEngine } from '../src/engine/engine.js';
import { Profiles } from '../src/engine/fixtures.js';
import { sacnMulticastAddress } from '../src/engine/sacn.js';
import { OutputScheduler } from '../src/engine/scheduler.js';
import { ArtNetTransport, NullSender, SACNTransport, type DatagramSender } from '../src/engine/transport.js';

class RecordingSender implements DatagramSender {
  sent: { packet: Buffer; address: string; port: number }[] = [];
  send(packet: Buffer, address: string, port: number): void {
    this.sent.push({ packet, address, port });
  }
}

test('sACN transport addressing and sequence numbers', () => {
  const s = new RecordingSender();
  const t = new SACNTransport(s, { cid: new Uint8Array(16).fill(1) });
  const data = new Uint8Array(512);
  t.send(1023, data);
  t.send(1023, data);
  assert.equal(s.sent[0].address, '239.255.4.0');
  assert.equal(s.sent[0].port, 5568);
  assert.equal(s.sent[0].packet[111], 0);
  assert.equal(s.sent[1].packet[111], 1);
});

test('Art-Net transport skips sequence 0 and splits port address', () => {
  const s = new RecordingSender();
  const t = new ArtNetTransport(s, '10.0.0.5');
  const data = new Uint8Array(512);
  for (let i = 0; i < 256; i++) t.send(1000, data);
  assert.equal(s.sent[0].packet[12], 1);
  assert.equal(s.sent[254].packet[12], 255);
  assert.equal(s.sent[255].packet[12], 1);
  assert.equal(s.sent[0].address, '10.0.0.5');
  assert.equal(s.sent[0].packet[14], 1000 & 0xff);
  assert.equal(s.sent[0].packet[15], 1000 >> 8);
});

test('scheduler sends changes and keep-alives for patched universes only', () => {
  const e = new DMXEngine(8);
  const a = e.patch(Profiles.rgb, { universe: 2, channel: 1 });
  e.patch(Profiles.rgb, { universe: 5, channel: 1 });
  const s = new RecordingSender();
  const sched = new OutputScheduler(e, [new SACNTransport(s)], 1.0);
  assert.equal(sched.tick(0), 2);
  assert.equal(sched.tick(0.5), 0);
  e.setValue(a, 'red', 1);
  assert.equal(sched.tick(0.6), 1);
  assert.equal(s.sent.at(-1)!.packet[126], 255);
  assert.equal(s.sent.at(-1)!.address, sacnMulticastAddress(3));
  assert.equal(sched.tick(1.0), 1);
  assert.equal(s.sent.at(-1)!.address, sacnMulticastAddress(6));
});

test('full rig frame goes out over sACN', () => {
  const e = new DMXEngine();
  for (let u = 0; u < 1024; u++) e.patch(Profiles.rgb, { universe: u, channel: 1 });
  const sender = new NullSender();
  const sched = new OutputScheduler(e, [new SACNTransport(sender)]);
  assert.equal(sched.tick(0), 1024);
  assert.equal(sender.datagrams, 1024);
  assert.equal(sender.bytes, 1024 * 638);
});
