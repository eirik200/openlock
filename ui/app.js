'use strict';

const $ = (s) => document.querySelector(s);
const PRESETS = ['#00E5FF', '#39FF14', '#FFEA00', '#FF2BD6', '#FF3B3B', '#FF8A00', '#8A5CFF', '#FFFFFF'];
const PRESET_NAMES = {
  '#00E5FF': 'Cyan',
  '#39FF14': 'Green',
  '#FFEA00': 'Yellow',
  '#FF2BD6': 'Pink',
  '#FF3B3B': 'Red',
  '#FF8A00': 'Orange',
  '#8A5CFF': 'Purple',
  '#FFFFFF': 'White',
};
const GROUPS = ['Colors', 'Visuals', 'Sounds'];

let catalog = [];
let sounds = {};
let waveCache = {};
let status = {};
let config = {};
let busyNow = false;
let update = null;    // a newer OpenLock: { version, page, ready }, until the player says Later
let applying = false; // Apply is between its click and the end of its flow (plan, review dialog, run)
let activeAudio = null;
let playRaf = null;
// Volume of the sound previews (the slider in the Sounds header), 0..1. Kept in localStorage like the theme.
// The slider is squared into the gain, so its lower half stays usable.
const VOLUME_KEY = 'openlock.volume';
let previewVolume = (() => {
  try { const v = parseFloat(localStorage.getItem(VOLUME_KEY)); return v >= 0 && v <= 1 ? v : 0.4; } catch { return 0.4; }
})();
const previewGain = () => previewVolume * previewVolume;
// How loud each choice is written into the mod; same numbers as Synth.Level in the app, so previews match the game's balance.
const LEVELS = { quiet: 0.25, normal: 0.5, loud: 1 };

// ------------------------------------------------------------------ bridge to the C# host

const waiting = new Map();
let nextId = 1;

// Photino gives every platform the same two functions: window.external.sendMessage(string)
// and window.external.receiveMessage(callback). Messages are JSON strings.
function call(cmd, extra = {}) {
  return new Promise((resolve, reject) => {
    const id = nextId++;
    waiting.set(id, { resolve, reject });
    window.external.sendMessage(JSON.stringify({ id, cmd, ...extra }));
  });
}

window.external.receiveMessage((raw) => {
  const m = JSON.parse(raw);
  if (m.event === 'progress') { $('#busyText').textContent = m.text; return; }
  const w = waiting.get(m.id);
  if (!w) return;
  waiting.delete(m.id);
  m.ok ? w.resolve(m.result) : w.reject(new Error(m.error));
});

// ------------------------------------------------------------------ helpers

function el(tag, props = {}, ...children) {
  const n = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (k === 'class') n.className = v;
    else if (k.startsWith('on')) n.addEventListener(k.slice(2), v);
    else if (k in n) n[k] = v;
    else n.setAttribute(k, v);
  }
  for (const c of children.flat()) if (c != null) n.append(c);
  return n;
}

function svgEl(tag, attrs = {}, ...children) {
  const n = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [k, v] of Object.entries(attrs)) n.setAttribute(k, String(v));
  for (const c of children.flat()) if (c != null) n.append(c);
  return n;
}

function toast(text, kind = '') {
  const t = $('#toast');
  t.textContent = text;
  t.className = 'toast ' + kind;
  t.hidden = false;
  clearTimeout(toast.timer);
  toast.timer = setTimeout(() => (t.hidden = true), kind === 'error' ? 9000 : 4500);
}

function busy(on, text = 'Working') {
  busyNow = on;
  $('#busy').hidden = !on;
  $('#busyText').textContent = text;
}

function decodeWavPeaks(b64, buckets = 96) {
  if (!b64) return { peaks: new Float32Array(buckets), ms: 0 };
  try {
    const bin = atob(b64);
    const bytes = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
    const view = new DataView(bytes.buffer);
    let sampleRate = 44100;
    let channels = 1;
    let bits = 16;
    let dataStart = 44;
    let dataLen = Math.max(0, bytes.length - 44);
    // Parse RIFF chunks defensively (do not assume a fixed 44-byte header)
    if (bytes.length > 12 && view.getUint32(0, false) === 0x52494646) {
      let off = 12;
      while (off + 8 <= bytes.length) {
        const id = view.getUint32(off, false);
        const size = view.getUint32(off + 4, true);
        if (id === 0x666d7420 && off + 24 <= bytes.length) {
          channels = view.getUint16(off + 10, true) || 1;
          sampleRate = view.getUint32(off + 12, true) || 44100;
          bits = view.getUint16(off + 22, true) || 16;
        } else if (id === 0x64617461) {
          dataStart = off + 8;
          dataLen = Math.min(size, bytes.length - dataStart);
          break;
        }
        off += 8 + size + (size % 2);
      }
    }
    const bytesPerSample = Math.max(1, bits >> 3);
    const frameSize = bytesPerSample * channels;
    const totalFrames = Math.floor(dataLen / frameSize);
    const peaks = new Float32Array(buckets);
    let maxAbs = 0.001;
    if (totalFrames > 0) {
      for (let b = 0; b < buckets; b++) {
        const f0 = Math.floor((b * totalFrames) / buckets);
        const f1 = Math.max(f0 + 1, Math.floor(((b + 1) * totalFrames) / buckets));
        let p = 0;
        const step = Math.max(1, Math.floor((f1 - f0) / 16));
        for (let f = f0; f < f1 && f < totalFrames; f += step) {
          const pos = dataStart + f * frameSize;
          if (pos + 2 <= bytes.length && bits === 16) {
            const v = Math.abs(view.getInt16(pos, true)) / 32768;
            if (v > p) p = v;
          } else if (pos < bytes.length) {
            const v = Math.abs(view.getUint8(pos) - 128) / 128;
            if (v > p) p = v;
          }
        }
        peaks[b] = p;
        if (p > maxAbs) maxAbs = p;
      }
      const gain = maxAbs < 0.85 ? 0.88 / maxAbs : 1;
      for (let b = 0; b < buckets; b++) peaks[b] = Math.min(1, peaks[b] * gain);
    }
    const ms = sampleRate > 0 ? Math.round((totalFrames / sampleRate) * 1000) : 0;
    return { peaks, ms };
  } catch {
    return { peaks: new Float32Array(buckets), ms: 0 };
  }
}

function getWave(soundId) {
  if (!waveCache[soundId]) {
    const s = sounds[soundId];
    const decoded = decodeWavPeaks(s?.wav, 96);
    if (!decoded.ms && s?.seconds) decoded.ms = Math.round(s.seconds * 1000);
    waveCache[soundId] = decoded;
  }
  return waveCache[soundId];
}

function drawWaveform(canvas, soundId, st, progress = -1) {
  const rect = canvas.getBoundingClientRect();
  const w = Math.max(120, Math.round(rect.width || 280));
  const h = Math.max(26, Math.round(rect.height || 38));
  const dpr = Math.min(window.devicePixelRatio || 1, 2);
  if (canvas.width !== w * dpr || canvas.height !== h * dpr) {
    canvas.width = w * dpr;
    canvas.height = h * dpr;
  }
  const ctx = canvas.getContext('2d');
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);

  const mid = h / 2;
  ctx.strokeStyle = 'rgba(242, 238, 228, 0.08)';
  ctx.lineWidth = 1;
  ctx.beginPath();
  ctx.moveTo(0, mid);
  ctx.lineTo(w, mid);
  ctx.stroke();

  const { peaks } = getWave(soundId);
  const count = peaks.length;
  const barW = w / count;

  let color = '#66655E'; // dimmed when switched off
  if (st === 'installed') color = '#49B582';
  else if (st === 'install' || st === 'update' || st === 'remove') color = '#EC5A3A';
  else if (st === 'outdated') color = '#E05252';

  ctx.fillStyle = color;
  for (let i = 0; i < count; i++) {
    const x = i * barW + 0.5;
    const amp = Math.max(1.5, peaks[i] * (h * 0.42));
    const bw = Math.max(1.2, barW - 1.2);
    ctx.fillRect(x, mid - amp, bw, amp * 2);
  }

  if (progress >= 0 && progress <= 1) {
    const px = Math.round(progress * w) + 0.5;
    ctx.strokeStyle = '#FAF8F2';
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    ctx.moveTo(px, 2);
    ctx.lineTo(px, h - 2);
    ctx.stroke();
  }
}

