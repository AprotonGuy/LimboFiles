// LIMBOFILES 3D viewer — read-only preview of GLB / glTF / OBJ (+MTL) / STL / FBX / DAE (Collada) / PLY.
// Everything runs locally; model files come only from https://model.limbofiles/ (served by LIMBOFILES),
// every other network request is blocked by the host and by this page's Content-Security-Policy.
// Nothing is ever written back: materials are only changed in memory (wireframe).

import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import { loadModelFile, modelUrlFor, removeModelLights, dropMissingTextures, measureModel, formatNumber, formatLength } from './loaders.js';

const params = new URLSearchParams(location.search);
const model = {
  path: params.get('model') ?? '',
  format: (params.get('format') ?? '').toLowerCase(),
  name: params.get('name') ?? '',
  size: params.get('size') ?? '',
  index: params.get('index') ?? '',
  count: params.get('count') ?? '',
};

const host = window.chrome?.webview;
const post = (message) => host?.postMessage(message);
const $ = (id) => document.getElementById(id);

// Neutral greys like the rest of LIMBOFILES (older saved names such as "Slate" fall back to Grey).
const BACKGROUNDS = [
  { name: 'Grey', color: 0x262628, grid: [0x6E6E74, 0x3A3A3E] },
  { name: 'Dark', color: 0x121213, grid: [0x55555B, 0x2A2A2D] },
  { name: 'Light', color: 0xD9D9DC, grid: [0x7E7E84, 0xBDBDC2] },
];
const LIGHTS = ['Studio', 'Neutral', 'Dramatic'];

// thumb=1: LIMBOFILES renders a tile picture in a hidden window (no interface, transparent background).
const THUMB_MODE = params.get('thumb') === '1';
const THUMB_WIDTH = 480, THUMB_HEIGHT = 360;
// view | auto: whether the library tile uses a view the user picked; absent: no tile to set (section hidden).
let thumbChoice = params.get('thumbnail');

const state = {
  background: Math.max(0, BACKGROUNDS.findIndex(b => b.name === params.get('bg'))),
  light: Math.max(0, LIGHTS.indexOf(params.get('light') ?? 'Studio')),
  wireframe: false,
  grid: !THUMB_MODE,
  home: null,
};

// ---------------- Scene ----------------

let renderer;
try {
  // alpha: tile pictures are rendered on a transparent background (the viewer itself always paints one).
  renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true });
} catch (error) {
  if (THUMB_MODE) post({ type: 'error', message: 'WebGL is not available.' });
  showMessage('3D graphics are not available', 'Windows did not provide hardware 3D acceleration (WebGL) for the viewer.', true);
  throw error;
}
if (THUMB_MODE) document.body.classList.add('thumb');
renderer.setPixelRatio(THUMB_MODE ? 1 : window.devicePixelRatio);
renderer.outputColorSpace = THREE.SRGBColorSpace;
renderer.toneMapping = THREE.ACESFilmicToneMapping;
$('stage').appendChild(renderer.domElement);

const scene = new THREE.Scene();
const camera = new THREE.PerspectiveCamera(45, 1, 0.01, 1000);
const controls = new OrbitControls(camera, renderer.domElement); // left: rotate · wheel: zoom · right: pan
controls.enableDamping = true;
controls.screenSpacePanning = true;

const pmrem = new THREE.PMREMGenerator(renderer);
const environment = pmrem.fromScene(new RoomEnvironment(), 0.04).texture;
const lights = new THREE.Group();
scene.add(lights);

let grid = null;
const content = new THREE.Group();
scene.add(content);

function resize() {
  if (THUMB_MODE) {
    renderer.setSize(THUMB_WIDTH, THUMB_HEIGHT, false);
    camera.aspect = THUMB_WIDTH / THUMB_HEIGHT;
    camera.updateProjectionMatrix();
    return;
  }
  const stage = $('stage');
  const width = Math.max(1, stage.clientWidth), height = Math.max(1, stage.clientHeight);
  renderer.setSize(width, height, false);
  camera.aspect = width / height;
  camera.updateProjectionMatrix();
}
resize();
if (!THUMB_MODE) {
  new ResizeObserver(resize).observe($('stage'));
  renderer.setAnimationLoop(() => {
    controls.update();
    renderer.render(scene, camera);
  });
}

// Textures (FBX, OBJ+MTL) keep arriving after the model itself: tile pictures wait until loading is idle.
let pendingLoads = 0;
THREE.DefaultLoadingManager.onStart = () => { pendingLoads++; };
THREE.DefaultLoadingManager.onLoad = () => { pendingLoads = 0; dropMissingTextures(content); };
THREE.DefaultLoadingManager.onError = () => {};

