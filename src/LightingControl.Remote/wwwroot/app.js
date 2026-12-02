// Lighting Control web app: stage preview and live controls.
// Talks to the engine service over a WebSocket at /ws.

const $ = (id) => document.getElementById(id);
const canvas = $('stage');
const ctx = canvas.getContext('2d');

let state = null;
let byId = new Map();
const fixture = (id) => byId.get(id);
let socket = null;
let selected = new Set();
const pending = new Map(); // coalesces rapid slider changes into one message per frame

// ---------- connection ----------
function connect(delay = 0) {
  setTimeout(() => {
    const proto = location.protocol === 'https:' ? 'wss' : 'ws';
    socket = new WebSocket(`${proto}://${location.host}/ws`);
    socket.onopen = () => setConn('ok', 'Live');
    socket.onmessage = (e) => {
      const msg = JSON.parse(e.data);
      if (msg.type === 'state') {
        state = msg;
        byId = new Map(state.fixtures.map((f) => [f.id, f]));
        // Drop selections of fixtures that were deleted in the app.
        for (const id of [...selected]) if (!byId.has(id)) selected.delete(id);
        syncControls();
      }
    };
    socket.onclose = () => {
      setConn('down', 'Reconnecting…');
      connect(Math.min((delay || 500) * 2, 5000));
    };
  }, delay);
}

function setConn(cls, text) {
  $('conn').className = `pill ${cls}`;
  $('conn').querySelector('span').textContent = text;
}

function send(key, message) {
  pending.set(key, message);
}

function flush() {
  if (socket?.readyState === WebSocket.OPEN) {
    for (const m of pending.values()) socket.send(JSON.stringify(m));
  }
  pending.clear();
}

// ---------- selection ----------
function selectedIds() {
  return [...selected];
}

function setSelection(ids) {
  selected = new Set(ids);
  updateSelectionUI();
}

function updateSelectionUI() {
  $('sel-count').textContent = `${selected.size} selected`;
  const hasHeads = state && [...selected].some((id) => fixture(id)?.hasPosition);
  $('position-card').hidden = !hasHeads;
  syncSelectedControls();
}

$('select-groups').addEventListener('click', (e) => {
  const kind = e.target.dataset?.select;
  if (!kind || !state) return;
  if (kind === 'none') setSelection([]);
  else if (kind === 'all') setSelection(state.fixtures.map((f) => f.id));
  else setSelection(state.fixtures.filter((f) => f.kind === kind).map((f) => f.id));
});

// ---------- fixture controls ----------
const SWATCHES = ['#ffffff', '#ff2a2a', '#ff8c1a', '#ffe11a', '#2aff5a', '#1ae0ff', '#2a5bff', '#b42aff',
  '#ff2ad4', '#ffd8a8', '#a8d8ff', '#ff6f6f', '#8cff6f', '#6f8cff', '#ffb36f', '#000000'];

for (const hex of SWATCHES) {
  const b = document.createElement('button');
  b.style.background = hex;
  b.title = hex;
  b.addEventListener('click', () => applyColor(hex));
  $('swatches').appendChild(b);
}

function hexToRGB(hex) {
  const n = parseInt(hex.slice(1), 16);
  return { r: ((n >> 16) & 255) / 255, g: ((n >> 8) & 255) / 255, b: (n & 255) / 255 };
}

function rgbToHex({ r, g, b }) {
  const h = (v) => Math.round(v * 255).toString(16).padStart(2, '0');
  return `#${h(r)}${h(g)}${h(b)}`;
}

function requireSelection() {
  if (selected.size === 0 && state) setSelection(state.fixtures.map((f) => f.id));
  return selectedIds();
}

function applyColor(hex) {
  const ids = requireSelection();
  $('color-input').value = hex;
  send('color', { type: 'fixtures', ids, color: hexToRGB(hex) });
}

$('color-input').addEventListener('input', (e) => applyColor(e.target.value));

$('dimmer').addEventListener('input', (e) => {
  const ids = requireSelection();
  $('dimmer-out').textContent = pct(e.target.value);
  send('dimmer', { type: 'fixtures', ids, dimmer: Number(e.target.value) });
});

// Pan/tilt pad
const xy = $('xy');
let xyDragging = false;
function xyFromEvent(e) {
  const r = xy.getBoundingClientRect();
  const pan = Math.min(Math.max((e.clientX - r.left) / r.width, 0), 1);
  const tilt = Math.min(Math.max((e.clientY - r.top) / r.height, 0), 1);
  setXYDot(pan, tilt);
  const ids = selectedIds().filter((id) => fixture(id)?.hasPosition);
  send('position', { type: 'fixtures', ids, pan, tilt });
}
xy.addEventListener('pointerdown', (e) => { xyDragging = true; xy.setPointerCapture(e.pointerId); xyFromEvent(e); });
xy.addEventListener('pointermove', (e) => { if (xyDragging) xyFromEvent(e); });
xy.addEventListener('pointerup', () => { xyDragging = false; });
$('center').addEventListener('click', () => {
  setXYDot(0.5, 0.5);
  const ids = selectedIds().filter((id) => fixture(id)?.hasPosition);
  send('position', { type: 'fixtures', ids, pan: 0.5, tilt: 0.5 });
});
function setXYDot(pan, tilt) {
  $('xy-dot').style.left = `${pan * 100}%`;
  $('xy-dot').style.top = `${tilt * 100}%`;
}