// Sound previews. The sounds are 0.1 to 0.8 s short and a sound card that has been quiet for a few seconds goes to sleep,
// so a cold start can swallow one whole. That is why every sound is decoded up front, the audio output stays open while the
// Sounds section is on screen, and a sound that has to wake the output first waits WAKE seconds for it.
const WAKE = 0.3;
let audioOut = null; // { ctx, buffers: id -> promise of the decoded sound, awakeAt, rest }

async function wakeAudio() {
  if (!audioOut) {
    const ctx = new AudioContext();
    const buffers = {};
    for (const s of Object.values(sounds))
      buffers[s.id] = ctx.decodeAudioData(Uint8Array.from(atob(s.wav), (c) => c.charCodeAt(0)).buffer);
    audioOut = { ctx, buffers, awakeAt: null, rest: null };
  }
  clearTimeout(audioOut.rest);
  if (audioOut.awakeAt !== null) return;
  await audioOut.ctx.resume();
  audioOut.awakeAt ??= audioOut.ctx.currentTime;
}

/** Lets the output sleep once the Sounds section has been out of sight for a while. */
function restAudio() {
  if (!audioOut) return;
  clearTimeout(audioOut.rest);
  audioOut.rest = setTimeout(() => {
    audioOut.awakeAt = null;
    audioOut.ctx.suspend();
  }, 10000);
}

let soundsInView = false;
const soundsWatch = new IntersectionObserver((entries) => {
  soundsInView = entries[entries.length - 1].isIntersecting;
  if (soundsInView && !document.hidden) wakeAudio().catch(() => {});
  else restAudio();
});
document.addEventListener('visibilitychange', () => {
  if (soundsInView && !document.hidden) wakeAudio().catch(() => {});
  else restAudio();
});

function stopPlayback() {
  if (playRaf) cancelAnimationFrame(playRaf);
  playRaf = null;
  if (activeAudio) {
    activeAudio.source?.stop();
    const { canvas, soundId, modId } = activeAudio;
    activeAudio = null;
    if (canvas) drawWaveform(canvas, soundId, stateOfById(modId), -1);
  }
}

function stateOfById(id) {
  const def = catalog.find((d) => d.id === id);
  return def ? stateOf(def) : 'off';
}

async function play(id, canvas = null, modId = null, volume = 'normal') {
  stopPlayback();
  if (!sounds[id]) return;
  const mine = activeAudio = { level: LEVELS[volume] ?? LEVELS.normal, canvas, soundId: id, modId, gain: null, source: null };
  let buffer;
  try {
    await wakeAudio();
    buffer = await audioOut.buffers[id];
  } catch {
    toast('OpenLock can\u2019t open your sound output.', 'error');
    return;
  }
  if (activeAudio !== mine) return; // another Play or a stop came first
  const { ctx, awakeAt } = audioOut;
  mine.gain = new GainNode(ctx, { gain: previewGain() * mine.level });
  mine.gain.connect(ctx.destination);
  mine.source = new AudioBufferSourceNode(ctx, { buffer });
  mine.source.connect(mine.gain);
  const start = Math.max(ctx.currentTime, awakeAt + WAKE);
  mine.source.start(start);
  const tick = () => {
    if (activeAudio !== mine) return;
    // The audio clock, not the time since the click: a slow start moves the line, it never cuts the sound off.
    const p = (ctx.currentTime - start) / buffer.duration;
    if (p >= 1) { stopPlayback(); return; }
    if (canvas) drawWaveform(canvas, id, stateOfById(modId), Math.max(0, p));
    playRaf = requestAnimationFrame(tick);
  };
  tick();
}

function defaults(def) {
  return Object.fromEntries(def.options.map((o) => [o.key, o.default]));
}

/** What the switches show: exactly what is installed, keeping earlier picks for mods that are off. */
function configFromStatus(previous = {}) {
  const c = {};
  for (const def of catalog) {
    const inst = status.installed?.[def.id];
    c[def.id] = {
      on: !!inst,
      options: { ...defaults(def), ...(previous[def.id]?.options || {}), ...(inst?.options || {}) },
    };
  }
  return c;
}

function stateOf(def) {
  const want = config[def.id];
  const inst = status.installed?.[def.id];
  if (!want.on) return inst ? 'remove' : 'off';
  if (!inst) return 'install';
  if (inst.outdated) return 'outdated';
  const same = def.options.every((o) =>
    String(want.options[o.key]).toLowerCase() === String(inst.options[o.key]).toLowerCase());
  return same ? 'installed' : 'update';
}

const STATE_LABELS = {
  installed: ['Installed', 'installed'],
  install: ['Will install', 'pending'],
  update: ['Will update', 'pending'],
  remove: ['Will remove', 'pending'],
  outdated: ['Needs rebuild', 'outdated'],
};

// ------------------------------------------------------------------ original SVG diagrams

// The end of the path is the part people recognise: …/steamapps/common/Deadlock.
function shortPath(p) {
  const parts = String(p).split(/[\\/]+/).filter(Boolean);
  return parts.length > 3 ? '…/' + parts.slice(-3).join('/') : p;
}

