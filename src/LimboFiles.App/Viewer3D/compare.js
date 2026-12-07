// LIMBOFILES 3D compare — two models side by side, seen through ONE shared camera: rotating, panning or
// zooming either half moves both, so the same angle of each model is always visible.
// Model files come only from https://model.limbofiles/a/… (left file) and …/b/… (right file), served by
// LIMBOFILES; every other request is blocked. Read-only: nothing is ever written back.

import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import { loadModelFile, modelUrlFor, removeModelLights, dropMissingTextures, measureModel, formatNumber, formatLength } from './loaders.js';

const params = new URLSearchParams(location.search);
const host = window.chrome?.webview;
const post = (message) => host?.postMessage(message);
const $ = (id) => document.getElementById(id);

const BACKGROUNDS = [
  { name: 'Grey', color: 0x262628, grid: [0x6E6E74, 0x3A3A3E] },
  { name: 'Dark', color: 0x121213, grid: [0x55555B, 0x2A2A2D] },
  { name: 'Light', color: 0xD9D9DC, grid: [0x7E7E84, 0xBDBDC2] },
];
const LIGHTS = ['Studio', 'Neutral', 'Dramatic'];

const state = {
  background: Math.max(0, BACKGROUNDS.findIndex(b => b.name === params.get('bg'))),
  light: Math.max(0, LIGHTS.indexOf(params.get('light') ?? 'Studio')),
  wireframe: false,
  grid: true,
  match: params.get('match') !== '0',
  home: null,
};

const fileFrom = (key) => ({
  path: params.get(key) ?? '',
  format: (params.get(key + 'f') ?? '').toLowerCase(),
  name: params.get(key + 'n') ?? '',
  size: params.get(key + 's') ?? '',
});

function makeSide(file) {
  const scene = new THREE.Scene();
  const lights = new THREE.Group();
  const holder = new THREE.Group(); // scaled and moved so the model stands on the grid, centred
  scene.add(lights, holder);
  return { file, scene, lights, holder, grid: null, object: null, box: null, radius: 1, measure: null, message: null };
}

// sides[0] is drawn on the left, sides[1] on the right (Swap reverses them).
const sides = [makeSide(fileFrom('a')), makeSide(fileFrom('b'))];

// ---------------- Scene ----------------

let renderer;
try {
  renderer = new THREE.WebGLRenderer({ antialias: true });
} catch (error) {
  for (const side of sides) side.message = { title: '3D graphics are not available', text: 'Windows did not provide hardware 3D acceleration (WebGL).', error: true };
  showPanels();
  throw error;
}
renderer.setPixelRatio(window.devicePixelRatio);
renderer.outputColorSpace = THREE.SRGBColorSpace;
renderer.toneMapping = THREE.ACESFilmicToneMapping;
$('stage').appendChild(renderer.domElement);

const camera = new THREE.PerspectiveCamera(45, 1, 0.01, 1000);
const controls = new OrbitControls(camera, renderer.domElement); // one camera, one set of controls for both halves
controls.enableDamping = true;
controls.screenSpacePanning = true;

const pmrem = new THREE.PMREMGenerator(renderer);
const environment = pmrem.fromScene(new RoomEnvironment(), 0.04).texture;

function stageSize() {
  const stage = $('stage');
  return { width: Math.max(2, stage.clientWidth), height: Math.max(1, stage.clientHeight) };
}

function resize() {
  const { width, height } = stageSize();
  renderer.setSize(width, height, false);
  camera.aspect = (width / 2) / height;
  camera.updateProjectionMatrix();
}
resize();
new ResizeObserver(resize).observe($('stage'));

renderer.setAnimationLoop(() => {
  controls.update();
  const { width, height } = stageSize();
  const half = Math.floor(width / 2);
  renderer.setScissorTest(true);
  sides.forEach((side, i) => {
    const x = i === 0 ? 0 : half, w = i === 0 ? half : width - half;
    renderer.setViewport(x, 0, w, height);
    renderer.setScissor(x, 0, w, height);
    renderer.render(side.scene, camera);
  });
});

// Textures (FBX, OBJ+MTL) keep arriving after the model itself; missing ones are dropped once loading is idle.
THREE.DefaultLoadingManager.onLoad = () => { for (const side of sides) dropMissingTextures(side.holder); };
THREE.DefaultLoadingManager.onError = () => {};

function applyBackground() {
  const bg = BACKGROUNDS[state.background];
  for (const side of sides) side.scene.background = new THREE.Color(bg.color);
  buildGrids();
  $('bgButton').textContent = `Background: ${bg.name}`;
  post({ type: 'setting', background: bg.name });
}

