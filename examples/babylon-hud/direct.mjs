import { Engine, Scene, FreeCamera, Vector3, HemisphericLight, MeshBuilder } from '@babylonjs/core';
import { AdvancedDynamicTexture, Rectangle, TextBlock, Button, Control } from '@babylonjs/gui';
const game = document.querySelector('#game');
const engine = new Engine(game, true);
const scene = new Scene(engine);
const camera = new FreeCamera('camera', new Vector3(0, 2, -6), scene);
camera.setTarget(Vector3.Zero());
new HemisphericLight('light', new Vector3(0, 1, 0), scene);
MeshBuilder.CreateBox('box', {}, scene);
const texture = AdvancedDynamicTexture.CreateFullscreenUI('hud', true, scene);
texture.idealWidth = 320; texture.idealHeight = 180; texture.useSmallestIdeal = true;
function position(control, x,y,w,h) { control.horizontalAlignment=Control.HORIZONTAL_ALIGNMENT_LEFT; control.verticalAlignment=Control.VERTICAL_ALIGNMENT_TOP; control.left=`${x}px`; control.top=`${y}px`; control.width=`${w}px`; control.height=`${h}px`; }
function rectangle(parent,x,y,w,h,color) { const c=new Rectangle(); position(c,x,y,w,h); c.thickness=0; c.background=color; parent.addControl(c); return c; }
function label(parent,x,y,w,h,text,size) { const c=new TextBlock(); position(c,x,y,w,h); c.text=text; c.color='white'; c.fontSize=size; c.textHorizontalAlignment=Control.HORIZONTAL_ALIGNMENT_LEFT; c.textVerticalAlignment=Control.VERTICAL_ALIGNMENT_TOP; parent.addControl(c); return c; }
function button(parent,x,y,w,h,text,action) { const c=Button.CreateSimpleButton(text,text); position(c,x,y,w,h); c.thickness=0; c.background='#334455'; c.color='white'; c.fontSize=12; c.onPointerUpObservable.add(action); parent.addControl(c); return c; }
const bar=rectangle(texture,10,10,100,12,'#662222'); rectangle(bar,0,0,70,12,'#55cc66');
label(texture,10,27,140,18,'Score: 42',12);
const menu=rectangle(texture,95,55,130,70,'#223344'); menu.isVisible=false;
label(menu,10,8,110,18,'Paused',14); button(menu,20,32,90,22,'Resume',()=>{menu.isVisible=false;});
button(texture,250,5,60,22,'Pause',()=>{menu.isVisible=true;});
window.addEventListener('resize',()=>engine.resize());
function renderFrame() { scene.render(); }
engine.runRenderLoop(renderFrame);
window.example={engine,renderFrame};

window.exampleReady = performance.now();