async function waitForTextures(timeoutMs) {
  const until = Date.now() + timeoutMs;
  await new Promise(r => setTimeout(r, 50));
  while (pendingLoads > 0 && Date.now() < until) await new Promise(r => setTimeout(r, 100));
}

/** One picture of the scene at tile size, on a transparent background, without the grid. PNG data URL. */
function capturePicture() {
  const previous = { background: scene.background, grid: grid?.visible, ratio: renderer.getPixelRatio(), aspect: camera.aspect };
  scene.background = null;
  if (grid) grid.visible = false;
  renderer.setPixelRatio(1);
  renderer.setSize(THUMB_WIDTH, THUMB_HEIGHT, false);
  camera.aspect = THUMB_WIDTH / THUMB_HEIGHT;
  camera.updateProjectionMatrix();
  renderer.render(scene, camera);
  const data = renderer.domElement.toDataURL('image/png');
  scene.background = previous.background;
  if (grid) grid.visible = previous.grid;
  if (!THUMB_MODE) {
    renderer.setPixelRatio(previous.ratio);
    resize();
  }
  return data;
}

function applyBackground() {
  const bg = BACKGROUNDS[state.background];
  scene.background = THUMB_MODE ? null : new THREE.Color(bg.color);
  if (grid) buildGrid(state.gridSize, grid.position.y);
  $('bgButton').textContent = `Background: ${bg.name}`;
  post({ type: 'setting', background: bg.name });
}

