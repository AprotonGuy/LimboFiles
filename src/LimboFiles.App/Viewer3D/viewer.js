// LIMBOFILES 3D viewer — read-only preview of GLB / glTF / OBJ (+MTL) / STL / FBX.
// Everything runs locally; model files come only from https://model.limbofiles/ (served by LIMBOFILES),
// every other network request is blocked by the host and by this page's Content-Security-Policy.
// Nothing is ever written back: materials are only changed in memory (wireframe).

import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { DRACOLoader } from 'three/addons/loaders/DRACOLoader.js';
import { OBJLoader } from 'three/addons/loaders/OBJLoader.js';
import { MTLLoader } from 'three/addons/loaders/MTLLoader.js';
import { STLLoader } from 'three/addons/loaders/STLLoader.js';
import { FBXLoader } from 'three/addons/loaders/FBXLoader.js';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import { MeshoptDecoder } from 'three/addons/libs/meshopt_decoder.module.js';

const MODEL_BASE = 'https://model.limbofiles/';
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

const BACKGROUNDS = [
  { name: 'Dark', color: 0x070109, grid: [0x729AA1, 0x2E3850] },
  { name: 'Deep', color: 0x1E182E, grid: [0x729AA1, 0x3D4C63] },
  { name: 'Slate', color: 0x2E3850, grid: [0xCAEBE0, 0x5A7480] },
  { name: 'Light', color: 0xE8F5F0, grid: [0x446077, 0xB4C8C6] },
];
const LIGHTS = ['Studio', 'Neutral', 'Dramatic'];

const state = {
  background: Math.max(0, BACKGROUNDS.findIndex(b => b.name === params.get('bg'))),
  light: Math.max(0, LIGHTS.indexOf(params.get('light') ?? 'Studio')),
  wireframe: false,
  grid: true,
  home: null,
};

// ---------------- Scene ----------------

let renderer;
try {
  renderer = new THREE.WebGLRenderer({ antialias: true });
} catch (error) {
  showMessage('3D graphics are not available', 'Windows did not provide hardware 3D acceleration (WebGL) for the viewer.', true);
  throw error;
}
renderer.setPixelRatio(window.devicePixelRatio);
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
  const stage = $('stage');
  const width = Math.max(1, stage.clientWidth), height = Math.max(1, stage.clientHeight);
  renderer.setSize(width, height, false);
  camera.aspect = width / height;
  camera.updateProjectionMatrix();
}
new ResizeObserver(resize).observe($('stage'));

renderer.setAnimationLoop(() => {
  controls.update();
  renderer.render(scene, camera);
});

function applyBackground() {
  const bg = BACKGROUNDS[state.background];
  scene.background = new THREE.Color(bg.color);
  if (grid) buildGrid(state.gridSize, grid.position.y);
  $('bgButton').textContent = `Background: ${bg.name}`;
  post({ type: 'setting', background: bg.name });
}

