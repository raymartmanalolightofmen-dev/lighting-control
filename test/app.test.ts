import assert from 'node:assert/strict';
import { test } from 'node:test';
import { WebSocket } from 'ws';
import { ControlApp, DEFAULT_OPTIONS } from '../src/app.js';
import { Show } from '../src/show/show.js';
import { DMXEngine } from '../src/engine/engine.js';
import { Profiles } from '../src/engine/fixtures.js';

test('show writes colour, dimmer and master into the engine', () => {
  const e = new DMXEngine(1);
  const show = new Show(e);
  const par = show.add(Profiles.dimmerRGB, { universe: 0, channel: 1 }, { name: 'P', kind: 'par', x: 0, y: 0 });
  const px = show.add(Profiles.rgb, { universe: 0, channel: 10 }, { name: 'X', kind: 'pixel', x: 0, y: 0 });
  show.updateFixtures({ color: { r: 1, g: 0, b: 0 }, dimmer: 0.5 });
  show.updateShow({ master: 0.5 });
  show.step(0.02);
  e.render();
  const u = e.universe(0);
  assert.deepEqual([...u.subarray(0, 4)], [64, 255, 0, 0]);     // dimmer 0.25, colour full
  assert.deepEqual([...u.subarray(9, 12)], [64, 0, 0]);         // pixel scaled
  assert.equal(par.output.r, 0.25);
  show.updateShow({ blackout: true });
  show.step(0.02);
  e.render();
  assert.equal(u[0], 0);
  assert.equal(u[9], 0);
  assert.equal(px.output.r, 0);
});

test('circle effect moves heads', () => {
  const e = new DMXEngine(1);
  const show = new Show(e);
  const head = show.add(Profiles.movingHead16, { universe: 0, channel: 1 }, { name: 'H', kind: 'moving-head', x: 0, y: 0 });
  show.updateShow({ effect: 'circle' });
  show.step(0.1);
  assert.notEqual(head.livePan, 0.5);
  assert.equal(head.pan, 0.5); // operator's base position is untouched
});

test('serves the web app and syncs commands over WebSocket', async () => {
  const app = new ControlApp({ ...DEFAULT_OPTIONS, port: 0, host: '127.0.0.1', dryRun: true });
  const port = await app.start();
  try {
    const page = await fetch(`http://127.0.0.1:${port}/`);
    assert.equal(page.status, 200);
    assert.match(await page.text(), /Lighting Control/);
    assert.equal((await fetch(`http://127.0.0.1:${port}/app.js`)).status, 200);
    assert.equal((await fetch(`http://127.0.0.1:${port}/..%2Fpackage.json`)).status, 403);

    const state = await (await fetch(`http://127.0.0.1:${port}/api/state`)).json();
    assert.equal(state.fixtures.length, 42);
    assert.equal(state.stats.universeCount, 1024);

    const ws = new WebSocket(`ws://127.0.0.1:${port}/ws`);
    await new Promise((resolve) => ws.once('message', resolve));
    ws.send(JSON.stringify({ type: 'show', effect: 'rainbow', master: 0.3 }));
    ws.send(JSON.stringify({ type: 'fixtures', ids: [0], color: { r: 0, g: 1, b: 0 } }));
    ws.send('not json');
    await new Promise((r) => setTimeout(r, 100));
    assert.equal(app.show.effect, 'rainbow');
    assert.equal(app.show.master, 0.3);
    assert.deepEqual(app.show.fixtures[0].color, { r: 0, g: 1, b: 0 });
    ws.close();
  } finally {
    await app.stop();
  }
});
