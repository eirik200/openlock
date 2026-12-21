// Clicks through the real OpenLock window. Loaded only when OPENLOCK_UITEST points at this file;
// run it with tests/run-ui-test.sh, which sets up a scratch game folder first.
// Uses the same hooks as tools/preview/shoot.mjs, plus the page's own call() and status.
'use strict';

(async () => {
  const log = [];
  let failures = 0;
  const check = (ok, what) => { log.push(`  ${ok ? 'ok  ' : 'FAIL'} ${what}`); if (!ok) failures++; };
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const $ = (s) => document.querySelector(s);
  async function until(test, what, ms = 120000) {
    const end = Date.now() + ms;
    while (Date.now() < end) { if (test()) return true; await sleep(100); }
    check(false, 'timed out waiting for ' + what);
    return false;
  }
  const visible = (el) => !!el && !el.hidden && getComputedStyle(el).display !== 'none';
  const idle = () => !visible($('#busy'));
  const sw = (id) => $(`#card-${id} [data-role=switch]`);
  async function flip(id, on) {
    const el = sw(id);
    if (!el) { check(false, `switch for ${id} exists`); return; }
    if (el.checked !== on) el.click();
    await sleep(100);
  }
  async function confirmIn(dialogSel, okSel) {
    await until(() => $(dialogSel)?.open, dialogSel + ' to open', 5000);
    $(okSel).click();
    await sleep(200);
    await until(idle, 'the busy overlay to close');
  }

  try {
    log.push('UI test (real window, scratch game folder)');
    await until(() => sw('hero_color'), 'the mod cards');
    let st = await call('status');
    check(st.found && Object.keys(st.installed).length === 0, 'starts with a found game and nothing installed');
    check(!st.addonsEnabled, 'scratch gameinfo.gi starts with mods switched off');
    check(document.documentElement.dataset.theme === 'dark', 'the first start is dark');

    // The hero preview is the real model, exported from the (scratch copy of the) game files.
    const well = () => document.querySelector('[data-preview=hero_color]');
    await until(() => well() && !well().classList.contains('loading') && document.querySelector('#hero-preview option'), 'the hero preview to load', 60000);
    const note = well() && well().querySelector('.stage-note');
    check(!!well() && !!well().querySelector('canvas') && (!note || note.hidden),
      'hero preview shows ' + ($('#hero-preview')?.selectedOptions[0]?.textContent || 'nothing') + (note && !note.hidden ? ' (note: ' + note.textContent + ')' : ''));
    check($('#hero-preview').options.length >= 20, `hero picker lists ${$('#hero-preview').options.length} heroes`);

    // Sound previews play at the slider's volume (squared into the gain) times the sound's own level, and the slider keeps its value.
    const vol = $('#previewVolume');
    check(!!vol, 'the Sounds header has a preview volume slider');
    const soundId = Object.keys(sounds)[0];
    if (vol && soundId) {
      vol.value = '20';
      vol.dispatchEvent(new Event('input'));
      const RealAudio = window.Audio;
      let made = null;
      window.Audio = function (src) { made = new RealAudio(src); return made; };
      const gains = {};
      try {
        for (const level of ['quiet', 'normal', 'loud']) {
          play(soundId, null, null, level);
          if (made) { made.pause(); gains[level] = made.volume; }
          made = null;
        }
      } finally { window.Audio = RealAudio; }
      check(Math.abs(gains.quiet - 0.01) < 0.001 && Math.abs(gains.normal - 0.02) < 0.001 && Math.abs(gains.loud - 0.04) < 0.001,
        `previews at 20% play quiet, normal and loud at gains ${JSON.stringify(gains)}`);
      check($('#wall_jump-soundVolume')?.value === 'loud' && $('#hit_sounds-bodyVolume')?.value === 'normal' && $('#hit_sounds-headVolume')?.value === 'normal',
        'each sound has its own game volume, wall jump starts on Loud');
      check(localStorage.getItem('openlock.volume') === '0.2' && /20%/.test(vol.parentElement.textContent), 'the slider shows 20% and saves it');
    }

    await flip('hero_color', true);
    await flip('hit_sounds', true);
    check(!$('#btnApply').disabled, 'Apply is enabled after switching two mods on');

    // A double click: the second Apply, while the first is still fetching its plan, must do nothing
    // (it used to open the review dialog twice and lose the real Apply).
    const first = apply();
    const second = apply();
    check($('#btnApply').disabled, 'Apply is disabled while its flow runs');
    let secondFine = true;
    await second.catch(() => { secondFine = false; });
    await until(() => $('#review')?.open, 'the review dialog', 5000);
    check(secondFine && document.querySelectorAll('dialog[open]').length === 1, 'a second Apply while the first is open does nothing');
    $('#reviewCancel').click();
    await first;
    check(!$('#review').open && !$('#btnApply').disabled, 'cancelling the review leaves Apply usable again');

    $('#btnApply').click();
    await until(() => $('#review')?.open, 'the review dialog', 5000);
    const steps = [...$('#review').querySelectorAll('li')].map((li) => li.textContent.trim());
    check(steps.length === 3, `review lists 3 steps: ${steps.join(' | ')}`);
    $('#reviewOk').click();
    await sleep(200);
    await until(idle, 'Apply to finish');
    st = await call('status');
    check(st.addonsEnabled, 'gameinfo.gi switched on');
    check(!!st.installed.hero_color && !!st.installed.hit_sounds, 'hero color and hit sounds installed: ' + Object.values(st.installed).map((m) => m.file).join(', '));
    check($('#btnApply').disabled, 'Apply is disabled again when everything is applied');

    $('#btnUndo').click();
    await confirmIn('#confirm', '#confirmOk');
    st = await call('status');
    check(Object.keys(st.installed).length === 0, 'Undo took both mods out again');
    check(!sw('hero_color').checked, 'the hero color switch shows off after Undo');

    await flip('soul_orbs', true);
    $('#btnApply').click();
    await until(() => $('#review')?.open, 'the review dialog', 5000);
    $('#reviewOk').click();
    await sleep(200);
    await until(idle, 'Apply to finish');
    st = await call('status');
    check(!!st.installed.soul_orbs, 'soul orbs installed');

    $('#btnRemoveAll').click();
    await confirmIn('#confirm', '#confirmOk');
    st = await call('status');
    check(Object.keys(st.installed).length === 0, 'Remove all left nothing installed');
  } catch (e) {
    check(false, 'crashed: ' + e.message);
  }
  log.push(failures ? `${failures} FAILED` : 'ALL PASSED');
  await call('testDone', { failures, log: log.join('\n') });
})();