function buildDiagram(def) {
  const svg = svgEl('svg', { viewBox: def.id === 'sky' ? '0 0 460 128' : '0 0 280 118', preserveAspectRatio: def.id === 'sky' ? 'xMidYMid slice' : 'xMidYMid meet', 'aria-hidden': 'true' });
  const centerRule = svgEl('line', { x1: 140, y1: 6, x2: 140, y2: 112, stroke: 'rgba(242,238,228,0.18)', 'stroke-width': 1, 'stroke-dasharray': '3 3' });

  if (def.id === 'health_bars') {
    const drawBarPair = (x, allyCol, enemyCol, isAfter) => svgEl('g', { transform: `translate(${x}, 20)` },
      svgEl('text', { x: 0, y: 8, fill: '#B0AEA5', 'font-size': 9.5, 'font-family': 'monospace' }, 'Ally'),
      svgEl('rect', { x: 0, y: 14, width: 108, height: 14, rx: 1.5, fill: '#0E100F', stroke: 'rgba(242,238,228,0.34)', 'stroke-width': 1 }),
      svgEl('rect', { 'data-fill': isAfter ? 'ally' : '', x: 2, y: 16, width: 82, height: 10, rx: 1, fill: allyCol }),
      svgEl('line', { x1: 28, y1: 14, x2: 28, y2: 28, stroke: '#0E100F', 'stroke-width': 1.2 }),
      svgEl('line', { x1: 54, y1: 14, x2: 54, y2: 28, stroke: '#0E100F', 'stroke-width': 1.2 }),
      svgEl('line', { x1: 80, y1: 14, x2: 80, y2: 28, stroke: '#0E100F', 'stroke-width': 1.2 }),

      svgEl('text', { x: 0, y: 50, fill: '#B0AEA5', 'font-size': 9.5, 'font-family': 'monospace' }, 'Enemy'),
      svgEl('rect', { x: 0, y: 56, width: 108, height: 14, rx: 1.5, fill: '#0E100F', stroke: 'rgba(242,238,228,0.34)', 'stroke-width': 1 }),
      svgEl('rect', { 'data-fill': isAfter ? 'enemy' : '', x: 2, y: 58, width: 66, height: 10, rx: 1, fill: enemyCol }),
      svgEl('line', { x1: 28, y1: 56, x2: 28, y2: 70, stroke: '#0E100F', 'stroke-width': 1.2 }),
      svgEl('line', { x1: 54, y1: 56, x2: 54, y2: 70, stroke: '#0E100F', 'stroke-width': 1.2 }),
      svgEl('line', { x1: 80, y1: 56, x2: 80, y2: 70, stroke: '#0E100F', 'stroke-width': 1.2 })
    );
    svg.append(
      drawBarPair(16, '#FFEFD7', '#FD4949', false), // the game's own colors, from unit_status_v2.vcss_c
      centerRule,
      svgEl('g', { class: 'after-group' }, drawBarPair(156, '#3CFF6B', '#FF3B3B', true))
    );
    return { svg, labels: ['Default', 'Custom bars'] };
  }

  if (def.id === 'map_textures') {
    const before = svgEl('g', { transform: 'translate(16, 13)' },
      svgEl('rect', { x: 0, y: 0, width: 108, height: 92, rx: 2, fill: '#35342F', stroke: 'rgba(242,238,228,0.28)' }),
      svgEl('rect', { x: 0, y: 56, width: 108, height: 36, fill: '#4A463E' }),
      svgEl('path', { d: 'M0 64h108M0 74h108M0 84h108M18 56v36M42 56v36M68 56v36M90 56v36', stroke: '#2A2824', 'stroke-width': 1 }),
      svgEl('rect', { x: 10, y: 12, width: 32, height: 44, fill: '#575046', stroke: '#2B2823' }),
      svgEl('path', { d: 'M14 18h24M14 26h24M14 34h24M14 42h24M22 12v44', stroke: '#36322C', 'stroke-width': 1 }),
      svgEl('rect', { x: 52, y: 20, width: 46, height: 36, fill: '#4C4942', stroke: '#2B2823' }),
      svgEl('path', { d: 'M56 26l14 10-8 14M74 24l18 14-10 12M62 24h28', stroke: '#312F29', 'stroke-width': 1.2, fill: 'none' })
    );
    const after = svgEl('g', { transform: 'translate(156, 13)', class: 'after-group' },
      svgEl('rect', { x: 0, y: 0, width: 108, height: 92, rx: 2, fill: '#2B3338', stroke: 'rgba(242,238,228,0.34)' }),
      svgEl('rect', { 'data-fill': 'ground', x: 0, y: 56, width: 108, height: 36, fill: '#7B776A' }),
      svgEl('rect', { 'data-fill': 'wallA', x: 10, y: 12, width: 32, height: 44, fill: '#9A8E7A' }),
      svgEl('rect', { 'data-fill': 'wallB', x: 52, y: 20, width: 46, height: 36, fill: '#6C7D78' }),
      svgEl('rect', { 'data-fill': 'trim', x: 10, y: 52, width: 32, height: 4, fill: '#C5B89E' }),
      svgEl('rect', { 'data-fill': 'trim', x: 52, y: 52, width: 46, height: 4, fill: '#9BB0A8' })
    );
    svg.append(before, centerRule, after);
    return { svg, labels: ['Noisy surface', 'Flat planes'] };
  }

  if (def.id === 'sky') {
    // Full-bleed multi-band aurora + lit city skyline (inspired by inspector/03-pending.png)
    const defs = svgEl('defs', {},
      svgEl('linearGradient', { id: 'sky-bg', x1: '0', y1: '0', x2: '0', y2: '1' },
        svgEl('stop', { offset: '0%', 'stop-color': '#09121B' }),
        svgEl('stop', { offset: '62%', 'stop-color': '#102430' }),
        svgEl('stop', { offset: '100%', 'stop-color': '#0D171E' })
      ),
      svgEl('linearGradient', { id: 'aur-1', x1: '0', y1: '0', x2: '1', y2: '0' },
        svgEl('stop', { offset: '0%', 'stop-color': '#1E7A72', 'stop-opacity': '0.18' }),
        svgEl('stop', { offset: '38%', 'stop-color': '#38C29B', 'stop-opacity': '0.62' }),
        svgEl('stop', { offset: '75%', 'stop-color': '#55A8D9', 'stop-opacity': '0.42' }),
        svgEl('stop', { offset: '100%', 'stop-color': '#2B6E8C', 'stop-opacity': '0.15' })
      ),
      svgEl('linearGradient', { id: 'aur-2', x1: '0', y1: '0', x2: '1', y2: '0' },
        svgEl('stop', { offset: '0%', 'stop-color': '#4998D0', 'stop-opacity': '0.12' }),
        svgEl('stop', { offset: '55%', 'stop-color': '#6CE2BA', 'stop-opacity': '0.52' }),
        svgEl('stop', { offset: '100%', 'stop-color': '#3876A8', 'stop-opacity': '0.2' })
      )
    );
    const stars = [
      [24, 18], [58, 12], [96, 26], [134, 14], [176, 22], [218, 16], [262, 28], [308, 12],
      [352, 20], [398, 15], [434, 24], [78, 38], [154, 34], [244, 40], [330, 32], [412, 36],
    ].map(([cx, cy], i) => svgEl('circle', { cx, cy, r: i % 4 === 0 ? 1.5 : 0.9, fill: '#F2EEE4', opacity: i % 2 === 0 ? 0.85 : 0.52 }));

    const aurora = svgEl('g', { 'data-part': 'aurora' },
      svgEl('path', { d: 'M0 78 Q92 38 188 64 T380 42 L460 54 L460 98 Q340 82 228 96 T0 100 Z', fill: 'url(#aur-1)' }),
      svgEl('path', { d: 'M0 64 Q120 18 232 50 T460 28 L460 66 Q336 74 220 56 T0 82 Z', fill: 'url(#aur-2)' })
    );

    const skyline = svgEl('path', {
      d: 'M0 128 L0 94 L28 94 L28 74 L58 74 L58 88 L88 88 L88 64 L124 64 L124 84 L158 84 L158 70 L188 70 L188 92 L222 92 L222 54 L256 54 L256 80 L286 80 L286 68 L316 68 L316 88 L352 88 L352 58 L384 58 L384 82 L416 82 L416 72 L442 72 L442 94 L460 94 L460 128 Z',
      fill: '#0A0E11',
    });

    const windows = [
      [38, 84], [46, 84], [38, 94], [98, 74], [108, 74], [108, 84], [166, 80], [232, 66], [242, 66],
      [232, 78], [242, 78], [236, 90], [296, 78], [362, 68], [372, 68], [362, 80], [426, 82],
    ].map(([x, y], i) => svgEl('rect', { x, y, width: 3.5, height: 5, fill: '#E8B86A', opacity: i % 3 === 0 ? 0.85 : 0.48 }));

    svg.append(defs, svgEl('rect', { x: 0, y: 0, width: 460, height: 128, fill: 'url(#sky-bg)' }), aurora, stars, skyline, windows);
    return { svg, fullBleed: true, labels: ['Aurora night', 'Animated · 150 MB'] };
  }

  if (def.id === 'vindicta_scope') {
    const before = svgEl('g', { transform: 'translate(16, 13)' },
      svgEl('rect', { x: 0, y: 0, width: 108, height: 92, rx: 2, fill: '#2B302E' }),
      svgEl('circle', { cx: 54, cy: 46, r: 30, fill: '#3C4340' }),
      svgEl('path', { d: 'M0 0h108v92H0z M54 16a30 30 0 1 0 0 60a30 30 0 1 0 0-60z', fill: '#0B0C0B', 'fill-rule': 'evenodd' }),
      svgEl('line', { x1: 24, y1: 46, x2: 84, y2: 46, stroke: '#101211', 'stroke-width': 2.5 }),
      svgEl('line', { x1: 54, y1: 16, x2: 54, y2: 76, stroke: '#101211', 'stroke-width': 2.5 }),
      svgEl('circle', { cx: 54, cy: 46, r: 14, fill: 'none', stroke: '#101211', 'stroke-width': 2 })
    );
    const chargeMoved = svgEl('circle', { 'data-part': 'charge-moved', cx: 88, cy: 22, r: 9, fill: 'none', stroke: '#EC5A3A', 'stroke-width': 2, 'stroke-dasharray': '36 20', display: 'none' });
    const chargeCenter = svgEl('circle', { 'data-part': 'charge-center', cx: 54, cy: 46, r: 11, fill: 'none', stroke: '#E8E4DA', 'stroke-width': 1.2, 'stroke-dasharray': '14 8', opacity: 0.7 });
    const soundWave = svgEl('g', { 'data-part': 'sound-wave', display: 'none', transform: 'translate(8, 70)' },
      svgEl('path', { d: 'M2 6h3l4-4v12l-4-4H2z', fill: '#EC5A3A' }),
      svgEl('path', { d: 'M12 4a4 4 0 0 1 0 8M15 2a7 7 0 0 1 0 12', fill: 'none', stroke: '#EC5A3A', 'stroke-width': 1.4 })
    );
    const after = svgEl('g', { transform: 'translate(156, 13)', class: 'after-group' },
      svgEl('rect', { x: 0, y: 0, width: 108, height: 92, rx: 2, fill: '#353C39', stroke: 'rgba(242,238,228,0.38)' }),
      svgEl('line', { x1: 42, y1: 46, x2: 50, y2: 46, stroke: '#FAF8F2', 'stroke-width': 1.3 }),
      svgEl('line', { x1: 58, y1: 46, x2: 66, y2: 46, stroke: '#FAF8F2', 'stroke-width': 1.3 }),
      svgEl('line', { x1: 54, y1: 34, x2: 54, y2: 42, stroke: '#FAF8F2', 'stroke-width': 1.3 }),
      svgEl('line', { x1: 54, y1: 50, x2: 54, y2: 58, stroke: '#FAF8F2', 'stroke-width': 1.3 }),
      svgEl('circle', { cx: 54, cy: 46, r: 1.8, fill: '#EC5A3A' }),
      chargeCenter,
      chargeMoved,
      soundWave
    );
    svg.append(before, centerRule, after);
    return { svg, labels: ['Heavy vignette', 'Open view'] };
  }

  // no_shake
  const before = svgEl('g', { transform: 'translate(16, 13)' },
    svgEl('rect', { x: 10, y: 12, width: 78, height: 58, rx: 2, fill: 'none', stroke: 'rgba(236,90,58,0.4)', 'stroke-width': 1.2, 'stroke-dasharray': '4 3' }),
    svgEl('rect', { x: 20, y: 20, width: 78, height: 58, rx: 2, fill: 'none', stroke: 'rgba(236,90,58,0.72)', 'stroke-width': 1.4 }),
    svgEl('rect', { x: 14, y: 16, width: 78, height: 58, rx: 2, fill: 'none', stroke: '#FAF8F2', 'stroke-width': 1.2 }),
    svgEl('line', { x1: 54, y1: 45, x2: 44, y2: 36, stroke: '#EC5A3A', 'stroke-width': 1.5 }),
    svgEl('line', { x1: 54, y1: 45, x2: 65, y2: 52, stroke: '#EC5A3A', 'stroke-width': 1.5 }),
    svgEl('circle', { cx: 54, cy: 45, r: 3, fill: '#FAF8F2' })
  );
  const after = svgEl('g', { transform: 'translate(156, 13)', class: 'after-group' },
    svgEl('rect', { x: 15, y: 16, width: 78, height: 58, rx: 2, fill: 'rgba(73,181,130,0.09)', stroke: '#49B582', 'stroke-width': 1.5 }),
    svgEl('path', { d: 'M15 26v-10h10M83 16h10v10M93 64v10H83M25 74H15V64', fill: 'none', stroke: '#FAF8F2', 'stroke-width': 1.6 }),
    svgEl('circle', { cx: 54, cy: 45, r: 3, fill: '#49B582' })
  );
  svg.append(before, centerRule, after);
  return { svg, labels: ['Camera jitter', 'Locked frame'] };
}

