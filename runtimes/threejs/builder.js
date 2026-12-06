import * as THREE from './vendor/three.module.min.js';
import {validateUil} from './uil-loader.js';
import {validatedBindingAnalysis} from './binding-analysis.js';
import {bindingKeys, resolveBinding, parseColor, createBackgroundPool, absoluteLayout, clickEvent, sliceAxis, textLayout} from './bindings.js';

function reportDiagnostic({kind, id, url, error, event}) {
  if (kind === 'image') console.warn('UIL 이미지 로드 실패:', url, error);
  else if (kind === 'unsupported-event') console.warn('UIL에서 지원하지 않는 이벤트:', event, id);
  else console.warn('UIL 텍스트가 영역을 벗어나 잘린다:', id);
}

function resolveAsset(path, basePath) {
  const base = new URL(basePath || '.', document.baseURI);
  return new URL(path, base.href.endsWith('/') ? base : new URL(base.href + '/')).href;
}

const wrapperFields = new Set(['id', 'kind', 'layout', 'style', 'children']);
const layoutFields = new Set(['x', 'y', 'width', 'height']);
const emptyStyleFields = new Set();

function hasOnlyPlainFields(value, allowed) {
  const prototype = Object.getPrototypeOf(value);
  return (prototype === Object.prototype || prototype === null)
    && Reflect.ownKeys(value).every(key => allowed.has(key));
}

function isStaticWrapper(node) {
  return node.kind === 'panel'
    && node.children?.length > 0
    && hasOnlyPlainFields(node, wrapperFields)
    && hasOnlyPlainFields(node.layout, layoutFields)
    && (node.style == null || hasOnlyPlainFields(node.style, emptyStyleFields));
}

