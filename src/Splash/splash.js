// Заставка: осколки перематываются назад и собираются в голову козла, проходит луч, за ней бежит киноплёнка. По любой кнопке закрывается диафрагма.
// Голова и шейдер кристалла те же, что в GOAT Music (app/ui/splash.js).
{
  const P = {
    A: [0, .2, .26], H1: [.27, .8, .12], H2: [.66, 1.1, -.02], H3: [1.16, 1.12, -.25], H4: [.82, .9, -.05], H5: [.53, .6, .06], H6: [.42, .3, .1], R1: [.35, .5, .3], R2: [.62, .89, .16],
    E1: [.4, .12, .1], E2: [.62, .15, 0], E3: [1.04, -.04, -.18], E4: [.78, -.14, 0], E5: [.46, -.15, .1], EM: [.68, 0, .14],
    B: [.2, 0, .4], F: [0, -.08, .52], EO: [.39, -.08, .22], EI: [.12, -.27, .4], EB: [.29, -.31, .27], J1: [.26, -.62, .16], J2: [.17, -.86, .2], M: [0, -.62, .54], N: [0, -.95, .34], BJ: [.13, -.93, .2], D: [0, -1.34, .08]
  }
  const FACES = 'A H1 R1,A R1 B,B R1 H6,R1 H5 H6,H1 R2 R1,R1 R2 H5,H1 H2 R2,H2 H3 R2,R2 H3 H4,R2 H4 H5,B H6 E1,E1 E2 EM,E2 E3 EM,E3 E4 EM,E4 E5 EM,E5 E1 EM,A B F,B E1 EO,E1 E5 EO,B EO EI,F B EI,EO E5 EB,E5 J1 EB,EB J1 EI,EI J1 M,F EI M,M J1 J2,M J2 N,N J2 BJ,N BJ D'
  const EYE = 'EI EO EB'
  const { random, min, max, sin, exp } = Math, clamp = v => min(1, max(0, v)), ease = v => 1 - (1 - clamp(v)) ** 3
  const mid = (a, b) => a.map((v, i) => (v + b[i]) / 2), sub = (a, b) => a.map((v, i) => v - b[i]), cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]], unit = a => { const l = Math.hypot(...a) || 1; return a.map(v => v / l) }
  function mesh() {
    const out = []
    const shard = (tri, kind) => { const c = mid(mid(tri[0], tri[1]), tri[2]); let n = unit(cross(sub(tri[1], tri[0]), sub(tri[2], tri[0]))); if (n[2] < 0) n = n.map(v => -v); if (!kind) n = unit(n.map(v => v + (random() - .5) * .3)); const s = [random(), random(), random(), kind]; for (const v of tri) out.push(...v, ...c, ...n, ...s) }
    const cut = ([a, b, c], kind) => { const x = mid(a, b), y = mid(b, c), z = mid(c, a); for (const t of [[a, x, z], [x, b, y], [z, y, c], [x, y, z]]) shard(t, kind) }
    for (const m of [1, -1]) { const tri = f => f.split(' ').map(k => [P[k][0] * m, P[k][1], P[k][2]]); FACES.split(',').forEach(f => cut(tri(f), 0)); shard(tri(EYE), 1) }
    // Осколки, которые остаются парить вокруг головы.
    for (let i = 0; i < 70; i++) { const a = random() * 6.28, r = 1.35 + random() * 1.5, c = [r * Math.cos(a) * 1.35, r * sin(a) * .8, (random() - .6) * 1.4], z = .015 + random() ** 3 * .075, v = [[0, z * 1.7, 0], [z, 0, 0], [0, 0, z], [-z, 0, 0], [0, 0, -z], [0, -z * 1.7, 0]].map(q => q.map((t, j) => t + c[j])), s = [random(), random(), random(), 2]
      for (const f of [[0, 1, 2], [0, 2, 3], [0, 3, 4], [0, 4, 1], [5, 1, 2], [5, 2, 3], [5, 3, 4], [5, 4, 1]]) { const t = f.map(j => v[j]), n = unit(sub(mid(mid(t[0], t[1]), t[2]), c)); for (const q of t) out.push(...q, ...c, ...n, ...s) } }
    return new Float32Array(out)
  }

  const FULL = '#version 300 es\nout vec2 q;void main(){vec2 p=vec2(gl_VertexID&1,gl_VertexID>>1)*2.;q=p;gl_Position=vec4(p*2.-1.,.999,1);}', HEAD = '#version 300 es\nprecision highp float;out vec4 o;'
  const FILM = HEAD + `in vec2 q;uniform float t,a,roll,blur,show;
float h(float p){return fract(sin(p*127.1)*43758.5453);}
float w(float x){float i=floor(x),f=fract(x);f=f*f*(3.-2.*f);return mix(h(i),h(i+1.),f);}
float box(vec2 p,vec2 b,float r){vec2 d=abs(p)-b+r;return length(max(d,0.))+min(max(d.x,d.y),0.)-r;}
vec4 strip(vec2 s,float g,float off,float k,float move,float soft){
float c=cos(g),z=sin(g);vec2 p=vec2(c*s.x+z*s.y,c*s.y-z*s.x);p.y-=off+.05*sin(p.x*1.7+g*4.+t*.25);p/=k;float e=.0016/k+soft,body=smoothstep(1.+e,1.-e,abs(p.y));
p.x+=move;float id=floor(p.x/2.1);vec2 f=vec2((fract(p.x/2.1)-.5)*2.1,p.y);
float row=smoothstep(.62+e,.62-e,abs(p.y)),pic=mix(smoothstep(e,-e,box(f,vec2(.95,.62),.07)),row*.9,blur);
float sky=.16+.3*smoothstep(-.6,.6,f.y)*h(id+3.),far=-.1+.5*(w(f.x*1.6+id*9.)-.5),near=-.34+.6*(w(f.x*2.7+id*5.+4.)-.5);
vec2 sun=vec2((h(id)-.5)*1.2,.1+.3*h(id+9.));sky+=.7*smoothstep(.13+e,.13-e,length(f-sun))+.16*exp(-length(f-sun)*3.);
sky=mix(sky,.11,smoothstep(far+e,far-e,f.y));sky=mix(sky,.035,smoothstep(near+e,near-e,f.y));sky=mix(sky,.2,blur);
float hole=mix(smoothstep(e,-e,box(vec2((fract(p.x/.35)-.5)*.35,abs(p.y)-.81),vec2(.085,.085),.03)),.45*smoothstep(.1+e,.1-e,abs(abs(p.y)-.81)),blur);
float edge=smoothstep(.035,.0,abs(abs(p.y)-.985))*.16;return vec4(vec3(mix(.045,sky,pic)+edge+hole*.4)*vec3(.97,.98,1.),body);}
void main(){vec2 s=vec2((q.x-.5)*a,q.y-.5);vec3 k=vec3(.012);
vec4 x=strip(s,.62,.03,.085,roll*1.25+3.,.03);k=mix(k,x.rgb*.3,x.a);x=strip(s,-.3,.17,.15,-roll*.9+8.,.006);k=mix(k,x.rgb*.62,x.a);x=strip(s,.2,-.16,.19,roll,.0);k=mix(k,x.rgb*.9,x.a);
float d=length((s-vec2(0.,.1))*vec2(.9,1.));k*=1.-.72*smoothstep(.55,.08,d);k*=1.-.55*smoothstep(-.02,-.36,s.y)*smoothstep(.95,.3,abs(s.x));k*=1.-.5*smoothstep(.45,1.1,length(s));
o=vec4(k*show,1.);}`
  const GEMV = `#version 300 es
layout(location=0)in vec3 v;layout(location=1)in vec3 mid;layout(location=2)in vec3 n;layout(location=3)in vec4 s;uniform float t,a,z;uniform vec2 l;out vec3 P,N;out vec4 S;out float K;
mat3 rot(vec3 u,float g){float x=cos(g),y=sin(g),i=1.-x;return mat3(x+u.x*u.x*i,u.y*u.x*i+u.z*y,u.z*u.x*i-u.y*y,u.x*u.y*i-u.z*y,x+u.y*u.y*i,u.z*u.y*i+u.x*y,u.x*u.z*i+u.y*y,u.y*u.z*i-u.x*y,x+u.z*u.z*i);}
void main(){float k=clamp((t-.1-s.x*.75)/1.15,0.,1.);k=1.-pow(1.-k,3.);float b=1.-k;vec3 u=normalize(s.xyz-.5+.001);bool dust=s.w>1.5;
mat3 m=rot(u,b*9.*(s.y+.3)+(dust?t*(.3+s.x):0.));vec3 far=normalize(mid+(s.xyz-.5)*2.)*(1.2+2.4*s.z);
vec3 p=m*(v-mid)+mid+far*b;p=rot(vec3(0,0,1),b*1.6*(s.y-.2))*p;if(dust)p.y+=.05*sin(t*.8+s.y*40.);
mat3 h=rot(vec3(0,1,0),l.x)*rot(vec3(1,0,0),l.y);if(dust)h=rot(vec3(0,1,0),l.x*.5);P=h*p;N=h*(m*n);S=s;K=k*smoothstep(0.,.25,t);
float d=4.2-P.z;gl_Position=vec4(P.x*z/a,P.y*z+.30*d*.95,(d-1.)*.3,d);}`
  const GEMF = HEAD + `in vec3 P,N;in vec4 S;in float K;uniform float t,beam,flash;uniform vec3 c,eye;
float env(vec3 d){float x=sin(d.x*7.+sin(d.y*5.+1.)*2.)+sin(d.y*9.-d.z*6.+d.x*3.);return pow(clamp(.46+.3*x,0.,1.),3.2)+.9*pow(max(0.,dot(d,normalize(vec3(-.4,.8,.5)))),14.);}
void main(){vec3 V=normalize(vec3(0,0,4.2)-P),n=normalize(N);if(dot(n,V)<0.)n=-n;float br=exp(-abs(P.y-beam)*9.);
if(S.w>.5&&S.w<1.5){o=vec4(eye*(1.25+.35*sin(t*2.2))*K+br,1);return;}
vec3 j=normalize(n+(S.xyz-.5)*.55),r=reflect(-V,n);vec3 a=refract(-V,j,.44),b=refract(-V,j,.41),g=refract(-V,j,.38);a=reflect(a,j.zxy);b=reflect(b,j.zxy);g=reflect(g,j.zxy);
vec3 k=vec3(env(a*1.7+t*.05),env(b*1.7+t*.05),env(g*1.7+t*.05))*.85;k=mix(k,k*mix(c*1.8,vec3(1.),.62),.7);
float F=pow(1.-max(dot(n,V),0.),3.);k+=env(r)*(.45+F)*vec3(.93,.96,1.);k+=.05+.17*max(dot(n,normalize(vec3(-.5,.8,.6))),0.)+c*.12;
k+=br*vec3(.7,.85,1.)*1.5+flash*.7;o=vec4(k*K,1.);}`
  const GLOW = HEAD + `in vec2 q;uniform float t,a,beam,on,flash,z,rew;uniform vec3 c;float h(vec2 p){return fract(sin(dot(p,vec2(127.1,311.7)))*43758.5453);}
void main(){vec2 s=vec2((q.x*2.-1.)*a,q.y*2.-1.);float y=beam*z/4.2+.285;vec2 d=s-vec2(0.,y);float w=exp(-abs(d.x)*1.5);
vec3 k=on*w*(vec3(.45,.75,1.)*exp(-abs(d.y)*26.)*.55+vec3(1.)*exp(-abs(d.y)*230.));k+=on*vec3(.4,.65,1.)*exp(-length(d*vec2(.55,1.))*6.)*.5;
k+=(flash*.85+.13)*mix(c,vec3(.6,.7,1.),.4)*exp(-length(s-vec2(0.,.29))*2.3)*smoothstep(.2,1.2,t);float n=floor(t*30.),y0=floor(q.y*150.),band=step(.94,h(vec2(y0,n)))+step(abs(q.y-fract(1.-t*.9)),.02)*.8;k+=rew*band*step(.35,h(vec2(floor(q.x*70.)+n,y0)))*.3;o=vec4(k,0.);}`


  const TINT = [.5, .53, .6], EYE_RED = [1, .2, .16]
  function painter(canvas) {
    const gl = canvas.getContext('webgl2', { alpha: false, antialias: true, powerPreference: 'high-performance' }); if (!gl) throw new Error('WebGL 2 недоступен')
    const build = (v, f) => { const p = gl.createProgram(), parts = [[gl.VERTEX_SHADER, v], [gl.FRAGMENT_SHADER, f]].map(([k, src]) => { const s = gl.createShader(k); gl.shaderSource(s, src); gl.compileShader(s); gl.attachShader(p, s); return s }); gl.linkProgram(p); if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw new Error(parts.map(s => gl.getShaderInfoLog(s)).join(' ') + gl.getProgramInfoLog(p)); const u = {}; return { p, u: n => u[n] ||= gl.getUniformLocation(p, n) } }
    const film = build(FULL, FILM), gem = build(GEMV, GEMF), glow = build(FULL, GLOW), data = mesh(), none = gl.createVertexArray(), vao = gl.createVertexArray()
    gl.bindVertexArray(vao); gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ARRAY_BUFFER, data, gl.STATIC_DRAW); [3, 3, 3, 4].reduce((at, n, i) => { gl.enableVertexAttribArray(i); gl.vertexAttribPointer(i, n, gl.FLOAT, false, 52, at); return at + n * 4 }, 0)
    const use = (x, vals) => { gl.useProgram(x.p); for (const [k, v] of Object.entries(vals)) v.length === 3 ? gl.uniform3f(x.u(k), ...v) : v.length === 2 ? gl.uniform2f(x.u(k), ...v) : gl.uniform1f(x.u(k), v) }
    return ({ t, look, zoom, roll, blur }) => {
      const k = min(devicePixelRatio, 1920 / innerWidth), w = innerWidth * k | 0, h = innerHeight * k | 0; if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h }
      const a = w / h, sweep = (t - 1.8) / .85, beam = 1.35 - 2.8 * clamp(sweep), on = sweep > 0 && sweep < 1 ? sin(sweep * 3.14) ** .6 : 0, flash = t > 1.75 ? exp(-(t - 1.75) * 4.5) : 0, z = min(1.68, 1.75 * a) * zoom
      gl.viewport(0, 0, w, h); gl.clear(gl.DEPTH_BUFFER_BIT); gl.disable(gl.BLEND); gl.disable(gl.DEPTH_TEST); gl.bindVertexArray(none); use(film, { t, a, roll, blur, show: clamp(t / .5) }); gl.drawArrays(gl.TRIANGLES, 0, 3)
      gl.enable(gl.DEPTH_TEST); gl.bindVertexArray(vao); use(gem, { t, a, z, l: look, beam: on ? beam : 99, flash, c: TINT, eye: EYE_RED }); gl.drawArrays(gl.TRIANGLES, 0, data.length / 13)
      gl.disable(gl.DEPTH_TEST); gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE); gl.bindVertexArray(none); use(glow, { t, a, z, beam, on, flash, rew: clamp((1.9 - t) * 4), c: TINT }); gl.drawArrays(gl.TRIANGLES, 0, 3)
    }
  }

  // Диафрагма. Такая же, с теми же числами, в Splash.cs: там она открывается уже над окном приложения.
  function drawIris(canvas, open) {
    const w = innerWidth, h = innerHeight, k = devicePixelRatio; if (canvas.width !== (w * k | 0)) { canvas.width = w * k | 0; canvas.height = h * k | 0 }
    const g = canvas.getContext('2d'), N = 8, R = Math.hypot(w, h) * .56, r = R * open, L = R * 3, turn = (1 - open) * 1.1, st = 2 * Math.PI / N
    g.setTransform(k, 0, 0, k, 0, 0); g.clearRect(0, 0, w, h); g.lineWidth = 1.5; g.lineJoin = 'round'; g.strokeStyle = '#34343a'
    for (let i = 0; i < N; i++) {
      const a = turn + i * st, b = a + st, d = a + st / 2 + Math.PI / 2, e = d - st, x1 = w / 2 + r * Math.cos(a), y1 = h / 2 + r * Math.sin(a), x2 = w / 2 + r * Math.cos(b), y2 = h / 2 + r * Math.sin(b), v = 14 + 5 * (i % 2)
      g.fillStyle = `rgb(${v},${v},${v + 1})`; g.beginPath(); g.moveTo(x1, y1); g.lineTo(x2, y2); g.lineTo(x2 + L * Math.cos(d), y2 + L * Math.sin(d)); g.lineTo(x1 + L * Math.cos(e), y1 + L * Math.sin(e)); g.closePath(); g.fill(); g.stroke()
    }
  }

  const ask = new URLSearchParams(location.search), $ = id => document.getElementById(id), tell = m => window.chrome?.webview?.postMessage(m), body = document.body, tape = document.querySelector('#tape span')
  const length = +ask.get('sec') || 195, calm = matchMedia('(prefers-reduced-motion:reduce)').matches, clock = s => (s / 60 | 0) + ':' + String(s % 60 | 0).padStart(2, '0')
  document.querySelector('h1').innerHTML = [...'GOAT CLIPS'].map((l, i) => l === ' ' ? '<i></i>' : `<span style="--i:${i}">${l}</span>`).join('')
  if (calm) body.classList.add('calm')
  let draw = null, t = calm ? 9 : +ask.get('at') || 0, last = 0, roll = 0, left = 0, look = [0, 0], aim = [0, 0], first = true
  function frame(now) {
    // Если компьютер занят, анимация чуть замедляется, а не перескакивает через кадры.
    const ms = min(last ? now - last : 0, 34); last = now; if (!calm) t += ms / 1000
    const speed = t < 1.8 ? -15 * clamp((1.95 - t) * 2) : .32 * clamp((t - 1.9) * 1.5); roll += speed * ms / 1000
    if (t > 1.9) body.classList.add('name')
    tape.textContent = t < 1.9 ? clock(length * (1 - clamp(t / 1.8))) : clock(t - 1.9)
    look = look.map((v, i) => v + (aim[i] - v) * .06)
    const bite = left ? clamp((now - left) / 420) : 0
    draw({ t, roll, blur: clamp(Math.abs(speed) / 7), zoom: 1 + .35 * bite * bite + (calm ? 0 : .012 * sin(t * 1.3)), look: [look[0] + (calm ? 0 : .2 * sin(t * .7) - 2.2 * (1 - ease(t / 2.2))), look[1] + (calm ? 0 : .06 * sin(t * .9))] })
    if (left) drawIris($('iris'), calm ? 0 : 1 - bite * bite)
    if (first) { first = false; tell('ready') }
    if (left && (calm || bite >= 1)) return tell('shut')
    requestAnimationFrame(frame)
  }
  window.enter = () => { if (!left) { left = performance.now(); body.classList.add('left') } }
  addEventListener('keydown', e => { if (e.repeat || ['Alt', 'Control', 'Shift', 'Meta', 'Tab'].includes(e.key) || e.altKey || e.ctrlKey || e.metaKey) return; e.preventDefault(); window.enter() })
  addEventListener('pointerdown', window.enter); addEventListener('contextmenu', e => e.preventDefault())
  addEventListener('pointermove', e => { aim = [(e.clientX / innerWidth - .5) * .8, (e.clientY / innerHeight - .45) * .5] })
  document.fonts.load('40px Anton').finally(() => { try { draw = painter($('art')); requestAnimationFrame(frame) } catch (e) { console.error(e); tell('fail ' + e.message) } })
}