// ---------- show controls ----------
$('effects').addEventListener('click', (e) => {
  const effect = e.target.dataset?.effect;
  if (effect) send('effect', { type: 'show', effect });
});
$('speed').addEventListener('input', (e) => {
  $('speed-out').textContent = pct(e.target.value);
  send('speed', { type: 'show', speed: Number(e.target.value) });
});
$('master').addEventListener('input', (e) => {
  $('master-out').textContent = pct(e.target.value);
  send('master', { type: 'show', master: Number(e.target.value) });
});
$('blackout').addEventListener('click', () => {
  send('blackout', { type: 'show', blackout: !state?.show.blackout });
});

const pct = (v) => `${Math.round(Number(v) * 100)}%`;

// ---------- control panel (buttons and faders built in the Windows app) ----------
$('tap').addEventListener('click', () => socket?.send(JSON.stringify({ type: 'tap' })));
$('release').addEventListener('click', () => socket?.send(JSON.stringify({ type: 'release' })));

let panelKey = '';
function renderPanel() {
  const panel = state.panel || [];
  const key = panel.map((c) => `${c.id}:${c.name}:${c.kind}`).join('|');
  if (key !== panelKey) {
    panelKey = key;
    const buttons = $('cue-buttons');
    const faders = $('cue-faders');
    buttons.replaceChildren();
    faders.replaceChildren();
    for (const c of panel) {
      if (c.kind === 'button') {
        const b = document.createElement('button');
        b.textContent = c.name;
        b.dataset.id = c.id;
        b.addEventListener('click', () => socket?.send(JSON.stringify({ type: 'control', id: c.id })));
        buttons.appendChild(b);
      } else {
        const label = document.createElement('label');
        label.className = 'slider';
        label.innerHTML = '<span><span class="name"></span> <output></output></span><input type="range" min="0" max="1" step="0.001">';
        label.querySelector('.name').textContent = c.name;
        const input = label.querySelector('input');
        input.id = `fader-${c.id}`;
        label.querySelector('output').id = `fader-${c.id}-out`;
        input.addEventListener('input', () => {
          label.querySelector('output').textContent = pct(input.value);
          send(input.id, { type: 'control', id: c.id, value: Number(input.value) });
        });
        faders.appendChild(label);
      }
    }
  }
  for (const c of panel) {
    if (c.kind === 'button') {
      const b = $('cue-buttons').querySelector(`[data-id="${c.id}"]`);
      b?.classList.toggle('active', c.active);
    } else {
      setSlider(`fader-${c.id}`, c.value);
    }
  }
  $('panel-empty').hidden = panel.length > 0;
  $('bpm').textContent = Math.round(state.show.bpm);
  $('beat').classList.toggle('on', state.show.beatPhase < 0.2);
}

// Keep controls in step with the engine (another phone may have changed them),
// but never fight a control the user is touching right now.
let activeInput = null;
document.addEventListener('pointerdown', (e) => { if (e.target instanceof HTMLInputElement) activeInput = e.target; });
document.addEventListener('pointerup', () => { activeInput = null; });

function setSlider(id, value) {
  const el = $(id);
  if (!el || el === activeInput || pending.has(id)) return;
  el.value = value;
  $(`${id}-out`).textContent = pct(value);
}

function syncControls() {
  const { show, stats } = state;
  setSlider('master', show.master);
  setSlider('speed', show.speed);
  for (const b of $('effects').children) b.classList.toggle('active', b.dataset.effect === show.effect);
  $('blackout').classList.toggle('active', show.blackout);
  $('blackout').textContent = show.blackout ? 'Blackout on: tap to restore' : 'Blackout';
  $('stat-fps').textContent = `${Math.round(stats.fps)} fps`;
  $('stat-load').textContent = `${stats.frameMs.toFixed(1)} ms/frame`;
  $('stat-universes').textContent = `${stats.universesInUse} / ${stats.universeCount} universes`;
  $('stat-output').textContent = stats.output;
  $('stat-output').title = `${stats.output}: ${stats.fixtures} fixtures, ${stats.packetsPerSecond} packets/s, ${stats.clients} connected`;
  syncSelectedControls();
  renderPanel();
}

function syncSelectedControls() {
  if (!state) return;
  const first = fixture(selectedIds()[0]);
  if (!first) return;
  setSlider('dimmer', first.dimmer);
  if (activeInput !== $('color-input')) $('color-input').value = rgbToHex(first.color);
  if (first.hasPosition && !xyDragging && !pending.has('position')) setXYDot(first.pan, first.tilt);
}

// ---------- stage preview ----------
function resize() {
  const dpr = window.devicePixelRatio || 1;
  const r = canvas.getBoundingClientRect();
  canvas.width = Math.round(r.width * dpr);
  canvas.height = Math.round(r.height * dpr);
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
}
new ResizeObserver(resize).observe(canvas);

