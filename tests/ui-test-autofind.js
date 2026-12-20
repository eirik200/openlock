// Startup with no remembered game folder: the app has to find Deadlock in the fake Steam folder by itself
// (libraryfolders.vdf pointing at a second library). Run by tests/run-ui-test.sh.
'use strict';

(async () => {
  const log = [];
  let failures = 0;
  const check = (ok, what) => { log.push(`  ${ok ? 'ok  ' : 'FAIL'} ${what}`); if (!ok) failures++; };
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const $ = (s) => document.querySelector(s);
  const visible = (el) => !!el && !el.hidden && getComputedStyle(el).display !== 'none';

  try {
    log.push('Auto-find test (real window, Deadlock in a Steam library from libraryfolders.vdf)');
    for (let i = 0; i < 300 && !$('#card-hero_color [data-role=switch]'); i++) await sleep(100);
    let st = await call('status');
    check(st.found === true, 'Deadlock was found without being told where');
    check(/steamapps[\\/]common[\\/]Deadlock$/.test(st.gameDir || ''), 'found in the library folder: ' + st.gameDir);
    check(($('#game .game-dir')?.textContent || '').includes('Deadlock'), 'the header shows the game folder');
    check(!(visible($('#alertBand')) && $('#alertBand').textContent.includes('not found')), 'no "not found" band');
    check(await call('findGame').then((s) => s.found && s.gameDir === st.gameDir), 'Find Deadlock again keeps the same folder');
    check(!$('[data-role=pick-game]').disabled, 'the Change button works');
  } catch (e) {
    check(false, 'crashed: ' + e.message);
  }
  log.push(failures ? `${failures} FAILED` : 'ALL PASSED');
  await call('testDone', { failures, log: log.join('\n') });
})();
