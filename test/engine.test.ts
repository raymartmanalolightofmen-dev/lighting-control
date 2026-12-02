import assert from 'node:assert/strict';
import { test } from 'node:test';
import { DMXEngine, PatchError } from '../src/engine/engine.js';
import { Profiles } from '../src/engine/fixtures.js';

test('defaults to 1,024 universes', () => {
  const e = new DMXEngine();
  assert.equal(e.universeCount, 1024);
  assert.equal(e.output.length, 1024 * 512);
});

test('renders 8-bit values', () => {
  const e = new DMXEngine(2);
  const f = e.patch(Profiles.rgb, { universe: 1, channel: 10 });
  e.setValue(f, 'red', 1);
  e.setValue(f, 'green', 0.5);
  e.setValue(f, 'blue', 0);
  assert.deepEqual(e.render(), [1]);
  assert.deepEqual([...e.universe(1).subarray(9, 12)], [255, 128, 0]);
  assert.ok(e.universe(0).every((b) => b === 0));
});

test('renders 16-bit coarse then fine', () => {
  const e = new DMXEngine(1);
  const head = e.patch(Profiles.movingHead16, { universe: 0, channel: 1 });
  e.setValue(head, 'pan', 1);
  e.render();
  const u = e.universe(0);
  assert.deepEqual([...u.subarray(0, 2)], [0xff, 0xff]);
  assert.deepEqual([...u.subarray(2, 4)], [0x80, 0x00]); // tilt default 0.5
});

test('clamps values', () => {
  const e = new DMXEngine(1);
  const f = e.patch(Profiles.rgb, { universe: 0, channel: 1 });
  e.setValues(f, [2, -1, Number.NaN]);
  e.render();
  assert.deepEqual([...e.universe(0).subarray(0, 3)], [255, 0, 0]);
});

test('reports only changed universes', () => {
  const e = new DMXEngine(4);
  const f = e.patch(Profiles.rgb, { universe: 3, channel: 1 });
  e.setValue(f, 'red', 1);
  assert.deepEqual(e.render(), [3]);
  assert.deepEqual(e.render(), []);
  e.setValue(f, 'blue', 0.2);
  assert.deepEqual(e.render(), [3]);
});

test('last universe and last channel', () => {
  const e = new DMXEngine();
  const f = e.patch(Profiles.rgb, { universe: 1023, channel: 510 });
  e.setValues(f, [1, 1, 1]);
  assert.deepEqual(e.render(), [1023]);
  assert.deepEqual([...e.universe(1023).subarray(509, 512)], [255, 255, 255]);
});

test('rejects bad patches', () => {
  const e = new DMXEngine(2);
  const first = e.patch(Profiles.rgb, { universe: 0, channel: 1 });
  const code = (fn: () => void) => {
    try { fn(); } catch (err) { return (err as PatchError).code; }
    return 'none';
  };
  assert.equal(code(() => e.patch(Profiles.rgb, { universe: 2, channel: 1 })), 'universeOutOfRange');
  assert.equal(code(() => e.patch(Profiles.rgb, { universe: 0, channel: 0 })), 'channelOutOfRange');
  assert.equal(code(() => e.patch(Profiles.rgb, { universe: 0, channel: 511 })), 'doesNotFit');
  assert.equal(code(() => e.patch(Profiles.rgb, { universe: 0, channel: 3 })), 'overlap');
  try { e.patch(Profiles.rgb, { universe: 0, channel: 3 }); } catch (err) { assert.equal((err as PatchError).existing, first); }
  e.patch(Profiles.rgb, { universe: 0, channel: 4 });
  assert.equal(e.fixtureCount, 2);
});

test('renders a full 1,024-universe rig quickly', () => {
  const e = new DMXEngine();
  const ids: number[] = [];
  for (let u = 0; u < 1024; u++) {
    for (let c = 1; c + 2 <= 512; c += 3) ids.push(e.patch(Profiles.rgb, { universe: u, channel: c }));
  }
  assert.equal(ids.length, 1024 * 170);
  ids.forEach((id, i) => {
    const v = (i % 256) / 255;
    e.setValues(id, [v, 1 - v, 0.5]);
  });
  const start = performance.now();
  const changed = e.render();
  const ms = performance.now() - start;
  console.log(`Rendered ${ids.length} fixtures / 1024 universes in ${ms.toFixed(1)} ms`);
  assert.equal(changed.length, 1024);
  assert.ok(ms < 500, `render took ${ms} ms`);
});
