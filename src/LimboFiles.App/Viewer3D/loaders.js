// LIMBOFILES 3D — model loading shared by the viewer (viewer.js) and the side-by-side compare (compare.js).
// Read-only: materials are only rebuilt in memory, nothing is ever written back.

import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { DRACOLoader } from 'three/addons/loaders/DRACOLoader.js';
import { OBJLoader } from 'three/addons/loaders/OBJLoader.js';
import { MTLLoader } from 'three/addons/loaders/MTLLoader.js';
import { STLLoader } from 'three/addons/loaders/STLLoader.js';
import { FBXLoader } from 'three/addons/loaders/FBXLoader.js';
import { ColladaLoader } from 'three/addons/loaders/ColladaLoader.js';
import { PLYLoader } from 'three/addons/loaders/PLYLoader.js';
import { MeshoptDecoder } from 'three/addons/libs/meshopt_decoder.module.js';

export const MODEL_BASE = 'https://model.limbofiles/';

/** URL of a model file served by LIMBOFILES ("folder/name.obj" → https://model.limbofiles/folder/name.obj). */
export function modelUrlFor(path) {
  return MODEL_BASE + path.split('/').map(encodeURIComponent).join('/');
}

/** Loads one model: resolves { object, animations }; rejects with a readable message. */
export function loadModelFile(url, format, onProgress) {
  return new Promise((resolve, reject) => {
    const progress = (event) => {
      if (onProgress && event.lengthComputable && event.total > 0) onProgress(event.loaded / event.total);
    };
    switch (format) {
      case 'glb':
      case 'gltf': {
        const draco = new DRACOLoader().setDecoderPath('./vendor/addons/libs/draco/gltf/');
        const loader = new GLTFLoader().setDRACOLoader(draco).setMeshoptDecoder(MeshoptDecoder);
        loader.load(url, gltf => gltf.scene ? resolve({ object: gltf.scene, animations: gltf.animations }) : reject(new Error('This glTF file contains no scene to show.')), progress, reject);
        break;
      }
      case 'obj':
        loadObj(url).then(resolve, reject);
        break;
      case 'stl':
        new STLLoader().load(url, geometry => {
          geometry.computeVertexNormals();
          const material = new THREE.MeshStandardMaterial({
            color: geometry.hasColors ? 0xffffff : 0xB4B4BA, vertexColors: !!geometry.hasColors, roughness: 0.55, metalness: 0.05,
          });
          const mesh = new THREE.Mesh(geometry, material);
          mesh.rotation.x = -Math.PI / 2; // STL files are usually Z-up (3D printing)
          resolve({ object: mesh, animations: [] });
        }, progress, reject);
        break;
      case 'fbx':
        new FBXLoader().load(url, object => resolve({ object, animations: object.animations ?? [] }), progress, reject);
        break;
      case 'dae':
        // Collada: textures next to the file are found like OBJ's; Z-up files are turned upright by the loader.
        new ColladaLoader().load(url, collada => {
          if (!collada?.scene) return reject(new Error('This Collada file contains no scene to show.'));
          toStandardMaterials(collada.scene);
          resolve({ object: collada.scene, animations: collada.scene.animations ?? [] });
        }, progress, reject);
        break;
      case 'ply':
        new PLYLoader().load(url, geometry => {
          if (!geometry.hasAttribute('normal')) geometry.computeVertexNormals();
          const colours = geometry.hasAttribute('color');
          const material = new THREE.MeshStandardMaterial({
            color: colours ? 0xffffff : 0xB4B4BA, vertexColors: colours, roughness: 0.55, metalness: 0.05,
          });
          // A PLY with faces is a mesh; without faces it is a point cloud (e.g. a 3D scan).
          const object = geometry.index !== null
            ? new THREE.Mesh(geometry, material)
            : new THREE.Points(geometry, new THREE.PointsMaterial({ size: 2, sizeAttenuation: false, vertexColors: colours, color: colours ? 0xffffff : 0xB4B4BA }));
          resolve({ object, animations: [] });
        }, progress, reject);
        break;
      case 'blend':
        reject(new Error('Blender (.blend) files can\'t be previewed here — no viewer outside Blender reads them reliably. Use Open to view it in Blender.'));
        break;
      default:
        reject(new Error(`.${format} files can't be shown in the 3D viewer.`));
    }
  });
}

