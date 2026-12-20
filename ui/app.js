'use strict';

const $ = (s) => document.querySelector(s);
const PRESETS = ['#00E5FF', '#39FF14', '#FFEA00', '#FF2BD6', '#FF3B3B', '#FF8A00', '#8A5CFF', '#FFFFFF'];
const GROUPS = ['Colors', 'Visuals', 'Sounds'];

let catalog = [];
let sounds = {};
let status = {};
let config = {};
let busyNow = false;

// ------------------------------------------------------------------ bridge to the C# host

const waiting = new Map();
let nextId = 1;

function call(cmd, extra = {}) {
  return new Promise((resolve, reject) => {
    const id = nextId++;
    waiting.set(id, { resolve, reject });
    window.chrome.webview.postMessage({ id, cmd, ...extra });
  });
}

window.chrome.webview.addEventListener('message', (e) => {
  const m = e.data;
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

function play(id) {
  const s = sounds[id];
  if (s) new Audio('data:audio/wav;base64,' + s.wav).play();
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

const BADGES = {
  installed: ['Installed', 'installed'],
  install: ['Will install', 'pending'],
  update: ['Will update', 'pending'],
  remove: ['Will remove', 'pending'],
  outdated: ['Game updated: Apply to rebuild', 'outdated'],
};

// ------------------------------------------------------------------ rendering

function renderGame() {
  const g = $('#game');
  g.replaceChildren();
  if (!status.found) {
    g.append(
      el('span', { class: 'pill bad' }, el('span', { class: 'dot' }), 'Deadlock not found'),
      el('button', { class: 'small', onclick: pickGame }, 'Find Deadlock'));
    return;
  }
  g.append(el('span', { class: 'pill', title: status.gameDir }, el('span', { class: 'dot' }), status.gameDir));
  if (!status.addonsEnabled) {
    g.append(el('span', { class: 'pill warn', title: 'A game update switched mods off. Apply switches them back on.' },
      el('span', { class: 'dot' }), 'Mods switched off in gameinfo.gi'));
  }
  g.append(el('button', { class: 'small ghost', onclick: pickGame }, 'Change'));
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
      presets.append(el('button', {
        class: 'swatch' + (p === want.options[opt.key].toUpperCase() ? ' sel' : ''),
        style: `background:${p}`, title: p, 'aria-label': p, 'data-c': p, onclick: () => update(p),
      }));
    }
    row.append(input, hex, presets);
  } else if (opt.kind === 'sound') {
    const sel = el('select', { id, onchange: (e) => { set(e.target.value); play(e.target.value); } },
      Object.values(sounds).map((s) => el('option', { value: s.id, selected: s.id === want.options[opt.key], title: s.description }, s.name)));
    row.append(sel, el('button', { class: 'play', 'aria-label': `Play ${opt.label}`, onclick: () => play(sel.value) }, '▶ Play'));
  } else if (opt.kind === 'choice') {
    row.append(el('select', { id, onchange: (e) => set(e.target.value) },
      opt.choices.map((c) => el('option', { value: c.id, selected: c.id === want.options[opt.key] }, c.label))));
  }
  return row;
}

function card(def) {
  const want = config[def.id];
  const sw = el('input', {
    type: 'checkbox', checked: want.on, 'aria-label': `${def.title}: on or off`,
    onchange: (e) => { want.on = e.target.checked; refresh(); },
  });
  const source = def.source === 'gamebanana'
    ? el('span', { class: 'badge source', title: 'Downloaded from its author\'s GameBanana page when you apply' }, 'GameBanana')
    : el('span', { class: 'badge source', title: 'Built from your own game files when you apply' }, 'Generated');

  return el('article', { class: 'card', id: `card-${def.id}` },
    el('div', { class: 'card-head' },
      el('div', { class: 'card-title' }, def.title, source, el('span', { class: 'badge state', hidden: true })),
      el('label', { class: 'switch' }, sw, el('span'))),
    el('p', { class: 'blurb' }, def.blurb),
    def.options.length ? el('div', { class: 'options' }, def.options.map((o) => optionRow(def, o))) : null,
    def.note ? el('p', { class: 'note' }, def.note) : null,
    def.credit ? el('div', { class: 'credit' }, 'Mod: ',
      el('a', { href: '#', onclick: (e) => { e.preventDefault(); call('openUrl', { url: def.creditUrl }); } }, def.credit + ' ↗')) : null);
}

function renderCards() {
  $('#groups').replaceChildren(...GROUPS.map((g) =>
    el('section', { class: 'group' }, el('h2', {}, g), el('div', { class: 'grid' }, catalog.filter((d) => d.group === g).map(card)))));
  refresh();
}

/** Updates badges, dependent options and the footer without rebuilding inputs (keeps the color picker open). */
function refresh() {
  let pending = 0;
  for (const def of catalog) {
    const c = $(`#card-${def.id}`);
    const st = stateOf(def);
    const badge = c.querySelector('.badge.state');
    badge.hidden = !BADGES[st];
    if (BADGES[st]) { badge.textContent = BADGES[st][0]; badge.className = 'badge state ' + BADGES[st][1]; }
    c.classList.toggle('on', config[def.id].on);
    c.classList.toggle('changed', ['install', 'update', 'remove'].includes(st));
    if (st !== 'off' && st !== 'installed') pending++;
    for (const row of c.querySelectorAll('[data-show-if]'))
      row.hidden = config[def.id].options[row.dataset.showIf] !== 'true';
  }
  const anyOn = catalog.some((d) => config[d.id].on);
  const needsPatch = status.found && !status.addonsEnabled && anyOn;
  const t = $('#pendingText');
  t.textContent = pending ? `${pending} change${pending > 1 ? 's' : ''} to apply` : needsPatch ? 'Mods need switching back on' : 'Everything is applied';
  t.classList.toggle('has', pending > 0 || needsPatch);
  $('#btnApply').disabled = !status.found || (!pending && !needsPatch);
  $('#btnUndo').disabled = !status.undo;
  $('#btnUndo').title = status.undo ? `Undo the last ${status.undo}` : 'Nothing to undo';
  $('#btnRemoveAll').disabled = !status.found || !Object.keys(status.installed || {}).length;
  $('#btnAddons').disabled = !status.found;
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

async function apply() {
  let plan;
  try { plan = await call('plan', { config }); } catch (e) { toast(e.message, 'error'); return; }
  if (!plan.length) { toast('Nothing to change.'); return; }
  $('#reviewList').replaceChildren(...plan.map((s) => el('li', {},
    el('span', { class: 'act ' + s.action }, s.action === 'patch' ? 'fix' : s.action),
    s.title, el('span', { class: 'file' }, s.file))));
  if (!(await ask('#review', '#reviewOk'))) return;
  await run('Starting', () => call('apply', { config }), 'Done. Start Deadlock (or restart it) to see your mods.');
}

async function undo() {
  if (!(await confirmBox('Undo last change', `This puts back the OpenLock mods you had before your last ${status.undo}.`, 'Undo'))) return;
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

async function pickGame() {
  try {
    status = await call('pickGame');
    config = configFromStatus(config);
    renderGame();
    renderCards();
  } catch (e) { toast(e.message, 'error'); }
}

$('#btnApply').onclick = apply;
$('#btnUndo').onclick = undo;
$('#btnRemoveAll').onclick = removeAll;
$('#btnAddons').onclick = () => call('openAddons').catch((e) => toast(e.message, 'error'));

(async () => {
  const init = await call('init');
  catalog = init.catalog;
  sounds = Object.fromEntries(init.sounds.map((s) => [s.id, s]));
  status = init.status;
  config = configFromStatus(init.settings || {});
  renderGame();
  renderCards();
})().catch((e) => toast(e.message, 'error'));
