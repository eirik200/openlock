// Serves a UI folder in a normal browser with the fake host (mock-host.js) in place of the C# app.
// Usage: node tools/preview/serve.mjs [--ui path/to/ui] [--port 5180] [--previews tools/preview/cache]
// 3D hero previews need real exported models: run the app once with
//   OpenLock --export-previews tools/preview/cache [path to Deadlock]
// (they come from your own game files, so they are not in git).
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const TYPES = { '.html': 'text/html; charset=utf-8', '.css': 'text/css; charset=utf-8', '.js': 'text/javascript; charset=utf-8',
  '.svg': 'image/svg+xml', '.png': 'image/png', '.woff2': 'font/woff2', '.woff': 'font/woff', '.ttf': 'font/ttf', '.json': 'application/json',
  '.glb': 'model/gltf-binary' };

// What --export-previews left in the cache: the hero list and each exported hero's meta.json.
function previewIndex(cacheDir) {
  const root = path.join(cacheDir, 'previews');
  if (!fs.existsSync(path.join(root, 'heroes.json'))) return null;
  const models = {};
  for (const build of fs.readdirSync(root, { withFileTypes: true }).filter((d) => d.isDirectory())) {
    for (const hero of fs.readdirSync(path.join(root, build.name), { withFileTypes: true }).filter((d) => d.isDirectory())) {
      const meta = path.join(root, build.name, hero.name, 'meta.json');
      if (fs.existsSync(meta)) models[hero.name] = JSON.parse(fs.readFileSync(meta, 'utf8'));
    }
  }
  return { heroes: JSON.parse(fs.readFileSync(path.join(root, 'heroes.json'), 'utf8')), models };
}

export function startServer({ uiDir = path.join(here, '..', '..', 'ui'), port = 0, previewsDir = path.join(here, 'cache') } = {}) {
  uiDir = path.resolve(uiDir);
  previewsDir = path.resolve(previewsDir);
  const server = http.createServer((req, res) => {
    const url = new URL(req.url, 'http://x');
    if (url.pathname === '/favicon.ico') { res.writeHead(204).end(); return; }
    if (url.pathname === '/__preview/models.json') {
      const index = previewIndex(previewsDir);
      res.writeHead(index ? 200 : 404, { 'Content-Type': 'application/json' }).end(JSON.stringify(index));
      return;
    }
    let file;
    if (url.pathname.startsWith('/__preview/')) file = path.join(here, url.pathname.slice('/__preview/'.length));
    else if (url.pathname.startsWith('/previews/')) file = path.join(previewsDir, decodeURIComponent(url.pathname));
    else file = path.join(uiDir, url.pathname === '/' ? 'index.html' : decodeURIComponent(url.pathname));
    if (!file.startsWith(uiDir) && !file.startsWith(here) && !file.startsWith(previewsDir + path.sep)) { res.writeHead(403).end(); return; }
    fs.readFile(file, (err, data) => {
      if (err) { res.writeHead(404).end('not found'); return; }
      if (file === path.join(uiDir, 'index.html')) {
        // The fake host has to exist before app.js runs, like Photino's bridge does.
        data = data.toString().replace(/<script/i, '<script src="/__preview/mock-host.js"></script>\n  <script');
      }
      res.writeHead(200, { 'Content-Type': TYPES[path.extname(file)] || 'application/octet-stream', 'Cache-Control': 'no-store' });
      res.end(data);
    });
  });
  return new Promise((resolve) => server.listen(port, '127.0.0.1', () => resolve({ server, url: `http://127.0.0.1:${server.address().port}/` })));
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const arg = (name, def) => { const i = process.argv.indexOf(name); return i > 0 ? process.argv[i + 1] : def; };
  const { url } = await startServer({ uiDir: arg('--ui', undefined), port: Number(arg('--port', 5180)), previewsDir: arg('--previews', undefined) });
  console.log(`Preview: ${url}  (add ?scenario=fresh|installed|outdated|modsoff|notfound, &fail=1, &slow=ms)`);
}
