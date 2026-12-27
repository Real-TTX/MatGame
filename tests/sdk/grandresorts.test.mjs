import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';

test('Grand Resorts builds valid 3D geometry with every hotel and four guests',async()=>{
    const source=readFileSync(new URL('../../src/GrandResorts.Module/wwwroot/world.js',import.meta.url),'utf8');
    const module=await import('data:text/javascript;base64,'+Buffer.from(
        'const window={addEventListener(){}}, document={getElementById(){return {getContext(){return null}}}};'+source+
        '\nexport function render(s){scene=s;build();return data};export {point}').toString('base64'));
    assert.equal(module.hotels.length,8);
    assert.deepEqual(module.point(0),module.point(32));
    for(let i=0;i<32;i++){
        const [x,y]=module.point(i),[u,v]=module.point(i+1);
        assert.ok(Math.hypot(u-x,v-y)>1);
    }
    for(let level=0;level<=4;level++){
        const vertices=module.render({stars:Array(8).fill(level),players:[0,1,1,31].map(pos=>({pos}))});
        assert.ok(vertices.length>10000);
        assert.equal(vertices.length%18,0);
        assert.ok(vertices.every(Number.isFinite));
    }
});
