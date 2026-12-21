// Screenshots every main state of a UI folder in headless Chromium, using the fake host.
// Usage: node tools/preview/shoot.mjs [--ui path/to/ui] [--out path/to/shots] [--browser /usr/bin/chromium] [--theme light|dark]
// Writes NN-state.png files, contact.png (all states on one sheet) and report.txt (JS errors, broken hooks).
//
// The script finds things by these hooks, which every UI version must keep:
//   #card-<modId>  with an  input[type=checkbox][data-role=switch]  inside (the mod's on/off switch)
//   #btnApply #btnUndo #btnRemoveAll #btnAddons   [data-role=pick-game]
//   dialog#review with #reviewOk #reviewCancel    dialog#confirm with #confirmOk
//   #busy (working overlay)   #toast (messages)
import fs from 'node:fs';
import path from 'node:path';
import { chromium } from 'playwright-core';
import { startServer } from './serve.mjs';

const arg = (name, def) => { const i = process.argv.indexOf(name); return i > 0 ? process.argv[i + 1] : def; };
const uiDir = arg('--ui', undefined);
const out = path.resolve(arg('--out', 'shots'));
const browserPath = arg('--browser', '/usr/bin/chromium');
const theme = arg('--theme', 'light');
fs.mkdirSync(out, { recursive: true });

const { server, url } = await startServer({ uiDir });
const browser = await chromium.launch({ executablePath: browserPath, args: ['--autoplay-policy=no-user-gesture-required', '--use-angle=swiftshader', '--enable-unsafe-swiftshader'] });
const report = [];
const shots = [];

async function open(query, size = { width: 1180, height: 860 }) {
  const page = await browser.newPage({ viewport: size, deviceScaleFactor: 1, colorScheme: theme });
  await page.addInitScript((t) => localStorage.setItem('openlock.theme', t), theme);
  page.on('pageerror', (e) => report.push(`[${query}] page error: ${e.message}`));
  page.on('console', (m) => { if (m.type() === 'error') report.push(`[${query}] console error: ${m.text()}`); });
  await page.goto(url + '?' + query);
  await page.waitForSelector('[data-role=switch], [data-role=pick-game]', { timeout: 8000 })
    .catch(() => report.push(`[${query}] UI never showed a mod switch or the pick-game button`));
  // Give the 3D hero preview time to load (it shows a note while loading or when it can't).
  await page.waitForFunction(() => { const w = document.querySelector('[data-preview=hero_color]'); return !w || !w.classList.contains('loading'); }, null, { timeout: 30000 })
    .catch(() => report.push(`[${query}] hero preview still loading after 30 s`));
  await page.waitForTimeout(600);
  return page;
}

async function shot(page, name, opts = {}) {
  const file = path.join(out, name + '.png');
  await page.screenshot({ path: file, ...opts });
  shots.push({ name, file });
  await page.close(); // the 3D previews keep drawing, so idle tabs would slow the next ones down
}

async function toggle(page, modId) {
  const sw = page.locator(`#card-${modId} [data-role=switch]`);
  if (!(await sw.count())) { report.push(`hook missing: #card-${modId} [data-role=switch]`); return; }
  // Custom switches often hide the real checkbox; click its label/parent if needed.
  await sw.first().click({ timeout: 2000 }).catch(async () => sw.first().evaluate((el) => el.click()));
  await page.waitForTimeout(150);
}

async function click(page, selector) {
  const el = page.locator(selector);
  if (!(await el.count())) { report.push(`hook missing: ${selector}`); return false; }
  await el.first().click({ timeout: 3000 }).catch((e) => report.push(`could not click ${selector}: ${e.message.split('\n')[0]}`));
  return true;
}

async function pending(page) {
  await toggle(page, 'soul_orbs');
  await toggle(page, 'level_up');
  await toggle(page, 'sky');
}

const states = [
  ['01-fresh', async () => shot(await open('scenario=fresh'), '01-fresh')],
  ['02-installed', async () => shot(await open('scenario=installed'), '02-installed')],
  ['03-pending', async () => { const p = await open('scenario=installed'); await pending(p); await shot(p, '03-pending'); }],
  ['04-review', async () => {
    const p = await open('scenario=installed'); await pending(p);
    await click(p, '#btnApply'); await p.waitForTimeout(500); await shot(p, '04-review');
  }],
  ['05-busy', async () => {
    const p = await open('scenario=installed&slow=6000'); await pending(p);
    await click(p, '#btnApply'); await p.waitForTimeout(400); await click(p, '#reviewOk'); await p.waitForTimeout(700);
    await shot(p, '05-busy');
  }],
  ['06-done', async () => {
    const p = await open('scenario=installed&slow=60'); await pending(p);
    await click(p, '#btnApply'); await p.waitForTimeout(400); await click(p, '#reviewOk'); await p.waitForTimeout(1500);
    await shot(p, '06-done');
  }],
  ['07-error', async () => {
    const p = await open('scenario=installed&slow=60&fail=1'); await pending(p);
    await click(p, '#btnApply'); await p.waitForTimeout(400); await click(p, '#reviewOk'); await p.waitForTimeout(1500);
    await shot(p, '07-error');
  }],
  ['08-confirm', async () => {
    const p = await open('scenario=installed'); await click(p, '#btnRemoveAll'); await p.waitForTimeout(500); await shot(p, '08-confirm');
  }],
  ['09-notfound', async () => shot(await open('scenario=notfound'), '09-notfound')],
  ['09b-wrongfolder', async () => {
    const p = await open('scenario=notfound&wrongfolder=1'); await click(p, '[data-role=pick-game]'); await p.waitForTimeout(500); await shot(p, '09b-wrongfolder');
  }],
  ['10-outdated', async () => shot(await open('scenario=outdated'), '10-outdated')],
  ['11-modsoff', async () => shot(await open('scenario=modsoff'), '11-modsoff')],
  ['12-small', async () => shot(await open('scenario=installed', { width: 900, height: 640 }), '12-small')],
  ['13-fullpage', async () => shot(await open('scenario=installed'), '13-fullpage', { fullPage: true })],
];

for (const [name, run] of states) {
  try { await run(); } catch (e) { report.push(`[${name}] failed: ${e.message.split('\n')[0]}`); }
}

// One sheet with every state (except the tall full-page shot) for side-by-side judging.
const sheet = await browser.newPage({ viewport: { width: 1800, height: 1000 } });
const imgs = shots.filter((s) => s.name !== '13-fullpage')
  .map((s) => `<figure><img src="data:image/png;base64,${fs.readFileSync(s.file).toString('base64')}"><figcaption>${s.name}</figcaption></figure>`).join('');
await sheet.setContent(`<style>body{margin:0;background:#222;font:14px sans-serif;color:#ddd;display:grid;grid-template-columns:repeat(4,1fr);gap:10px;padding:10px}
  figure{margin:0}img{width:100%;display:block;border:1px solid #444}figcaption{padding:4px 0}</style>${imgs}`);
await sheet.screenshot({ path: path.join(out, 'contact.png'), fullPage: true });

fs.writeFileSync(path.join(out, 'report.txt'), report.length ? report.join('\n') + '\n' : 'No JS errors, all hooks found.\n');
console.log(`${shots.length} screenshots + contact.png in ${out}`);
console.log(report.length ? report.join('\n') : 'No JS errors, all hooks found.');
await browser.close();
server.close();