function applyLights() {
  lights.clear();
  const preset = LIGHTS[state.light];
  if (preset === 'Studio') {
    scene.environment = environment;
    // Tuned so a surface shows about its own colour on the lit side (was 1 / 1.6: colours came out pale).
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
  $('lightButton').textContent = `Light: ${preset}`;
  post({ type: 'setting', light: preset });
}

function applyWireframe() {
  content.traverse(object => {
    if (!object.isMesh) return;
    for (const material of [object.material].flat()) if (material) material.wireframe = state.wireframe;
  });
  $('wireButton').classList.toggle('on', state.wireframe);
}

function buildGrid(size, y = 0) {
  if (grid) { scene.remove(grid); grid.geometry.dispose(); grid.material.dispose(); }
  state.gridSize = size;
  const [center, lines] = BACKGROUNDS[state.background].grid;
  grid = new THREE.GridHelper(size, 20, center, lines);
  grid.position.y = y;
  grid.material.transparent = true;
  grid.material.opacity = 0.55;
  grid.visible = state.grid;
  scene.add(grid);
}

function fit() {
  const box = new THREE.Box3().setFromObject(content);
  if (box.isEmpty()) return;
  const center = box.getCenter(new THREE.Vector3());
  // Bounding sphere (corners included) and the narrower of the vertical/horizontal field of view.
  const radius = box.getBoundingSphere(new THREE.Sphere()).radius || 1;
  const vertical = THREE.MathUtils.degToRad(camera.fov);
  const horizontal = 2 * Math.atan(Math.tan(vertical / 2) * camera.aspect);
  const distance = radius / Math.sin(Math.min(vertical, horizontal) / 2) * 1.08;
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

// ---------------- Loading ----------------

const modelUrl = modelUrlFor(model.path);

function loadModel() {
  return loadModelFile(modelUrl, model.format, fraction => { $('loadingHint').textContent = `${Math.round(fraction * 100)}%`; });
}

function collectStats(object, animations) {
  const m = measureModel(object);
  return {
    Format: model.format.toUpperCase(),
    'File size': model.size,
    Dimensions: `${formatLength(m.size.x)} × ${formatLength(m.size.y)} × ${formatLength(m.size.z)} units`,
    Vertices: formatNumber(m.vertices),
    Triangles: formatNumber(m.triangles),
    Meshes: formatNumber(m.meshes),
    Materials: formatNumber(m.materials),
    Textures: formatNumber(m.textures),
    Animations: formatNumber(animations?.length ?? 0),
    stats: { vertices: m.vertices, triangles: m.triangles, meshes: m.meshes, materials: m.materials, textures: m.textures },
  };
}

function showInfo(info) {
  $('name').textContent = model.name;
  const list = $('details');
  list.replaceChildren();
  for (const [key, value] of Object.entries(info)) {
    if (key === 'stats' || value === '') continue;
    const dt = document.createElement('dt'); dt.textContent = key;
    const dd = document.createElement('dd'); dd.textContent = value;
    list.append(dt, dd);
  }
}

function showMessage(title, text, isError, hint) {
  $('overlay').classList.remove('hidden');
  $('overlayBox').classList.toggle('error', !!isError);
  $('overlayTitle').textContent = title;
  $('overlayText').textContent = text;
  $('loadingHint').textContent = hint ?? '';
}

async function start() {
  $('counter').textContent = model.count > 1 ? `${model.index} / ${model.count}` : '';
  $('name').textContent = model.name;
  document.title = model.name;
  applyBackground();
  applyLights();
  showMessage('Loading model…', model.name, false, model.size);
  try {
    const { object, animations } = await loadModel();
    removeModelLights(object);
    content.add(object);
    const box = new THREE.Box3().setFromObject(object);
    const size = box.getSize(new THREE.Vector3());
    // Put the grid under the model.
    buildGrid(Math.max(size.x, size.z, 1) * 2.5, box.min.y);
    fit();
    if (THUMB_MODE) {
      await waitForTextures(10000);
      renderer.render(scene, camera); // first frame uploads textures
      post({ type: 'thumbnail', data: capturePicture() });
      return;
    }
    const info = collectStats(object, animations);
    showInfo(info);
    showThumbState();
    $('overlay').classList.add('hidden');
    post({ type: 'loaded', ...info.stats });
  } catch (error) {
    const message = error?.message ?? String(error);
    if (THUMB_MODE) {
      post({ type: 'error', message });
      return;
    }
    showMessage("This model can't be shown", message, true,
      model.format === 'fbx' ? 'FBX support is best effort — very old or ASCII FBX files often fail. Use Open to view it in Blender.' : '');
    post({ type: 'error', message });
  }
}

// ---------------- Library thumbnail ----------------

function showThumbState() {
  const section = $('thumbSection');
  section.classList.toggle('hidden', !thumbChoice);
  $('thumbState').textContent = thumbChoice === 'view'
    ? 'The library tile shows a view you picked.'
    : 'Made automatically (front, three-quarter view).';
  $('autoThumbButton').style.display = thumbChoice === 'view' ? '' : 'none';
}

let toastTimer = 0;
function toast(text) {
  const element = $('toast');
  element.textContent = text;
  element.classList.add('show');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => element.classList.remove('show'), 2600);
}

function useViewAsThumbnail() {
  if (!thumbChoice || content.children.length === 0) return;
  post({ type: 'thumbnail', data: capturePicture() });
  thumbChoice = 'view';
  showThumbState();
  toast('Thumbnail updated — the tile in your library now shows this view.');
}

function automaticThumbnail() {
  if (thumbChoice !== 'view') return;
  post({ type: 'thumbnailReset' });
  thumbChoice = 'auto';
  showThumbState();
  toast('The tile goes back to the automatic picture.');
}

// ---------------- Controls ----------------

const actions = {
  useView: useViewAsThumbnail,
  autoThumb: automaticThumbnail,
  reset: resetCamera,
  fit,
  wireframe: () => { state.wireframe = !state.wireframe; applyWireframe(); },
  grid: () => { state.grid = !state.grid; if (grid) grid.visible = state.grid; $('gridButton').classList.toggle('on', state.grid); },
  background: () => { state.background = (state.background + 1) % BACKGROUNDS.length; applyBackground(); },
  light: () => { state.light = (state.light + 1) % LIGHTS.length; applyLights(); },
  info: () => { $('info').classList.toggle('hidden'); $('app').classList.toggle('no-info'); resize(); },
  fullscreen: () => post({ type: 'fullscreen' }),
  previous: () => post({ type: 'previous' }),
  next: () => post({ type: 'next' }),
  open: () => post({ type: 'open' }),
  compare: () => {
    // LIMBOFILES opens its menu just above the button (or above the toolbar when C was pressed).
    const r = document.querySelector('[data-action="compare"]').getBoundingClientRect();
    post({ type: 'compare', x: r.left, y: r.top, width: r.width, height: r.height });
  },
  close: () => post({ type: 'close' }),
};

for (const button of document.querySelectorAll('[data-action]'))
  button.addEventListener('click', () => { actions[button.dataset.action](); renderer.domElement.focus(); });

window.addEventListener('keydown', event => {
  const map = { r: 'reset', f: 'fit', '0': 'fit', w: 'wireframe', g: 'grid', b: 'background', l: 'light', i: 'info', t: 'useView', c: 'compare',
    F11: 'fullscreen', Escape: 'close', ArrowLeft: 'previous', ArrowRight: 'next' };
  const action = map[event.key.length === 1 ? event.key.toLowerCase() : event.key];
  if (!action) return;
  event.preventDefault();
  actions[action]();
});

window.addEventListener('contextmenu', event => event.preventDefault());
$('gridButton').classList.toggle('on', state.grid);
start();
