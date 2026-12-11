import * as THREE from './vendor/three.module.min.js';
import {buildUil, mountUil} from './renderer.js';
import {flatteningFixture} from './flattening.fixture.js';
import {measureThreeWorkloads} from './gh51-threejs.js';
import {measureWrapperGroup} from './gh51-wrapper-group.js';
import {compareWrapperGroups} from './gh51-wrapper-compare.js';
import {measureHudGroup} from './gh51-hud-group.js';
import {buildManualHud} from './benchmark-manual-hud.js';
import {compareHudGroups, compareInventoryGroups} from './gh51-hud-compare.js';
import {measureInventoryGroup} from './gh51-inventory-group.js';
import {trackAssetLoads} from './gh51-asset-tracker.js';

function equal(actual, expected, message) {
  if (JSON.stringify(actual) !== JSON.stringify(expected)) {
    throw new Error(`${message}: expected ${JSON.stringify(expected)}, got ${JSON.stringify(actual)}`);
  }
}

async function readFixture(path) {
  const response = await fetch(new URL(path, new URL('../../tests/fixtures/', import.meta.url)));
  if (!response.ok) throw new Error(`Fixture ${path}: HTTP ${response.status}`);
  return response.json();
}

function hostScene() {
  const ui = buildUil({
    version: 1, name: 'host', viewport: {width: 100, height: 100},
    root: {
      id: 'root', kind: 'panel', layout: {x: 0, y: 0, width: 30, height: 30},
      style: {clip: true},
      children: [{
        id: 'child', kind: 'panel', layout: {x: 20, y: 5, width: 20, height: 15},
        style: {background: '#ff0000'}, events: {click: 'child.click'},
      }],
    },
  });
  const renderer = new THREE.WebGLRenderer({alpha: true});
  try {
    equal(ui.root.parent, null, 'detached build');
    renderer.localClippingEnabled = true;
    renderer.setSize(100, 100);
    const scene = new THREE.Scene();
    const parent = new THREE.Group();
    scene.add(parent);
    parent.add(ui.root);
    parent.position.set(65, 10, 0);
    ui.root.rotation.z = Math.PI / 2;
    ui.root.scale.set(1, 2, 1);
    const camera = new THREE.OrthographicCamera(0, 100, 100, 0, 0, 100);
    camera.position.z = 10;
    const read = (x, y) => {
      const gl = renderer.getContext();
      const pixel = new Uint8Array(4);
      gl.readPixels(x, y, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, pixel);
      return [...pixel];
    };
    renderer.render(scene, camera);
    equal(read(45, 35), [255, 0, 0, 255], 'pixel inside transformed clip');
    equal(read(45, 45), [0, 0, 0, 0], 'pixel outside transformed clip');
    const ray = new THREE.Raycaster(new THREE.Vector3(45, 35, 10), new THREE.Vector3(0, 0, -1));
    equal(ui.pick(ray), {id: 'child', event: 'child.click'}, 'pick inside transformed clip');
    ui.dispose();
    equal(parent.children.length, 0, 'disposed root detached');
    renderer.render(scene, camera);
    equal(read(45, 35), [0, 0, 0, 0], 'disposed object cleared');
  } finally {
    ui.dispose();
    renderer.dispose();
  }
}

