/* Mapa del cerebro: vista principal de /cerebros/{slug}. Cada nota es un punto de luz, cada carpeta una constelacion de
   su color y los enlaces laten como sinapsis. WebGL2 propio, sin dependencias.
   - Los datos llegan POR PARTES (NDJSON de /cerebros/{slug}/mapa) y se pintan a medida que entran.
   - El acomodo corre en un worker (cerebro-mapa-worker.js); aqui solo se interpola y se dibuja.
   - Sin WebGL2 se usa el grafo en canvas de cerebro.js.
   Los textos van por textContent o canvas, nunca como HTML. Solo ASCII. */
window.visalCerebroMapa = (function () {
  'use strict';

  var maps = {};
  var WIDTH = 128; // ancho de las texturas de datos (un texel por nota)
  var FONT = 'system-ui, -apple-system, Segoe UI, sans-serif';
  var KINDS = ['note', 'tag', 'missing', 'file'];
  var FOV = 0.82;
  var MAX_LABELS = 46;

  function clamp(v, a, b) { return v < a ? a : (v > b ? b : v); }
  function plain(s) { return String(s || '').toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, ''); }
  function miles(v) { return String(v).replace(/\B(?=(\d{3})+(?!\d))/g, '.'); }
  function rgb(c) {
    var m = /^#([0-9a-f]{6})$/i.exec(c || ''), v = m ? parseInt(m[1], 16) : 0xaab2c5;
    return [(v >> 16) / 255, ((v >> 8) & 255) / 255, (v & 255) / 255];
  }
  function mk(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) { e.className = cls; }
    if (text !== undefined) { e.textContent = text; }
    return e;
  }

  // ------------------------------------------------------------------ sombreadores

  var HEAD = '#version 300 es\nprecision highp float;\nprecision highp int;\n';
  var COMMON = HEAD +
    'uniform highp sampler2D uPos; uniform highp sampler2D uCol; uniform highp sampler2D uSt;\n' +
    'uniform mat3 uRot; uniform vec3 uTgt; uniform float uDist; uniform vec2 uF; uniform vec2 uRes; uniform float uTime; uniform vec2 uFog;\n' +
    'ivec2 at(int i){ return ivec2(i % ' + WIDTH + ', i / ' + WIDTH + '); }\n' +
    'vec3 eye(vec3 p){ return uRot * (p - uTgt) - vec3(0.0, 0.0, uDist); }\n' +
    'float fog(float d){ return clamp(1.0 - (d - uFog.x) / uFog.y, 0.22, 1.0); }\n';

  var BG_V = HEAD + 'out vec2 q; void main(){ vec2 p = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2)); q = p; gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0); }';
  var BG_F = HEAD + 'in vec2 q; out vec4 o; uniform vec2 uRes; uniform vec2 uSky;\n' +
    'float h(vec2 p){ return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }\n' +
    'void main(){ vec2 c = (q - 0.5) * vec2(uRes.x / uRes.y, 1.0);\n' +
    ' vec3 col = mix(vec3(0.071, 0.067, 0.161), vec3(0.020, 0.024, 0.055), smoothstep(0.0, 0.95, length(c)));\n' +
    ' col += vec3(0.055, 0.020, 0.090) * exp(-6.0 * dot(c - vec2(-0.38, 0.20), c - vec2(-0.38, 0.20)));\n' +
    ' col += vec3(0.000, 0.045, 0.075) * exp(-5.0 * dot(c - vec2(0.42, -0.22), c - vec2(0.42, -0.22)));\n' +
    ' vec2 g = q * uRes / 26.0 + uSky; vec2 id = floor(g); float r = h(id);\n' +
    ' if (r > 0.90) { vec2 s = vec2(h(id + 3.1), h(id + 7.7)) * 0.8 + 0.1; float d = length(fract(g) - s) * 26.0; col += vec3(0.62, 0.68, 0.95) * smoothstep(1.3, 0.0, d) * (r - 0.90) * 4.5; }\n' +
    ' o = vec4(col, 1.0); }';

  var EDGE_V = COMMON + 'layout(location=0) in uvec2 e; out vec4 c; out vec3 k; out float side; uniform float uAlpha; uniform float uPx;\n' +
    'void main(){ ivec2 a = at(int(e.x)), b = at(int(e.y));\n' +
    ' vec3 pa = texelFetch(uPos, a, 0).xyz, pb = texelFetch(uPos, b, 0).xyz; vec3 sa = texelFetch(uSt, a, 0).xyz, sb = texelFetch(uSt, b, 0).xyz;\n' +
    ' vec3 va = eye(pa), vb = eye(pb); float t = float(gl_VertexID & 1), s = float((gl_VertexID >> 1) & 1) * 2.0 - 1.0;\n' +
    ' float show = min(sa.x, sb.x); float hot = sa.z * sb.z; float dim = min(sa.y, sb.y);\n' +
    ' if (va.z > -1.0 || vb.z > -1.0 || show < 0.01) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); c = vec4(0.0); k = vec3(0.0); side = 0.0; return; }\n' +
    ' vec2 na = va.xy * uF / -va.z, nb = vb.xy * uF / -vb.z; vec2 dir = (nb - na) * uRes; float len = max(length(dir), 0.001); dir /= len;\n' +
    ' float w = uPx * (1.0 + hot * 1.1) + 0.7; vec2 p = mix(na, nb, t) + vec2(-dir.y, dir.x) * s * w / uRes;\n' +
    ' float far = length(pa - pb); float a1 = uAlpha * mix(1.0, 0.30, smoothstep(45.0, 210.0, far));\n' +
    ' a1 = mix(a1 * dim, max(a1, 0.55), hot);\n' +
    ' c = vec4(mix(texelFetch(uCol, a, 0).rgb, texelFetch(uCol, b, 0).rgb, t) * 0.85 + 0.12, a1 * show * fog(-mix(va.z, vb.z, t)));\n' +
    ' k = vec3(t, fract(float(e.x * 7919u + e.y * 104729u) * 0.0000317), hot); side = s; gl_Position = vec4(p, 0.0, 1.0); }';
  var EDGE_F = COMMON + 'in vec4 c; in vec3 k; in float side; out vec4 o; uniform float uPulse;\n' +
    'void main(){ float edge = 1.0 - smoothstep(0.35, 1.0, abs(side)); float a = c.a * edge;\n' +
    ' float on = max(step(0.90, k.y), k.z) * uPulse; float ph = fract(uTime * (0.11 + 0.10 * k.y) + k.y * 17.0) * 1.35 - 0.15;\n' +
    ' float d = k.x - ph; float tail = d < 0.0 ? exp(d * 16.0) : exp(-d * 90.0);\n' +
    ' o = vec4(c.rgb * a + (c.rgb * 0.6 + 0.4) * tail * on * edge * min(1.0, a * 5.0) * 0.9, 1.0); }';

  var NODE_V = COMMON + 'uniform float uHalo; uniform float uMaxPx; out vec4 c; out vec3 s; out float px; flat out int kind;\n' +
    'void main(){ ivec2 i = at(gl_VertexID); vec4 p = texelFetch(uPos, i, 0); vec4 col = texelFetch(uCol, i, 0); vec4 st = texelFetch(uSt, i, 0);\n' +
    ' vec3 v = eye(p.xyz); kind = int(col.a + 0.5);\n' +
    ' if (v.z > -1.0 || st.x < 0.01) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); gl_PointSize = 0.0; c = vec4(0.0); s = vec3(0.0); px = 0.0; return; }\n' +
    ' float r = clamp(p.w * uF.y * uRes.y * 0.5 / -v.z, 1.25, uMaxPx) * st.x * (1.0 + 0.35 * st.z); px = r;\n' +
    ' float f = fog(-v.z); c = vec4(col.rgb, f); s = st.xyz;\n' +
    ' gl_PointSize = 2.0 * (uHalo > 0.5 ? r * 3.4 + 5.0 : r + 1.0);\n' +
    ' float depth = clamp((-v.z) / (uDist * 4.0 + 2000.0), 0.0, 1.0) * 2.0 - 1.0;\n' +
    ' gl_Position = vec4(v.xy * uF / -v.z, depth, 1.0); }';
  var NODE_F = COMMON + 'uniform float uHalo; in vec4 c; in vec3 s; in float px; flat in int kind; out vec4 o;\n' +
    'void main(){ vec2 q = gl_PointCoord * 2.0 - 1.0; float d = length(q); if (d > 1.0) discard;\n' +
    ' if (uHalo > 0.5) { if (kind == 2) discard; float g = pow(1.0 - d, 2.6); float beat = 0.86 + 0.14 * sin(uTime * 1.3 + c.r * 40.0 + px * 3.0);\n' +
    '  o = vec4(c.rgb * g * (0.42 + 0.75 * s.z) * beat * s.y * c.a * s.x, 1.0); return; }\n' +
    ' float a = 1.0 - smoothstep(1.0 - 1.6 / (px + 1.0), 1.0, d); if (a < 0.02) discard;\n' +
    ' if (kind == 2) { a *= smoothstep(1.0 - 4.0 / (px + 1.0), 1.0 - 1.8 / (px + 1.0), d); if (a < 0.02) discard; }\n' +
    ' float z = sqrt(max(0.0, 1.0 - d * d)); vec3 n = vec3(q.x, -q.y, z); float l = max(0.0, dot(n, normalize(vec3(-0.45, 0.6, 0.75))));\n' +
    ' vec3 base = c.rgb * (0.50 + 0.70 * l) + pow(l, 14.0) * 0.55 + (1.0 - z) * c.rgb * 0.25;\n' +
    ' vec3 dot0 = c.rgb * 1.05 + 0.16; vec3 col = mix(dot0, base, smoothstep(2.5, 6.0, px));\n' +
    ' col = mix(col, vec3(1.0), 0.22 * s.z); float v = c.a * mix(0.13, 1.0, s.y);\n' +
    ' o = vec4(mix(vec3(0.045, 0.045, 0.10), col, v), a * mix(0.55, 1.0, s.y)); }';

  function program(gl, vs, fs) {
    var p = gl.createProgram();
    [[gl.VERTEX_SHADER, vs], [gl.FRAGMENT_SHADER, fs]].forEach(function (x) {
      var s = gl.createShader(x[0]);
      gl.shaderSource(s, x[1]);
      gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) { throw new Error('sombreador: ' + gl.getShaderInfoLog(s)); }
      gl.attachShader(p, s);
    });
    gl.linkProgram(p);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS)) { throw new Error('programa: ' + gl.getProgramInfoLog(p)); }
    var u = {}, count = gl.getProgramParameter(p, gl.ACTIVE_UNIFORMS);
    for (var i = 0; i < count; i++) { var name = gl.getActiveUniform(p, i).name; u[name] = gl.getUniformLocation(p, name); }
    return { p: p, u: u };
  }

  function texture(gl) {
    var t = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, t);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.NEAREST);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    return t;
  }

  // ------------------------------------------------------------------ abrir, cargar y cerrar

  function abrir(id, url, dotnet, opts) {
    var el = document.getElementById(id);
    if (!el) { return false; }
    cerrar(id);
    opts = opts || {};
    var g = {
      id: id, el: el, url: url, dotnet: dotnet, focusId: opts.focus || null, abort: new AbortController(), closed: false,
      total: 0, n: 0, m: 0, nodes: [], byId: {}, groups: [], folders: [], adj: [], edges: null, hidden: {}, notes: 0,
      flat: pref('flat') === '1', spin: pref('spin') !== '0',
      still: !!(window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches),
      yaw: 0.6, pitch: 0.32, dist: 900, tx: 0, ty: 0, tz: 0, goal: null, auto: true, vyaw: 0, lastTouch: 0,
      hover: -1, sel: -1, found: null, ptr: {}, drag: null, dirty: 4, frame: 0, last: 0, time: 0, moving: true, labels: {}
    };
    if (g.flat) { g.yaw = g.pitch = 0; }
    maps[id] = g;
    build(g);
    try { initGl(g); }
    catch (e) { g.gl = null; if (window.console) { console.warn('Mapa del cerebro sin WebGL2: se usa el grafo simple.', e); } }
    if (g.gl) {
      g.worker = new Worker('js/cerebro-mapa-worker.js?v=1');
      g.worker.onmessage = function (ev) { onWorker(g, ev.data); };
      bindPointer(g);
      g.ro = new ResizeObserver(function () { resize(g); });
      g.ro.observe(g.stage);
      resize(g);
      g.raf = requestAnimationFrame(function step(t) { if (!g.closed) { g.raf = requestAnimationFrame(step); loop(g, t); } });
    }
    load(g);
    return true;
  }

  function pref(k, v) {
    try {
      if (v === undefined) { return localStorage.getItem('visal.cerebro.mapa.' + k); }
      localStorage.setItem('visal.cerebro.mapa.' + k, v);
    } catch (e) { }
    return null;
  }

  function cerrar(id) {
    var g = maps[id];
    if (!g) { return; }
    delete maps[id];
    g.closed = true;
    g.abort.abort();
    if (g.raf) { cancelAnimationFrame(g.raf); }
    if (g.worker) { g.worker.terminate(); }
    if (g.ro) { g.ro.disconnect(); }
    if (g.simple && window.visalCerebro) { window.visalCerebro.disposeGraphById(g.simple); }
    if (g.gl) { var x = g.gl.getExtension('WEBGL_lose_context'); if (x) { x.loseContext(); } }
    g.dotnet = null;
    try { g.el.innerHTML = ''; } catch (e) { }
  }

  async function load(g) {
    try {
      var r = await fetch(g.url, { credentials: 'same-origin', signal: g.abort.signal, cache: 'no-store' });
      if (!r.ok || r.redirected) { throw new Error('HTTP ' + r.status); }
      var reader = r.body.getReader(), dec = new TextDecoder(), rest = '', ended = false;
      for (; ;) {
        var part = await reader.read();
        if (g.closed) { return; }
        rest += part.done ? dec.decode() : dec.decode(part.value, { stream: true });
        var lines = rest.split('\n');
        rest = lines.pop();
        for (var i = 0; i < lines.length; i++) { if (lines[i] && line(g, JSON.parse(lines[i])) === 'fin') { ended = true; } }
        if (part.done) { break; }
      }
      if (!ended) { throw new Error('incompleto'); }
      finished(g);
    } catch (e) {
      if (g.closed) { return; }
      g.bar.classList.add('error');
      g.barText.textContent = g.n > 0 ? 'El mapa no termino de cargar.' : 'No se pudo cargar el mapa.';
      if (!g.retry) {
        g.retry = mk('button', 'cm-btn', 'Reintentar');
        g.retry.onclick = function () { abrir(g.id, g.url, g.dotnet, { focus: g.focusId }); };
        g.bar.appendChild(g.retry);
      }
    }
  }

  function line(g, d) {
    if (d.t === 'meta') { meta(g, d); }
    else if (d.t === 'lote') { batch(g, d); }
    return d.t;
  }

  function meta(g, d) {
    g.total = d.nodos;
    g.notes = d.notas;
    g.groups = d.grupos.map(function (x) { return { name: x[0], color: x[1], rgb: rgb(x[1]), count: x[2], hollow: !!x[3], x: 0, y: 0, z: 0, r: 0, seen: 0 }; });
    g.folders = d.carpetas;
    // Las subcarpetas son tonos del color de su carpeta principal.
    var subs = {};
    g.folders.forEach(function (f, i) { var k = f.split('/')[0].toLowerCase(); (subs[k] = subs[k] || []).push(i); });
    g.tone = [];
    Object.keys(subs).forEach(function (k) { subs[k].forEach(function (i, j) { g.tone[i] = subs[k].length < 2 ? 0 : j / (subs[k].length - 1) * 2 - 1; }); });
    g.count.textContent = miles(d.notas) + (d.notas === 1 ? ' nota' : ' notas') + ' \u00b7 ' + miles(d.enlaces) + ' enlaces';
    legend(g);
    if (d.nodos === 0) { g.empty.style.display = ''; }
    if (!g.gl) { return; }
    var gl = g.gl, rows = Math.max(1, Math.ceil(g.total / WIDTH)), size = rows * WIDTH;
    g.rows = rows;
    g.cur = new Float32Array(size * 4);   // x, y, z, radio
    g.aim = new Float32Array(size * 3);
    g.col = new Float32Array(size * 4);   // color, tipo
    g.st = new Float32Array(size * 4);    // visible, atenuacion, resaltado
    g.want = new Float32Array(size * 3);
    g.born = new Float32Array(size);
    g.scr = new Float32Array(size * 3);
    g.edges = new Uint32Array(Math.max(1, d.enlaces) * 2);
    [['tPos', g.cur], ['tCol', g.col], ['tSt', g.st]].forEach(function (x) {
      gl.bindTexture(gl.TEXTURE_2D, g[x[0]]);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA32F, WIDTH, rows, 0, gl.RGBA, gl.FLOAT, x[1]);
    });
    gl.bindBuffer(gl.ARRAY_BUFFER, g.edgeBuf);
    gl.bufferData(gl.ARRAY_BUFFER, g.edges.byteLength, gl.DYNAMIC_DRAW);
    g.worker.postMessage({ type: 'init', nodes: g.total, edges: d.enlaces, groups: g.groups.map(function (x) { return x.count; }), flat: g.flat });
  }

  function batch(g, d) {
    var first = g.n, group = new Int16Array(d.n.length);
    d.n.forEach(function (x, k) {
      var i = first + k, node = { label: String(x[0]), kind: x[1], group: x[2], folder: x[3], id: x[4], degree: 0 };
      group[k] = node.group;
      g.nodes.push(node);
      g.adj.push([]);
      if (node.id) { g.byId[node.id] = i; }
      // Nota indice de una familia: su nombre es el del grupo y va en grande bajo ella.
      if (node.kind === 0 && node.label === g.groups[node.group].name) { g.groups[node.group].node = i; }
      if (!g.gl) { return; }
      var c = g.groups[node.group].rgb, t = node.kind === 0 && node.folder >= 0 && g.tone[node.folder] ? g.tone[node.folder] : 0;
      for (var a = 0; a < 3; a++) { g.col[i * 4 + a] = t < 0 ? c[a] * (1 + t * 0.32) : c[a] + (1 - c[a]) * t * 0.36; }
      g.col[i * 4 + 3] = node.kind;
      g.st[i * 4 + 1] = 1;
      g.born[i] = g.time + (g.still ? 0 : k * 0.0011);
    });
    g.n += d.n.length;
    for (var e = 0; e + 1 < d.e.length; e += 2) {
      var s = d.e[e], q = d.e[e + 1];
      g.nodes[s].degree++; g.nodes[q].degree++;
      g.adj[s].push(q); g.adj[q].push(s);
      if (g.edges) { g.edges[g.m * 2] = s; g.edges[g.m * 2 + 1] = q; }
      g.m++;
    }
    progress(g);
    if (!g.gl) { return; }
    var gl = g.gl;
    gl.bindBuffer(gl.ARRAY_BUFFER, g.edgeBuf);
    gl.bufferSubData(gl.ARRAY_BUFFER, 0, g.edges.subarray(0, g.m * 2));
    // El tamano depende de las conexiones: en cerebros pequenos los puntos son mas grandes.
    var few = clamp(1.9 - Math.log10(Math.max(10, g.total)) * 0.27, 0.85, 1.6);
    for (var i = 0; i < g.n; i++) { g.cur[i * 4 + 3] = Math.min(11, (1.25 + Math.sqrt(g.nodes[i].degree) * 0.62) * few); }
    gl.bindTexture(gl.TEXTURE_2D, g.tCol);
    gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, WIDTH, g.rows, gl.RGBA, gl.FLOAT, g.col);
    g.worker.postMessage({ type: 'add', group: group, edges: Uint32Array.from(d.e) });
    emphasis(g);
    if (g.focusId && g.byId[g.focusId] !== undefined && g.sel < 0) { select(g, g.byId[g.focusId], true); }
  }

  function progress(g) {
    var p = g.total ? g.n / g.total : 1;
    g.fill.style.transform = 'scaleX(' + p + ')';
    g.barText.textContent = 'Cargando ' + miles(g.n) + ' de ' + miles(g.total);
  }

  function finished(g) {
    g.bar.classList.add('done');
    g.ready = true;
    g.byDegree = g.nodes.map(function (_, i) { return i; }).sort(function (a, b) { return g.nodes[b].degree - g.nodes[a].degree || a - b; });
    if (g.input.value) { search(g); }
    if (!g.gl) { simple(g); }
  }

  /** Sin WebGL2: el grafo en canvas de cerebro.js con los mismos datos. */
  function simple(g) {
    g.stage.id = g.id + '-simple';
    g.simple = g.stage.id;
    g.stage.innerHTML = '';
    g.tools.style.display = 'none';
    window.visalCerebro.renderGraphById(g.simple, {
      nodes: g.nodes.map(function (n, i) {
        return { id: String(i), kind: KINDS[n.kind], label: n.label, noteId: n.kind === 0 ? n.id : '', key: n.id, folder: n.folder < 0 ? '' : g.folders[n.folder], repealed: g.groups[n.group].name === 'Derogadas' };
      }),
      edges: [].concat.apply([], g.adj.map(function (a, i) { return a.filter(function (j) { return j < i; }).map(function (j) { return { source: String(j), target: String(i) }; }); }))
    }, g.dotnet, { groups: g.groups.map(function (x) { return { key: x.name, color: x.color }; }) });
  }

  // ------------------------------------------------------------------ controles sobre el mapa

  function build(g) {
    var el = g.el;
    el.innerHTML = '';
    g.stage = mk('div', 'cm-stage');
    g.canvas = mk('canvas', 'cm-canvas');
    g.canvas.setAttribute('role', 'img');
    g.canvas.setAttribute('aria-label', 'Mapa de las notas del cerebro. Usa el buscador para llegar a una nota con el teclado.');
    g.over = mk('canvas', 'cm-over');
    g.stage.appendChild(g.canvas);
    g.stage.appendChild(g.over);

    var find = mk('div', 'cm-find');
    g.input = mk('input', 'cm-input');
    g.input.type = 'search';
    g.input.placeholder = 'Buscar en el mapa';
    g.input.setAttribute('aria-label', 'Buscar una nota en el mapa');
    g.hits = mk('div', 'cm-hits');
    g.hits.style.display = 'none';
    g.input.addEventListener('input', function () { search(g); });
    g.input.addEventListener('keydown', function (ev) {
      if (ev.key === 'Enter' && g.found && g.found.length) { ev.preventDefault(); pick(g, g.found[0]); }
      else if (ev.key === 'Escape') { g.input.value = ''; search(g); }
    });
    find.appendChild(g.input);
    find.appendChild(g.hits);
    g.count = mk('div', 'cm-count');
    find.appendChild(g.count);

    g.tools = mk('div', 'cm-tools');
    g.bFlat = tool(g, g.flat ? 'Ver en 3D' : 'Ver en 2D', 'Cambiar entre 3D y 2D', function () { setFlat(g, !g.flat); });
    g.bSpin = tool(g, g.spin ? 'Pausar giro' : 'Girar', 'Giro automatico', function () {
      g.spin = !g.spin; pref('spin', g.spin ? '1' : '0'); g.bSpin.textContent = g.spin ? 'Pausar giro' : 'Girar'; g.lastTouch = 0;
    });
    tool(g, 'Ver todo', 'Encuadrar todo el mapa', function () { deselect(g); fit(g); });
    tool(g, 'Pantalla completa', 'Entrar o salir de pantalla completa', function () {
      if (document.fullscreenElement) { document.exitFullscreen(); } else if (g.el.parentElement.requestFullscreen) { g.el.parentElement.requestFullscreen(); }
    });
    if (g.still || g.flat) { g.bSpin.style.display = 'none'; }

    g.legend = mk('div', 'cm-legend');
    g.tip = mk('div', 'cm-tip');
    g.tip.style.display = 'none';
    g.bar = mk('div', 'cm-bar');
    g.barText = mk('span', 'cm-bar-text', 'Abriendo el cerebro');
    g.fill = mk('i');
    var track = mk('div', 'cm-track');
    track.appendChild(g.fill);
    g.bar.appendChild(track);
    g.bar.appendChild(g.barText);
    g.empty = mk('div', 'cm-empty', 'El cerebro esta vacio. Crea la primera nota o importa tu vault desde la vista Notas.');
    g.empty.style.display = 'none';
    [g.stage, find, g.tools, g.legend, g.bar, g.empty, g.tip].forEach(function (x) { el.appendChild(x); });
  }

  function tool(g, text, title, fn) {
    var b = mk('button', 'cm-btn', text);
    b.type = 'button';
    b.title = title;
    b.onclick = fn;
    g.tools.appendChild(b);
    return b;
  }

  function legend(g) {
    g.legend.innerHTML = '';
    g.groups.forEach(function (x, i) {
      var b = mk('button'), dot = mk('i');
      b.type = 'button';
      b.title = 'Clic: ir a este grupo. El punto lo muestra u oculta.';
      dot.style.cssText = x.hollow ? 'border:1.5px solid ' + x.color : 'background:' + x.color + ';box-shadow:0 0 8px ' + x.color;
      dot.setAttribute('role', 'checkbox');
      dot.setAttribute('aria-checked', 'true');
      dot.setAttribute('aria-label', 'Mostrar ' + x.name);
      dot.onclick = function (ev) {
        ev.stopPropagation();
        g.hidden[i] = !g.hidden[i];
        b.classList.toggle('off', g.hidden[i]);
        dot.setAttribute('aria-checked', g.hidden[i] ? 'false' : 'true');
        emphasis(g);
      };
      b.appendChild(dot);
      b.appendChild(mk('span', null, x.name));
      b.appendChild(mk('small', null, miles(x.count)));
      b.onclick = function () { if (g.gl && !g.hidden[i]) { deselect(g); fit(g, i); } };
      g.legend.appendChild(b);
    });
  }

  function setFlat(g, flat) {
    g.flat = flat;
    pref('flat', flat ? '1' : '0');
    g.bFlat.textContent = flat ? 'Ver en 3D' : 'Ver en 2D';
    g.bSpin.style.display = flat || g.still ? 'none' : '';
    g.vyaw = 0;
    if (g.worker) { g.worker.postMessage({ type: 'flat', flat: flat }); }
    g.moving = true;
    fit(g);
    if (flat) { g.goal.yaw = Math.round(g.yaw / (Math.PI * 2)) * Math.PI * 2; g.goal.pitch = 0; } else { g.goal.yaw = 0.6; g.goal.pitch = 0.32; }
  }

  function search(g) {
    var words = plain(g.input.value).split(/\s+/).filter(Boolean);
    g.hits.innerHTML = '';
    if (words.length === 0) { g.found = null; g.hits.style.display = 'none'; emphasis(g); return; }
    g.found = [];
    var order = g.byDegree || g.nodes.map(function (_, i) { return i; });
    order.forEach(function (i) {
      var n = g.nodes[i], l = n.plain || (n.plain = plain(n.label));
      if (!g.hidden[n.group] && words.every(function (w) { return l.indexOf(w) >= 0; })) { g.found.push(i); }
    });
    g.found.slice(0, 8).forEach(function (i) {
      var n = g.nodes[i], b = mk('button');
      b.type = 'button';
      var dot = mk('i');
      dot.style.background = g.groups[n.group].color;
      b.appendChild(dot);
      b.appendChild(mk('span', null, n.label));
      b.title = n.label;
      b.onclick = function () { pick(g, i); };
      g.hits.appendChild(b);
    });
    g.hits.appendChild(mk('small', null, g.found.length === 0 ? 'Ninguna nota coincide.' : miles(g.found.length) + (g.found.length === 1 ? ' coincidencia' : ' coincidencias')));
    g.hits.style.display = '';
    emphasis(g);
  }

  function pick(g, i) {
    g.input.value = '';
    search(g);
    select(g, i, true);
    tell(g, i);
  }

  function tell(g, i) {
    var n = g.nodes[i];
    if (!g.dotnet) { return; }
    g.dotnet.invokeMethodAsync('OnGraphNode', KINDS[n.kind], n.kind === 0 ? '' : n.id, n.kind === 0 ? n.id : '', n.label);
  }

  // ------------------------------------------------------------------ seleccion y resaltado

  function select(g, i, travel) {
    g.sel = i;
    emphasis(g);
    if (!travel || !g.gl) { return; }
    var far = 40;
    g.adj[i].forEach(function (j) { far = Math.max(far, Math.min(130, dist3(g.aim, i, j))); });
    g.auto = false;
    g.goal = { node: i, dist: far * (g.flat ? 3.2 : 2.9) };
  }

  function deselect(g) { g.sel = -1; g.focusId = null; emphasis(g); }

  function dist3(a, i, j) {
    var x = a[i * 3] - a[j * 3], y = a[i * 3 + 1] - a[j * 3 + 1], z = a[i * 3 + 2] - a[j * 3 + 2];
    return Math.sqrt(x * x + y * y + z * z);
  }

  /** Deja lo que cada punto debe mostrar (visible, atenuacion, resaltado); el dibujo se acerca a eso poco a poco. */
  function emphasis(g) {
    if (!g.gl || !g.want) { return; }
    var i, w = g.want, center = g.hover >= 0 ? g.hover : g.sel, found = g.found ? {} : null;
    if (found) { g.found.forEach(function (k) { found[k] = true; }); }
    for (i = 0; i < g.n; i++) {
      w[i * 3] = g.hidden[g.nodes[i].group] ? 0 : 1;
      w[i * 3 + 1] = found ? (found[i] ? 1 : 0.12) : (center >= 0 ? 0.2 : 1);
      w[i * 3 + 2] = found && found[i] ? 0.7 : 0;
    }
    if (center >= 0) {
      g.adj[center].forEach(function (j) { w[j * 3 + 1] = 1; w[j * 3 + 2] = Math.max(w[j * 3 + 2], 0.6); });
      w[center * 3 + 1] = 1; w[center * 3 + 2] = 1;
    }
    g.easing = true;
  }

  function seleccionar(id, noteId) {
    var g = maps[id];
    if (!g) { return; }
    if (!noteId) { deselect(g); return; }
    g.focusId = noteId;
    var i = g.byId[noteId];
    if (i !== undefined && i !== g.sel) { select(g, i, true); }
  }

  // ------------------------------------------------------------------ camara

  function bounds(g, group) {
    var a = g.aim, i, k = 0, x = 0, y = 0, z = 0, list = [];
    for (i = 0; i < g.n; i++) {
      if (g.hidden[g.nodes[i].group] || (group !== undefined && g.nodes[i].group !== group)) { continue; }
      x += a[i * 3]; y += a[i * 3 + 1]; z += a[i * 3 + 2]; k++;
    }
    if (k === 0) { return null; }
    x /= k; y /= k; z /= k;
    for (i = 0; i < g.n; i++) {
      if (g.hidden[g.nodes[i].group] || (group !== undefined && g.nodes[i].group !== group)) { continue; }
      var dx = a[i * 3] - x, dy = a[i * 3 + 1] - y, dz = a[i * 3 + 2] - z;
      // En 2D la pantalla es ancha: lo horizontal pesa menos.
      list.push(g.flat ? Math.max(Math.abs(dx) / Math.max(1, g.w / g.h), Math.abs(dy)) : Math.sqrt(dx * dx + dy * dy + dz * dz));
    }
    list.sort(function (p, q) { return p - q; });
    return { x: x, y: y, z: z, r: Math.max(26, list[Math.floor((list.length - 1) * 0.985)]) };
  }

  function fit(g, group) {
    var b = bounds(g, group);
    if (!b) { return; }
    var side = Math.min(1, g.w / g.h);
    g.auto = group === undefined;
    g.goal = { x: b.x, y: b.y, z: b.z, dist: b.r * (g.flat ? 1.14 : 0.98) / Math.tan(FOV / 2) / side + (g.flat ? 0 : b.r * 0.22) };
  }

  function camera(g, dt) {
    var ease = 1 - Math.exp(-dt * 4.2), q = g.goal;
    if (q) {
      var x = q.x, y = q.y, z = q.z;
      if (q.node !== undefined) { x = g.cur[q.node * 4]; y = g.cur[q.node * 4 + 1]; z = g.cur[q.node * 4 + 2]; }
      g.tx += (x - g.tx) * ease; g.ty += (y - g.ty) * ease; g.tz += (z - g.tz) * ease;
      g.dist += (q.dist - g.dist) * ease;
      if (q.yaw !== undefined) { g.yaw += (q.yaw - g.yaw) * ease; g.pitch += (q.pitch - g.pitch) * ease; }
      if (Math.abs(q.dist - g.dist) < g.dist * 0.002 && Math.abs(x - g.tx) + Math.abs(y - g.ty) + Math.abs(z - g.tz) < g.dist * 0.002) { g.goal = null; }
      g.dirty = 3;
    }
    if (!g.drag && !g.flat) {
      if (Math.abs(g.vyaw) > 0.0004) { g.yaw += g.vyaw * Math.min(0.05, dt); g.vyaw *= Math.exp(-dt * 2.4); g.dirty = 3; }
      var idle = performance.now() - g.lastTouch > 2500;
      if (g.spin && !g.still && idle && g.hover < 0 && !g.found) { g.yaw += Math.min(0.05, dt) * (g.sel >= 0 ? 0.03 : 0.055); g.dirty = Math.max(g.dirty, 1); }
    }
    var cy = Math.cos(g.yaw), sy = Math.sin(g.yaw), cp = Math.cos(g.pitch), sp = Math.sin(g.pitch);
    // Filas de la rotacion Rx(pitch) * Ry(yaw).
    g.R = [cy, 0, -sy, sp * sy, cp, sp * cy, cp * sy, -sp, cp * cy];
  }

  function project(g) {
    var R = g.R, c = g.cur, o = g.scr, f = g.h / 2 / Math.tan(FOV / 2), i;
    for (i = 0; i < g.n; i++) {
      var x = c[i * 4] - g.tx, y = c[i * 4 + 1] - g.ty, z = c[i * 4 + 2] - g.tz;
      var d = g.dist - (R[6] * x + R[7] * y + R[8] * z);
      if (d < 1) { o[i * 3 + 2] = 0; continue; }
      o[i * 3] = g.w / 2 + (R[0] * x + R[1] * y + R[2] * z) * f / d;
      o[i * 3 + 1] = g.h / 2 - (R[3] * x + R[4] * y + R[5] * z) * f / d;
      o[i * 3 + 2] = d;
    }
    g.f = f;
  }

  function px(g, i) { return clamp(g.cur[i * 4 + 3] * g.f / g.scr[i * 3 + 2], 1.25, 40); }

  // ------------------------------------------------------------------ dibujo

  function initGl(g) {
    var gl = g.canvas.getContext('webgl2', { alpha: false, antialias: false, powerPreference: 'high-performance' });
    if (!gl) { throw new Error('sin webgl2'); }
    if (gl.getParameter(gl.MAX_VERTEX_TEXTURE_IMAGE_UNITS) < 3) { throw new Error('sin texturas de vertice'); }
    g.pBg = program(gl, BG_V, BG_F);
    g.pEdge = program(gl, EDGE_V, EDGE_F);
    g.pNode = program(gl, NODE_V, NODE_F);
    g.tPos = texture(gl); g.tCol = texture(gl); g.tSt = texture(gl);
    g.vaoEdge = gl.createVertexArray();
    g.edgeBuf = gl.createBuffer();
    gl.bindVertexArray(g.vaoEdge);
    gl.bindBuffer(gl.ARRAY_BUFFER, g.edgeBuf);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribIPointer(0, 2, gl.UNSIGNED_INT, 0, 0);
    gl.vertexAttribDivisor(0, 1);
    g.vaoNone = gl.createVertexArray();
    g.canvas.addEventListener('webglcontextlost', function (ev) {
      ev.preventDefault();
      if (!g.closed) { setTimeout(function () { if (!g.closed) { abrir(g.id, g.url, g.dotnet, { focus: g.focusId }); } }, 400); }
    });
    g.gl = gl;
  }

  function resize(g) {
    var r = g.stage.getBoundingClientRect();
    g.w = r.width; g.h = r.height;
    if (g.w < 2 || g.h < 2) { return; }
    g.dpr = Math.min(2, window.devicePixelRatio || 1);
    [g.canvas, g.over].forEach(function (c) { c.width = Math.round(g.w * g.dpr); c.height = Math.round(g.h * g.dpr); });
    g.dirty = 3;
    if (g.auto && g.n > 0) { fit(g); }
  }

  function onWorker(g, d) {
    if (d.type === 'pos') {
      g.aim.set(d.p);
      g.moving = true;
      if (!g.placed && d.p.length) { g.placed = true; var b = bounds(g); if (b) { fit(g); g.tx = b.x; g.ty = b.y; g.tz = b.z; g.dist = g.goal.dist * 0.55; } }
      else if (g.auto && !g.goal) { fit(g); }
    } else if (d.type === 'rest') { g.settled = true; if (g.auto) { fit(g); } }
  }

  function loop(g, t) {
    if (g.w < 2 || g.h < 2 || !g.cur) { g.last = t; return; }
    // En reposo basta la mitad de los cuadros (el giro es lento) y se ahorra bateria.
    var quiet = !g.moving && !g.easing && !g.goal && !g.drag && g.dirty <= 1;
    g.frame++;
    if (quiet && g.frame % 2) { return; }
    // Con la ventana tapada el navegador da un cuadro por segundo: la camara y los nodos avanzan lo que toca (el giro, no).
    var dt = Math.min(1, (t - g.last) / 1000) || 0.016;
    g.last = t;
    g.time += dt;
    move(g, dt);
    camera(g, dt);
    if (quiet && g.still && g.dirty <= 0) { return; }
    paint(g);
    project(g);
    labels(g, dt);
    if (g.dirty > 0) { g.dirty--; }
  }

  function move(g, dt) {
    var gl = g.gl, i, k = 1 - Math.exp(-dt * 7), c = g.cur, a = g.aim, sum = 0;
    if (g.moving) {
      for (i = 0; i < g.n; i++) {
        if (g.time < g.born[i]) { continue; }
        var p = i * 4, q = i * 3, dx = a[q] - c[p], dy = a[q + 1] - c[p + 1], dz = a[q + 2] - c[p + 2];
        c[p] += dx * k; c[p + 1] += dy * k; c[p + 2] += dz * k;
        sum += Math.abs(dx) + Math.abs(dy) + Math.abs(dz);
      }
      gl.bindTexture(gl.TEXTURE_2D, g.tPos);
      gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, WIDTH, g.rows, gl.RGBA, gl.FLOAT, c);
      if (g.ready && g.settled && sum < g.n * 0.02) { g.moving = false; }
      g.dirty = 3;
    }
    if (g.easing) {
      var s = g.st, w = g.want, e = 1 - Math.exp(-dt * 11), left = 0;
      for (i = 0; i < g.n; i++) {
        for (var f = 0; f < 3; f++) {
          var goal = f === 0 && g.time < g.born[i] ? 0 : w[i * 3 + f], diff = goal - s[i * 4 + f];
          s[i * 4 + f] += diff * e;
          left += Math.abs(w[i * 3 + f] - s[i * 4 + f]);
        }
      }
      gl.bindTexture(gl.TEXTURE_2D, g.tSt);
      gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, WIDTH, g.rows, gl.RGBA, gl.FLOAT, s);
      if (left < 0.01 * g.n * 0.05 + 0.01) { g.easing = false; }
      g.dirty = 3;
    }
  }

  function paint(g) {
    var gl = g.gl, W = g.canvas.width, H = g.canvas.height, f = 1 / Math.tan(FOV / 2), R = g.R;
    gl.viewport(0, 0, W, H);
    gl.disable(gl.DEPTH_TEST);
    gl.disable(gl.BLEND);
    gl.bindVertexArray(g.vaoNone);
    gl.useProgram(g.pBg.p);
    gl.uniform2f(g.pBg.u.uRes, g.w, g.h);
    gl.uniform2f(g.pBg.u.uSky, g.yaw * -9, g.pitch * 9);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
    if (g.n === 0) { return; }
    [g.tPos, g.tCol, g.tSt].forEach(function (t, i) { gl.activeTexture(gl.TEXTURE0 + i); gl.bindTexture(gl.TEXTURE_2D, t); });
    gl.activeTexture(gl.TEXTURE0);

    var common = function (p) {
      gl.useProgram(p.p);
      gl.uniform1i(p.u.uPos, 0); gl.uniform1i(p.u.uCol, 1); gl.uniform1i(p.u.uSt, 2);
      gl.uniformMatrix3fv(p.u.uRot, true, R);
      gl.uniform3f(p.u.uTgt, g.tx, g.ty, g.tz);
      gl.uniform1f(p.u.uDist, g.dist);
      gl.uniform2f(p.u.uF, f * H / W, f);
      gl.uniform2f(p.u.uRes, W, H);
      if (p.u.uTime) { gl.uniform1f(p.u.uTime, g.still ? 0 : g.time); }
      gl.uniform2f(p.u.uFog, g.dist * (g.flat ? 1.5 : 0.95), g.dist * 1.25);
    };

    gl.enable(gl.BLEND);
    gl.blendFunc(gl.ONE, gl.ONE);
    if (g.m > 0) {
      common(g.pEdge);
      gl.uniform1f(g.pEdge.u.uAlpha, clamp(0.62 - Math.log10(1 + g.m) * 0.118, 0.10, 0.42));
      gl.uniform1f(g.pEdge.u.uPx, g.dpr * (g.m < 800 ? 1.25 : 0.95));
      gl.uniform1f(g.pEdge.u.uPulse, g.still ? 0 : 1);
      gl.bindVertexArray(g.vaoEdge);
      gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, g.m);
      gl.bindVertexArray(g.vaoNone);
    }
    common(g.pNode);
    gl.uniform1f(g.pNode.u.uMaxPx, 40 * g.dpr);
    gl.uniform1f(g.pNode.u.uHalo, 1);
    gl.drawArrays(gl.POINTS, 0, g.n);
    gl.enable(gl.DEPTH_TEST);
    gl.clear(gl.DEPTH_BUFFER_BIT);
    gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
    gl.uniform1f(g.pNode.u.uHalo, 0);
    gl.drawArrays(gl.POINTS, 0, g.n);
  }

  /** Nombres: el de cada carpeta sobre su constelacion y los de las notas grandes o cercanas, sin encimarse. */
  function labels(g, dt) {
    var ctx = g.over.getContext('2d'), placed = [], i, k, s = g.scr, seen = {};
    ctx.setTransform(g.dpr, 0, 0, g.dpr, 0, 0);
    ctx.clearRect(0, 0, g.w, g.h);
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.lineJoin = 'round';
    var center = g.hover >= 0 ? g.hover : g.sel, step = 1 - Math.exp(-dt * 9);

    var free = function (x, y, w, h) {
      for (var b = 0; b < placed.length; b++) {
        var o = placed[b];
        if (x - w < o[2] && x + w > o[0] && y - h < o[3] && y + h > o[1]) { return false; }
      }
      placed.push([x - w, y - h, x + w, y + h]);
      return true;
    };
    var write = function (text, x, y, font, color, alpha, halo) {
      ctx.globalAlpha = alpha;
      ctx.font = font;
      ctx.strokeStyle = 'rgba(8,8,22,.85)';
      ctx.lineWidth = halo;
      ctx.strokeText(text, x, y);
      ctx.fillStyle = color;
      ctx.fillText(text, x, y);
    };
    var short = function (t, max) { return t.length > max ? t.slice(0, max - 1) + '\u2026' : t; };

    // La nota abierta o senalada y sus vecinas mandan; luego las carpetas; luego las mas conectadas.
    var queue = [];
    if (center >= 0) { queue.push(center); g.adj[center].slice(0, 26).forEach(function (j) { queue.push(j); }); }
    else if (g.found) { queue = g.found.slice(0, 40); }

    var tryNote = function (n, force) {
      if (seen[n] || s[n * 3 + 2] <= 0 || g.st[n * 4] < 0.5) { return; }
      var x = s[n * 3], y = s[n * 3 + 1], r = px(g, n);
      if (x < 0 || y < 0 || x > g.w || y > g.h) { return; }
      var big = n === center, font = big ? '600 14px ' + FONT : '12px ' + FONT;
      ctx.font = font;
      var text = short(g.nodes[n].label, big ? 70 : 38), w = ctx.measureText(text).width / 2 + 5, ty = y + r + 11;
      var old = g.labels[n] || 0;
      if (!free(x, ty, w, 8)) { return; }
      seen[n] = true;
      var depth = clamp(1.35 - (s[n * 3 + 2] - g.dist * 0.8) / (g.dist * 0.9), 0.35, 1);
      var a = old + (1 - old) * step;
      g.labels[n] = a;
      write(text, x, ty, font, big ? '#ffffff' : '#dfe3f3', a * (force ? 1 : depth), 3.5);
    };
    queue.forEach(function (n) { tryNote(n, true); });

    if (center < 0 && !g.found && g.groups.length > 1) {
      g.groups.forEach(function (x) { x.x = x.y = x.seen = 0; x.top = Infinity; });
      for (i = 0; i < g.n; i++) {
        var gr = g.groups[g.nodes[i].group];
        if (s[i * 3 + 2] <= 0 || g.st[i * 4] < 0.5) { continue; }
        gr.x += s[i * 3]; gr.y += s[i * 3 + 1]; gr.seen++;
      }
      g.groups.forEach(function (x) {
        if (x.seen < 3) { return; }
        if (x.node !== undefined) {
          if (s[x.node * 3 + 2] <= 0) { return; }
          x.x = s[x.node * 3]; x.y = s[x.node * 3 + 1] + px(g, x.node) + 14; seen[x.node] = true;
        } else { x.x /= x.seen; x.y /= x.seen; }
        // Se suaviza para que el titulo no tiemble mientras las notas se acomodan.
        x.sx = x.sx === undefined || x.node !== undefined ? x.x : x.sx + (x.x - x.sx) * Math.max(step, 0.2);
        x.sy = x.sy === undefined || x.node !== undefined ? x.y : x.sy + (x.y - x.sy) * Math.max(step, 0.2);
        if (x.sx < -40 || x.sy < -20 || x.sx > g.w + 40 || x.sy > g.h + 20) { return; }
        var family = x.node !== undefined, text = short(x.name, 34);
        var font = '700 ' + Math.round(family ? clamp(10 + Math.log10(x.count) * 2, 12, 15) : clamp(13 + Math.log10(x.count) * 2.4, 14, 22)) + 'px ' + FONT;
        ctx.font = font;
        var w = ctx.measureText(text).width / 2 + 10;
        if (free(x.sx, x.sy, w, family ? 10 : 14)) { write(text, x.sx, x.sy, font, '#ffffff', 0.94, 5); }
      });
    }

    if (center < 0 && !g.found) {
      // Primero las que ya se veian: asi no parpadean con el giro.
      var shown = Object.keys(g.labels).map(Number).filter(function (n) { return n < g.n && s[n * 3 + 2] > 0 && px(g, n) > 5.2; });
      shown.sort(function (a, b) { return g.nodes[b].degree - g.nodes[a].degree || a - b; }).forEach(function (n) { tryNote(n); });
      var order = g.byDegree, limit = order ? order.length : 0;
      for (i = 0, k = Object.keys(seen).length; i < limit && k < MAX_LABELS; i++) {
        var n = order[i];
        if (seen[n] || s[n * 3 + 2] <= 0 || px(g, n) < (g.total < 60 ? 3 : 6.4)) { continue; }
        tryNote(n);
        if (seen[n]) { k++; }
      }
    }
    Object.keys(g.labels).forEach(function (n) { if (!seen[n]) { delete g.labels[n]; } });
    ctx.globalAlpha = 1;
  }

  // ------------------------------------------------------------------ raton y dedo

  function hit(g, x, y, touch) {
    var best = -1, near = Infinity, s = g.scr;
    for (var i = 0; i < g.n; i++) {
      var d = s[i * 3 + 2];
      if (d <= 0 || g.st[i * 4] < 0.5) { continue; }
      var dx = s[i * 3] - x, dy = s[i * 3 + 1] - y, r = px(g, i) + (touch ? 14 : 5), q = dx * dx + dy * dy;
      if (q > r * r) { continue; }
      var score = Math.sqrt(q) + d / g.dist * 6;
      if (score < near) { near = score; best = i; }
    }
    return best;
  }

  function setHover(g, i, x, y) {
    if (i !== g.hover) {
      g.hover = i;
      g.canvas.style.cursor = i >= 0 ? 'pointer' : 'grab';
      emphasis(g);
      if (i >= 0) {
        var n = g.nodes[i], gr = g.groups[n.group];
        g.tip.innerHTML = '';
        g.tip.appendChild(mk('b', null, n.label));
        g.tip.appendChild(mk('span', null, n.kind === 2 ? 'Pendiente de crear' : n.kind === 1 ? 'Etiqueta' : n.folder >= 0 ? g.folders[n.folder].split('/').join(' / ') : gr.name));
        g.tip.appendChild(mk('span', null, n.degree + (n.degree === 1 ? ' conexion' : ' conexiones') + (gr.name === 'Derogadas' ? ' \u00b7 Derogada' : '')));
      }
      g.tip.style.display = i >= 0 ? '' : 'none';
    }
    if (i >= 0) {
      var w = g.tip.offsetWidth, h = g.tip.offsetHeight;
      g.tip.style.transform = 'translate(' + clamp(x + 16, 4, Math.max(4, g.w - w - 4)) + 'px,' + clamp(y - h - 12, 4, Math.max(4, g.h - h - 4)) + 'px)';
    }
  }

  /** Punto del plano de la camara a la profundidad de la nota i (para arrastrarla). */
  function world(g, i, x, y) {
    var d = g.scr[i * 3 + 2], R = g.R, a = (x - g.w / 2) * d / g.f, b = (g.h / 2 - y) * d / g.f, c = g.dist - d;
    return [g.tx + R[0] * a + R[3] * b + R[6] * c, g.ty + R[1] * a + R[4] * b + R[7] * c, g.tz + R[2] * a + R[5] * b + R[8] * c];
  }

  function pan(g, dx, dy) {
    var k = g.dist / g.f, R = g.R;
    g.tx -= (R[0] * dx - R[3] * dy) * k; g.ty -= (R[1] * dx - R[4] * dy) * k; g.tz -= (R[2] * dx - R[5] * dy) * k;
  }

  function zoom(g, factor, x, y) {
    var next = clamp(g.dist * factor, 18, 12000), real = next / g.dist;
    // Hacia donde apunta el cursor.
    pan(g, -(x - g.w / 2) * (1 - real), -(y - g.h / 2) * (1 - real));
    g.dist = next;
    touched(g);
  }

  function touched(g) { g.auto = false; g.goal = null; g.lastTouch = performance.now(); g.dirty = 3; }

  function bindPointer(g) {
    var c = g.canvas, at = function (ev) { var r = c.getBoundingClientRect(); return [ev.clientX - r.left, ev.clientY - r.top]; };
    c.addEventListener('contextmenu', function (ev) { ev.preventDefault(); });
    c.addEventListener('pointerdown', function (ev) {
      var p = at(ev);
      g.ptr[ev.pointerId] = p;
      try { c.setPointerCapture(ev.pointerId); } catch (e) { }
      var ids = Object.keys(g.ptr);
      if (ids.length === 2) { g.drag = { pinch: true, d: gap(g), moved: true }; g.lastTouch = performance.now(); return; }
      if (ids.length > 2) { return; }
      g.drag = { x: p[0], y: p[1], sx: p[0], sy: p[1], node: ev.button === 0 ? hit(g, p[0], p[1], ev.pointerType === 'touch') : -1, pan: ev.button !== 0 || ev.shiftKey || g.flat, moved: false, t: ev.timeStamp };
      g.vyaw = 0;
      ev.preventDefault();
    });
    c.addEventListener('pointermove', function (ev) {
      var p = at(ev), d = g.drag;
      if (g.ptr[ev.pointerId]) { g.ptr[ev.pointerId] = p; }
      if (!d) { if (ev.pointerType !== 'touch') { setHover(g, hit(g, p[0], p[1]), p[0], p[1]); } return; }
      if (d.pinch) {
        var now = gap(g);
        if (now[0] > 0 && d.d[0] > 0) { pan(g, now[1] - d.d[1], now[2] - d.d[2]); zoom(g, d.d[0] / now[0], now[1], now[2]); }
        d.d = now;
        return;
      }
      if (!d.moved && Math.abs(p[0] - d.sx) + Math.abs(p[1] - d.sy) <= 4) { return; }
      if (!d.moved) { d.moved = true; setHover(g, -1); c.style.cursor = 'grabbing'; }
      var dx = p[0] - d.x, dy = p[1] - d.y, dt = Math.max(1, ev.timeStamp - d.t) / 1000;
      d.x = p[0]; d.y = p[1]; d.t = ev.timeStamp;
      touched(g);
      if (d.node >= 0) {
        var w = world(g, d.node, p[0], p[1]);
        g.settled = false;
        g.moving = true;
        g.worker.postMessage({ type: 'hold', i: d.node, x: w[0], y: w[1], z: g.flat ? 0 : w[2] });
      } else if (d.pan) { pan(g, dx, dy); }
      else {
        g.yaw += dx * 0.0052;
        g.pitch = clamp(g.pitch + dy * 0.0052, -1.45, 1.45);
        g.vyaw = clamp(dx * 0.0052 / dt, -2.5, 2.5);
      }
    });
    var up = function (ev) {
      delete g.ptr[ev.pointerId];
      var d = g.drag;
      if (!d) { return; }
      if (d.pinch) { if (Object.keys(g.ptr).length === 0) { g.drag = null; } return; }
      g.drag = null;
      c.style.cursor = 'grab';
      if (d.moved) {
        if (d.node >= 0) { g.worker.postMessage({ type: 'hold', i: -1 }); }
        if (ev.timeStamp - d.t > 90) { g.vyaw = 0; }
        return;
      }
      if (ev.type !== 'pointerup') { return; }
      if (d.node >= 0) { setHover(g, -1); select(g, d.node, true); tell(g, d.node); }
      else if (g.sel >= 0) { deselect(g); }
    };
    c.addEventListener('pointerup', up);
    c.addEventListener('pointercancel', up);
    c.addEventListener('pointerleave', function () { if (!g.drag) { setHover(g, -1); } });
    c.addEventListener('wheel', function (ev) {
      ev.preventDefault();
      var p = at(ev), delta = ev.deltaMode === 1 ? ev.deltaY * 30 : ev.deltaY;
      zoom(g, Math.exp(clamp(delta, -160, 160) * 0.0014), p[0], p[1]);
    }, { passive: false });
    c.addEventListener('dblclick', function (ev) { var p = at(ev); if (hit(g, p[0], p[1]) < 0) { fit(g); } });
  }

  /** Separacion y centro de los dos dedos. */
  function gap(g) {
    var k = Object.keys(g.ptr), a = g.ptr[k[0]], b = g.ptr[k[1]];
    if (!a || !b) { return [0, 0, 0]; }
    return [Math.sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1])), (a[0] + b[0]) / 2, (a[1] + b[1]) / 2];
  }

  return {
    abrir: abrir,
    cerrar: cerrar,
    seleccionar: seleccionar,
    /** Para pruebas: estado del mapa. */
    estado: function (id) {
      var g = maps[id];
      return g ? { nodos: g.n, enlaces: g.m, total: g.total, listo: !!g.ready, webgl: !!g.gl, quieto: !g.moving, cuadros: g.frame, plano: g.flat, sel: g.sel } : null;
    }
  };
})();