function applyLights() {
  const preset = LIGHTS[state.light];
  for (const side of sides) {
    const { scene, lights } = side;
    lights.clear();
    if (preset === 'Studio') {
      scene.environment = environment;
      scene.environmentIntensity = 0.6;
      const key = new THREE.DirectionalLight(0xffffff, 1.2);
      key.position.set(3, 5, 4);
      lights.add(key);
    } else if (preset === 'Neutral') {
      scene.environment = null;
      lights.add(new THREE.HemisphereLight(0xffffff, 0x3a3a46, 2.4));
      const fill = new THREE.DirectionalLight(0xffffff, 0.9);
      fill.position.set(-2, 4, 3);
      lights.add(fill);
    } else {
      scene.environment = environment;
      scene.environmentIntensity = 0.15;
      const key = new THREE.DirectionalLight(0xffffff, 3.4);
      key.position.set(-5, 3, 2);
      const rim = new THREE.DirectionalLight(0xDDE8FF, 2.0);
      rim.position.set(4, 2, -5);
      lights.add(key, rim);
    }
  }
  $('lightButton').textContent = `Light: ${preset}`;
  post({ type: 'setting', light: preset });
}

function applyWireframe() {
  for (const side of sides) {
    side.holder.traverse(object => {
      if (!object.isMesh) return;
      for (const material of [object.material].flat()) if (material) material.wireframe = state.wireframe;
    });
  }
  $('wireButton').classList.toggle('on', state.wireframe);
}

/** The same grid on both sides (same size, at the floor both models stand on), so sizes read the same. */
function buildGrids() {
  let footprint = 0;
  for (const side of sides) {
    if (!side.object) continue;
    const size = side.box.getSize(new THREE.Vector3());
    footprint = Math.max(footprint, Math.max(size.x, size.z) * side.holder.scale.x);
  }
  const extent = footprint > 0 ? footprint * 2.5 : 5;
  const [center, lines] = BACKGROUNDS[state.background].grid;
  for (const side of sides) {
    if (side.grid) { side.scene.remove(side.grid); side.grid.geometry.dispose(); side.grid.material.dispose(); }
    const grid = new THREE.GridHelper(extent, 20, center, lines);
    grid.material.transparent = true;
    grid.material.opacity = 0.55;
    grid.visible = state.grid;
    side.grid = grid;
    side.scene.add(grid);
  }
}

/**
 * Puts each model on the floor (y = 0), centred. Match size: each model scaled to the same size.
 * Otherwise both get the same scale, so their real sizes compare.
 */
function placeModels() {
  const loaded = sides.filter(s => s.object);
  const largest = Math.max(1e-9, ...loaded.map(s => s.radius));
  for (const side of loaded) {
    const scale = state.match ? 1 / side.radius : 1 / largest;
    const center = side.box.getCenter(new THREE.Vector3());
    side.holder.scale.setScalar(scale);
    side.holder.position.set(-center.x * scale, -side.box.min.y * scale, -center.z * scale);
  }
  buildGrids();
  showSizeNote();
}

function fit() {
  const box = new THREE.Box3();
  for (const side of sides) if (side.object) box.expandByObject(side.holder);
  if (box.isEmpty()) return;
  const center = box.getCenter(new THREE.Vector3());
  const radius = box.getBoundingSphere(new THREE.Sphere()).radius || 1;
  const vertical = THREE.MathUtils.degToRad(camera.fov);
  const horizontal = 2 * Math.atan(Math.tan(vertical / 2) * camera.aspect);
  const distance = radius / Math.sin(Math.min(vertical, horizontal) / 2) * 1.2; // a little room around the models
  camera.near = distance / 200;
  camera.far = distance * 200;
  camera.updateProjectionMatrix();
  camera.position.copy(center).add(new THREE.Vector3(1, 0.65, 1).normalize().multiplyScalar(distance));
  controls.target.copy(center);
  controls.update();
  state.home = { position: camera.position.clone(), target: center.clone() };
}

function resetCamera() {
  if (!state.home) return fit();
  camera.position.copy(state.home.position);
  controls.target.copy(state.home.target);
  controls.update();
}

// ---------------- Names, numbers and messages ----------------

/** The facts shown under each name; a value that differs from the other side is highlighted. */
function factsOf(side) {
  const facts = [{ key: 'format', text: side.file.format.toUpperCase() }];
  if (side.file.size) facts.push({ key: 'file', text: side.file.size });
  const m = side.measure;
  if (m) {
    facts.push(
      { key: 'vertices', text: `${formatNumber(m.vertices)} vertices` },
      { key: 'triangles', text: `${formatNumber(m.triangles)} triangles` },
      { key: 'materials', text: `${formatNumber(m.materials)} material${m.materials === 1 ? '' : 's'}` },
      { key: 'textures', text: `${formatNumber(m.textures)} texture${m.textures === 1 ? '' : 's'}` },
      { key: 'size', text: `${formatLength(m.size.x)} × ${formatLength(m.size.y)} × ${formatLength(m.size.z)} units` });
  }
  return facts;
}

