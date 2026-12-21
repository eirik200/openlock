// Fake OpenLock host for working on the UI in a normal browser.
// It replaces Photino's window.external bridge and answers the same commands the C# host does,
// with the real mod catalog (fixture.json) and a pretend game folder.
//
// URL options (query string):
//   scenario = fresh | installed | pending | outdated | modsoff | notfound   (default fresh)
//   slow     = milliseconds each apply step takes (default 350)
//   fail     = 1 to make Apply fail with an error
//   update   = 1 for a new OpenLock that is ready, 2 for one that has to be downloaded by hand
//   wrongfolder = 1 to make the folder picker return a folder that isn't Deadlock
//   autofind = 1 to make Find Deadlock find the game without opening the picker
'use strict';

(() => {
  const q = new URLSearchParams(location.search);
  const scenario = q.get('scenario') || 'fresh';
  const slow = Number(q.get('slow') || 350);
  const fail = q.get('fail') === '1';
  const wrongFolder = q.get('wrongfolder') === '1'; // the picker returns a folder that isn't Deadlock
  const autoFind = q.get('autofind') === '1';       // Find Deadlock finds it by itself, no picker
  const GAME_DIR = 'C:\\Program Files (x86)\\Steam\\steamapps\\common\\Deadlock';

  let fixture = null;
  let listener = () => {};
  let installed = {};
  let history = [];
  let found = scenario !== 'notfound';
  let addonsEnabled = scenario !== 'modsoff';
  let slot = 51;

  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const emit = (obj) => setTimeout(() => listener(JSON.stringify(obj)), 0);

  // A short sine blip as WAV, so the Play buttons make a sound. The real app sends the real sounds.
  function blip(seconds, hz) {
    const rate = 22050, n = Math.max(1, Math.floor(seconds * rate));
    const buf = new DataView(new ArrayBuffer(44 + n * 2));
    const str = (o, s) => [...s].forEach((c, i) => buf.setUint8(o + i, c.charCodeAt(0)));
    str(0, 'RIFF'); buf.setUint32(4, 36 + n * 2, true); str(8, 'WAVEfmt ');
    buf.setUint32(16, 16, true); buf.setUint16(20, 1, true); buf.setUint16(22, 1, true);
    buf.setUint32(24, rate, true); buf.setUint32(28, rate * 2, true); buf.setUint16(32, 2, true); buf.setUint16(34, 16, true);
    str(36, 'data'); buf.setUint32(40, n * 2, true);
    for (let i = 0; i < n; i++) {
      const t = i / rate;
      buf.setInt16(44 + i * 2, Math.sin(2 * Math.PI * hz * t) * Math.exp(-t * 9) * 16000, true);
    }
    let bin = '';
    new Uint8Array(buf.buffer).forEach((b) => (bin += String.fromCharCode(b)));
    return btoa(bin);
  }

  function defaults(def) {
    return Object.fromEntries(def.options.map((o) => [o.key, o.default]));
  }

  function install(id, options, outdated = false) {
    installed[id] = { file: `pak${slot++}_dir.vpk`, options: { ...options }, outdated };
  }

  function setupScenario() {
    const def = (id) => fixture.catalog.find((d) => d.id === id);
    if (['installed', 'pending', 'outdated', 'modsoff'].includes(scenario)) {
      install('hero_color', { ...defaults(def('hero_color')), color: '#FF2BD6' }, scenario === 'outdated');
      install('health_bars', defaults(def('health_bars')), scenario === 'outdated');
      install('hit_sounds', { ...defaults(def('hit_sounds')), body: 'tick', head: 'bell' });
      install('no_shake', {});
      install('sky', defaults(def('sky')));
      history.push({ reason: 'apply', installed: {} });
    }
  }

  function status() {
    if (!found) return { found: false, usual: 'C:\\Program Files (x86)\\Steam\\steamapps\\common\\Deadlock' };
    return {
      found: true,
      gameDir: GAME_DIR,
      addonsEnabled,
      installed: Object.fromEntries(Object.entries(installed).map(([k, v]) => [k, v])),
      undo: history.length ? history[history.length - 1].reason : null,
    };
  }

  function same(a, b) {
    return Object.keys({ ...a, ...b }).every((k) => String(a[k]).toLowerCase() === String(b[k]).toLowerCase());
  }

  function plan(config) {
    const steps = [];
    for (const def of fixture.catalog) {
      const want = config[def.id];
      const have = installed[def.id];
      const options = { ...defaults(def), ...(want?.options || {}) };
      if (want?.on) {
        if (!have) steps.push({ modId: def.id, title: def.title, action: 'install', file: 'new slot' });
        else if (have.outdated || !same(have.options, options)) steps.push({ modId: def.id, title: def.title, action: 'update', file: have.file });
      } else if (have) {
        steps.push({ modId: def.id, title: def.title, action: 'remove', file: have.file });
      }
    }
    if (steps.some((s) => s.action !== 'remove') && !addonsEnabled) {
      steps.push({ modId: '', title: 'Switch on the addons folder in gameinfo.gi. This also turns on the 2 other mod files already in that folder', action: 'patch', file: 'gameinfo.gi' });
    }
    return steps;
  }

  function snapshot(reason) {
    history.push({ reason, installed: structuredClone(installed) });
    if (history.length > 12) history.shift();
  }

  async function apply(config) {
    const steps = plan(config);
    if (!steps.length) return;
    snapshot('apply');
    for (const s of steps) {
      if (s.action === 'patch') continue;
      const def = fixture.catalog.find((d) => d.id === s.modId);
      if (s.action === 'remove') {
        emit({ event: 'progress', text: 'Removing ' + def.title });
        await sleep(slow / 2);
        delete installed[def.id];
        continue;
      }
      emit({ event: 'progress', text: 'Building ' + def.title });
      await sleep(slow);
      if (def.source === 'gamebanana') {
        for (const p of [10, 40, 75, 100]) {
          emit({ event: 'progress', text: `Downloading ${def.title.toLowerCase().replace(/ /g, '_')}.zip: ${p}%` });
          await sleep(slow / 3);
        }
      }
      if (fail) throw new Error("Can't write pak51_dir.vpk. Close Deadlock and try again. (The process cannot access the file because it is being used by another process.)");
      const options = { ...defaults(def), ...(config[def.id].options || {}) };
      const file = installed[def.id]?.file;
      if (file) installed[def.id] = { file, options, outdated: false };
      else install(def.id, options);
    }
    addonsEnabled = true;
    emit({ event: 'progress', text: 'Done' });
  }

  async function handle(msg) {
    switch (msg.cmd) {
      case 'init':
        return {
          catalog: fixture.catalog,
          sounds: fixture.sounds.map((s, i) => ({ ...s, wav: blip(Math.min(s.seconds, 0.4), 440 + i * 90) })),
          settings: null,
          status: status(),
          version: '0.2.0',
        };
      case 'status': return status();
      case 'findGame': if (autoFind) found = true; return status();
      case 'pickGame':
        if (wrongFolder) throw new Error("That isn't the Deadlock folder. Pick the folder named Deadlock. To find it: in Steam, right-click Deadlock, choose Manage, then Browse local files.");
        found = true; return status();
      case 'plan': return plan(msg.config);
      case 'apply':
        await apply(msg.config);
        return status();
      case 'removeAll':
        if (Object.keys(installed).length) {
          snapshot('remove all');
          for (const id of Object.keys(installed)) {
            emit({ event: 'progress', text: 'Removing ' + fixture.catalog.find((d) => d.id === id).title });
            await sleep(slow / 2);
          }
          installed = {};
        }
        return status();
      case 'undo': {
        const last = history.pop();
        if (!last) throw new Error('Nothing to undo.');
        emit({ event: 'progress', text: 'Undoing last change' });
        await sleep(slow);
        installed = last.installed;
        return status();
      }
      case 'heroes':
      case 'heroModel': {
        if (!found) throw new Error("Deadlock wasn't found.");
        const index = await models;
        if (!index) throw new Error('no exported models; run OpenLock --export-previews tools/preview/cache');
        if (msg.cmd === 'heroes') return index.heroes;
        const m = index.models[msg.hero];
        if (!m) throw new Error(`${msg.hero} isn't exported; run OpenLock --export-previews tools/preview/cache`);
        await sleep(200);
        return { url: m.Url, tint: m.Tint, animated: m.Animated };
      }
      case 'checkUpdate':
        await sleep(300);
        return q.get('update') ? { version: '0.3.0', page: 'https://github.com/eirik200/openlock/releases/latest', ready: q.get('update') === '1' } : null;
      case 'installUpdate': await sleep(1000); throw new Error('The fake host has nothing to restart.');
      case 'openAddons': return null;
      case 'openUrl': console.log('[mock] open', msg.url); return null;
      default: throw new Error('unknown command ' + msg.cmd);
    }
  }

  const models = fetch('/__preview/models.json').then((r) => (r.ok ? r.json() : null)).catch(() => null);
  const ready = fetch('/__preview/fixture.json').then((r) => r.json()).then((f) => { fixture = f; setupScenario(); });

  window.external = {
    sendMessage(raw) {
      const msg = JSON.parse(raw);
      ready
        .then(() => handle(msg))
        .then((result) => emit({ id: msg.id, ok: true, result }))
        .catch((e) => emit({ id: msg.id, ok: false, error: e.message }));
    },
    receiveMessage(callback) { listener = callback; },
  };

  // For the screenshot script: lets it pretend the user has made changes since the last Apply.
  window.__mock = { scenario, status, installed: () => installed };
})();