function updateDiagram(def) {
  const c = $(`#card-${def.id}`);
  if (!c) return;
  const opts = config[def.id].options;

  if (def.id === 'hero_color') {
    if (heroView) heroView.setColor(opts.color || '#00E5FF', GLOW[opts.glow] || 0, opts.look !== 'flat');
  } else if (def.id === 'soul_orbs') {
    if (orbView) orbView.set({ ally: opts.color || '#FF2BD6', enemy: opts.enemy || '#FF8A00', teams: opts.perTeam === 'true' });
  } else if (def.id === 'health_bars') {
    c.querySelectorAll('[data-fill="ally"]').forEach((n) => n.setAttribute('fill', opts.ally || '#3CFF6B'));
    c.querySelectorAll('[data-fill="enemy"]').forEach((n) => n.setAttribute('fill', opts.enemy || '#FF3B3B'));
  } else if (def.id === 'map_textures') {
    const vibrant = opts.variant === 'vibrant';
    c.querySelectorAll('[data-fill="ground"]').forEach((n) => n.setAttribute('fill', vibrant ? '#C79B42' : '#7B776A'));
    c.querySelectorAll('[data-fill="wallA"]').forEach((n) => n.setAttribute('fill', vibrant ? '#2B9C8F' : '#9A8E7A'));
    c.querySelectorAll('[data-fill="wallB"]').forEach((n) => n.setAttribute('fill', vibrant ? '#D95D39' : '#6C7D78'));
    c.querySelectorAll('[data-fill="trim"]').forEach((n) => n.setAttribute('fill', vibrant ? '#F2D675' : '#C5B89E'));
  } else if (def.id === 'sky') {
    const isStatic = opts.variant === 'static';
    const aurora = c.querySelector('[data-part="aurora"]');
    if (aurora) aurora.setAttribute('opacity', isStatic ? '0.28' : '1');
    const lbl = c.querySelector('[data-sky-meta]');
    if (lbl) lbl.textContent = isStatic ? 'Still · 9 MB' : 'Animated · 150 MB';
  } else if (def.id === 'vindicta_scope') {
    const moved = opts.variant === 'circle_scope' || opts.variant === 'all';
    const hasSound = opts.variant === 'all';
    const mEl = c.querySelector('[data-part="charge-moved"]');
    const cEl = c.querySelector('[data-part="charge-center"]');
    const sEl = c.querySelector('[data-part="sound-wave"]');
    if (mEl) mEl.setAttribute('display', moved ? 'inline' : 'none');
    if (cEl) cEl.setAttribute('display', moved ? 'none' : 'inline');
    if (sEl) sEl.setAttribute('display', hasSound ? 'inline' : 'none');
  }
}

// ------------------------------------------------------------------ rendering

function iconExt() {
  const s = svgEl('svg', { viewBox: '0 0 12 12', width: 11, height: 11, fill: 'none', 'aria-hidden': 'true' });
  s.append(svgEl('path', { d: 'M3.5 8.5L8.5 3.5M4.5 3.5h4v4', stroke: 'currentColor', 'stroke-width': 1.4, 'stroke-linecap': 'square' }));
  return s;
}

