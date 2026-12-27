export const hotels=['Meridian','Aurum','Mirador','Shinrin','Laguna','Bellavista','Maris','Orangerie'];
export const colors=['#ef5045','#268afd','#3ccb88','#f7be1b'];
const $=id=>document.getElementById(id);
const board=$('board'), layer=$('labels'), ctx=layer.getContext('2d');
const gl=board.getContext('webgl',{antialias:true});
const {sin,cos,PI}=Math, tau=2*PI;
const cream=0xffefcf,ink=0x143348,gold=0xf5bd55,water=0x26c9da;
let data=[],angle=0,zoom=1,scene,program,buffer,scale,dx=0,dy=0;
function rgb(c,k=1){return [c>>16,(c>>8)&255,c&255].map(n=>n*k/255)}
function tri(a,b,c,color,shade=1){
    const col=rgb(color,shade);
    data.push(...a,...col,...b,...col,...c,...col);
}
function prism(x,y,z,w,d,h,c,n=4,taper=1,r=0){
    const ring=(j,s,H)=>{
        const t=tau*(j+.5)/n;
        const u=w*s*cos(t)/(n===4?Math.SQRT2:2), v=d*s*sin(t)/(n===4?Math.SQRT2:2);
        return [x+u*cos(r)-v*sin(r),y+u*sin(r)+v*cos(r),H];
    };
    for(let i=0;i<n;i++){
        const a=ring(i,1,z), b=ring(i+1,1,z), p=ring(i,taper,z+h), q=ring(i+1,taper,z+h);
        const k=.74+.19*cos(tau*(i+1)/n+r+2.35);
        tri(a,b,p,c,k);tri(p,b,q,c,k);tri([x,y,z+h],p,q,c);
    }
}
function garden(x,y,i){
    prism(x,y,0,3.83,2.77,.06,0x88c579,24);
    prism(x+.77,y-.68,.061,1.35,.86,.04,cream,18);
    prism(x+.77,y-.68,.104,1.17,.71,.02,water,18);
    for(let j=0;j<7;j++){
        const a=j*.78-.32,u=x+1.54*cos(a),v=y+1.07*sin(a);
        prism(u,v,.06,.085,.085,.56,0x985938);
        prism(u,v,.28,.45,.45,.63,i===3?0xff9db6:j%2?0x379552:0x168568,8,.33);
        for(let l=0;l<3;l++)prism(u+.13*l-.13,v-.14,.063,.132,.132,.14,l===1?0xff8b71:0x50ac62,7,.6);
    }
    for(const k of [-1,1]){
        prism(x+.73+.43*k,y-.99,.07,.037,.037,.37,ink);
        prism(x+.73+.43*k,y-.99,.44,.47,.47,.118,k===1?cream:0xff614b,10,.12);
    }
}
function hotel(x,y,i,level){
    const accent=[0x1b6799,0xc17b35,0xf27d43,0xbb3629,0xb35c31,0xec8877,0x38b5ab,0x4ab79d][i];
    garden(x,y,i);
    if(i===3){
        for(let j=0;j<3+level;j++){
            const w=2.04-j*.205,z=.07+j*.48;
            prism(x,y,z,w*.76,w*.56,.42,accent);
            for(let u=-2;u<=2;u++)prism(x+u*w*.122,y-w*.283,z+.08,w*.087,.032,.238,cream);
            prism(x,y,z+.38,w,w*.81,.24,ink,4,.44);
        }
        prism(x,y,1.68+level*.48,.12,.12,.41,gold,8,.1);
    }else if(i===4){
        for(let j=-1;j<2;j++){
            prism(x+j*.92,y+.13,.07,.85,.85,.59,0xdda15b);
            prism(x+j*.92,y-.304,.09,.38,.04,.39,ink);
            prism(x+j*.92,y+.13,.66,1.04,1.04,.6,accent,4,.17);
        }
    }else{
        const n=[8,6,4,4,4,8,18,14][i];
        for(let j=-1;j<=1;j++){
            const X=x+j*.84,Y=y+.29-(i===5?.63:.13)*Math.abs(j);
            const floors=Math.max(2,[8,7,3,0,0,4,4,3][i]+level-2*Math.abs(j));
            for(let l=0;l<floors;l++){
                const z=.065+l*.296;
                prism(X,Y,z,.836,.78,.28,i<2?accent:cream,n);
                for(let k=-1;k<=1;k++)prism(X+k*.214,Y-.365,z+.03,.143,.092,.183,l%3===0&&k===1?gold:ink);
                prism(X,Y,z+.24,.91,.846,.059,i===1?ink:i<2?gold:accent,n);
            }
            prism(X,Y,.069+floors*.296,.942,.89,i===5?.51:.16,i===5?ink:accent,n,i===5?.17:.78);
        }
    }
    for(let j=0;j<level;j++)prism(x-1.09+j*.229,y-.823,.085,.156,.156,.25,gold,6,.86);
}
const centers=[[-7,3.75],[-2.8,3.29],[1.68,3.83],[6.68,3.3],[7.09,-3.22],[2.43,-3.52],[-2.22,-3.28],[-6.93,-3.41]];
// Two sweeping arcs through the hotel grounds and rounded ends
function point(t){
    const i=t%16, side=t%32<16?1:-1;
    if(!i)return [-10*side,0];
    const x=(i-8)*1.25;
    return [side*x,side*(1.17+.28*cos(x*1.25))+.18*sin(x*1.3)];
}
function build(){
    data=[];
    prism(0,0,-.46,22,12,.32,ink);
    prism(0,0,-.14,21.94,11.94,.09,gold);
    prism(0,0,-.05,21.76,11.76,.05,0x559d86);
    centers.forEach(([x,y],i)=>hotel(x,y,i,scene?.stars[i]||0));
    for(let i=0;i<32;i++){
        const [x,y]=point(i),[u,v]=point(i+1),a=Math.atan2(v-y,u-x),len=Math.hypot(u-x,v-y);
        const width=Math.min(.93,len*.95);
        prism((x+u)/2,(y+v)/2,.01,len+.15,width+.12,.057,ink,4,1,a);
        prism((x+u)/2,(y+v)/2,.071,len*.933,width,.022,i%4===3?gold:cream,4,1,a);
    }
    const players=scene?.players||[];
    players.forEach(({pos},i)=>{
        const [x,y]=point(pos),[u,v]=point(pos+1);
        const stack=players.slice(0,i).filter(p=>p.pos===pos).length;
        const a=Math.atan2(v-y,u-x),z=.12+.264*stack,c=parseInt(colors[i].slice(1),16);
        const X=(x+u)/2,Y=(y+v)/2;
        prism(X,Y,z,.55,.3,.135,c,4,1,a);
        prism(X,Y,z+.135,.31,.272,.115,ink,4,.81,a);
        prism(X,Y,z+.248,.246,.21,.019,c,4,1,a);
    });
}
function init(){
    program=gl.createProgram();
    function attach(type,src){
        const sh=gl.createShader(type);
        gl.shaderSource(sh,src);gl.compileShader(sh);
        if(!gl.getShaderParameter(sh,gl.COMPILE_STATUS))throw Error(gl.getShaderInfoLog(sh));
        gl.attachShader(program,sh);
    }
    attach(gl.VERTEX_SHADER,'attribute vec3 p,c;uniform vec4 view;uniform vec2 pan;varying vec3 color;void main(){float x=p.x*view.x-p.y*view.y;float y=p.x*view.y+p.y*view.x;gl_Position=vec4((x+pan.x)*view.z,(.78*y+.626*p.z+pan.y)*view.w,(.626*y-.78*p.z)/30.,1.);color=c;}');
    attach(gl.FRAGMENT_SHADER,'precision mediump float;varying vec3 color;void main(){gl_FragColor=vec4(color,1.);}');
    gl.linkProgram(program);
    if(!gl.getProgramParameter(program,gl.LINK_STATUS))throw Error(gl.getProgramInfoLog(program));
    gl.useProgram(program);buffer=gl.createBuffer();gl.bindBuffer(gl.ARRAY_BUFFER,buffer);
    ['p','c'].forEach((key,i)=>{
        const loc=gl.getAttribLocation(program,key);gl.enableVertexAttribArray(loc);
        gl.vertexAttribPointer(loc,3,gl.FLOAT,false,24,i*12);
    });
    gl.enable(gl.DEPTH_TEST);
}
function paint(){
    const w=board.clientWidth,h=board.clientHeight,d=Math.min(devicePixelRatio,2);
    if(!w||!h)return;
    for(const e of [board,layer]){e.width=w*d;e.height=h*d;}
    const C=cos(angle),S=sin(angle);
    scale=zoom*Math.min(w/(22.7*Math.abs(C)+12.6*Math.abs(S)),(h-50)/(12.8*Math.abs(C)+20*Math.abs(S)));
    const Y=dy-.23;
    if(gl){
        gl.viewport(0,0,board.width,board.height);
        gl.clear(gl.COLOR_BUFFER_BIT|gl.DEPTH_BUFFER_BIT);
        gl.uniform4f(gl.getUniformLocation(program,'view'),C,S,2*scale/w,2*scale/h);
        gl.uniform2f(gl.getUniformLocation(program,'pan'),dx,Y);
        gl.drawArrays(gl.TRIANGLES,0,data.length/6);
    }
    ctx.scale(d,d);ctx.textAlign='center';ctx.textBaseline='middle';
    function label(x,y,z,txt,col,sz){
        const X=w/2+scale*(x*C-y*S+dx),V=h/2-scale*(.78*(x*S+y*C)+z*.626+Y);
        ctx.font='bold '+sz+'px system-ui';
        const width=ctx.measureText(txt).width+10;
        ctx.fillStyle='#102438ed';ctx.fillRect(X-width/2,V-sz*.79,width,sz*1.6);
        ctx.fillStyle=col;ctx.fillText(txt,X,V);
    }
    centers.forEach(([x,y],i)=>{
        const id=scene?.owner[i]??-1;
        label(x,y-1.32,.1,(i+1)+' '+hotels[i]+(id>=0?' ★'+scene.stars[i]:''),colors[id]||'#fff5db',Math.min(17,Math.max(9,scale*.32)));
    });
    for(let i=0;i<32;i++){
        const [x,y]=point(i),[u,v]=point(i+1);
        const p=scene?.players.findIndex(s=>s.pos===i)??-1;
        if(!gl||p<0&&Math.hypot(x-u,y-v)*scale>22)
            label((x+u)/2,(y+v)/2,.13,p>=0?'●':String(1+Math.floor(i/4)),colors[p]||'#ffdf99',10);
    }
}
export function draw(s){
    scene=s;
    if(gl){
        if(!program)init();
        build();gl.bufferData(gl.ARRAY_BUFFER,new Float32Array(data),gl.STATIC_DRAW);
    }
    paint();
}
$('left').onclick=()=>{angle+=.23;paint()};
$('right').onclick=()=>{angle-=.23;paint()};
$('reset').onclick=()=>{zoom=1;angle=dx=dy=0;paint()};
$('zoom').onclick=()=>{zoom=Math.min(3,zoom+.4);paint()};
layer.onwheel=e=>{e.preventDefault();zoom=Math.max(1,Math.min(3,zoom-e.deltaY*.002));paint()};
layer.onpointerdown=e=>layer.setPointerCapture(e.pointerId);
layer.onpointermove=e=>{
    if(!layer.hasPointerCapture(e.pointerId))return;
    dx=Math.max(-10,Math.min(10,dx+e.movementX/scale));
    dy=Math.max(-7,Math.min(7,dy-e.movementY/scale));paint();
};
window.addEventListener('resize',paint);
