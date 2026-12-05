import * as THREE from './vendor/three.module.min.js';
import {validateUil, loadUil} from './uil-loader.js';
import {bindingKeys, resolveBinding, parseColor, absoluteLayout, clickEvent, sliceAxis, textLayout} from './bindings.js';
export {buildUil} from './builder.js';

export function mountUil(container, options = {}) {
  const renderer = new THREE.WebGLRenderer({antialias:true, alpha:true});
  renderer.localClippingEnabled = true;
  renderer.setPixelRatio(window.devicePixelRatio || 1);
  renderer.domElement.style.cssText = 'width:100%;height:100%;display:block';
  container.appendChild(renderer.domElement);
  const status = document.createElement('div');
  status.style.cssText = 'position:absolute;right:8px;bottom:8px;background:#222c;color:white;font:12px sans-serif;padding:4px;pointer-events:none';
  if (getComputedStyle(container).position === 'static') container.style.position = 'relative';
  container.appendChild(status);
  let scene, camera, current, lastText, timer, disposed = false, clicks = [], generation = 0, dependencies = new Map();
  const state = {};
  const geometry = new THREE.PlaneGeometry(1, 1);
  function release(old) {
    if (!old) return;
    old.userData.released = true;
    old.traverse(o => { if (o.material) { o.material.map?.dispose(); o.material.dispose(); } if (o.geometry && o.geometry !== geometry) o.geometry.dispose(); });
  }
  function color(value, fallback) {
    const parsed = parseColor(value, fallback); return {color: new THREE.Color(parsed.rgb), opacity: parsed.opacity};
  }
  function renderDoc(doc, elapsed = 0) {
    validateUil(doc);
    const next = new THREE.Scene(), targets = [], nextDependencies = new Map();
    let order = 0;
    const {width, height} = doc.viewport;
    const viewCamera = new THREE.OrthographicCamera(0,width,0,height,-100,100);
    viewCamera.position.z = 10;
    function add(node, px, py, parent = null, clips = []) {
      const {x:left,y:top,width:w,height:h} = absoluteLayout(node.layout,px,py);
      const planes = clips.flatMap(r => [new THREE.Plane(new THREE.Vector3(1,0,0),-r.left), new THREE.Plane(new THREE.Vector3(-1,0,0),r.right), new THREE.Plane(new THREE.Vector3(0,1,0),-r.top), new THREE.Plane(new THREE.Vector3(0,-1,0),r.bottom)]);
      const fill = color(node.style?.background, '#00000000');
      const material = new THREE.MeshBasicMaterial({color:fill.color, transparent:true, opacity:fill.opacity, depthTest:false, depthWrite:false,side:THREE.DoubleSide});
      material.clippingPlanes = planes;
      const mesh = new THREE.Mesh(geometry,material);
      mesh.position.set(left+w/2,top+h/2,0); mesh.scale.set(w,h,1); mesh.renderOrder = order++;
      next.add(mesh);
      const event = clickEvent(node); if (event) { mesh.userData.uil = event; mesh.userData.clips = clips; targets.push(mesh); }
      const item = {node, mesh, parent, children: [], label: null, ownVisible: true};
      if (parent) parent.children.push(item);
      for (const key of bindingKeys(node.bind)) { if (!nextDependencies.has(key)) nextDependencies.set(key, new Set()); nextDependencies.get(key).add(item); }
      if (node.style?.image || node.bind?.image) {
        const imageOrder = order++;
        let imageVersion = 0, lastPath;
        const removeImage = () => {
          if (!item.image) return;
          next.remove(item.image); item.image.material.map?.dispose(); item.image.material.dispose(); item.image.geometry.dispose();
          item.image = null; item.updateImage = null;
        };
        item.setImage = path => {
          if (path === lastPath) return;
          lastPath = path; const version = ++imageVersion;
          removeImage();
          if (!path) return;
          const base = new URL(options.assetBase || '.', document.baseURI);
          const loadPath = (candidate, fallback) => {
          const url = new URL(candidate, base.href.endsWith('/') ? base : new URL(base.href + '/'));
          new THREE.TextureLoader().load(url.href, texture => {
            if (next.userData.released || disposed || version !== imageVersion) { texture.dispose(); return; }
            texture.magFilter = THREE.NearestFilter; texture.minFilter = THREE.NearestFilter; texture.colorSpace = THREE.SRGBColorSpace;
            const tint = parseColor(node.style?.imageTint, '#ffffff');
            const imageMaterial = new THREE.MeshBasicMaterial({map:texture,color:new THREE.Color(tint.rgb),opacity:tint.opacity,transparent:true,depthTest:false,depthWrite:false,side:THREE.DoubleSide});
            imageMaterial.clippingPlanes = planes;
            const imageGeometry = new THREE.BufferGeometry();
            const image = new THREE.Mesh(imageGeometry,imageMaterial); image.renderOrder = imageOrder; image.visible = mesh.visible; next.add(image); item.image = image;
            item.updateImage = imageWidth => {
              const [l,t,r,b] = node.style?.imageSlice || [0,0,0,0];
              const sx = sliceAxis(imageWidth,texture.image.width,l,r), sy = sliceAxis(h,texture.image.height,t,b);
              const vertices = [], uvs = [], indices = [];
              for (let row=0; row<4; row++) for (let col=0; col<4; col++) { vertices.push(left+sx.positions[col],top+sy.positions[row],0); uvs.push(sx.uv[col],1-sy.uv[row]); }
              for (let row=0; row<3; row++) for (let col=0; col<3; col++) { const i=row*4+col; indices.push(i,i+4,i+1,i+1,i+4,i+5); }
              imageGeometry.setAttribute('position',new THREE.Float32BufferAttribute(vertices,3)); imageGeometry.setAttribute('uv',new THREE.Float32BufferAttribute(uvs,2)); imageGeometry.setIndex(indices); imageGeometry.computeBoundingSphere();
            };
            item.updateImage(resolveBinding(node,state).width); if (item.drawText) { item.drawText(resolveBinding(node,state).text); item.label.material.map.needsUpdate=true; } if (scene === next) resize();
          }, undefined, error => {
            if (next.userData.released || disposed || version !== imageVersion) return;
            console.warn('UIL 이미지 로드 실패:',url.href,error);
            if (fallback && fallback !== candidate) loadPath(fallback, null);
          });
          };
          loadPath(path, node.style?.image);
        };
      }
      const text = resolveBinding(node,state).text;
      if (text != null && w > 0 && h > 0 && left < width+256 && top < height+256 && left+w > -256 && top+h > -256) {
        const canvas = document.createElement('canvas'); canvas.width = Math.max(1,Math.min(2048,Math.ceil(w))); canvas.height = Math.max(1,Math.min(2048,Math.ceil(h)));
        const ctx = canvas.getContext('2d'); ctx.fillStyle = node.style?.color?.slice(0,7) || '#ffffff'; ctx.globalAlpha = node.style?.color?.length === 9 ? parseInt(node.style.color.slice(7),16)/255 : 1;
        ctx.font = `${node.style?.fontSize || 16}px ${options.fontFamily || 'sans-serif'}`;
        let warnedText = null;
        const drawText = value => {
          ctx.clearRect(0,0,canvas.width,canvas.height);
          const source=item.image?.material.map?.image;
          const box=textLayout(node,w,h,source?.width,source?.height), size=node.style?.fontSize || 16;
          ctx.save();ctx.beginPath();ctx.rect(box.left,box.top,box.width,box.height);ctx.clip();
          ctx.textAlign=box.align;ctx.textBaseline=box.valign==='middle'?'middle':box.valign==='bottom'?'bottom':'top';
          const measured=ctx.measureText(value ?? '');
          const clipped=Boolean(value) && (measured.width>box.width || size>box.height);
          if (clipped && warnedText!==value) console.warn('UIL 텍스트가 영역을 벗어나 잘린다:',node.id);
          warnedText=clipped?value:null;
          ctx.fillText(value ?? '',box.x,box.y);ctx.restore();
        };
        drawText(text);
        const texture = new THREE.CanvasTexture(canvas); texture.colorSpace = THREE.SRGBColorSpace; texture.flipY = false;
        const label = new THREE.Mesh(geometry,new THREE.MeshBasicMaterial({map:texture,transparent:true,depthTest:false,depthWrite:false,side:THREE.DoubleSide}));
        label.material.clippingPlanes = planes;
        label.position.copy(mesh.position); label.scale.copy(mesh.scale); label.renderOrder = order++; next.add(label); item.label = label; item.canvas = canvas; item.context = ctx; item.drawText = drawText;
      }
      item.update = () => {
        const value = resolveBinding(node,state);
        mesh.scale.x = value.width; mesh.position.x = left + value.width / 2;
        item.setImage?.(value.image);
        item.updateImage?.(value.width);
        item.ownVisible = value.visible;
        if (item.label) {
          item.label.scale.x = value.width; item.label.position.x = mesh.position.x;
          if (item.lastText !== value.text) { item.drawText(value.text); item.label.material.map.needsUpdate = true; item.lastText = value.text; }
        }
      };
      item.update();
      item.updateVisibility = () => { mesh.visible = item.ownVisible && (!parent || parent.mesh.visible); if (item.label) item.label.visible = mesh.visible; if (item.image) item.image.visible = mesh.visible; for (const child of item.children) child.updateVisibility(); };
      item.updateVisibility();
      const childClips = node.style?.clip ? [...clips, {left, top, right:left+w, bottom:top+h}] : clips;
      (node.children || []).forEach(child => add(child,left,top,item,childClips));
    }
    try { add(doc.root,0,0); } catch (error) { release(next); throw error; }
    const old = scene; scene = next; camera = viewCamera; clicks = targets; current = doc; dependencies = nextDependencies; release(old);
    status.textContent = `갱신 ${new Date().toLocaleTimeString()} · ${elapsed.toFixed(1)} ms`;
    resize();
  }
  function resize() {
    if (!camera || !current) return;
    const w = container.clientWidth, h = container.clientHeight; if (!w || !h) return;
    renderer.setSize(w,h,false);
    const ratio = Math.min(w/current.viewport.width,h/current.viewport.height);
    const vw = current.viewport.width*ratio, vh = current.viewport.height*ratio;
    renderer.setViewport((w-vw)/2,(h-vh)/2,vw,vh); renderer.setScissor((w-vw)/2,(h-vh)/2,vw,vh); renderer.setScissorTest(true);
    renderer.render(scene,camera);
  }
  const observer = new ResizeObserver(resize); observer.observe(container);
  function onClick(e) {
    if (!camera || !current) return;
    const rect = renderer.domElement.getBoundingClientRect(), ratio = Math.min(rect.width/current.viewport.width,rect.height/current.viewport.height);
    const vw = current.viewport.width*ratio, vh = current.viewport.height*ratio;
    const x = e.clientX-rect.left-(rect.width-vw)/2, y = e.clientY-rect.top-(rect.height-vh)/2;
    if (x < 0 || y < 0 || x > vw || y > vh) return;
    const ray = new THREE.Raycaster(); ray.setFromCamera(new THREE.Vector2(x/vw*2-1,1-y/vh*2),camera);
    const hits = ray.intersectObjects(clicks.filter(mesh => mesh.visible)).filter(hit => hit.object.userData.clips.every(r => hit.point.x >= r.left && hit.point.x <= r.right && hit.point.y >= r.top && hit.point.y <= r.bottom)).sort((a,b) => b.object.renderOrder-a.object.renderOrder);
    if (hits.length) { const detail = hits[0].object.userData.uil; console.log('uil-event',detail); window.dispatchEvent(new CustomEvent('uil-event',{detail})); }
  }
  renderer.domElement.addEventListener('click',onClick);
  async function refresh() {
    const id = ++generation, start = performance.now();
    try { const result = await loadUil(options.url); if (disposed || id !== generation || result.text === lastText) return; renderDoc(result.document, performance.now()-start); lastText = result.text; }
    catch (error) { console.warn('UIL 로드 실패:',error); }
  }
  if (options.document) renderDoc(options.document);
  if (options.url) { refresh(); if (options.watch) timer = setInterval(refresh,400); }
  return {setDocument: renderDoc, refresh, setState(partial) { if (!partial || typeof partial !== 'object' || Array.isArray(partial)) throw new TypeError('state must be an object'); Object.assign(state, partial); const affected = new Set(); for (const key of Object.keys(partial)) for (const item of dependencies.get(key) || []) affected.add(item); for (const item of affected) item.update(); for (const item of affected) item.updateVisibility(); resize(); }, getState() { return {...state}; }, dispose() { disposed = true; clearInterval(timer); observer.disconnect(); renderer.domElement.removeEventListener('click',onClick); release(scene); geometry.dispose(); renderer.dispose(); renderer.domElement.remove(); status.remove(); }};
}