function iconPlay() {
  const s = svgEl('svg', { viewBox: '0 0 12 12', width: 11, height: 11, fill: 'none', 'aria-hidden': 'true' });
  s.append(svgEl('path', { d: 'M3 2l7 4-7 4z', fill: 'currentColor' }));
  return s;
}

function iconRefresh() {
  return svgEl('svg', { class: 'ico', viewBox: '0 0 16 16', 'aria-hidden': 'true' },
    svgEl('path', {
      d: 'M13 8a5 5 0 1 1-1.6-3.7M13 2.5v2.8h-2.8',
      fill: 'none', stroke: 'currentColor', 'stroke-width': 1.5, 'stroke-linecap': 'square',
    }));
}

function iconAlert() {
  const s = svgEl('svg', { viewBox: '0 0 16 16', width: 16, height: 16, fill: 'none', 'aria-hidden': 'true' });
  s.append(
    svgEl('path', { d: 'M8 2L1.5 13.5h13z', stroke: 'currentColor', 'stroke-width': 1.5, 'stroke-linejoin': 'miter' }),
    svgEl('line', { x1: 8, y1: 6.2, x2: 8, y2: 9.8, stroke: 'currentColor', 'stroke-width': 1.5 }),
    svgEl('circle', { cx: 8, cy: 11.7, r: 0.9, fill: 'currentColor' })
  );
  return s;
}

/** The band above the cards that asks for a restart (a new OpenLock is ready) or, without one, for a rebuild of old mods. */
function renderUpdateBand() {
  const band = $('#updateBand');
  const old = catalog.filter((d) => stateOf(d) === 'outdated');
  // refresh() calls this on every click; screen readers would read an unchanged band out again.
  const key = JSON.stringify([update, status.found, old.map((d) => d.id), applying]);
  if (band.dataset.key === key) return;
  band.dataset.key = key;
  band.replaceChildren();
  band.hidden = true;
  const show = (role, title, text, ...buttons) => {
    band.hidden = false;
    band.dataset.kind = role;
    band.append(
      el('div', { class: 'alert-copy' }, iconRefresh(), el('strong', {}, title), el('span', {}, text)),
      el('div', { class: 'alert-actions' }, ...buttons));
  };
  const open = (e) => { e.preventDefault(); call('openUrl', { url: update.page }); };
  if (update) {
    show('update', `OpenLock ${update.version} is ${update.ready ? 'ready' : 'out'}`,
      update.ready
        ? 'It is downloaded. Restart OpenLock to use it. Your mods and settings stay.'
        : 'OpenLock can\u2019t replace itself in this folder, so download it from the release page.',
      el('button', { class: 'small', onclick: () => { update = null; renderUpdateBand(); } }, 'Later'),
      update.ready ? el('button', { class: 'small', onclick: open }, 'What\u2019s new') : null,
      update.ready
        ? el('button', { class: 'small signal-btn', 'data-role': 'update-now', onclick: installUpdate }, 'Restart OpenLock')
        : el('button', { class: 'small signal-btn', onclick: open }, 'Open release page'));
    return;
  }
  if (!status.found || !old.length) return;
  const names = old.length > 3 ? [...old.slice(0, 2).map((d) => d.title), `${old.length - 2} more`] : old.map((d) => d.title);
  const list = names.length > 1 ? names.slice(0, -1).join(', ') + ' and ' + names[names.length - 1] : names[0];
  show('rebuild', old.length > 1 ? `${old.length} mods need a rebuild` : '1 mod needs a rebuild',
    `${list} ${old.length > 1 ? 'were' : 'was'} made for an older Deadlock or by an older OpenLock.`,
    el('button', { class: 'small signal-btn', 'data-role': 'rebuild', disabled: applying, onclick: apply }, 'Rebuild'));
}

async function installUpdate() {
  if (busyNow || applying) return;
  busy(true, 'Restarting OpenLock');
  try {
    await call('installUpdate'); // the window closes now and the new version opens
  } catch (e) {
    busy(false);
    toast(e.message, 'error');
  }
}

/** Runs once after start. No internet or no answer from GitHub is no reason to bother anyone. */
async function checkUpdate() {
  update = await call('checkUpdate').catch(() => null);
  renderUpdateBand();
}

function renderGame() {
  const g = $('#game');
  const band = $('#alertBand');
  g.replaceChildren();
  band.replaceChildren();
  band.hidden = true;
  band.className = 'alert-band';

  if (!status.found) {
    g.append(
      el('div', { class: 'game-path' },
        el('span', { class: 'game-dot bad' }),
        el('span', { class: 'game-dir' }, 'No folder selected')));
    band.hidden = false;
    band.className = 'alert-band bad';
    // When Deadlock is not found, Find Deadlock gets the signal vermilion fill (one primary action)
    band.append(
      el('div', { class: 'alert-copy' },
        iconAlert(),
        el('strong', {}, 'Deadlock not found'),
        el('span', {}, 'OpenLock looked in your Steam folders and didn\u2019t find the game. Install Deadlock in Steam, or pick its folder yourself. It is usually in ',
          el('span', { class: 'path' }, status.usual || 'steamapps/common/Deadlock'), '.'),
        el('span', {}, 'Not sure where? In Steam, right-click Deadlock, choose Manage, then Browse local files.')),
      el('button', { class: 'small signal-btn', 'data-role': 'pick-game', onclick: findGame }, 'Find Deadlock'));
    return;
  }

  g.append(
    el('div', { class: 'game-path', title: status.gameDir },
      el('span', { class: 'game-dot' + (status.addonsEnabled ? '' : ' warn') }),
      el('span', { class: 'game-dir' }, shortPath(status.gameDir))),
    el('button', { class: 'small', 'data-role': 'pick-game', onclick: pickGame }, 'Change'));

  if (!status.addonsEnabled) {
    band.hidden = false;
    band.className = 'alert-band warn';
    band.append(
      el('div', { class: 'alert-copy' },
        iconAlert(),
        el('strong', {}, 'Mods switched off in gameinfo.gi'),
        el('span', {}, 'A game update reset gameinfo.gi. Press Apply to switch mods back on.')));
  }
}

function optionRow(def, opt) {
  const want = config[def.id];
  const id = `${def.id}-${opt.key}`;
  const set = (v) => { want.options[opt.key] = v; refresh(); };
  const row = el('div', { class: 'opt', 'data-key': opt.key });
  if (opt.showIf) row.dataset.showIf = opt.showIf;

  if (opt.kind === 'toggle') {
    row.append(el('label', { class: 'check' },
      el('input', { type: 'checkbox', checked: want.options[opt.key] === 'true', onchange: (e) => set(e.target.checked ? 'true' : 'false') }),
      opt.label));
    return row;
  }

  row.append(el('label', { htmlFor: id }, opt.label));

  if (opt.kind === 'color') {
    const hex = el('span', { class: 'hex' }, want.options[opt.key].toUpperCase());
    const presets = el('div', { class: 'presets', role: 'group', 'aria-label': `${opt.label} presets` });
    const input = el('input', {
      type: 'color', id, class: 'color-input', value: want.options[opt.key].toLowerCase(),
      oninput: (e) => update(e.target.value),
    });
    const update = (v) => {
      input.value = v.toLowerCase();
      hex.textContent = v.toUpperCase();
      for (const b of presets.children) b.classList.toggle('sel', b.dataset.c === v.toUpperCase());
      set(v.toUpperCase());
    };
    for (const p of PRESETS) {
      const label = `${PRESET_NAMES[p] || p} (${p})`;
      presets.append(el('button', {
        type: 'button',
        class: 'swatch' + (p === want.options[opt.key].toUpperCase() ? ' sel' : ''),
        style: `background:${p}`, title: label, 'aria-label': label, 'data-c': p, onclick: () => update(p),
      }));
    }
    row.append(el('div', { class: 'color-line' }, input, hex), presets);
  } else if (opt.kind === 'choice') {
    row.append(el('select', { id, onchange: (e) => set(e.target.value) },
      opt.choices.map((c) => el('option', { value: c.id, selected: c.id === want.options[opt.key] }, c.label))));
  }
  return row;
}