function hostText() {
  const ui = buildUil({
    version: 1, name: 'offscreen text', viewport: {width: 100, height: 100},
    root: {
      id: 'root', kind: 'panel', layout: {x: 0, y: 0, width: 100, height: 100},
      children: [{
        id: 'label', kind: 'label', text: 'UIL', layout: {x: 400, y: 5, width: 60, height: 24},
      }],
    },
  });
  const renderer = new THREE.WebGLRenderer({alpha: true});
  try {
    const scene = new THREE.Scene();
    scene.add(ui.root);
    ui.root.position.x = -400;
    const camera = new THREE.OrthographicCamera(0, 100, 0, 100, 0, 100);
    camera.position.z = 10;
    renderer.setSize(100, 100);
    renderer.render(scene, camera);
    const gl = renderer.getContext();
    const pixels = new Uint8Array(60 * 24 * 4);
    gl.readPixels(0, 71, 60, 24, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
    equal(pixels.some((value, index) => index % 4 === 3 && value > 0), true, 'host can bring offscreen text into view');
  } finally {
    ui.dispose();
    renderer.dispose();
  }
}

async function hostAssets() {
  const doc = await readFixture('uil-v1/behavior.json');
  const paths = [], failures = [];
  let rendered;
  const imageReady = new Promise(resolve => { rendered = resolve; });
  const ui = buildUil(doc, {
    state: {art: 'blocked'},
    resolveAsset(path, id) {
      paths.push([path, id]);
      return path === 'blocked' ? null : new URL(path, new URL('../../runtimes/', import.meta.url));
    },
    onDiagnostic(event) {
      if (event.kind === 'image') failures.push(event);
    },
    onChange: rendered,
  });
  let timeout;
  try {
    await Promise.race([
      imageReady,
      new Promise((_, reject) => { timeout = setTimeout(() => reject(new Error('Image fallback timed out')), 5000); }),
    ]);
    equal(paths, [
      ['blocked', 'example/frame'],
      ['../games/assets/ui/button.png', 'example/frame'],
    ], 'bound and fallback paths use the host resolver');
    equal(failures.map(({id, url}) => [id, url]), [['example/frame', 'blocked']], 'denied image diagnostic');
    const image = ui.root.children.find(mesh => mesh.material.map?.image instanceof HTMLImageElement);
    equal(image.material.map.image.naturalWidth, 474, 'fallback texture loaded');
    const loadedImage = image.material.map.image;
    let releases = 0;
    for (const resource of [image.material.map, image.material, image.geometry]) {
      resource.addEventListener('dispose', () => releases++);
    }
    let finishPending;
    let pendingReleases = 0;
    const load = THREE.TextureLoader.prototype.load;
    THREE.TextureLoader.prototype.load = function (_url, onLoad) {
      const texture = new THREE.Texture();
      texture.addEventListener('dispose', () => pendingReleases++);
      finishPending = () => {
        texture.image = loadedImage;
        texture.needsUpdate = true;
        onLoad(texture);
      };
      return texture;
    };
    try {
      ui.updateState({art: '../games/assets/ui/health-bar.png'});
    } finally {
      THREE.TextureLoader.prototype.load = load;
    }
    equal(releases, 3, 'replaced image resources released');
    ui.dispose();
    finishPending();
    equal(pendingReleases, 1, 'late texture released once');
    equal(ui.root.children.length, 0, 'pending replacement cannot attach after disposal');
  } finally {
    clearTimeout(timeout);
    ui.dispose();
  }
}

async function mountInventoryAndHud() {
  const [inventoryDoc, hudDoc] = await Promise.all([
    readFixture('inventory/24-6.json'), readFixture('uil-v1/hud.json'),
  ]);
  const container = document.createElement('div');
  container.style.cssText = 'width:640px;height:480px';
  document.body.append(container);
  const events = [], groups = [], labels = [];
  const receive = event => events.push(event.detail);
  const add = THREE.Scene.prototype.add;
  const fillText = CanvasRenderingContext2D.prototype.fillText;
  THREE.Scene.prototype.add = function (object) {
    if (object.isGroup) groups.push(object);
    return add.call(this, object);
  };
  CanvasRenderingContext2D.prototype.fillText = function (value, ...args) {
    labels.push(value);
    return fillText.call(this, value, ...args);
  };
  window.addEventListener('uil-event', receive);
  let mount;
  try {
    mount = mountUil(container, {document: inventoryDoc, assetBase: '/runtimes/'});
    const canvas = container.querySelector('canvas');
    const click = (doc, x, y) => {
      const rect = canvas.getBoundingClientRect();
      const ratio = Math.min(rect.width / doc.viewport.width, rect.height / doc.viewport.height);
      canvas.dispatchEvent(new MouseEvent('click', {
        clientX: rect.left + (rect.width - ratio * doc.viewport.width) / 2 + x * ratio,
        clientY: rect.top + (rect.height - ratio * doc.viewport.height) / 2 + y * ratio,
      }));
    };
    click(inventoryDoc, 582, 233);
    equal(events.pop(), {id: 'inventory/i0/npopup/nsort-options/nsort-0', event: 'sort:name'}, 'inventory click in letterboxed viewport');
    mount.setState({sortLabel: 'Name', hp: 75, hpRatio: 0.25});
    equal(labels.includes('Name'), true, 'inventory text binding');
    equal(groups.length, 1, 'mount adds the single group returned by the UIL builder');
    equal(groups[0].children.find(mesh => mesh.userData.uilId === 'inventory/i0/npopup/nsort-options/nsort-0').position.toArray(),
      [582, 233, 0], 'inventory button position');

    mount.setDocument(hudDoc);
    equal(groups[0].parent, null, 'inventory is detached on document replacement');
    equal(labels.includes('HP 75 / 100'), true, 'HUD inherits mounted state');
    const fill = groups[1].children.find(mesh => mesh.userData.uilId === 'hud/i0/nhealth/nhealth-fill');
    equal([fill.position.x, fill.scale.x], [261.125, 86.25], 'HUD width binding');
    try {
      mount.setDocument({...hudDoc, version: 0});
      throw new Error('invalid replacement unexpectedly mounted');
    } catch (error) {
      equal(error.message, 'Invalid UIL: document', 'invalid replacement is rejected');
    }
    click(hudDoc, 1700, 956);
    equal(events.pop(), {id: 'hud/i0/ninventory', event: 'toggleInventory'}, 'HUD click');
    mount.setState({inventoryButtonVisible: false});
    click(hudDoc, 1700, 956);
    equal(events, [], 'hidden HUD button does not receive clicks');
    equal(mount.getState(), {sortLabel: 'Name', hp: 75, hpRatio: 0.25, inventoryButtonVisible: false}, 'partial state merge');
  } finally {
    mount?.dispose();
    window.removeEventListener('uil-event', receive);
    THREE.Scene.prototype.add = add;
    CanvasRenderingContext2D.prototype.fillText = fillText;
    container.remove();
  }
}

async function replacementConformance() {
  const fixture = await readFixture('uil-v1/replacement.json');
  const {before, after, invalid, invalidEvents, updates, merged, expected} = fixture;
  const container = document.createElement('div');
  container.style.cssText = 'width:160px;height:100px';
  document.body.append(container);
  const groups = [];
  const labels = [];
  const events = [];
  const receive = event => events.push(event.detail);
  const add = THREE.Scene.prototype.add;
  const fillText = CanvasRenderingContext2D.prototype.fillText;
  const fetchOriginal = window.fetch;
  let resolveFetch;
  const response = new Promise(resolve => { resolveFetch = resolve; });
  window.fetch = async () => (await response).clone();
  THREE.Scene.prototype.add = function (object) {
    if (object.isGroup) groups.push(object);
    return add.call(this, object);
  };
  CanvasRenderingContext2D.prototype.fillText = function (value, ...args) {
    labels.push(value);
    return fillText.call(this, value, ...args);
  };
  const options = {resolveAsset: () => null, onDiagnostic() {}};
  let mount;
  let built;
  function captionRect(mesh) {
    return [mesh.position.x - mesh.scale.x / 2, mesh.position.y - mesh.scale.y / 2,
      mesh.scale.x, mesh.scale.y];
  }
  window.addEventListener('uil-event', receive);
  try {
    built = buildUil(after, {...options, state: {...merged, open: true}});
    new THREE.Group().add(built.root);
    const [x, y] = expected.inside;
    const ray = new THREE.Raycaster(new THREE.Vector3(x, y, 10), new THREE.Vector3(0, 0, -1));
    equal(built.pick(ray), expected.newClick, 'detached build click after attaching to host');
    equal(captionRect(built.getObjectByUilId('caption')), expected.captionRect, 'detached caption rectangle');
    equal(labels.splice(0).includes(expected.caption), true, 'detached caption binding');

    mount = mountUil(container, {...options, document: before, url: '/replacement-test'});
    const canvas = container.querySelector('canvas');
    function click([x, y]) {
      const {left, top} = canvas.getBoundingClientRect();
      canvas.dispatchEvent(new MouseEvent('click', {clientX: left + x, clientY: top + y}));
    }
    click(expected.oldPoint);
    equal(events.splice(0), [expected.oldClick], 'initial click');
    for (const patch of updates) mount.setState(patch);
    const pending = mount.refresh();
    mount.setDocument(after);
    equal(groups[0].parent, null, 'old tree detached');
    equal(mount.getState(), merged, 'state before and after replacement');
    const active = groups[1];
    const caption = active.children.find(mesh => mesh.userData.uilId === 'caption');
    equal(captionRect(caption), expected.captionRect, 'mounted caption rectangle');
    equal(labels.splice(0).includes(expected.caption), true, 'mounted caption binding');
    click(expected.inside);
    equal(events.splice(0), [], 'replacement retains hidden state');

    function rejectCandidate(candidate, diagnostic, name) {
      let message;
      try {
        mount.setDocument(candidate);
      } catch (error) {
        message = error.message;
      }
      equal(message, diagnostic, `${name} replacement diagnostic`);
      equal(groups.length, 2, `${name} creates no replacement tree`);
      equal(mount.getState(), merged, `${name} preserves state`);
    }
    rejectCandidate(invalid, 'Invalid UIL: root', 'invalid root');
    for (const {name, events: invalidValue} of invalidEvents) {
      const candidate = structuredClone(before);
      candidate.root.children[1].events = invalidValue;
      rejectCandidate(candidate, 'Invalid UIL: events', name);
    }
    mount.setState({open: true});
    click(expected.inside);
    equal(events.splice(0), [expected.newClick], 'previous tree still receives input after failure');
    mount.setState({gold: 13});
    equal(labels.splice(0).includes('New 13'), true, 'previous tree still binds after failure');

    resolveFetch(new Response(JSON.stringify(before)));
    await pending;
    click(expected.inside);
    equal(events.splice(0), [expected.newClick], 'stale refresh cannot overwrite explicit replacement');
    equal(groups.length, 2, 'stale refresh creates no tree');

    await mount.refresh();
    click(expected.oldPoint);
    equal(events.splice(0), [expected.oldClick], 'a new refresh can replace the document');
    mount.setDocument(after);
    await mount.refresh();
    click(expected.oldPoint);
    equal(events.splice(0), [expected.oldClick], 'last URL response is eligible after explicit replacement');
  } finally {
    resolveFetch(new Response(JSON.stringify(before)));
    built?.dispose();
    mount?.dispose();
    window.removeEventListener('uil-event', receive);
    window.fetch = fetchOriginal;
    THREE.Scene.prototype.add = add;
    CanvasRenderingContext2D.prototype.fillText = fillText;
    container.remove();
  }
}

async function replacementDisposal() {
  const {before, after, expected} = await readFixture('uil-v1/replacement.json');
  const container = document.createElement('div');
  container.style.cssText = 'width:160px;height:100px';
  document.body.append(container);
  const groups = [];
  const requests = [];
  const add = THREE.Scene.prototype.add;
  const load = THREE.TextureLoader.prototype.load;
  THREE.Scene.prototype.add = function (object) {
    if (object.isGroup) groups.push(object);
    return add.call(this, object);
  };
  THREE.TextureLoader.prototype.load = function (path, onLoad) {
    const texture = new THREE.Texture(document.createElement('canvas'));
    const request = {path, texture, releases: 0, finish: () => onLoad(texture)};
    texture.addEventListener('dispose', () => request.releases++);
    requests.push(request);
    return texture;
  };
  let mount;
  try {
    mount = mountUil(container, {
      document: before, resolveAsset: path => path === expected.missingArt ? null : path, onDiagnostic() {},
    });
    const canvas = container.querySelector('canvas');
    const removeListener = canvas.removeEventListener;
    let removedClicks = 0;
    canvas.removeEventListener = function (type, listener, options) {
      if (type === 'click') removedClicks++;
      return removeListener.call(this, type, listener, options);
    };
    const initial = requests[0];
    equal(initial.path, expected.fallbackArt, 'initial image request');
    initial.finish();
    const retired = groups[0];
    equal(retired.children.some(mesh => mesh.material.map === initial.texture), true, 'initial texture attaches');
    const background = retired.children.find(mesh => mesh.userData.uilId === 'art');
    let materials = 0;
    let geometry = 0;
    background.material.addEventListener('dispose', () => materials++);
    background.geometry.addEventListener('dispose', () => geometry++);
    mount.setState({art: expected.lateArt});
    const oldPending = requests[1];
    equal(oldPending.path, expected.lateArt, 'old pending request');
    mount.setDocument(after);
    equal([retired.parent, retired.children.length, materials, geometry, initial.releases],
      [null, 0, 1, 1, 1], 'replacement releases retired tree resources');
    const active = groups[1];
    const activeChildCount = active.children.length;
    oldPending.finish();
    equal([oldPending.releases, retired.children.length, active.children.length],
      [1, 0, activeChildCount], 'late request cannot attach to either tree');

    const activePending = requests[2];
    equal(activePending.path, expected.lateArt, 'new tree requests the merged image state');
    mount.dispose();
    mount.dispose();
    activePending.finish();
    equal([removedClicks, activePending.releases, active.parent, active.children.length, canvas.parentElement],
      [1, 1, null, 0, null], 'teardown removes the listener and ignores late image completion');
  } finally {
    mount?.dispose();
    THREE.Scene.prototype.add = add;
    THREE.TextureLoader.prototype.load = load;
    container.remove();
  }
}

async function replacementFallbackAndClip() {
  const {after, expected} = await readFixture('uil-v1/replacement.json');
  const container = document.createElement('div');
  container.style.cssText = 'width:160px;height:100px';
  document.body.append(container);
  const groups = [];
  const diagnostics = [];
  const events = [];
  const receive = event => events.push(event.detail);
  const add = THREE.Scene.prototype.add;
  THREE.Scene.prototype.add = function (object) {
    if (object.isGroup) groups.push(object);
    return add.call(this, object);
  };
  const options = {
    resolveAsset: path => new URL(`../../games/assets/${path}`, import.meta.url),
    onDiagnostic: diagnostic => diagnostics.push(diagnostic),
  };
  async function assertFallback(root, mode) {
    const deadline = performance.now() + 5000;
    const maps = () => root.children.flatMap(mesh => mesh.material.map?.image instanceof HTMLImageElement
      ? [new URL(mesh.material.map.image.src).pathname] : []);
    const failures = () => diagnostics.filter(({kind}) => kind === 'image').map(({id}) => id).sort();
    while ((!maps().length || failures().length < 2) && performance.now() < deadline) {
      await new Promise(resolve => setTimeout(resolve, 20));
    }
    equal(maps(), [`/games/assets/${expected.fallbackArt}`], `${mode} fallback image`);
    const background = root.children.find(mesh => mesh.userData.uilId === expected.unsupported.id);
    equal(`#${background.material.color.getHexString()}`, expected.background, `${mode} retains background color`);
    equal([background.visible, background.material.opacity], [true, 1], `${mode} background stays visible`);
    equal(failures(), ['art', expected.unsupported.id], `${mode} bound and static image diagnostics`);
    equal(diagnostics.filter(({kind}) => kind === 'unsupported-event').map(({id, event}) => ({id, event})),
      [expected.unsupported], `${mode} unsupported event diagnostic`);
  }
  let built;
  let mount;
  window.addEventListener('uil-event', receive);
  try {
    const narrow = {clipWidth: expected.narrowWidth, art: expected.missingArt};
    const wide = {...narrow, clipWidth: 1};
    built = buildUil(after, {...options, state: narrow});
    const host = new THREE.Group();
    host.add(built.root);
    function pick([x, y]) {
      const origin = host.localToWorld(new THREE.Vector3(x, y, 10));
      return built.pick(new THREE.Raycaster(origin, new THREE.Vector3(0, 0, -1)));
    }
    equal(pick(expected.inside), null, 'detached build uses the initial bound clip width');
    equal(pick(expected.narrowInside), expected.newClick, 'detached build accepts input inside the narrow clip');
    built.updateState(wide, ['clipWidth']);
    equal(pick(expected.inside), expected.newClick, 'detached build accepts input inside the clip');
    equal(pick(expected.edge), null, "detached build rejects input on the clip's right edge");
    equal(pick(expected.outside), null, 'detached build rejects input outside the clip');
    host.scale.set(5, 5, 1);
    equal(pick(expected.inside), expected.newClick, 'host scaling preserves input inside the clip');
    equal(pick(expected.edge), null, "host scaling preserves rejection on the clip's right edge");
    equal(pick(expected.outside), null, 'host scaling preserves rejection outside the clip');
    built.updateState(narrow, ['clipWidth']);
    equal(pick(expected.inside), null, 'width updates reach the child of a nested clip');
    equal(pick(expected.narrowInside), expected.newClick, 'the narrowed clip still accepts input inside');
    await assertFallback(built.root, 'detached build');

    diagnostics.length = 0;
    mount = mountUil(container, options);
    mount.setState({art: expected.missingArt});
    mount.setDocument(after);
    const canvas = container.querySelector('canvas');
    function click([x, y]) {
      const {left, top} = canvas.getBoundingClientRect();
      canvas.dispatchEvent(new MouseEvent('click', {clientX: left + x, clientY: top + y}));
      return events.splice(0);
    }
    for (const {point, clicks, location} of [
      {point: expected.inside, clicks: [expected.newClick], location: 'inside'},
      {point: expected.edge, clicks: [], location: 'on the right edge'},
      {point: expected.outside, clicks: [], location: 'outside'},
    ]) {
      equal(click(point), clicks, `mounted input ${location} of the clip`);
    }
    const gl = canvas.getContext('webgl2');
    function pixelAlpha([x, y]) {
      const pixel = new Uint8Array(4);
      const px = Math.floor(x * gl.drawingBufferWidth / after.viewport.width);
      const py = gl.drawingBufferHeight - 1 - Math.floor(y * gl.drawingBufferHeight / after.viewport.height);
      gl.readPixels(px, py, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, pixel);
      return pixel[3];
    }
    mount.setState({clipWidth: expected.narrowWidth});
    equal(click(expected.inside), [], 'mounted input follows the narrowed clip');
    equal(click(expected.narrowInside), [expected.newClick], 'mounted input inside the narrowed clip');
    equal(pixelAlpha(expected.inside), 0, 'rendering follows the narrowed clip');
    equal(pixelAlpha(expected.narrowInside), 255, 'rendering inside the narrowed clip stays visible');
    mount.setState({clipWidth: 1});
    equal(click(expected.inside), [expected.newClick], 'mounted input follows the expanded clip');
    equal(pixelAlpha(expected.inside), 255, 'rendering follows the expanded clip');
    await assertFallback(groups[0], 'mount');
  } finally {
    built?.dispose();
    mount?.dispose();
    window.removeEventListener('uil-event', receive);
    THREE.Scene.prototype.add = add;
    container.remove();
  }
}

function flatteningPixels() {
  const {document, outer, inner, lower, upper} = flatteningFixture();
  const manual = structuredClone(document);
  manual.root.children = [lower, upper].map(child => ({
    ...child,
    layout: {
      ...child.layout,
      x: outer.layout.x + inner.layout.x + child.layout.x,
      y: outer.layout.y + inner.layout.y + child.layout.y,
    },
  }));
  const {width, height} = document.viewport;
  const renderer = new THREE.WebGLRenderer({alpha: true});
  renderer.setSize(width, height);
  renderer.localClippingEnabled = true;
  const camera = new THREE.OrthographicCamera(0, width, 0, height, 0, 100);
  camera.position.z = 10;
  function render(doc, flattenStaticWrappers, open) {
    const ui = buildUil(doc, {flattenStaticWrappers, state: {open}});
    try {
      const scene = new THREE.Scene();
      scene.add(ui.root);
      renderer.render(scene, camera);
      const gl = renderer.getContext();
      const pixels = new Uint8Array(width * height * 4);
      gl.readPixels(0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
      return {pixels, calls: renderer.info.render.calls};
    } finally {
      ui.dispose();
    }
  }
  const pixel = (pixels, x, y) => [...pixels.slice(((height - 1 - y) * width + x) * 4, ((height - 1 - y) * width + x) * 4 + 4)];
  try {
    const baseline = render(document, false, true);
    const optimized = render(document, true, true);
    const control = render(manual, false, true);
    equal(pixel(baseline.pixels, 7, 12), [255, 0, 0, 255], 'opaque pixel');
    equal(pixel(baseline.pixels, 16, 15), [127, 0, 128, 255], 'overlapping translucent pixel');
    equal(pixel(baseline.pixels, 34, 15), [0, 0, 0, 0], 'clipped pixel');
    // Each transparent DoubleSide plane draws a back-face and a front-face pass.
    equal([baseline.calls, optimized.calls, control.calls], [10, 6, 6], 'draw calls for default, enabled and manual paths');
    equal(optimized.pixels.every((value, index) => value === baseline.pixels[index]), true, 'optimized pixels');
    equal(control.pixels.every((value, index) => value === baseline.pixels[index]), true, 'manual control pixels');
    const hidden = render(document, true, false);
    equal(hidden.pixels.every(value => value === 0), true, 'hidden hierarchy produces transparent pixels');
  } finally {
    renderer.dispose();
  }
}

// GH-31 AC-2: logical IDs remain addressable after static wrapper flattening.
async function phase2WrapperIds() {
  const doc = await readFixture('phase2/wrappers.json');
  const ids = ['example', 'example/outer', 'example/outer/inner',
    'example/outer/inner/lower', 'example/outer/inner/upper'];
  for (const flattenStaticWrappers of [false, true]) {
    const ui = buildUil(doc, {flattenStaticWrappers, state: {open: true}});
    try {
      for (const id of ids) {
        const object = ui.getObjectByUilId(id);
        equal(object?.userData.uilId, id, `${id} logical lookup`);
        equal(ui.getObjectByUilId(id) === object, true, `${id} lookup identity`);
      }
      equal(ui.getObjectByUilId('missing'), undefined, 'missing logical ID');
    } finally {
      ui.dispose();
    }
  }
}

// GH-31 AC-1: compare real WebGL frames for all common inventory and HUD fixtures.
async function phase2Frames() {
  for (const path of ['inventory/24-6.json', 'inventory/100-10.json', 'uil-v1/hud.json']) {
    const doc = await readFixture(path);
    const renderer = new THREE.WebGLRenderer({alpha: true, preserveDrawingBuffer: true});
    const {width, height} = doc.viewport;
    renderer.setPixelRatio(1);
    renderer.setSize(width, height);
    renderer.localClippingEnabled = true;
    const camera = new THREE.OrthographicCamera(0, width, 0, height, 0, 100);
    camera.position.z = 10;
    const load = THREE.TextureLoader.prototype.load;
    let pending = 0;
    const imageErrors = [];
    THREE.TextureLoader.prototype.load = function (url, onLoad, onProgress, onError) {
      pending++;
      return load.call(this, url, texture => { pending--; onLoad?.(texture); }, onProgress,
        error => { pending--; imageErrors.push(url); onError?.(error); });
    };
    async function frame(flattenStaticWrappers) {
      const ui = buildUil(doc, {flattenStaticWrappers, assetBase: '/runtimes/'});
      try {
        const deadline = performance.now() + 10000;
        while (pending && performance.now() < deadline) await new Promise(resolve => setTimeout(resolve, 20));
        equal(pending, 0, `${path} images settled`);
        equal(imageErrors, [], `${path} image requests`);
        const scene = new THREE.Scene();
        scene.add(ui.root);
        renderer.render(scene, camera);
        const gl = renderer.getContext();
        const pixels = new Uint8Array(width * height * 4);
        gl.readPixels(0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
        equal(pixels.some((value, index) => index % 4 === 3 && value > 0), true, `${path} visible pixels`);
        if (flattenStaticWrappers) {
          const capture = document.createElement('canvas');
          capture.width = width;
          capture.height = height;
          capture.style.width = '640px';
          const context = capture.getContext('2d');
          const image = context.createImageData(width, height);
          for (let y = 0; y < height; y++) {
            image.data.set(pixels.subarray((height - y - 1) * width * 4, (height - y) * width * 4), y * width * 4);
          }
          context.putImageData(image, 0, 0);
          const heading = document.createElement('p');
          heading.textContent = `${path}: flattened WebGL frame`;
          document.body.append(heading, capture);
        }
        return pixels;
      } finally { ui.dispose(); }
    }
    try {
      const baseline = await frame(false);
      const flattened = await frame(true);
      equal(flattened.every((value, index) => value === baseline[index]), true, `${path} equal frames`);
    } finally {
      THREE.TextureLoader.prototype.load = load;
      renderer.dispose();
    }
  }
}

async function waitForTab(before, after, mode) {
  results.append(`INPUT ${mode}: press Tab from Before UIL to After UIL.\n`);
  before.focus();
  const listeners = new AbortController();
  let pressedTab = false;
  let timeout;
  try {
    const focused = new Promise((resolve, reject) => {
      document.addEventListener('keydown', event => {
        pressedTab = event.isTrusted && event.target === before && event.key === 'Tab' && !event.shiftKey;
      }, {capture: true, signal: listeners.signal});
      document.addEventListener('focusin', event => {
        if (pressedTab && event.target === after) resolve();
        else reject(new Error('Tab from Before UIL must focus After UIL'));
      }, {signal: listeners.signal});
      timeout = setTimeout(() => reject(new Error('Real Tab input timed out')), 30000);
    });
    await Promise.all([focused, window.pressBrowserTab?.()]);
  } finally {
    listeners.abort();
    clearTimeout(timeout);
  }
}

async function flatteningMountedInput() {
  const {document: doc, lower, upper} = flatteningFixture();
  async function log(flattenStaticWrappers) {
    const host = document.createElement('div');
    const before = document.createElement('button');
    const after = document.createElement('button');
    const viewport = document.createElement('div');
    before.textContent = 'Before UIL';
    after.textContent = 'After UIL';
    viewport.style.cssText = 'width:64px;height:48px';
    host.append(before, viewport, after);
    document.body.append(host);
    const events = [], focusLog = [];
    const onClick = event => events.push(event.detail);
    const onFocus = event => focusLog.push(event.target.textContent);
    host.addEventListener('focusin', onFocus);
    window.addEventListener('uil-event', onClick);
    let mount;
    try {
      mount = mountUil(viewport, {document: doc, flattenStaticWrappers});
      const canvas = viewport.querySelector('canvas');
      const click = (x, y) => {
        const {left, top} = canvas.getBoundingClientRect();
        canvas.dispatchEvent(new MouseEvent('click', {clientX: left + x, clientY: top + y}));
      };
      await waitForTab(before, after, flattenStaticWrappers ? 'flattened' : 'default');
      equal(document.activeElement === after, true, 'focus moves between host buttons');
      click(7, 12);
      click(16, 15);
      click(34, 15);
      mount.setState({open: false});
      mount.setDocument(structuredClone(doc));
      equal(document.activeElement === after, true, 'host focus survives document replacement');
      click(16, 15);
      mount.setState({open: true});
      click(16, 15);
      return {events, focusLog};
    } finally {
      mount?.dispose();
      window.removeEventListener('uil-event', onClick);
      host.remove();
    }
  }
  const baseline = await log(false);
  equal(baseline, {
    events: [
      {id: lower.id, event: lower.events.click},
      {id: upper.id, event: upper.events.click},
      {id: upper.id, event: upper.events.click},
    ],
    focusLog: ['Before UIL', 'After UIL'],
  }, 'baseline click and focus log');
  equal(await log(true), baseline, 'optimized click and focus log');
}

async function gh51Collector() {
  const result = await measureThreeWorkloads();
  equal(result.measurementReady, false, 'asset completion is not yet verified');
  equal(result.records.map(record => record.workload),
    ['inventory-24', 'inventory-100', 'hud-update', 'hud-update', 'replace-valid', 'replace-invalid'], 'workload sequence');
  equal(result.records.slice(-2).map(record => record.accepted), [true, false], 'replacement outcomes');
  equal(result.records[0].initialState.sortLabel, 'Name', 'inventory 24 replay state');
  equal(result.records[1].initialState.sortLabel, 'Quantity', 'inventory 100 replay state');
  for (const record of result.records.slice(0, -1)) {
    if (!Number.isFinite(record.metrics['frame-ms']) || record.metrics.nodes < 1) throw new Error('missing frame or node observation');
    equal(record.assetSettlement.pending, 0, `${record.workload} assets settled`);
  }
  for (const record of result.records.slice(0, 2)) {
    const m = record.metrics;
    if (!['read-ms', 'parse-ms', 'build-ms', 'asset-wait-ms'].every(key => Number.isFinite(m[key]))) throw new Error(`${record.workload} missing input intervals`);
    equal(record.prepareStart, 'fixture-read', `${record.workload} prepare start`);
    if (Math.abs(m['prepare-ms'] - (m['read-ms'] + m['parse-ms'] + m['build-ms'] + m['asset-wait-ms'])) > 1e-6) throw new Error(`${record.workload} prepare sub-intervals do not add up`);
    if (Math.abs(m['first-draw-ms'] - (m['prepare-ms'] + m['frame-ms'])) > 1e-6) throw new Error(`${record.workload} first draw does not meet prepare and frame`);
  }
  const hud = result.records.filter(record => record.workload === 'hud-update');
  equal(hud.map(record => record.assetSettlement.failures), [0, 0], 'HUD failures exclude earlier workload');
  const inventory100 = result.records.find(record => record.workload === 'inventory-100');
  equal(inventory100.assetSettlement.failures, 1, 'inventory intentional missing image');
  equal(inventory100.assetSettlement.unexpectedFailures, 0, 'inventory expected missing image is identified');
  equal(inventory100.assetSettlement.diagnostics.every(item => item.expected), true, 'inventory diagnostics match replay');
  const replacement = result.records.find(record => record.workload === 'replace-valid');
  const art = replacement.assetSettlement.outcomes.filter(item => item.url.endsWith('/games/assets/ui/button.png'));
  equal(art.some(item => item.status === 'loaded'), true, 'replacement required image loaded');
  equal(art.filter(item => item.status === 'failed').length, 0, 'replacement required image failures');
  equal(replacement.assetSettlement.diagnostics.filter(item => item.id === 'art'), [], 'replacement required image diagnostics');
  equal(replacement.assetSettlement.failures, 1, 'replacement intentional missing image');
  equal(replacement.assetSettlement.unexpectedFailures, 0, 'replacement expected missing image is identified');
  equal(result.records.at(-1).missing['frame-ms'], 'not-applicable', 'invalid replacement has no frame');
}

async function gh51WrapperGroups() {
  const records = [];
  // Synthetic provenance tests comparison wiring; the standalone runner records real hashes.
  const provenance = {sourceCommit: 'a'.repeat(40), sourceClean: true, artifactSha256: 'b'.repeat(64), fixtureSha256: 'c'.repeat(64), replaySha256: 'd'.repeat(64)};
  for (const group of ['pass-off', 'pass-on', 'manual-optimized']) records.push({...await measureWrapperGroup(group), ...provenance});
  const comparison = compareWrapperGroups(records);
  // Without the runner there is no host focus probe (null, not checked), so the comparison defers.
  equal(comparison.status, 'defer', 'unchecked host focus keeps comparison deferred');
  equal(comparison.checks, {provenance: true, frame: true, events: true, hidden: true, replay: true, intervals: true, inputCost: true, logical: true,
    wrappers: true, focus: true, hostFocus: null, assets: true}, 'wrapper frame, replay, logical snapshot, wrapper lookup and assets');
  equal(records.map(record => record.prepareStart), ['object-build', 'object-build', 'object-build'], 'wrapper prepare start');
  // Each collector alone leaves the wrapper items unverified; the passing wrapper check clears them.
  equal(records.map(record => [record.unverified.length, record.measurementReady]), [[3, false], [3, false], [3, false]], 'collectors alone are not ready');
  equal(comparison.unverified, [], 'wrapper items cleared by the comparison');
  equal(records.map(record => record.featureDifferences), [[], [], [{feature: 'non-drawn-wrapper-lookup', status: 'unsupported'}]], 'manual group has no wrapper lookup');
  equal(records.map(record => record.logical.wrappers?.initial.length ?? null), [5, 5, null], 'every UIL node looked up in the MorphUI groups');
}

async function gh51HudGroups() {
  const records = [];
  // Synthetic provenance tests comparison wiring; the standalone runner records real hashes.
  const provenance = {sourceCommit: 'a'.repeat(40), sourceClean: true, artifactSha256: 'b'.repeat(64), fixtureSha256: 'c'.repeat(64), replaySha256: 'd'.repeat(64)};
  for (const group of ['pass-off', 'pass-on', 'manual-optimized']) records.push({...await measureHudGroup(group), ...provenance});
  const comparison = compareHudGroups(records);
  equal(comparison.checks, {provenance: true, frames: true, events: true, replay: true, assets: true, intervals: true, inputCost: true}, 'HUD frames, replay and assets');
  equal(comparison.status, 'defer', 'unchecked HUD semantics keep comparison deferred');
  equal(comparison.unverified, ['asset-fallback', 'focus', 'logical-structure', 'text-binding-read'], 'HUD structure is only compared through pixels');
  equal(records.map(record => record.transparentPasses), [2, 2, 1], 'draw passes per transparent quad');
  equal(records.map(record => record.frames.length), [3, 3, 3], 'first display and two state steps');
  equal(new Set(records[0].frames.map(frame => frame.sha256)).size, 3, 'each HUD state step changes the frame');
  equal(records.map(record => record.updates.length), [2, 2, 2], 'two timed state updates');
  equal(records.map(record => record.assets), Array(3).fill({expected: 6, loaded: 6, failed: 0}), 'HUD assets settle');
  const manual = records.find(record => record.group === 'manual-optimized');
  equal(manual.metrics.draws < records[0].metrics.draws, true, 'manual path skips transparent wrapper draws');
}

// The manual group's replay check reads the scene, so a stale mesh fails it even when the state is right.
async function gh51ManualHudObservesScene() {
  let loaded = 0;
  const ui = buildManualHud({onLoad: () => loaded++});
  try {
    for (let i = 0; i < 200 && loaded < 6; i++) await new Promise(resolve => setTimeout(resolve, 25));
    equal(loaded, 6, 'manual HUD images');
    ui.updateState({hpRatio: 0.5, inventoryButtonVisible: false}, ['hpRatio', 'inventoryButtonVisible']);
    equal(ui.observe('hud/i0/nhealth/nhealth-fill', 'width'), 172.5, 'fill width from geometry');
    equal(ui.observe('hud/i0/ninventory', 'visible'), false, 'button visibility from meshes');
    const fill = ui.root.children.find(mesh => mesh.userData.uilId === 'hud/i0/nhealth/nhealth-fill');
    fill.geometry.getAttribute('position').array[9] = 218;
    equal(ui.observe('hud/i0/nhealth/nhealth-fill', 'width'), 0, 'a stale fill geometry is observed');
    ui.root.children.find(mesh => mesh.userData.uilId === 'hud/i0/ninventory').visible = true;
    equal(ui.observe('hud/i0/ninventory', 'visible'), true, 'a stale button mesh is observed');
    ui.updateState({gold: 120, stage: 3}, ['gold', 'stage']);
    equal(ui.observe('hud/i0/nresources/ngold', 'text'), '골드 120 G', 'gold label text');
    equal(ui.observe('hud/i0/nresources/nstage', 'text'), '스테이지 3', 'stage label text');
  } finally { ui.dispose(); }
}

async function gh51InventoryGroups() {
  const provenance = {sourceCommit: 'a'.repeat(40), sourceClean: true, artifactSha256: 'b'.repeat(64), fixtureSha256: 'c'.repeat(64), replaySha256: 'd'.repeat(64)};
  for (const [workload, frames, events, assets] of [
    ['inventory-24', 2, 1, {expected: 2, loaded: 2, failed: 0, expectedFailed: 0, failedPaths: [], expectedFailedPaths: []}],
    ['inventory-100', 1, 2, {expected: 2, loaded: 1, failed: 1, expectedFailed: 1, failedPaths: ['/runtimes/uil-fixture-missing.png'], expectedFailedPaths: ['/runtimes/uil-fixture-missing.png']}]]) {
    const records = [];
    for (const group of ['pass-off', 'pass-on', 'manual-optimized']) records.push({...await measureInventoryGroup(group, workload), ...provenance});
    const comparison = compareInventoryGroups(records);
    equal(comparison.checks, {provenance: true, workload: true, frames: true, events: true, replay: true, assets: true, intervals: true, inputCost: true}, `${workload} frames, replay and assets`);
    equal(comparison.status, 'defer', `${workload} unchecked semantics keep comparison deferred`);
    equal(comparison.unverified, ['asset-fallback', 'filled-inventory', 'focus', 'image-binding-read', 'logical-structure', 'text-binding-read'], `${workload} structure and bindings are only compared through pixels`);
    equal(records.map(record => record.transparentPasses), [2, 2, 1], `${workload} draw passes per transparent quad`);
    equal(records.map(record => record.frames.length), [frames, frames, frames], `${workload} frames per state step`);
    equal(records.map(record => record.events.length), [events, events, events], `${workload} clicks`);
    equal(records.map(record => record.assets), Array(3).fill(assets), `${workload} assets settle`);
    const manual = records.find(record => record.group === 'manual-optimized');
    equal(manual.metrics.draws < records[0].metrics.draws, true, `${workload} manual path draws less`);
  }
}

async function gh51AssetFallback() {
  const tracker = trackAssetLoads(THREE.TextureLoader.prototype, 10000);
  let fallbackLoaded = false;
  try {
    const loader = new THREE.TextureLoader();
    loader.load('/tests/fixtures/missing-gh51-asset.png', () => {}, undefined, () => {
      loader.load('/games/assets/ui/button.png', texture => { fallbackLoaded = true; texture.dispose(); });
    });
    const result = await tracker.wait();
    equal(fallbackLoaded, true, 'fallback load completed');
    equal(result.pending, 0, 'fallback has no pending requests');
    equal(result.failures, 1, 'fallback tracked after original failure');
  } finally { tracker.restore(); }
}

async function gh51ReplacementAsset() {
  const result = await measureThreeWorkloads();
  const replacement = result.records.find(record => record.workload === 'replace-valid');
  equal(replacement.assetSettlement.diagnostics.filter(item => item.id === 'art'), [], 'replacement required image loads without errors');
}

const results = document.querySelector('#results');
let failed = false;
for (const [name, run] of [
  ['GH-3 AC-1 renders transformed UIL in a host scene', hostScene],
  ['GH-3 AC-1 shows text placed outside the UIL viewport after host translation', hostText],
  ['GH-3 AC-1 resolves and releases browser image assets', hostAssets],
  ['GH-3 AC-2 mounts inventory and HUD with builder objects', mountInventoryAndHud],
  ['GH-31 AC-1 compares common inventory and HUD frames', phase2Frames],
  ['GH-4 AC-1 keeps replacement state and preserves the active tree on failure', replacementConformance],
  ['GH-31 AC-3 releases retired trees and ignores late image completion', replacementDisposal],
  ['GH-4 AC-3 applies fallbacks, clipping and unsupported event diagnostics', replacementFallbackAndClip],
  ['GH-10 AC-3 preserves WebGL pixels and compares manual flattening', flatteningPixels],
  ['GH-31 AC-2 resolves common wrapper logical IDs in both modes', phase2WrapperIds],
  ['GH-10 AC-2 preserves mounted event and host focus logs', flatteningMountedInput],
  ['GH-51 AC-2 records Three.js workload operations', gh51Collector],
  ['GH-51 AC-3 AC-4 AC-9 compares wrapper groups', gh51WrapperGroups],
  ['GH-51 AC-3 AC-4 compares HUD groups', gh51HudGroups],
  ['GH-51 AC-3 manual HUD replay reads the scene', gh51ManualHudObservesScene],
  ['GH-51 AC-3 AC-4 compares inventory groups', gh51InventoryGroups],
  ['GH-51 AC-2 waits for failed asset fallback', gh51AssetFallback],
  ['GH-51 AC-2 resolves replacement required image', gh51ReplacementAsset],
]) {
  try {
    await run();
    results.append(`PASS ${name}\n`);
  } catch (error) {
    failed = true;
    results.append(`FAIL ${name}\n${error.stack}\n`);
  }
}
results.dataset.status = failed ? 'failed' : 'passed';