export function buildUil(doc, options = {}) {
  validateUil(doc);
  const {width, height} = doc.viewport;
  const root = new THREE.Group();
  const geometry = new THREE.PlaneGeometry(1, 1);
  const resources = new Set([geometry]);
  const meshes = new Set();
  const objects = new Map();
  const deferredWrappers = new Map();
  const dependencies = new Map();
  const compiledBindings = options.bindingAnalysis == null ? null : validatedBindingAnalysis(doc, options.bindingAnalysis);
  const targets = [];
  const loader = new THREE.TextureLoader();
  const diagnostic = options.onDiagnostic ?? reportDiagnostic;
  const asset = options.resolveAsset ?? (path => resolveAsset(path, options.assetBase));
  const backgroundColor = options.shareStaticBackgrounds === true ? createBackgroundPool() : parseColor;
  let order = 0;
  let disposed = false;
  let state = options.state ?? {};

  function release(resource) {
    if (resources.delete(resource)) resource.dispose();
  }

  function dispose() {
    if (disposed) return;
    disposed = true;
    // Disposal listeners can still inspect existing meshes, but cannot create deferred wrappers.
    deferredWrappers.clear();
    root.removeFromParent();
    for (const mesh of meshes) mesh.removeFromParent();
    for (const resource of resources) release(resource);
    meshes.clear();
    targets.length = 0;
    objects.clear();
    dependencies.clear();
    state = {};
  }

  function clipping({left, top, right, bottom}, parentClipping) {
    const rightPlane = new THREE.Plane(new THREE.Vector3(-1, 0, 0), right);
    const local = [
      new THREE.Plane(new THREE.Vector3(1, 0, 0), -left),
      rightPlane,
      new THREE.Plane(new THREE.Vector3(0, 1, 0), -top),
      new THREE.Plane(new THREE.Vector3(0, -1, 0), bottom),
    ];
    const world = local.map(plane => plane.clone());
    const lastMatrix = new THREE.Matrix4();
    const normalMatrix = new THREE.Matrix3();
    let dirty = false;
    return {
      world: [...(parentClipping?.world ?? []), ...world],
      setWidth(width) {
        const nextRight = left + width;
        if (right === nextRight) return;
        right = nextRight;
        rightPlane.constant = right;
        dirty = true;
      },
      contains(point) {
        return point.x >= left && point.x < right && point.y >= top && point.y < bottom
          && (!parentClipping || parentClipping.contains(point));
      },
      update() {
        parentClipping?.update();
        if (!dirty && lastMatrix.equals(root.matrixWorld)) return;
        dirty = false;
        lastMatrix.copy(root.matrixWorld);
        normalMatrix.getNormalMatrix(lastMatrix);
        world.forEach((plane, index) => plane.copy(local[index]).applyMatrix4(lastMatrix, normalMatrix));
      },
    };
  }

  function makeMesh(meshGeometry, materialOptions, renderOrder, clip) {
    const material = new THREE.MeshBasicMaterial({
      transparent: true, depthTest: false, depthWrite: false, side: THREE.DoubleSide,
      clippingPlanes: clip?.world ?? null,
      ...materialOptions,
    });
    resources.add(meshGeometry);
    resources.add(material);
    if (material.map) resources.add(material.map);
    const mesh = new THREE.Mesh(meshGeometry, material);
    mesh.renderOrder = renderOrder;
    if (clip) mesh.onBeforeRender = clip.update;
    meshes.add(mesh);
    return mesh;
  }

  function makeBackground(id, left, top, w, h, fill, renderOrder, clip) {
    const mesh = makeMesh(geometry, {color: fill.rgb, opacity: fill.opacity}, renderOrder, clip);
    mesh.position.set(left + w / 2, top + h / 2, 0);
    mesh.scale.set(w, h, 1);
    mesh.userData.uilId = id;
    objects.set(id, mesh);
    return mesh;
  }

  function visibleThrough(parent) {
    return !parent || (parent.mesh?.visible ?? parent.visible);
  }

  function add(node, px, py, parent = null, clip = null) {
    const {x: left, y: top, width: w, height: h} = absoluteLayout(node.layout, px, py);
    const backgroundOrder = order++;
    if (options.flattenStaticWrappers === true && parent && isStaticWrapper(node)) {
      // Keep the logical visibility chain and the original paint slot without allocating a render mesh.
      const item = {
        children: [],
        updateVisibility() {
          item.visible = visibleThrough(parent);
          if (item.mesh) item.mesh.visible = item.visible;
          for (const child of item.children) child.updateVisibility();
        },
      };
      parent.children.push(item);
      item.updateVisibility();
      const id = node.id;
      deferredWrappers.set(id, () => {
        const mesh = makeBackground(id, left, top, w, h, parseColor(), backgroundOrder, clip);
        item.mesh = mesh;
        mesh.visible = item.visible;
        root.add(mesh);
      });
      for (const child of node.children) add(child, left, top, item, clip);
      return;
    }

    const fill = backgroundColor(node.style?.background);
    options.onBackgroundDescriptor?.(node.id, fill);
    const mesh = makeBackground(node.id, left, top, w, h, fill, backgroundOrder, clip);
    root.add(mesh);

    for (const name of Object.keys(node.events ?? {})) {
      if (name !== 'click') diagnostic({kind: 'unsupported-event', id: node.id, event: name});
    }
    const event = clickEvent(node);
    if (event) targets.push({mesh, event, clip});
    const item = {mesh, children: [], ownVisible: true};
    if (parent) parent.children.push(item);
    for (const key of compiledBindings ? (compiledBindings.get(node.id) ?? []) : bindingKeys(node.bind)) {
      if (!dependencies.has(key)) dependencies.set(key, new Set());
      dependencies.get(key).add(item);
    }

    if (node.style?.image || node.bind?.image) {
      const imageOrder = order++;
      let imageVersion = 0;
      let lastPath;
      item.setImage = path => {
        if (path === lastPath) return;
        lastPath = path;
        const version = ++imageVersion;
        if (item.image) {
          const image = item.image;
          image.removeFromParent();
          meshes.delete(image);
          release(image.material.map);
          release(image.material);
          release(image.geometry);
          item.image = null;
          item.updateImage = null;
        }
        if (!path) return;

        function loadPath(candidate, fallback) {
          let url;
          function failure(error) {
            if (disposed || version !== imageVersion) return;
            diagnostic({kind: 'image', id: node.id, url: url ?? candidate, error});
            if (fallback && fallback !== candidate && !disposed && version === imageVersion) loadPath(fallback);
          }
          try {
            const resolved = asset(candidate, node.id);
            if (resolved == null) throw new Error('UIL asset resolver declined the path');
            url = String(resolved);
          } catch (error) {
            failure(error);
            return;
          }
          const pending = loader.load(url, texture => {
            if (disposed || version !== imageVersion) {
              release(texture);
              return;
            }
            texture.magFilter = THREE.NearestFilter;
            texture.minFilter = THREE.NearestFilter;
            texture.colorSpace = THREE.SRGBColorSpace;
            const tint = parseColor(node.style?.imageTint, '#ffffff');
            const image = makeMesh(new THREE.BufferGeometry(), {
              map: texture, color: tint.rgb, opacity: tint.opacity,
            }, imageOrder, clip);
            root.add(image);
            image.visible = mesh.visible;
            item.image = image;
            item.updateImage = imageWidth => {
              const [l, t, r, b] = node.style?.imageSlice || [0, 0, 0, 0];
              const sx = sliceAxis(imageWidth, texture.image.width, l, r);
              const sy = sliceAxis(h, texture.image.height, t, b);
              const vertices = [], uvs = [], indices = [];
              for (let row = 0; row < 4; row++) {
                for (let col = 0; col < 4; col++) {
                  vertices.push(left + sx.positions[col], top + sy.positions[row], 0);
                  uvs.push(sx.uv[col], 1 - sy.uv[row]);
                }
              }
              for (let row = 0; row < 3; row++) {
                for (let col = 0; col < 3; col++) {
                  const i = row * 4 + col;
                  indices.push(i, i + 4, i + 1, i + 1, i + 4, i + 5);
                }
              }
              image.geometry.setAttribute('position', new THREE.Float32BufferAttribute(vertices, 3));
              image.geometry.setAttribute('uv', new THREE.Float32BufferAttribute(uvs, 2));
              image.geometry.setIndex(indices);
              image.geometry.computeBoundingSphere();
            };
            item.updateImage(resolveBinding(node, state).width);
            if (item.label) item.drawText(resolveBinding(node, state).text);
            options.onChange?.();
          }, undefined, error => {
            release(pending);
            failure(error);
          });
          resources.add(pending);
        }
        loadPath(path, node.style?.image);
      };
    }

    const text = resolveBinding(node, state).text;
    const insidePreview = left < width + 256 && top < height + 256 && left + w > -256 && top + h > -256;
    if (text != null && w > 0 && h > 0 && (!options.cullTextOutsideViewport || insidePreview)) {
      const canvas = document.createElement('canvas');
      canvas.width = Math.max(1, Math.min(2048, Math.ceil(w)));
      canvas.height = Math.max(1, Math.min(2048, Math.ceil(h)));
      const ctx = canvas.getContext('2d');
      const ink = parseColor(node.style?.color, '#ffffff');
      ctx.fillStyle = ink.rgb;
      ctx.globalAlpha = ink.opacity;
      const size = node.style?.fontSize || 16;
      ctx.font = `${size}px ${options.fontFamily || 'sans-serif'}`;
      const texture = new THREE.CanvasTexture(canvas);
      texture.colorSpace = THREE.SRGBColorSpace;
      texture.flipY = false;
      const label = makeMesh(geometry, {map: texture}, order++, clip);
      root.add(label);
      label.position.copy(mesh.position);
      label.scale.copy(mesh.scale);
      item.label = label;
      let warnedText = null;
      item.drawText = value => {
        ctx.clearRect(0, 0, canvas.width, canvas.height);
        const source = item.image?.material.map?.image;
        const box = textLayout(node, w, h, source?.width, source?.height);
        ctx.save();
        ctx.beginPath();
        ctx.rect(box.left, box.top, box.width, box.height);
        ctx.clip();
        ctx.textAlign = box.align;
        ctx.textBaseline = box.valign === 'middle' ? 'middle' : box.valign === 'bottom' ? 'bottom' : 'top';
        const clipped = Boolean(value) && (ctx.measureText(value).width > box.width || size > box.height);
        if (clipped && warnedText !== value) diagnostic({kind: 'text-clip', id: node.id});
        warnedText = clipped ? value : null;
        ctx.fillText(value ?? '', box.x, box.y);
        ctx.restore();
        texture.needsUpdate = true;
      };
    }

    const ownClip = node.style?.clip ? clipping({left, top, right: left + w, bottom: top + h}, clip) : null;
    item.update = () => {
      const value = resolveBinding(node, state);
      mesh.scale.x = value.width;
      mesh.position.x = left + value.width / 2;
      ownClip?.setWidth(value.width);
      item.setImage?.(value.image);
      item.updateImage?.(value.width);
      item.ownVisible = value.visible;
      if (item.label) {
        item.label.scale.x = value.width;
        item.label.position.x = mesh.position.x;
        if (item.lastText !== value.text) {
          item.drawText(value.text);
          item.lastText = value.text;
        }
      }
    };
    item.updateVisibility = () => {
      mesh.visible = item.ownVisible && visibleThrough(parent);
      if (item.label) item.label.visible = mesh.visible;
      if (item.image) item.image.visible = mesh.visible;
      for (const child of item.children) child.updateVisibility();
    };
    item.update();
    item.updateVisibility();
    const childClip = ownClip ?? clip;
    for (const child of node.children ?? []) add(child, left, top, item, childClip);
  }

  try {
    add(doc.root, 0, 0);
  } catch (error) {
    dispose();
    throw error;
  }

  return {
    root,
    getObjectByUilId(id) {
      const materialize = deferredWrappers.get(id);
      if (materialize) {
        deferredWrappers.delete(id);
        materialize();
      }
      return objects.get(id);
    },
    updateState(snapshot, keys = dependencies.keys()) {
      if (disposed) return;
      state = snapshot;
      const affected = new Set();
      for (const key of keys) {
        for (const item of dependencies.get(key) ?? []) affected.add(item);
      }
      for (const item of affected) item.update();
      for (const item of affected) item.updateVisibility();
    },
    pick(raycaster) {
      for (let parent = root; parent; parent = parent.parent) {
        if (!parent.visible) return null;
      }
      root.updateWorldMatrix(true, true);
      const inverse = root.matrixWorld.clone().invert();
      const local = new THREE.Vector3();
      let best = null;
      for (const target of targets) {
        const {mesh, clip} = target;
        if (!mesh.visible || (best && best.mesh.renderOrder >= mesh.renderOrder)) continue;
        if (raycaster.intersectObject(mesh, false).some(hit => {
          if (!clip) return true;
          // Mesh raycasting rounds through mesh space. Use the original ray to retain its direction and origin.
          raycaster.ray.at(hit.distance, local).applyMatrix4(inverse);
          return clip.contains(local);
        })) best = target;
      }
      return best?.event ?? null;
    },
    dispose,
  };
}