function showPanels() {
  const facts = sides.map(factsOf);
  const bothLoaded = sides.every(s => s.measure);
  sides.forEach((side, i) => {
    $(`name${i}`).textContent = side.file.name;
    $(`name${i}`).title = side.file.name;
    const other = facts[1 - i];
    const list = $(`stats${i}`);
    list.replaceChildren();
    facts[i].forEach((fact, n) => {
      if (n > 0) list.append(' · ');
      const span = document.createElement('span');
      span.textContent = fact.text;
      const match = other.find(f => f.key === fact.key);
      if (bothLoaded && match && match.text !== fact.text) {
        span.className = 'changed';
        span.title = 'Different from the other model';
      }
      list.append(span);
    });

    const overlay = $(`overlay${i}`);
    overlay.classList.toggle('hidden', !side.message);
    if (side.message) {
      $(`box${i}`).classList.toggle('error', !!side.message.error);
      $(`title${i}`).textContent = side.message.title;
      $(`text${i}`).textContent = side.message.text ?? '';
      $(`hint${i}`).textContent = side.message.hint ?? '';
    }
  });
  document.title = `${sides[0].file.name} ↔ ${sides[1].file.name}`;
}

function showSizeNote() {
  const note = $('sizeNote');
  $('matchButton').classList.toggle('on', state.match);
  const [left, right] = sides;
  let text = state.match ? 'Match size: both models scaled to fill the view' : 'Real size: shown at their true size relative to each other';
  if (left.measure && right.measure) {
    const extent = (s) => Math.max(s.measure.size.x, s.measure.size.y, s.measure.size.z);
    const ratio = extent(right) / Math.max(1e-9, extent(left));
    text += Math.abs(ratio - 1) < 0.005 ? ' · same size' : ` · right is ${ratio >= 10 || ratio < 0.1 ? ratio.toPrecision(2) : ratio.toFixed(2)}× the left`;
  }
  note.textContent = text;
}

// ---------------- Loading ----------------

async function loadSide(side) {
  side.message = { title: 'Loading model…', text: side.file.name, hint: side.file.size };
  showPanels();
  try {
    const url = modelUrlFor(side.file.path);
    const { object } = await loadModelFile(url, side.file.format, fraction => {
      if (side.message && !side.message.error) {
        side.message.hint = `${Math.round(fraction * 100)}%`;
        showPanels();
      }
    });
    removeModelLights(object);
    // Measured before it goes into its holder, so the numbers are the model's own.
    side.box = new THREE.Box3().setFromObject(object);
    if (side.box.isEmpty()) throw new Error('This file contains nothing to show.');
    side.radius = side.box.getBoundingSphere(new THREE.Sphere()).radius || 1;
    side.measure = measureModel(object);
    side.holder.add(object);
    side.object = object;
    side.message = null;
    if (state.wireframe) applyWireframe();
  } catch (error) {
    const message = error?.message ?? String(error);
    side.message = { title: "This model can't be shown", text: message, error: true,
      hint: side.file.format === 'fbx' ? 'FBX support is best effort — very old or ASCII FBX files often fail.' : '' };
    post({ type: 'error', message: `${side.file.name}: ${message}` });
  }
  placeModels();
  fit();
  showPanels();
}

// ---------------- Controls ----------------

const actions = {
  reset: resetCamera,
  fit,
  match: () => { state.match = !state.match; placeModels(); fit(); },
  wireframe: () => { state.wireframe = !state.wireframe; applyWireframe(); },
  grid: () => {
    state.grid = !state.grid;
    for (const side of sides) if (side.grid) side.grid.visible = state.grid;
    $('gridButton').classList.toggle('on', state.grid);
  },
  background: () => { state.background = (state.background + 1) % BACKGROUNDS.length; applyBackground(); },
  light: () => { state.light = (state.light + 1) % LIGHTS.length; applyLights(); },
  swap: () => { sides.reverse(); showPanels(); showSizeNote(); },
  close: () => post({ type: 'close' }),
};

for (const button of document.querySelectorAll('[data-action]'))
  button.addEventListener('click', () => { actions[button.dataset.action](); renderer.domElement.focus(); });

window.addEventListener('keydown', event => {
  if (event.ctrlKey || event.altKey || event.metaKey) return;
  const map = { r: 'reset', f: 'fit', '0': 'fit', m: 'match', w: 'wireframe', g: 'grid', b: 'background', l: 'light', s: 'swap', Escape: 'close' };
  const action = map[event.key.length === 1 ? event.key.toLowerCase() : event.key];
  if (!action) return;
  event.preventDefault();
  actions[action]();
});

window.addEventListener('contextmenu', event => event.preventDefault());
$('gridButton').classList.toggle('on', state.grid);
applyBackground();
applyLights();
showSizeNote();
showPanels();
Promise.all(sides.map(loadSide)).then(() => post({ type: 'loaded' }));