/**
 * Collada files use old-style Lambert/Phong (or, without a material, flat magenta) materials, which the
 * viewer's studio lighting washes out to white. Rebuild them as the same physically based material the
 * other formats use, keeping colour, textures, transparency and vertex colours.
 */
function toStandardMaterials(root) {
  const converted = new Map();
  const convert = (material) => {
    if (!material || material.isMeshStandardMaterial) return material;
    if (converted.has(material)) return converted.get(material);
    const fallback = material.isMeshBasicMaterial || material.name === THREE.Loader.DEFAULT_MATERIAL_NAME;
    const standard = new THREE.MeshStandardMaterial({
      name: material.name,
      color: fallback ? 0xB4B4BA : (material.color ?? new THREE.Color(0xffffff)),
      map: material.map ?? null,
      normalMap: material.normalMap ?? null,
      alphaMap: material.alphaMap ?? null,
      emissive: material.emissive ?? new THREE.Color(0x000000),
      emissiveMap: material.emissiveMap ?? null,
      transparent: material.transparent,
      opacity: material.opacity,
      side: material.side,
      vertexColors: material.vertexColors,
      roughness: material.isMeshPhongMaterial ? Math.max(0.25, 1 - Math.sqrt(material.shininess ?? 30) / 12) : 0.7,
      metalness: 0,
    });
    converted.set(material, standard);
    return standard;
  };
  root.traverse(node => {
    if (!node.isMesh) return;
    node.material = Array.isArray(node.material) ? node.material.map(convert) : convert(node.material);
  });
}

/** OBJ: read the text first to find its .mtl (materials + textures), then build the model. */
async function loadObj(url) {
  const response = await fetch(url);
  if (!response.ok) throw new Error('The model file could not be read.');
  const text = await response.text();
  const loader = new OBJLoader();
  const mtlName = /^\s*mtllib\s+(.+?)\s*$/m.exec(text)?.[1];
  if (mtlName) {
    try {
      const mtlUrl = new URL(mtlName.replace(/\\/g, '/'), url).href;
      const materials = await new MTLLoader().setResourcePath(new URL('.', mtlUrl).href).loadAsync(mtlUrl);
      materials.preload();
      loader.setMaterials(materials);
    } catch {
      // Without its .mtl the model still shows, in a neutral material.
    }
  }
  return { object: loader.parse(text), animations: [] };
}

/**
 * A texture that could not be found (e.g. a .dae or .fbx stored without its image files) has no picture and
 * would paint its material black. Once all loading is done, such textures are removed so the model shows
 * in its plain material colour instead.
 */
export function dropMissingTextures(root) {
  root.traverse(node => {
    for (const material of [node.material ?? []].flat()) {
      let changed = false;
      for (const [key, value] of Object.entries(material)) {
        if (value?.isTexture && !value.image && !value.isRenderTargetTexture) {
          material[key] = null;
          changed = true;
        }
      }
      if (changed) material.needsUpdate = true;
    }
  });
}

/**
 * Lamps saved in the model file (Blender's default 1000 W point light in a .dae or .fbx, glTF punctual lights)
 * would add to the viewer's own light presets and wash the model out to white. The viewer lights the model itself.
 */
export function removeModelLights(root) {
  const lamps = [];
  root.traverse(node => { if (node.isLight) lamps.push(node); });
  for (const lamp of lamps) {
    lamp.removeFromParent();
    lamp.dispose?.();
  }
}

/** Counts of what a model is made of, plus its bounding-box size. */
export function measureModel(object) {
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
  return { vertices, triangles, meshes, materials: materials.size, textures: textures.size, size };
}

export const formatNumber = (n) => Math.round(n).toLocaleString();
export const formatLength = (n) => (Math.abs(n) >= 100 ? n.toFixed(0) : n.toFixed(2));
