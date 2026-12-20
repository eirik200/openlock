// First run with no Deadlock anywhere: the window must say so plainly. Run by tests/run-ui-test.sh
// (empty home folder, no remembered game folder, drives hidden). Same hooks as tests/ui-test.js.
'use strict';

(async () => {
  const log = [];
  let failures = 0;
  const check = (ok, what) => { log.push(`  ${ok ? 'ok  ' : 'FAIL'} ${what}`); if (!ok) failures++; };
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const $ = (s) => document.querySelector(s);
  const visible = (el) => !!el && !el.hidden && getComputedStyle(el).display !== 'none';

  try {
    log.push('First-run test (real window, no Deadlock to find)');
    for (let i = 0; i < 300 && !$('[data-role=pick-game]'); i++) await sleep(100);
    check(!!$('[data-role=pick-game]'), 'the Find Deadlock button is shown');
    let st = await call('status');
    check(st.found === false, 'status says Deadlock was not found');
    check(/Deadlock$/.test(st.usual || ''), 'status carries the usual folder: ' + st.usual);
    const band = $('#alertBand');
    check(visible(band) && band.textContent.includes('Deadlock not found'), 'the red band says "Deadlock not found"');
    check(band.textContent.includes(st.usual), 'the band names the usual folder');
    check(band.textContent.includes('Browse local files'), 'the band says how to find the folder in Steam');
    check($('#btnApply').disabled, 'Apply is locked');
    // "Find Deadlock" searches again first; with nothing to find it would open the folder picker, so only the command is called here.
    st = await call('findGame');
    check(st.found === false, 'searching again finds nothing and changes nothing');
    let err = '';
    try { await call('plan', { config: {} }); } catch (e) { err = e.message; }
    check(/Deadlock wasn.t found/.test(err), 'a mod command before Deadlock is found says so: ' + err);
  } catch (e) {
    check(false, 'crashed: ' + e.message);
  }
  log.push(failures ? `${failures} FAILED` : 'ALL PASSED');
  await call('testDone', { failures, log: log.join('\n') });
})();