// ------------------------------------------------------------------ 3D previews (hero, soul orbs)

// The wells are made once and moved into each rebuilt card, so their WebGL canvases survive renderCards().
const previewWells = {};
let heroView = null;
let orbView = null;
let heroPicker = null;
let heroesFor = null;
const HERO_KEY = 'openlock.previewHero';
// Same strengths as Mods.GlowScale in the app.
const GLOW = { off: 0, soft: 0.4, strong: 0.85 };

function previewWell(def) {
  if (previewWells[def.id]) return previewWells[def.id];
  const labels = def.id === 'hero_color' ? ['Default', 'Tinted'] : ['Default', 'Chosen orb'];
  const note = el('p', { class: 'stage-note', hidden: true });
  const well = el('div', { class: 'diagram-well stage-well', 'data-preview': def.id },
    note,
    el('div', { class: 'diagram-labels' }, el('span', {}, labels[0]), el('span', {}, labels[1])));
  well.note = (text) => { note.textContent = text || ''; note.hidden = !text; };
  if (!window.Preview3D || !Preview3D.supported) {
    well.note('3D preview needs WebGL, which this system doesn’t offer.');
  } else if (def.id === 'hero_color') {
    heroView = Preview3D.hero(well);
  } else {
    orbView = Preview3D.orbs(well);
  }
  previewWells[def.id] = well;
  return well;
}

function heroPickerRow() {
  if (!heroPicker) {
    heroPicker = el('select', {
      id: 'hero-preview',
      'aria-label': 'Hero shown in the preview',
      onchange: (e) => { localStorage.setItem(HERO_KEY, e.target.value); showHero(e.target.value); },
    });
    heroPicker.row = el('div', { class: 'opt preview-pick', hidden: true },
      el('label', { htmlFor: 'hero-preview' }, 'Preview on'), heroPicker);
  }
  return heroPicker.row;
}

let heroToken = 0;
async function showHero(id) {
  const well = previewWells.hero_color;
  if (!heroView || !well) return;
  const mine = ++heroToken;
  const name = heroPicker && heroPicker.selectedOptions[0] ? heroPicker.selectedOptions[0].textContent : 'the hero';
  well.note(`Loading ${name}…`);
  well.classList.add('loading');
  try {
    const model = await call('heroModel', { hero: id });
    if (mine !== heroToken) return;
    await heroView.load(model.url, model.tint);
    if (mine !== heroToken) return;
    const o = config.hero_color.options;
    heroView.setColor(o.color || '#00E5FF', GLOW[o.glow] || 0, o.look !== 'flat');
    well.note('');
  } catch (e) {
    if (mine === heroToken) well.note(`Couldn’t load ${name}: ${e.message}`);
  } finally {
    if (mine === heroToken) well.classList.remove('loading');
  }
}

/** Fills the hero picker and shows a hero, once per game folder. */
async function loadPreviews() {
  if (!heroView) return;
  const well = previewWells.hero_color;
  if (!status.found) {
    heroesFor = null;
    heroPicker.row.hidden = true;
    well.note('The preview loads from your game files once Deadlock is found.');
    return;
  }
  if (heroesFor === status.gameDir) return;
  heroesFor = status.gameDir;
  try {
    const heroes = await call('heroes');
    heroPicker.replaceChildren(...heroes.map((h) => el('option', { value: h.id }, h.name)));
    const saved = localStorage.getItem(HERO_KEY);
    const pick = heroes.some((h) => h.id === saved) ? saved : heroes.some((h) => h.id === 'hero_atlas') ? 'hero_atlas' : heroes[0].id;
    heroPicker.value = pick;
    heroPicker.row.hidden = false;
    showHero(pick);
  } catch (e) {
    heroesFor = null;
    well.note(`Couldn’t read the hero list: ${e.message}`);
  }
}

function plateCard(def) {
  const want = config[def.id];
  const sw = el('input', {
    type: 'checkbox', checked: want.on, 'aria-label': `Turn ${def.title} on or off`, 'data-role': 'switch',
    onchange: (e) => { want.on = e.target.checked; refresh(); },
  });
  const diag = def.id === 'hero_color' || def.id === 'soul_orbs' ? null : buildDiagram(def);

  const well = !diag ? previewWell(def) : diag.fullBleed
    ? el('div', { class: 'diagram-well sky-well' },
        diag.svg,
        el('div', { class: 'sky-overlay-label' },
          el('span', {}, diag.labels[0]),
          el('span', { 'data-sky-meta': '1' }, diag.labels[1])))
    : el('div', { class: 'diagram-well' },
        diag.svg,
        el('div', { class: 'diagram-labels' },
          el('span', {}, diag.labels[0]),
          el('span', {}, diag.labels[1])));

  return el('article', { class: 'plate', id: `card-${def.id}` },
    el('div', { class: 'plate-head' },
      el('div', { class: 'plate-id' },
        el('h3', { class: 'plate-title' }, def.title),
        el('span', { class: 'state-tag', hidden: true })),
      el('label', { class: 'switch' }, sw, el('span'))),
    well,
    el('div', { class: 'plate-body' },
      el('p', { class: 'blurb' }, def.blurb),
      def.options.length ? el('div', { class: 'options' }, def.options.map((o) => optionRow(def, o)), def.id === 'hero_color' && heroView ? heroPickerRow() : null) : null,
      def.note ? el('p', { class: 'note' }, def.note) : null,
      def.credit ? el('div', { class: 'credit' },
        el('a', { href: '#', onclick: (e) => { e.preventDefault(); call('openUrl', { url: def.creditUrl }); } },
          def.credit, iconExt())) : null));
}

function soundRow(def) {
  const want = config[def.id];
  const sw = el('input', {
    type: 'checkbox', checked: want.on, 'aria-label': `Turn ${def.title} on or off`, 'data-role': 'switch',
    onchange: (e) => { want.on = e.target.checked; refresh(); },
  });

  const waveEls = [];
  const ctlEls = [];
  const soundOpts = def.options.filter((o) => o.kind === 'sound');
  const isMulti = soundOpts.length > 1;

  for (const opt of soundOpts) {
    const volOpt = def.options.find((o) => o.key === opt.key + 'Volume');
    const id = `${def.id}-${opt.key}`;
    const canvas = el('canvas', { class: 'wave-canvas', 'data-sound-key': opt.key, 'aria-hidden': 'true' });
    const msSpan = el('span', { class: 'wave-ms', 'data-ms-key': opt.key }, `${getWave(want.options[opt.key]).ms} ms`);
    waveEls.push(el('div', { class: 'wave-box' + (isMulti ? ' compact' : '') },
      isMulti ? el('span', { class: 'wave-label' }, opt.label) : null,
      canvas,
      msSpan));

    const preview = () => play(want.options[opt.key], canvas, def.id, want.options[volOpt.key]);
    const sel = el('select', {
      id,
      'aria-label': `${def.title} ${opt.label}`,
      onchange: (e) => {
        want.options[opt.key] = e.target.value;
        msSpan.textContent = `${getWave(e.target.value).ms} ms`;
        refresh();
        preview();
      },
    }, Object.values(sounds).map((s) =>
      el('option', { value: s.id, selected: s.id === want.options[opt.key], title: s.description }, s.name)));

    const playBtn = el('button', {
      type: 'button',
      class: 'play-btn',
      'aria-label': `Play ${def.title} ${opt.label}`,
      onclick: () => preview(),
    }, iconPlay(), 'Play');

    const vol = el('select', {
      id: `${def.id}-${volOpt.key}`,
      class: 'vol-select',
      title: 'How loud this sound is in the game',
      'aria-label': `${def.title}: ${volOpt.label}`,
      onchange: (e) => { want.options[volOpt.key] = e.target.value; refresh(); preview(); },
    }, volOpt.choices.map((c) => el('option', { value: c.id, selected: c.id === want.options[volOpt.key] }, c.label)));

    ctlEls.push(el('div', { class: 'sound-ctl-row' }, sel, vol, playBtn));
  }

  return el('article', { class: 'sound-row', id: `card-${def.id}` },
    el('div', { class: 'sound-info' },
      el('div', { class: 'sound-title-row' },
        el('h3', { class: 'plate-title' }, def.title),
        el('span', { class: 'state-tag', hidden: true })),
      el('p', { class: 'blurb' }, def.blurb)),
    el('div', { class: 'sound-waves' }, waveEls),
    el('div', { class: 'sound-controls' }, ctlEls),
    el('div', { class: 'sound-switch-cell' },
      el('label', { class: 'switch' }, sw, el('span'))));
}