const css = (c, a = 1) => `rgba(${Math.round(c.r * 255)},${Math.round(c.g * 255)},${Math.round(c.b * 255)},${a})`;
const brightness = (c) => Math.max(c.r, c.g, c.b);

function fixtureSize(f) {
  const k = Math.min(1, Math.max(0.55, canvas.clientWidth / 900));
  return (f.kind === 'pixel' ? 7 : f.kind === 'moving-head' ? 13 : 15) * k;
}

function draw() {
  flush();
  const w = canvas.clientWidth;
  const h = canvas.clientHeight;
  ctx.clearRect(0, 0, w, h);

  // Backdrop: floor and trusses
  const floor = ctx.createLinearGradient(0, 0, 0, h);
  floor.addColorStop(0, '#0d1017');
  floor.addColorStop(1, '#090b10');
  ctx.fillStyle = floor;
  ctx.fillRect(0, 0, w, h);
  ctx.strokeStyle = '#1f2533';
  ctx.lineWidth = 3;
  for (const y of [0.2, 0.52, 0.78]) {
    ctx.beginPath();
    ctx.moveTo(w * 0.05, h * y);
    ctx.lineTo(w * 0.95, h * y);
    ctx.stroke();
  }

  if (!state) return requestAnimationFrame(draw);

  // Beams from moving heads
  ctx.globalCompositeOperation = 'lighter';
  for (const f of state.fixtures) {
    if (!f.hasPosition || brightness(f.output) < 0.01) continue;
    const x = f.x * w;
    const y = f.y * h;
    const tx = (f.x + (f.livePan - 0.5) * 0.9) * w;
    const ty = (0.95 + (f.liveTilt - 0.5) * 0.2) * h;
    const spread = 26;
    const g = ctx.createLinearGradient(x, y, tx, ty);
    g.addColorStop(0, css(f.output, 0.55));
    g.addColorStop(1, css(f.output, 0.02));
    ctx.fillStyle = g;
    ctx.beginPath();
    ctx.moveTo(x - 4, y);
    ctx.lineTo(tx - spread, ty);
    ctx.lineTo(tx + spread, ty);
    ctx.lineTo(x + 4, y);
    ctx.closePath();
    ctx.fill();
  }

  // Glow
  for (const f of state.fixtures) {
    const b = brightness(f.output);
    if (b < 0.01) continue;
    const x = f.x * w;
    const y = f.y * h;
    const r = fixtureSize(f) * 3.2;
    const g = ctx.createRadialGradient(x, y, 0, x, y, r);
    g.addColorStop(0, css(f.output, 0.5));
    g.addColorStop(1, css(f.output, 0));
    ctx.fillStyle = g;
    ctx.fillRect(x - r, y - r, r * 2, r * 2);
  }
  ctx.globalCompositeOperation = 'source-over';

  // Fixture bodies
  for (const f of state.fixtures) {
    const x = f.x * w;
    const y = f.y * h;
    const s = fixtureSize(f);
    ctx.fillStyle = '#1b2030';
    ctx.strokeStyle = '#39415a';
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    if (f.kind === 'pixel') ctx.roundRect(x - s, y - s, s * 2, s * 2, 3);
    else ctx.arc(x, y, s, 0, Math.PI * 2);
    ctx.fill();
    ctx.stroke();
    ctx.fillStyle = css(f.output, Math.min(1, 0.15 + brightness(f.output)));
    ctx.beginPath();
    if (f.kind === 'pixel') ctx.roundRect(x - s + 2, y - s + 2, s * 2 - 4, s * 2 - 4, 2);
    else ctx.arc(x, y, s - 3, 0, Math.PI * 2);
    ctx.fill();

    if (selected.has(f.id)) {
      ctx.strokeStyle = '#ffffff';
      ctx.lineWidth = 2;
      ctx.setLineDash([4, 3]);
      ctx.beginPath();
      if (f.kind === 'pixel') ctx.rect(x - s - 4, y - s - 4, s * 2 + 8, s * 2 + 8);
      else ctx.arc(x, y, s + 5, 0, Math.PI * 2);
      ctx.stroke();
      ctx.setLineDash([]);
    }
    if (f.kind !== 'pixel' && w > 500) {
      ctx.fillStyle = '#8b93a7';
      ctx.font = '11px -apple-system, sans-serif';
      ctx.textAlign = 'center';
      ctx.fillText(f.name, x, y + s + 15);
    }
  }
  requestAnimationFrame(draw);
}

canvas.addEventListener('click', (e) => {
  if (!state) return;
  const r = canvas.getBoundingClientRect();
  const px = e.clientX - r.left;
  const py = e.clientY - r.top;
  let best = null;
  let bestD = Infinity;
  for (const f of state.fixtures) {
    const d = Math.hypot(f.x * r.width - px, f.y * r.height - py);
    if (d < bestD) { bestD = d; best = f; }
  }
  if (!best || bestD > fixtureSize(best) + 14) {
    setSelection([]);
    return;
  }
  if (selected.has(best.id)) selected.delete(best.id);
  else selected.add(best.id);
  updateSelectionUI();
});

resize();
connect();
requestAnimationFrame(draw);
