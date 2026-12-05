import * as THREE from './vendor/three.module.min.js';
import {buildUil, mountUil} from './renderer.js';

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

const results = document.querySelector('#results');
let failed = false;
for (const [name, run] of [
  ['GH-3 AC-1 renders transformed UIL in a host scene', hostScene],
  ['GH-3 AC-1 shows text placed outside the UIL viewport after host translation', hostText],
  ['GH-3 AC-1 resolves and releases browser image assets', hostAssets],
  ['GH-3 AC-2 mounts inventory and HUD with builder objects', mountInventoryAndHud],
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
