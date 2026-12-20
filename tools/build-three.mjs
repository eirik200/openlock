// Bundles the parts of three.js the previews use into ui/vendor/three.js (one classic script,
// global OL3D), so the page needs no module loader and no network. Rerun after updating three:
//   cd tools && npm install && node build-three.mjs
import { build } from 'esbuild';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.join(here, '..', 'ui', 'vendor', 'three.js');
const version = JSON.parse(fs.readFileSync(path.join(here, 'node_modules', 'three', 'package.json'), 'utf8')).version;

await build({
  stdin: {
    contents: `
      export * as THREE from 'three';
      export { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
      export { clone as cloneSkinned } from 'three/addons/utils/SkeletonUtils.js';
    `,
    resolveDir: here,
  },
  bundle: true,
  minify: true,
  format: 'iife',
  globalName: 'OL3D',
  target: 'es2020',
  legalComments: 'none',
  banner: { js: `/* three.js r${version.split('.')[1]} (${version}), https://threejs.org, MIT License, Copyright 2010-2026 three.js authors. Built by tools/build-three.mjs. */` },
  outfile: out,
});
console.log(out, fs.statSync(out).size, 'bytes');
