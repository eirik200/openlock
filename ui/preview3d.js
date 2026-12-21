// 3D previews for the Colors cards. The hero is the real model, exported by the app from the
// player's own game files (Previews.cs); the soul orb is drawn the way the game draws it, a lit
// glowing sphere. Needs ui/vendor/three.js (global OL3D). If WebGL is missing, cards keep their
// plain well and say so.
'use strict';

window.Preview3D = (() => {
  const lib = window.OL3D;
  const THREE = lib && lib.THREE;

  const supported = (() => {
    try {
      const c = document.createElement('canvas');
      return !!(THREE && (c.getContext('webgl2') || c.getContext('webgl')));
    } catch { return false; }
  })();

  // One loop for all stages, about 30 fps; a stage only draws while it is on screen.
  const stages = new Set();
  let last = 0;
  let running = false;
  function loop(t) {
    requestAnimationFrame(loop);
    if (document.hidden || t - last < 33) return;
    const dt = last ? Math.min(0.1, (t - last) / 1000) : 0;
    last = t;
    for (const s of stages) if (s.visible) s.draw(dt);
  }

  function stage(well) {
    const canvas = document.createElement('canvas');
    canvas.className = 'stage3d';
    canvas.setAttribute('aria-hidden', 'true');
    well.prepend(canvas);
    const renderer = new THREE.WebGLRenderer({ canvas, antialias: true, alpha: true, powerPreference: 'low-power' });
    renderer.outputColorSpace = THREE.SRGBColorSpace;
    renderer.toneMapping = THREE.NeutralToneMapping;
    renderer.setPixelRatio(Math.min(2, window.devicePixelRatio || 1));
    const scene = new THREE.Scene();
    scene.add(new THREE.HemisphereLight(0xdfe6ff, 0x2a2622, 1.4));
    const key = new THREE.DirectionalLight(0xffffff, 2.6);
    key.position.set(2, 3, 4);
    const rim = new THREE.DirectionalLight(0x9fc4ff, 1.6);
    rim.position.set(-3, 2, -3);
    scene.add(key, rim);
    const camera = new THREE.PerspectiveCamera(26, 2, 0.05, 1000);

    const s = {
      canvas, renderer, scene, camera, visible: false, update: null, fit: null,
      draw(dt) {
        const w = canvas.clientWidth;
        const h = canvas.clientHeight;
        if (!w || !h) return;
        const size = renderer.getSize(new THREE.Vector2());
        if (size.x !== w || size.y !== h) {
          renderer.setSize(w, h, false);
          camera.aspect = w / h;
          camera.updateProjectionMatrix();
          if (s.fit) s.fit();
        }
        if (s.update) s.update(dt);
        renderer.render(scene, camera);
      },
    };
    new IntersectionObserver((e) => { s.visible = e[0].isIntersecting; }).observe(canvas);
    stages.add(s);
    if (!running) { running = true; requestAnimationFrame(loop); }
    return s;
  }

  // Drag sideways to turn the models.
  function turnable(canvas, onTurn) {
    let x = null;
    canvas.addEventListener('pointerdown', (e) => { x = e.clientX; canvas.setPointerCapture(e.pointerId); });
    canvas.addEventListener('pointermove', (e) => { if (x === null) return; onTurn((e.clientX - x) * 0.012); x = e.clientX; });
    const end = () => { x = null; };
    canvas.addEventListener('pointerup', end);
    canvas.addEventListener('pointercancel', end);
  }

  function dispose(root) {
    root.traverse((o) => {
      if (o.geometry) o.geometry.dispose();
      // A skinned mesh's skeleton owns a bone texture on the GPU that geometry and material disposal don't free.
      if (o.isSkinnedMesh && o.skeleton) o.skeleton.dispose();
      for (const m of [].concat(o.material || [])) {
        for (const v of Object.values(m)) if (v && v.isTexture) v.dispose();
        m.dispose();
      }
    });
  }

  /** The hero card: the game's model as it is, and next to it with the mod's color. */
  function hero(well) {
    const s = stage(well);
    const group = new THREE.Group();
    s.scene.add(group);
    let mixers = [];
    let tinted = [];
    let color = '#00E5FF';
    // Shared by every recolored material: the mod's glow and whether it keeps the model's detail.
    const glowU = { value: 0 };
    const detailU = { value: 1 };
    let token = 0;
    let turn = 0;
    const pair = [];

    s.update = (dt) => {
      for (const m of mixers) m.update(dt);
      for (const p of pair) p.rotation.y = turn;
    };
    // Each model stands in the middle of its half of the well, as large as fits.
    let modelSize = null;
    s.fit = () => {
      if (!pair.length || !modelSize) return;
      const tan = Math.tan(THREE.MathUtils.degToRad(s.camera.fov) / 2);
      const dist = Math.max((modelSize.y * 1.08) / (2 * tan), (modelSize.x * 1.06) / (tan * s.camera.aspect));
      const halfView = dist * tan * s.camera.aspect;
      pair[0].position.x = -halfView / 2;
      pair[1].position.x = halfView / 2;
      const midY = modelSize.y / 2;
      s.camera.position.set(0, midY, dist + modelSize.z / 2);
      s.camera.lookAt(0, midY, 0);
      s.camera.near = dist / 50;
      s.camera.far = dist * 4;
      s.camera.updateProjectionMatrix();
    };
    turnable(s.canvas, (d) => { turn += d; });

    // Same recolor as Recolor.cs in the app: each pixel becomes the chosen color at the original pixel's
    // brightness (scaled so the texture's bright parts reach the full color, the darkest stay at FLOOR).
    // The glow is self-illumination taken from that color, as the mod sets it in the game's materials.
    const FLOOR = 0.5;
    function tintOf(mat, scales) {
      const name = mat.userData && mat.userData.vmat && mat.userData.vmat.Name;
      if (!Object.prototype.hasOwnProperty.call(scales, name)) return mat;
      const t = mat.clone();
      t.color = new THREE.Color(color);
      t.emissive = new THREE.Color(0x000000);
      t.emissiveMap = null;
      // The mod gives every recolored part one matte roughness (Recolor.MatteLevel), so shiny prints don't show.
      t.roughnessMap = null;
      t.roughness = 240 / 255;
      const scale = { value: scales[name] || 0 };
      t.onBeforeCompile = (shader) => {
        shader.uniforms.olScale = scale;
        shader.uniforms.olGlow = glowU;
        shader.uniforms.olDetail = detailU;
        shader.fragmentShader = 'uniform float olScale;\nuniform float olGlow;\nuniform float olDetail;\n' + shader.fragmentShader
          .replace('#include <map_fragment>', `
            #ifdef USE_MAP
              vec3 olSrgb = pow(max(texture2D(map, vMapUv).rgb, vec3(0.0)), vec3(1.0 / 2.2));
              float olLuma = dot(olSrgb, vec3(0.2126, 0.7152, 0.0722));
              float olShade = olDetail > 0.5 && olScale > 0.0 ? ${FLOOR.toFixed(2)} + ${(1 - FLOOR).toFixed(2)} * min(1.0, olLuma * olScale) : 1.0;
              diffuseColor.rgb *= pow(olShade, 2.2);
            #endif`)
          .replace('#include <emissivemap_fragment>', '#include <emissivemap_fragment>\n  totalEmissiveRadiance = diffuseColor.rgb * olGlow;');
      };
      t.customProgramCacheKey = () => 'openlock-recolor';
      t.needsUpdate = true;
      tinted.push(t);
      return t;
    }

    return {
      /** Loads a hero exported by the app; resolves when it is on screen. */
      /** tint: material name -> brightness scale (Previews.HeroModel.Tint); an older list of names means flat. */
      load(url, tint) {
        const mine = ++token;
        return new Promise((resolve, reject) => {
          new lib.GLTFLoader().load(url, (gltf) => {
            if (mine !== token) { dispose(gltf.scene); resolve(); return; }
            for (const p of pair.splice(0)) { group.remove(p); dispose(p); }
            mixers = [];
            tinted = [];
            turn = 0;
            const plain = gltf.scene;
            const colored = lib.cloneSkinned(plain);
            const scales = Array.isArray(tint) ? Object.fromEntries(tint.map((n) => [n, 0])) : tint || {};
            colored.traverse((o) => {
              if (o.isMesh) o.material = Array.isArray(o.material) ? o.material.map((m) => tintOf(m, scales)) : tintOf(o.material, scales);
            });
            // Pose both in the idle clip first, so the framing fits the pose they stand in.
            for (const m of [plain, colored]) {
              if (!gltf.animations.length) break;
              const mixer = new THREE.AnimationMixer(m);
              mixer.clipAction(gltf.animations[0]).play();
              mixer.update(0.5);
              mixers.push(mixer);
            }
            plain.updateMatrixWorld(true);
            plain.traverse((o) => { if (o.isSkinnedMesh) o.computeBoundingBox(); });
            const box = new THREE.Box3().setFromObject(plain);
            const size = box.getSize(new THREE.Vector3());
            const center = box.getCenter(new THREE.Vector3());
            modelSize = size;
            for (const m of [plain, colored]) {
              const holder = new THREE.Group();
              m.position.set(-center.x, -box.min.y, -center.z);
              holder.add(m);
              group.add(holder);
              pair.push(holder);
            }
            s.fit();
            resolve();
          }, undefined, (err) => reject(err instanceof Error ? err : new Error(String(err))));
        });
      },
      /** hex: the mod's color; strength: its glow, 0 for none (Mods.GlowScale); detail: false for one flat color. */
      setColor(hex, strength, detail = true) {
        color = hex;
        glowU.value = strength || 0;
        detailU.value = detail ? 1 : 0;
        for (const t of tinted) t.color.set(hex);
      },
    };
  }

  // In-game defaults: the ally orb's color from particles/generic/spirit_orb_ambient_model.vpcf,
  // the enemy orb's from the tint in materials/models/particle/generic_soul_orb_enemy.vmat.
  const GAME_ALLY = '#2DEC9F';
  const GAME_ENEMY = '#FF8433';

  function glowTexture() {
    const c = document.createElement('canvas');
    c.width = c.height = 128;
    const g = c.getContext('2d');
    const r = g.createRadialGradient(64, 64, 0, 64, 64, 64);
    r.addColorStop(0, 'rgba(255,255,255,0.75)');
    r.addColorStop(0.35, 'rgba(255,255,255,0.28)');
    r.addColorStop(1, 'rgba(255,255,255,0)');
    g.fillStyle = r;
    g.fillRect(0, 0, 128, 128);
    const t = new THREE.CanvasTexture(c);
    t.colorSpace = THREE.SRGBColorSpace;
    return t;
  }

  /** The soul orb card: the game's orb and the chosen one (two of each when teams differ). */
  function orbs(well) {
    const s = stage(well);
    const glow = glowTexture();
    const geometry = new THREE.SphereGeometry(1, 48, 32);
    const all = [];
    let time = 0;
    let turn = 0;

    function orb(hex) {
      const mat = new THREE.MeshStandardMaterial({ color: hex, emissive: hex, emissiveIntensity: 0.6, roughness: 0.32, metalness: 0 });
      const ball = new THREE.Mesh(geometry, mat);
      const halo = new THREE.Sprite(new THREE.SpriteMaterial({ map: glow, color: hex, transparent: true, depthWrite: false }));
      halo.scale.setScalar(3.4);
      halo.position.z = -0.6;
      const holder = new THREE.Group();
      holder.add(halo, ball);
      holder.userData.set = (c) => { mat.color.set(c); mat.emissive.set(c); halo.material.color.set(c); };
      s.scene.add(holder);
      all.push(holder);
      return holder;
    }
    const game = [orb(GAME_ALLY), orb(GAME_ENEMY)];
    const mine = [orb('#FF2BD6'), orb('#FF8A00')];
    let perTeam = false;

    function place() {
      const spots = perTeam ? [-3.9, -1.7, 1.7, 3.9] : [-2.8, 2.8];
      const shown = perTeam ? [game[0], game[1], mine[0], mine[1]] : [game[0], mine[0]];
      for (const o of all) o.visible = shown.includes(o);
      shown.forEach((o, i) => { o.position.x = spots[i]; o.scale.setScalar(perTeam ? 0.78 : 1); });
    }
    s.fit = () => {
      const fov = THREE.MathUtils.degToRad(s.camera.fov);
      const dist = Math.max(3.2 / (2 * Math.tan(fov / 2)), 9.6 / (2 * Math.tan(fov / 2) * s.camera.aspect));
      s.camera.position.set(0, 0.2, dist);
      s.camera.lookAt(0, 0, 0);
      s.camera.updateProjectionMatrix();
    };
    s.update = (dt) => {
      time += dt;
      all.forEach((o, i) => {
        o.position.y = Math.sin(time * 1.6 + i * 1.3) * 0.12;
        o.children[1].rotation.y = time * 0.5 + turn;
      });
    };
    turnable(s.canvas, (d) => { turn += d; });
    place();

    return {
      set({ ally, enemy, teams }) {
        perTeam = !!teams;
        mine[0].userData.set(ally);
        mine[1].userData.set(enemy);
        place();
      },
    };
  }

  return { supported, hero, orbs };
})();