function applyLights() {
  lights.clear();
  const preset = LIGHTS[state.light];
  if (preset === 'Studio') {
    scene.environment = environment;
    scene.environmentIntensity = 1;
    const key = new THREE.DirectionalLight(0xffffff, 1.6);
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
    const rim = new THREE.DirectionalLight(0xCAEBE0, 2.0);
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

const modelUrl = MODEL_BASE + model.path.split('/').map(encodeURIComponent).join('/');

function loadModel() {
  return new Promise((resolve, reject) => {
    const progress = (event) => {
      if (event.lengthComputable && event.total > 0)
        $('loadingHint').textContent = `${Math.round(event.loaded / event.total * 100)}%`;
    };
    switch (model.format) {
      case 'glb':
      case 'gltf': {
        const draco = new DRACOLoader().setDecoderPath('./vendor/addons/libs/draco/gltf/');
        const loader = new GLTFLoader().setDRACOLoader(draco).setMeshoptDecoder(MeshoptDecoder);
        loader.load(modelUrl, gltf => gltf.scene ? resolve({ object: gltf.scene, animations: gltf.animations }) : reject(new Error('This glTF file contains no scene to show.')), progress, reject);
        break;
      }
      case 'obj':
        loadObj().then(resolve, reject);
        break;
      case 'stl':
        new STLLoader().load(modelUrl, geometry => {
          geometry.computeVertexNormals();
          const material = new THREE.MeshStandardMaterial({
            color: geometry.hasColors ? 0xffffff : 0x9FC3C4, vertexColors: !!geometry.hasColors, roughness: 0.55, metalness: 0.05,
          });
          const mesh = new THREE.Mesh(geometry, material);
          mesh.rotation.x = -Math.PI / 2; // STL files are usually Z-up (3D printing)
          resolve({ object: mesh, animations: [] });
        }, progress, reject);
        break;
      case 'fbx':
        new FBXLoader().load(modelUrl, object => resolve({ object, animations: object.animations ?? [] }), progress, reject);
        break;
      case 'blend':
        reject(new Error('Blender (.blend) files can\'t be previewed here — no viewer outside Blender reads them reliably. Use Open to view it in Blender.'));
        break;
      default:
        reject(new Error(`.${model.format} files can't be shown in the 3D viewer.`));
    }
  });
}

/** OBJ: read the text first to find its .mtl (materials + textures), then build the model. */
async function loadObj() {
  const response = await fetch(modelUrl);
  if (!response.ok) throw new Error('The model file could not be read.');
  const text = await response.text();
  const loader = new OBJLoader();
  const mtlName = /^\s*mtllib\s+(.+?)\s*$/m.exec(text)?.[1];
  if (mtlName) {
    try {
      const mtlUrl = new URL(mtlName.replace(/\\/g, '/'), modelUrl).href;
      const materials = await new MTLLoader().setResourcePath(new URL('.', mtlUrl).href).loadAsync(mtlUrl);
      materials.preload();
      loader.setMaterials(materials);
    } catch {
      // Without its .mtl the model still shows, in a neutral material.
    }
  }
  return { object: loader.parse(text), animations: [] };
}

function collectStats(object, animations) {
  let vertices = 0, triangles = 0, meshes = 0;
  const materials = new Set(), textures = new Set();
  object.traverse(node => {
    if (!node.isMesh) return;
    meshes++;
    const geometry = node.geometry;
    const count = geometry.attributes.position?.count ?? 0;
    vertices += count;
    triangles += geometry.index ? geometry.index.count / 3 : count / 3;
    for (const material of [node.material].flat()) {
      if (!material) continue;
      materials.add(material);
      for (const value of Object.values(material)) if (value?.isTexture) textures.add(value);
    }
  });
  const size = new THREE.Box3().setFromObject(object).getSize(new THREE.Vector3());
  const number = (n) => Math.round(n).toLocaleString();
  const dim = (n) => (Math.abs(n) >= 100 ? n.toFixed(0) : n.toFixed(2));
  return {
    Format: model.format.toUpperCase(),
    'File size': model.size,
    Dimensions: `${dim(size.x)} × ${dim(size.y)} × ${dim(size.z)} units`,
    Vertices: number(vertices),
    Triangles: number(triangles),
    Meshes: number(meshes),
    Materials: number(materials.size),
    Textures: number(textures.size),
    Animations: number(animations?.length ?? 0),
    stats: { vertices, triangles, meshes, materials: materials.size, textures: textures.size },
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
    content.add(object);
    const box = new THREE.Box3().setFromObject(object);
    const size = box.getSize(new THREE.Vector3());
    // Put the grid under the model.
    buildGrid(Math.max(size.x, size.z, 1) * 2.5, box.min.y);
    fit();
    const info = collectStats(object, animations);
    showInfo(info);
    $('overlay').classList.add('hidden');
    post({ type: 'loaded', ...info.stats });
  } catch (error) {
    const message = error?.message ?? String(error);
    showMessage("This model can't be shown", message, true,
      model.format === 'fbx' ? 'FBX support is best effort — very old or ASCII FBX files often fail. Use Open to view it in Blender.' : '');
    post({ type: 'error', message });
  }
}

// ---------------- Controls ----------------

const actions = {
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
  close: () => post({ type: 'close' }),
};

for (const button of document.querySelectorAll('[data-action]'))
  button.addEventListener('click', () => { actions[button.dataset.action](); renderer.domElement.focus(); });

window.addEventListener('keydown', event => {
  const map = { r: 'reset', f: 'fit', '0': 'fit', w: 'wireframe', g: 'grid', b: 'background', l: 'light', i: 'info',
    F11: 'fullscreen', Escape: 'close', ArrowLeft: 'previous', ArrowRight: 'next' };
  const action = map[event.key.length === 1 ? event.key.toLowerCase() : event.key];
  if (!action) return;
  event.preventDefault();
  actions[action]();
});

window.addEventListener('contextmenu', event => event.preventDefault());
$('gridButton').classList.add('on');
start();
