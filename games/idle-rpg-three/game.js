import * as THREE from '../../runtimes/threejs/vendor/three.module.min.js';
import { mountUil } from '../../runtimes/threejs/renderer.js';
import { validateUil } from '../../runtimes/threejs/uil-loader.js';
import { initialState, hit, hurt, respawn } from './logic.mjs';
import { initialInventory, addDrop, sortInventory, useItem, itemKey, rarityNames, nextSort, slotCountFromUil } from './inventory.mjs';

const game = document.querySelector('#game');
const scene = new THREE.Scene();
const camera = new THREE.OrthographicCamera(-8, 8, 4.5, -4.5, 0.1, 30);
camera.position.z = 10;
const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: false });
renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
renderer.outputColorSpace = THREE.SRGBColorSpace;
game.prepend(renderer.domElement);
const resize = () => renderer.setSize(game.clientWidth, game.clientHeight, false);
new ResizeObserver(resize).observe(game); resize();
const loader = new THREE.TextureLoader();
function texture(path) {
  const t = loader.load(path);
  t.colorSpace = THREE.SRGBColorSpace;
  t.magFilter = THREE.NearestFilter;
  return t;
}
function plane(w, h, map, z) {
  const mesh = new THREE.Mesh(new THREE.PlaneGeometry(w, h), new THREE.MeshBasicMaterial({ map, transparent: true, depthWrite: false }));
  mesh.position.z = z; scene.add(mesh); return mesh;
}
const fieldTexture = texture('../assets/field-clean.png');
const field = plane(16.5, 9.28, fieldTexture, 0);
function sprite(path, w, h, x, y) {
  const t = texture(path); t.repeat.set(0.25, 1 / 3);
  const mesh = plane(w, h, t, 2); mesh.position.set(x, y, 2);
  return { mesh, t };
}
const hero = sprite('../assets/hero-atlas/hero.png', 3.4, 4.54, -2.4, -1.1);
const monster = sprite('../assets/slime-atlas/slime.png', 3.1, 4.14, 3.4, -1.3);
function frame(s, row, index) { s.t.offset.set((index % 4) / 4, (2 - row) / 3); }
const monsterTypes = [
  { name: '숲 슬라임', texture: monster.t },
  { name: '숲 고블린', texture: texture('../assets/goblin-atlas/goblin.png') },
  { name: '떠도는 해골', texture: texture('../assets/skeleton-atlas/skeleton.png') },
];
for (const type of monsterTypes) type.texture.repeat.set(0.25, 1 / 3);
let monsterIndex = 0;
function effect(path, x, y, size) {
  const t=texture(path); t.repeat.set(0.25,1);
  const mesh=plane(size/4,size,t,3); mesh.position.set(x,y,3);mesh.visible=false;
  return {mesh,t};
}
const slash=effect('../assets/effects/slash.png',2.7,-0.4,6.5);
const impact=effect('../assets/effects/hit.png',3.4,-0.4,4.8);
const reward=effect('../assets/effects/gold.png',3.4,0,4.8);
function effectFrame(e, active, progress) {
  e.mesh.visible=active;
  if(active) e.t.offset.x=Math.min(3,Math.floor(progress*4))/4;
}
await document.fonts.load('16px Galmuri');
const catalogResponse=await fetch('../assets/items/index.json');
if(!catalogResponse.ok) throw new Error('아이템 메타데이터를 불러오지 못했다.');
const catalog=await catalogResponse.json();
const panel = document.querySelector('#inventory');
const hud = mountUil(document.querySelector('#hud'), {url: '../../out/hud.json', watch: true, assetBase: '../../out/', fontFamily: 'Galmuri, monospace'});
const inventory = mountUil(document.querySelector('#inventory-view'), {url: '../../out/inventory.json', watch: true, assetBase: '../../out/', fontFamily: 'Galmuri, monospace'});
let state=initialState(), items=initialInventory(catalog), selected=null, sortMode=null, sortDirection='asc', slotCount=0, lastInventoryText='';
let stage=1, cycle=0, lastTime=null, lastHit=-1, hurtThisCycle=false;
function syncHud() { hud.setState({inventoryButtonVisible:true, hp:state.hp, hpRatio:state.hp/100, gold:state.gold, stage, enemyHp:state.enemyHp, enemyHpRatio:state.enemyHp/30, enemy:monsterTypes[monsterIndex].name}); }
function syncInventory() {
  const item=items.find(entry=>itemKey(entry)===selected);
  const details=item ? `${item.name} · ${rarityNames[item.rarity]} · ${item.quantity}개 · ${['potion','healthsmall','healthmedium','healthlarge'].includes(item.id)?'체력 30 회복':'모험에서 얻은 아이템'}` : '아이템을 선택한다';
  const names={name:'이름',quantity:'수량',grade:'등급'};
  const bindings={detail:details, sortLabel:sortMode ? `정렬: ${names[sortMode]} ${sortDirection==='asc'?'▲':'▼'}` : '정렬 기준을 선택한다'};
  for(let i=0;i<slotCount;i++) {
    const slot=items[i];
    bindings[`slotIcon${i}`]=slot ? `../games/assets/items/${slot.id}.png` : '';
    bindings[`slotFrame${i}`]=slot ? `../games/assets/ui/rarity/${slot.rarity}.png` : '../games/assets/ui/rarity/common.png';
  }
  inventory.setState(bindings);
}
async function readInventorySlots() {
  try {
    const response=await fetch('../../out/inventory.json',{cache:'no-store'});if(!response.ok)return;
    const text=await response.text();if(text===lastInventoryText)return;
    const document=validateUil(JSON.parse(text));slotCount=slotCountFromUil(document);lastInventoryText=text;syncInventory();
  } catch(error) { console.warn('인벤토리 상태 동기화 실패:',error); }
}
readInventorySlots();setInterval(readInventorySlots,400);
function toggleInventory() { panel.classList.toggle('open');syncInventory(); }
addEventListener('keydown', e => { if ((e.key.toLowerCase()==='i' || e.key==='Escape') && !e.repeat) { if (e.key !== 'Escape' || panel.classList.contains('open')) toggleInventory(); } });
addEventListener('uil-event', ({detail}) => {
  const event=detail.event;
  if(event==='toggleInventory' || event==='inventory.close') toggleInventory();
  else if(event.startsWith('inventory.select.')) { const index=Number(event.slice('inventory.select.'.length));selected=items[index] ? itemKey(items[index]) : null;syncInventory(); }
  else if(event.startsWith('sort:')) { const modes={'sort:name':'name','sort:quantity':'quantity','sort:rarity':'grade'};if(!Object.hasOwn(modes,event)){console.warn('알 수 없는 정렬 이벤트:',event);return} const next=nextSort(sortMode,sortDirection,modes[event]);sortMode=next.mode;sortDirection=next.direction;items=sortInventory(items,sortMode,sortDirection);syncInventory(); }
  else if(event==='inventory.use') { const result=useItem(items,selected,state.hp);items=result.items;state={...state,hp:result.hp};if(!items.some(item=>itemKey(item)===selected))selected=null;syncHud();syncInventory(); }
});
syncHud();syncInventory();
function popup(text, kind='') { const el=document.createElement('span');el.className=`popup ${kind}`;el.textContent=text;document.querySelector('#popups').append(el);el.addEventListener('animationend',()=>el.remove(),{once:true}); }
function applyHit() {
  state=hit(state); syncHud();
  popup('−10');
  if(state.enemyHp===0){items=addDrop(items,stage,catalog);if(sortMode)items=sortInventory(items,sortMode,sortDirection);syncInventory();popup('+12 G','gold')}
}
function applyHurt() { state=hurt(state);syncHud();syncInventory();popup('−5','hurt'); }
function animate(now) {
  if(lastTime===null)lastTime=now;
  const dt=Math.min((now-lastTime)/1000,0.1);lastTime=now;cycle+=dt;
  if(cycle>=6){cycle-=6;state=respawn(state);stage++;lastHit=-1;hurtThisCycle=false;monsterIndex=(monsterIndex+1)%monsterTypes.length;monster.t=monsterTypes[monsterIndex].texture;monster.mesh.material.map=monster.t;syncHud()}
  const hitIndex = cycle>=1 && cycle<3.4 ? Math.floor((cycle-1)/0.8) : -1;
  if(hitIndex>=0 && hitIndex<3 && hitIndex!==lastHit){lastHit=hitIndex;applyHit()}
  if(cycle>=2.45 && cycle<3.4 && !hurtThisCycle){hurtThisCycle=true;applyHurt()}
  const isHit=hitIndex>=0 && hitIndex<3 && (cycle-1)%0.8<0.22;
  const walk=cycle<0.8 || (cycle>4.7 && cycle<5.1);
  const heroRow=walk?1:(isHit?2:0), monsterRow=isHit?2:(walk?1:0);
  const f=Math.floor(now/140)%4;frame(hero,heroRow,f);frame(monster,monsterRow,f);
  const fade=cycle>3.4 && cycle<5.1 ? Math.max(0,1-(cycle-3.4)*1.4) : cycle>=5.1 ? Math.min(1,(cycle-5.1)*2) : 1;
  monster.mesh.material.opacity=fade; monster.mesh.material.color.set(isHit?'#ffb9a2':'#ffffff');
  monster.mesh.position.x=3.4+(isHit?0.15:0)+(cycle>5.1?(6-cycle)*0.7:0);
  monster.mesh.position.y=-1.3+(isHit?0.12:Math.sin(now/250)*0.04);
  const approach = cycle < 0.8 ? cycle / 0.8 : cycle < 4.7 ? 1 : Math.max(0, 1 - (cycle - 4.7) / 0.4);
  hero.mesh.position.x=-2.4 + approach * 3.5 + (walk?Math.sin(now/210)*0.06:0) + (isHit?0.12:0);
  const impactProgress=((cycle-1)%0.8)/0.22;
  effectFrame(slash,isHit,impactProgress);effectFrame(impact,isHit,impactProgress);
  effectFrame(reward,cycle>3.4 && cycle<4.3,(cycle-3.4)/0.9);
  const shake=isHit?0.045:0; camera.position.x=Math.sin(now*0.08)*shake;camera.position.y=Math.cos(now*0.07)*shake;
  field.position.x=Math.sin(now/5000)*0.04;
  renderer.render(scene,camera);requestAnimationFrame(animate);
}
requestAnimationFrame(animate);