function volumeControl() {
  const value = el('span', { class: 'volume-val' }, `${Math.round(previewVolume * 100)}%`);
  const input = el('input', {
    type: 'range', id: 'previewVolume', min: 0, max: 100, step: 1, value: Math.round(previewVolume * 100),
    'aria-label': 'Preview volume',
    oninput: () => {
      previewVolume = input.value / 100;
      value.textContent = `${input.value}%`;
      if (activeAudio?.gain) activeAudio.gain.gain.value = previewGain() * activeAudio.level;
      try { localStorage.setItem(VOLUME_KEY, String(previewVolume)); } catch {}
    },
  });
  return el('label', { class: 'volume', title: 'How loud the sounds play here. The Quiet / Normal / Loud choice next to a sound sets it for the game.' },
    el('span', {}, 'Preview volume'), input, value);
}

function renderCards() {
  const links = [];
  const sections = GROUPS.map((g, gi) => {
    const items = catalog.filter((d) => d.group === g);
    const secNum = gi + 1;
    links.push(el('a', { class: 'nav-link', href: `#sec-${g.toLowerCase()}` },
      el('span', { class: 'idx-num' }, `${secNum}.`),
      el('span', {}, g)));

    const head = el('div', { class: 'group-head' },
      el('div', { class: 'group-title' },
        el('span', { class: 'group-num' }, `${secNum}.`),
        el('h2', {}, g)),
      el('div', { class: 'group-tools' },
        g === 'Sounds' ? volumeControl() : null,
        el('span', { class: 'group-meta' }, g === 'Visuals' ? 'GameBanana' : 'Local build')));

    if (g === 'Sounds') {
      const table = el('div', { class: 'ledger-sounds' }, items.map((d) => soundRow(d)));
      return el('section', { class: 'group', id: `sec-${g.toLowerCase()}` }, head, table);
    }

    const cls = g === 'Colors' ? 'grid-colors' : 'grid-visuals';
    return el('section', { class: 'group', id: `sec-${g.toLowerCase()}` },
      head,
      el('div', { class: cls }, items.map((d) => plateCard(d))));
  });

  $('#indexLinks').replaceChildren(...links);
  $('#groups').replaceChildren(...sections);
  soundsWatch.disconnect();
  soundsWatch.observe($('#sec-sounds'));
  refresh();
  requestAnimationFrame(redrawAllWaveforms);
}

function redrawAllWaveforms() {
  for (const def of catalog) {
    if (def.group !== 'Sounds') continue;
    const c = $(`#card-${def.id}`);
    if (!c) continue;
    const st = stateOf(def);
    for (const opt of def.options) {
      const canvas = c.querySelector(`canvas[data-sound-key="${opt.key}"]`);
      if (canvas) drawWaveform(canvas, config[def.id].options[opt.key], st, -1);
    }
  }
}

/** Updates state indicators, diagrams, waveforms, dependent options and the Apply dock without rebuilding inputs. */
function refresh() {
  let pending = 0;
  let installedCount = 0;

  for (const def of catalog) {
    const c = $(`#card-${def.id}`);
    if (!c) continue;
    const st = stateOf(def);
    if (status.installed?.[def.id]) installedCount++;

    const tag = c.querySelector('.state-tag');
    tag.hidden = !STATE_LABELS[st];
    if (STATE_LABELS[st]) {
      tag.textContent = STATE_LABELS[st][0];
      tag.className = 'state-tag ' + STATE_LABELS[st][1];
    }

    c.classList.toggle('on', config[def.id].on);
    c.classList.remove('st-installed', 'st-install', 'st-update', 'st-remove', 'st-outdated');
    if (st !== 'off') c.classList.add('st-' + st);
    c.classList.toggle('changed', ['install', 'update', 'remove'].includes(st));

    if (st !== 'off' && st !== 'installed') pending++;
    for (const row of c.querySelectorAll('[data-show-if]'))
      row.hidden = config[def.id].options[row.dataset.showIf] !== 'true';

    if (def.group === 'Sounds') {
      for (const opt of def.options) {
        const canvas = c.querySelector(`canvas[data-sound-key="${opt.key}"]`);
        const msSpan = c.querySelector(`[data-ms-key="${opt.key}"]`);
        const sndId = config[def.id].options[opt.key];
        if (msSpan) msSpan.textContent = `${getWave(sndId).ms} ms`;
        if (canvas) drawWaveform(canvas, sndId, st, -1);
      }
    } else {
      updateDiagram(def);
    }
  }

  const anyOn = catalog.some((d) => config[d.id].on);
  const needsPatch = status.found && !status.addonsEnabled && anyOn;

  // Keep header summary counts strictly in agreement with the bottom bar
  const ledger = $('#ledger');
  if (ledger) {
    const pendingItem = pending > 0
      ? el('span', { class: 'ledger-item pending' }, 'Pending ', el('strong', {}, String(pending)))
      : needsPatch
        ? el('span', { class: 'ledger-item fix' }, 'Fix ', el('strong', {}, '1'))
        : el('span', { class: 'ledger-item' }, 'Pending ', el('strong', {}, '0'));
    ledger.replaceChildren(
      el('span', { class: 'ledger-item installed' }, 'Installed ', el('strong', {}, String(installedCount))),
      pendingItem);
  }

  const stamp = $('#pendingStamp');
  const count = $('#pendingCount');
  const t = $('#pendingText');
  const sub = $('#pendingSub');

  if (!status.found) {
    stamp.className = 'pending-chip';
    count.textContent = '0';
    t.textContent = 'Select Deadlock folder to apply';
    t.className = 'dock-headline';
    sub.textContent = 'Apply stays locked until a game folder is chosen';
  } else if (pending > 0) {
    stamp.className = 'pending-chip has';
    count.textContent = String(pending);
    t.textContent = `${pending} change${pending > 1 ? 's' : ''} to apply`;
    t.className = 'dock-headline has';
    sub.textContent = needsPatch ? 'Also switches mods back on in gameinfo.gi' : 'Press Apply to review the exact file changes';
  } else if (needsPatch) {
    stamp.className = 'pending-chip warn';
    count.textContent = '!';
    t.textContent = 'Mods need switching back on';
    t.className = 'dock-headline warn';
    sub.textContent = 'Apply will patch gameinfo.gi';
  } else {
    stamp.className = 'pending-chip';
    count.textContent = '0';
    t.textContent = 'Everything is applied';
    t.className = 'dock-headline';
    sub.textContent = 'No queued writes to Deadlock';
  }

  const applyBtn = $('#btnApply');
  applyBtn.disabled = !status.found || (!pending && !needsPatch) || applying;
  applyBtn.textContent = pending > 0 ? `Apply (${pending})` : needsPatch ? 'Fix & Apply' : 'Apply';

  $('#btnUndo').disabled = !status.undo;
  $('#btnUndo').title = status.undo ? `Undo the last change: ${status.undo}` : 'Nothing to undo';
  $('#btnRemoveAll').disabled = !status.found || !Object.keys(status.installed || {}).length;
  $('#btnAddons').disabled = !status.found;
  renderUpdateBand();
}

