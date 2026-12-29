// Recreate the reference buoy from the authoring profiles before effects were added.
// No model data, scene fragments or parse errors may be printed by this check.
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const {isDeepStrictEqual} = require('node:util');
const {createHash} = require('node:crypto');

const models=[],accessors=[],bufferViews=[],buffers=[],materials=[],primitives=[];
const tau=Math.PI*2;
let cursor=0;
function storeData(arr,vertex){
    const bytes=Buffer.from(arr.buffer);
    const id=bufferViews.length;
    bufferViews.push({buffer:0,byteOffset:cursor,byteLength:bytes.length});
    let acc={bufferView:id,count:vertex?arr.length/3:arr.length,componentType:vertex?5126:5123,type:vertex?'VEC3':'SCALAR'};
    if(vertex) for(let name of ['min','max'])acc[name]=[0,1,2].map(n=>Math[name](...arr.filter((_,i)=>i%3==n)));
    accessors.push(acc);buffers.push(bytes);cursor+=bytes.length;
    if(cursor%4){buffers.push(Buffer.alloc(4-cursor%4));cursor+=4-cursor%4}
    return id
}
function mat(color,metal,rough,light=[0,0,0]){let id=materials.length;
    materials.push({pbrMetallicRoughness:{baseColorFactor:[...color.map(x=>x*x),1],metallicFactor:metal,roughnessFactor:rough},emissiveFactor:light});
    models.push({v:[],f:[]});return id;}
let red=mat([.72,.098,.029],.38,.34), iron=mat([.18,.21,.23],.78,.31), edge=mat([.44,.52,.62],.8,.26), white=mat([.86,.75,.57],.06,.53),glass=mat([1,.38,.03],0,.44,[1,.37,.025]),lamp=mat([1,.9,.29],0,.5,[1,.72,.24]);
function lathe(id,profile,seg=24,cx=0,cz=0){
  let {v,f}=models[id];
  for(let j=0;j<profile.length;j++){
    const [y,r]=profile[j],off=v.length/3;
    for(let i=0;i<seg;i++){
       let a=tau*i/seg;v.push(cx+Math.cos(a)*r,y,cz+Math.sin(a)*r);
       if(j){let b=off+i,c=off+(i+1)%seg;
         if(profile[j-1][1])f.push(b-seg,b,c-seg);if(r)f.push(c-seg,b,c);
       }
    }
  }
}
function ring(id,y,r,d,seg=32){lathe(id,Array.from({length:7},(_,i)=>[y+d*Math.sin(tau*i/6),r+d*Math.cos(tau*i/6)]),seg)}
lathe(iron,[[0,0],[0,.12],[.08,.12],[.215,.3],[.23,.31],[.24,0]]);
lathe(red,[[.19,0],[.19,.28],[.22,.304],[.34,.304],[.37,.265],[.39,.115],[.375,0]]);
ring(iron,.273,.302,.017);ring(red,.332,.296,.009);ring(edge,.235,.3,.004);
lathe(iron,[[.382,0],[.382,.144],[.398,.144],[.404,.075],[.404,0]]);
lathe(red,[[.40,.098],[.53,.086]]); lathe(white,[[.53,.086],[.615,.078]]);lathe(red,[[.615,.078],[.72,.072]]);
lathe(iron,[[.713,0],[.713,.103],[.737,.103],[.737,0]]);
lathe(glass,[[.735,.071],[.82,.071],[.84,.045],[.84,0]]);
lathe(lamp,[[.76,.072],[.805,.072]]);
lathe(red,[[.827,0],[.827,.096],[.843,.092],[.874,.04],[.874,0]]);
lathe(edge,[[.873,.011],[1,.005],[1,0]],8);
for(let i=0;i<8;i++){
   let x=Math.cos(i*tau/8),z=Math.sin(i*tau/8);
   lathe(red,[[.36,.008],[.523,.008]],6,x*.238,z*.238);
   lathe(iron,[[.735,.005],[.832,.005]],5,x*.078,z*.078);
   lathe(edge,[[.399,.011],[.412,.011],[.412,0]],6,x*.118,z*.118);
}
ring(red,.52,.238,.009);ring(edge,.454,.238,.004);
models.forEach(({v,f},i)=>primitives.push({attributes:{POSITION:storeData(new Float32Array(v),true)},indices:storeData(new Uint16Array(f),false),material:i}));
const scene={asset:{version:"2.0"},scene:0,scenes:[{nodes:[0]}],nodes:[{mesh:0}],meshes:[{primitives}],materials,accessors,bufferViews,buffers:[{byteLength:cursor}]};
let json=JSON.stringify(scene);while(json.length%4)json+=' ';
function u(x){let b=Buffer.alloc(4);b.writeUInt32LE(x);return b}
let bytes=Buffer.concat([u(0x46546c67),u(2),u(28+json.length+cursor),u(json.length),u(0x4e4f534a),Buffer.from(json),u(cursor),u(0x004e4942),...buffers]);
let part={id:"beacon",name:"Навигационный буй",shape:"mesh",color:"#FFFFFF",body:"float",geometry:bytes.toString("base64"),values:{x:-2.1,z:2.05,size:1.04,drag:0,mass:3,glow:.055,friction:.6}};

const expectedHash = '7e70e237ca2ae888866dc9c17a25186f76cd5c0afbb8c61de9d6a7a4a9f031dc';
const hash = createHash('sha256').update(bytes).digest('hex');
const mismatch = 'Fjord object verification failed';
const invalid = 'Fjord file unavailable or invalid';

function verify(input, output) {
    let objects;
    try {
        objects = JSON.parse(input).objects;
    } catch {
        output.error(invalid);
        return 1;
    }
    if (!isDeepStrictEqual(objects, [part])) {
        output.error(mismatch);
        return 1;
    }
    output.log('Fjord objects match · GLB SHA-256', hash);
    return 0;
}

const marker = 'DUMMY-MARKER';
function rejectsSafely(input, expected) {
    const messages = [];
    const capture = (...args) => messages.push(args.join(' '));
    const code = verify(input, {log: capture, error: capture});
    return code === 1 && !messages.join('\n').includes(marker)
        && isDeepStrictEqual(messages, [expected]);
}

try {
    const changed = JSON.stringify({objects: [{...part, geometry: marker}]});
    const malformed = '{"objects":[' + marker + ']}';
    if (hash !== expectedHash) {
        process.exitCode = 1;
        console.error('Fjord reference GLB verification failed');
    } else if (!rejectsSafely(changed, mismatch) || !rejectsSafely(malformed, invalid)) {
        process.exitCode = 1;
        console.error('Fjord diagnostic verification failed');
    } else {
        const input = fs.readFileSync(path.join(__dirname, '../../scene-studio/Fjord.screenscene'), 'utf8');
        process.exitCode = verify(input, console);
    }
} catch {
    process.exitCode = 1;
    console.error(invalid);
}