// ------------------------------------------------------------------ actions

function ask(dialog, okButton) {
  return new Promise((resolve) => {
    const d = $(dialog);
    const done = (v) => { d.close(); resolve(v); };
    $(okButton).onclick = () => done(true);
    d.querySelector('.ghost').onclick = () => done(false);
    d.oncancel = () => resolve(false);
    d.showModal();
  });
}

function confirmBox(title, text, ok) {
  $('#confirmTitle').textContent = title;
  $('#confirmText').textContent = text;
  $('#confirmOk').textContent = ok;
  return ask('#confirm', '#confirmOk');
}

async function run(text, work, doneText) {
  if (busyNow) return;
  busy(true, text);
  try {
    status = await work();
    toast(doneText, 'ok');
  } catch (e) {
    toast(e.message, 'error');
    status = await call('status').catch(() => status);
  } finally {
    busy(false);
    renderGame();
    refresh();
  }
}

const STEP_LABELS = { install: 'Install', update: 'Update', remove: 'Remove', patch: 'Fix' };

async function apply() {
  // A second click while the plan is still being fetched would open the review dialog twice.
  if (applying || busyNow) return;
  applying = true;
  refresh();
  try {
    let plan;
    try { plan = await call('plan', { config }); } catch (e) { toast(e.message, 'error'); return; }
    if (!plan.length) { toast('Nothing to change.'); return; }
    $('#reviewList').replaceChildren(...plan.map((s) => el('li', {},
      el('span', { class: 'act ' + s.action }, STEP_LABELS[s.action] || s.action),
      el('span', {}, s.title),
      el('span', { class: 'file' }, s.file))));
    if (!(await ask('#review', '#reviewOk'))) return;
    await run('Starting', () => call('apply', { config }), 'Done. Start Deadlock (or restart it) to see your mods.');
  } finally {
    applying = false;
    refresh();
  }
}

async function undo() {
  if (!(await confirmBox('Undo last change', 'This puts back the OpenLock mods you had before the last change.', 'Undo'))) return;
  await run('Undoing', () => call('undo'), 'Undone.');
  config = configFromStatus(config);
  renderCards();
}

async function removeAll() {
  if (!(await confirmBox('Remove all OpenLock mods', 'This deletes every mod OpenLock installed. Your other mods stay. You can undo this.', 'Remove all'))) return;
  await run('Removing', () => call('removeAll'), 'All OpenLock mods removed.');
  config = configFromStatus(config);
  renderCards();
}

function gameChanged() {
  config = configFromStatus(config);
  renderGame();
  renderCards();
  loadPreviews();
}

/** "Change": the folder picker. The app works out the real Deadlock folder from whatever is picked. */
async function pickGame() {
  try {
    status = await call('pickGame');
    gameChanged();
  } catch (e) { toast(e.message, 'error'); }
}

/** "Find Deadlock": search the Steam folders again, and only ask for a folder if that finds nothing. */
async function findGame() {
  try {
    status = await call('findGame');
    if (status.found) {
      toast('Found Deadlock.', 'ok');
      gameChanged();
    } else {
      await pickGame();
    }
  } catch (e) { toast(e.message, 'error'); }
}

$('#btnApply').onclick = apply;
$('#btnUndo').onclick = undo;
$('#btnRemoveAll').onclick = removeAll;
$('#btnAddons').onclick = () => call('openAddons').catch((e) => toast(e.message, 'error'));

let resizeTimer;
window.addEventListener('resize', () => {
  clearTimeout(resizeTimer);
  resizeTimer = setTimeout(redrawAllWaveforms, 100);
});

(async () => {
  const init = await call('init');
  catalog = init.catalog;
  sounds = Object.fromEntries(init.sounds.map((s) => [s.id, s]));
  // WebKitGTK only lets sound start from a click or, as here, from a reply of the app. Once started it stays allowed,
  // so later the output can wake by itself when the Sounds section comes into view.
  wakeAudio().then(() => { if (!soundsInView) restAudio(); }).catch(() => {});
  waveCache = {};
  status = init.status;
  config = configFromStatus(init.settings || {});
  renderGame();
  renderCards();
  loadPreviews();
  if (init.updated) toast(`OpenLock is now ${init.version}.`, 'ok');
  const problem = init.updateFailed || status.notice;
  if (problem) toast(problem, 'error');
  checkUpdate();
})().catch((e) => toast(e.message, 'error'));

// ------------------------------------------------------------------ theme toggle (Dark by default / Light / System)

function initThemeToggle() {
  const btn = $('#btnTheme');
  if (!btn) return;
  const KEY = 'openlock.theme';
  const ORDER = ['dark', 'light', 'system'];
  const META = {
    system: {
      label: 'Theme: System (click for Dark)',
      icon: () => [
        svgEl('circle', { cx: 8, cy: 8, r: 5.5, fill: 'none', stroke: 'currentColor', 'stroke-width': 1.5 }),
        svgEl('path', { d: 'M8 2.5a5.5 5.5 0 0 0 0 11z', fill: 'currentColor' }),
      ],
    },
    light: {
      label: 'Theme: Light (click for System)',
      icon: () => [
        svgEl('circle', { cx: 8, cy: 8, r: 3, fill: 'none', stroke: 'currentColor', 'stroke-width': 1.5 }),
        svgEl('path', {
          d: 'M8 1.5v1.8M8 12.7v1.8M1.5 8h1.8M12.7 8h1.8M3.4 3.4l1.3 1.3M11.3 11.3l1.3 1.3M12.6 3.4l-1.3 1.3M4.7 11.3l-1.3 1.3',
          fill: 'none', stroke: 'currentColor', 'stroke-width': 1.4, 'stroke-linecap': 'square',
        }),
      ],
    },
    dark: {
      label: 'Theme: Dark (click for Light)',
      icon: () => [
        svgEl('path', {
          d: 'M13 9.8A5.5 5.5 0 0 1 6.2 3a5.5 5.5 0 1 0 6.8 6.8z',
          fill: 'none', stroke: 'currentColor', 'stroke-width': 1.5, 'stroke-linejoin': 'round',
        }),
      ],
    },
  };

  let current = 'dark';
  try {
    const saved = localStorage.getItem(KEY);
    if (ORDER.includes(saved)) current = saved;
  } catch {}

  const applyTheme = (mode) => {
    current = mode;
    if (mode === 'system') document.documentElement.removeAttribute('data-theme');
    else document.documentElement.setAttribute('data-theme', mode);
    const m = META[mode];
    btn.title = m.label;
    btn.setAttribute('aria-label', m.label);
    const svg = btn.querySelector('svg');
    if (svg) svg.replaceChildren(...m.icon());
  };

  applyTheme(current);
  btn.addEventListener('click', () => {
    const next = ORDER[(ORDER.indexOf(current) + 1) % ORDER.length];
    applyTheme(next);
    try { localStorage.setItem(KEY, next); } catch {}
  });
}

initThemeToggle();
