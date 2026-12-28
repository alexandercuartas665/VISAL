/* Modulo Cerebros (portado de ECOREX maqueta-cerebro.js): grafo de notas, clic en los [[enlaces]] de la vista previa y
   autocompletado al escribir "[[" en el editor. SIN dependencias: ECOREX usaba ECharts (serie graph/force); aqui el grafo
   es un layout de fuerzas propio sobre <canvas> estilo Obsidian (repulsion Barnes-Hut + resortes por grado + gravedad),
   con color por carpeta, busqueda, zoom (rueda), paneo y arrastre de nodos. Los textos se pintan en el canvas (nunca como HTML). Solo ASCII. */
window.visalCerebro = (function () {
  'use strict';

  var KIND = {
    note: { name: 'Nota', color: '#7c3aed' },
    tag: { name: 'Etiqueta', color: '#16a34a', dark: '#5fd39a' },
    missing: { name: 'Pendiente', color: '#94a3b8' },
    file: { name: 'Adjunto', color: '#64748b' }
  };
  var graphs = {};

  // Soltar una nota en una carpeta del arbol: el navegador solo lo permite si "dragover" se cancela en el momento, y por
  // el circuito llegaria tarde (y seria una llamada por cada movimiento). El movimiento lo hace el componente (ondrop).
  document.addEventListener('dragover', function (ev) {
    if (ev.target && ev.target.closest && ev.target.closest('.ce-row.folder[data-drop]')) { ev.preventDefault(); }
  });

  // ------------------------------------------------------------------ grafo (estilo Obsidian: fuerzas en canvas)

  // Tema oscuro propio del grafo (no depende del tema de la pagina).
  var TH = { bg: '#14161d', line: [150, 160, 190], text: '#dfe3ee', soft: '#8d95a8', accent: '#a78bfa', card: 'rgba(28,31,41,.96)', cardLine: 'rgba(255,255,255,.12)' };
  var NEUTRAL = '#aab2c5';
  var REPEALED = '#5d6475';
  var FONT = 'system-ui, -apple-system, Segoe UI, sans-serif';

  function clamp(v, a, b) { return v < a ? a : (v > b ? b : v); }

  function hex(c) {
    var m = /^#([0-9a-f]{6})$/i.exec(c || '');
    if (!m) { return [170, 178, 197]; }
    var n = parseInt(m[1], 16);
    return [n >> 16, (n >> 8) & 255, n & 255];
  }

  function mix(a, b, t) {
    return 'rgb(' + a.map(function (v, i) { return Math.round(v + (b[i] - v) * t); }).join(',') + ')';
  }

  /** Radio en pixeles de pantalla: crece con las conexiones y, mas despacio, con el zoom. */
  function radius(g, n) {
    var r = Math.min(g.compact ? 11 : 17, (g.compact ? 3.4 : 2.7) + Math.sqrt(n.degree || 0) * 1.05);
    return r * (g.k < 1 ? Math.pow(g.k, 0.42) : Math.pow(g.k, 0.62));
  }

  /** Color por carpeta principal (opts.groups); las subcarpetas son tonos del mismo color. */
  function colorNodes(g, groups) {
    var byKey = {}, subs = {};
    (groups || []).forEach(function (x) { byKey[x.key] = x.color; });
    g.nodes.forEach(function (n) {
      if (n.kind !== 'note') { return; }
      var i = n.folder.indexOf('/');
      n.group = i < 0 ? n.folder : n.folder.slice(0, i);
      if (i >= 0) { (subs[n.group] = subs[n.group] || {})[n.folder] = true; }
    });
    var tone = {};
    Object.keys(subs).forEach(function (k) {
      var list = Object.keys(subs[k]).sort();
      list.forEach(function (f, i) { tone[f] = list.length < 2 ? 1 : i / (list.length - 1); });
    });
    var bg = hex(TH.bg), white = [255, 255, 255];
    g.nodes.forEach(function (n) {
      if (n.kind === 'tag') { n.color = KIND.tag.dark; return; }
      if (n.kind !== 'note') { n.color = KIND.missing.color; return; }
      if (n.repealed) { n.color = REPEALED; return; }
      var base = hex(byKey[n.group] || NEUTRAL), t = tone[n.folder];
      n.color = t === undefined ? mix(base, white, 0) : (t < 0.7 ? mix(base, bg, (0.7 - t) * 0.6) : mix(base, white, (t - 0.7) * 1.1));
    });
  }

  function renderGraph(el, data, dotnet, opts) {
    if (!el) { return false; }
    opts = opts || {};
    var g = graphs[el.id];
    if (!g || g.el !== el) {
      if (g) { disposeGraph(el.id); }
      g = createGraph(el);
      graphs[el.id] = g;
    }
    g.dotnet = dotnet;
    g.compact = !!opts.compact;
    g.focus = opts.focus || null;

    var old = g.map, kept = 0;
    var nodes = ((data && data.nodes) || []).map(function (d, i) {
      var prev = old[d.id];
      if (prev) { kept++; }
      var angle = i * 2.399963; // angulo aureo: siembra en espiral, sin aleatoriedad
      var rad = 14 * Math.sqrt(i + 1);
      return {
        id: d.id, kind: KIND[d.kind] ? d.kind : 'note', label: String(d.label || ''), degree: 0,
        noteId: d.noteId || '', key: d.key || '', folder: d.folder || '', repealed: !!d.repealed, group: '', color: NEUTRAL,
        x: prev ? prev.x : Math.cos(angle) * rad, y: prev ? prev.y : Math.sin(angle) * rad, vx: 0, vy: 0, fixed: false, on: 0
      };
    });
    var map = {}, adj = {};
    nodes.forEach(function (n) { map[n.id] = n; adj[n.id] = {}; });
    var edges = [];
    ((data && data.edges) || []).forEach(function (e) {
      var s = map[e.source], t = map[e.target];
      if (!s || !t || s === t || adj[s.id][t.id]) { return; }
      adj[s.id][t.id] = adj[t.id][s.id] = true;
      s.degree++; t.degree++;
      edges.push({ s: s, t: t });
    });
    edges.forEach(function (e) {
      e.k = 1 / Math.min(e.s.degree, e.t.degree);
      e.b = e.s.degree / (e.s.degree + e.t.degree);
    });

    g.nodes = nodes;
    g.edges = edges;
    g.map = map;
    g.adj = adj;
    g.byDegree = nodes.slice().sort(function (a, b) { return b.degree - a.degree || (a.label < b.label ? -1 : 1); });
    g.hover = null;
    g.glow = 0;
    g.auto = true;
    colorNodes(g, opts.groups);
    applySearch(g);

    // La mayor parte del acomodo se calcula antes de pintar; el resto se ve asentarse.
    g.alpha = kept > nodes.length / 2 ? 0.3 : 1;
    var still = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    var limit = performance.now() + (g.compact ? 120 : (still ? 1500 : 450));
    while (g.alpha > (still ? 0.004 : 0.06) && performance.now() < limit) { tick(g); }
    if (still) { g.alpha = 0; }
    fit(g);
    start(g);
    return true;
  }

  function createGraph(el) {
    el.innerHTML = '';
    var canvas = document.createElement('canvas');
    canvas.className = 'ce-graph-canvas';
    canvas.style.cssText = 'width:100%;height:100%;display:block;cursor:grab;touch-action:none';
    el.appendChild(canvas);
    var g = {
      el: el, canvas: canvas, ctx: canvas.getContext('2d'), nodes: [], edges: [], map: {}, adj: {}, byDegree: [],
      tx: 0, ty: 0, k: 1, alpha: 0, raf: 0, dotnet: null, compact: false, focus: null, auto: true,
      hover: null, last: null, glow: 0, query: '', found: null, drag: null, w: 0, h: 0, dpr: 1
    };
    resize(g);
    g.ro = new ResizeObserver(function () { resize(g); if (g.auto) { fit(g); } draw(g); });
    g.ro.observe(el);
    bindPointer(g);
    return g;
  }

  function resize(g) {
    var r = g.el.getBoundingClientRect();
    g.dpr = window.devicePixelRatio || 1;
    g.w = Math.max(10, r.width);
    g.h = Math.max(10, r.height);
    g.canvas.width = Math.round(g.w * g.dpr);
    g.canvas.height = Math.round(g.h * g.dpr);
  }

  // ---- fisica: repulsion por arbol cuaternario (Barnes-Hut), resortes por grado y gravedad suave

  function buildTree(nodes) {
    var x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
    nodes.forEach(function (n) { x0 = Math.min(x0, n.x); y0 = Math.min(y0, n.y); x1 = Math.max(x1, n.x); y1 = Math.max(y1, n.y); });
    var root = { x: x0, y: y0, s: Math.max(x1 - x0, y1 - y0, 1) + 1, n: null, c: null, m: 0, cx: 0, cy: 0 };
    nodes.forEach(function (n) {
      var q = root, depth = 0;
      for (; ;) {
        q.cx = (q.cx * q.m + n.x) / (q.m + 1);
        q.cy = (q.cy * q.m + n.y) / (q.m + 1);
        q.m++;
        if (!q.c) {
          if (!q.n) { q.n = n; return; }
          if (depth > 24) { return; }
          var o = q.n;
          q.n = null;
          q.c = [null, null, null, null];
          var oc = child(q, o);
          oc.n = o; oc.m = 1; oc.cx = o.x; oc.cy = o.y;
        }
        q = child(q, n);
        depth++;
      }
    });
    return root;
  }

  function child(q, n) {
    var h = q.s / 2, right = n.x >= q.x + h ? 1 : 0, low = n.y >= q.y + h ? 1 : 0, i = low * 2 + right;
    return q.c[i] || (q.c[i] = { x: q.x + right * h, y: q.y + low * h, s: h, n: null, c: null, m: 0, cx: 0, cy: 0 });
  }

  function repel(n, q, force) {
    var dx = q.cx - n.x, dy = q.cy - n.y, d2 = dx * dx + dy * dy;
    if (q.c && q.s * q.s > d2 * 0.8) {
      for (var i = 0; i < 4; i++) { if (q.c[i]) { repel(n, q.c[i], force); } }
      return;
    }
    if (q.n === n && q.m === 1) { return; }
    if (d2 < 1) { dx = ((n.degree * 7) % 5) - 2.1; dy = ((n.label.length * 3) % 5) - 1.9; d2 = 6; }
    if (d2 > 2250000) { return; }
    n.vx -= dx * force * q.m / d2;
    n.vy -= dy * force * q.m / d2;
  }

  function tick(g) {
    var nodes = g.nodes, n = nodes.length, a = g.alpha, i, p;
    if (n === 0) { g.alpha = 0; return; }
    var force = (g.compact ? 70 : 95) * a, len = g.compact ? 42 : 46;
    var tree = buildTree(nodes);
    for (i = 0; i < n; i++) { repel(nodes[i], tree, force); }
    g.edges.forEach(function (e) {
      var dx = e.t.x + e.t.vx - e.s.x - e.s.vx, dy = e.t.y + e.t.vy - e.s.y - e.s.vy;
      var d = Math.sqrt(dx * dx + dy * dy) || 0.01, f = (d - len) / d * a * e.k;
      dx *= f; dy *= f;
      e.t.vx -= dx * e.b; e.t.vy -= dy * e.b;
      e.s.vx += dx * (1 - e.b); e.s.vy += dy * (1 - e.b);
    });
    // Gravedad segun la forma del panel: en uno ancho la nube se estira a lo ancho.
    var wide = g.compact ? 1 : clamp(g.w / g.h, 0.6, 2.6);
    var grav = (g.compact ? 0.06 : 0.055) * a, gx = grav / wide, gy = grav * wide;
    for (i = 0; i < n; i++) {
      p = nodes[i];
      if (p.fixed) { p.vx = 0; p.vy = 0; continue; }
      p.vx = clamp((p.vx - p.x * gx) * 0.6, -60, 60);
      p.vy = clamp((p.vy - p.y * gy) * 0.6, -60, 60);
      p.x += p.vx; p.y += p.vy;
    }
    g.alpha = a * 0.977;
  }

  function fit(g, only) {
    var list = only && only.length ? only : g.nodes;
    if (list.length === 0) { g.tx = g.w / 2; g.ty = g.h / 2; g.k = 1; return; }
    var minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    list.forEach(function (n) { minX = Math.min(minX, n.x); minY = Math.min(minY, n.y); maxX = Math.max(maxX, n.x); maxY = Math.max(maxY, n.y); });
    var pad = g.compact ? 26 : 48;
    var bw = Math.max(1, maxX - minX), bh = Math.max(1, maxY - minY);
    g.k = clamp(Math.min((g.w - pad * 2) / bw, (g.h - pad * 2) / bh), 0.08, g.compact ? 1.7 : 1.8);
    g.tx = g.w / 2 - (minX + bw / 2) * g.k;
    g.ty = g.h / 2 - (minY + bh / 2) * g.k;
  }

  function start(g) {
    if (g.raf) { return; }
    var loop = function () {
      g.raf = 0;
      if (graphs[g.el.id] !== g) { return; }
      if (g.alpha > 0.004 || (g.drag && g.drag.node)) { tick(g); if (g.auto && !g.drag) { fit(g); } }
      var goal = g.hover ? 1 : 0;
      g.glow += (goal - g.glow) * 0.22;
      if (Math.abs(goal - g.glow) < 0.02) { g.glow = goal; }
      draw(g);
      if (g.alpha > 0.004 || (g.drag && g.drag.node) || g.glow !== goal) { g.raf = requestAnimationFrame(loop); }
    };
    g.raf = requestAnimationFrame(loop);
  }

  // ---- busqueda dentro del grafo

  function plain(s) { return String(s || '').toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, ''); }

  function applySearch(g) {
    var words = plain(g.query).split(/\s+/).filter(Boolean);
    g.found = words.length === 0 ? null : {};
    if (!g.found) { return []; }
    var hits = g.byDegree.filter(function (n) {
      var l = plain(n.label);
      return words.every(function (w) { return l.indexOf(w) >= 0; });
    });
    hits.forEach(function (n) { g.found[n.id] = true; });
    return hits;
  }

  function searchGraph(id, text) {
    var g = graphs[id];
    if (!g) { return 0; }
    g.query = text || '';
    var hits = applySearch(g);
    if (hits.length > 0) { g.auto = false; fit(g, hits.slice(0, 60)); if (hits.length === 1) { g.k = Math.min(g.k, 1.5); g.tx = g.w / 2 - hits[0].x * g.k; g.ty = g.h / 2 - hits[0].y * g.k; } }
    else if (!g.found) { g.auto = true; fit(g); }
    draw(g);
    return hits.length;
  }

  // ---- dibujo

  function lineColor(alpha) { return 'rgba(' + TH.line.join(',') + ',' + alpha + ')'; }

  function draw(g) {
    var ctx = g.ctx, k = g.k, t = g.glow, hv = g.hover || (t > 0 ? g.last : null);
    var near = hv ? g.adj[hv.id] || {} : null;
    var sx = function (n) { return n.x * k + g.tx; }, sy = function (n) { return n.y * k + g.ty; };
    ctx.setTransform(g.dpr, 0, 0, g.dpr, 0, 0);
    ctx.fillStyle = TH.bg;
    ctx.fillRect(0, 0, g.w, g.h);

    // Enlaces: un solo trazo para todos (rapido); los del nodo senalado van encima.
    var base = g.compact ? 0.32 : clamp(0.5 - Math.log(1 + g.edges.length) * 0.043, 0.13, 0.34);
    if (g.found) { base *= 0.45; }
    ctx.lineWidth = g.compact ? 1 : clamp(k, 0.6, 1.2);
    ctx.strokeStyle = lineColor(base * (1 - t * 0.72));
    ctx.beginPath();
    g.edges.forEach(function (e) { ctx.moveTo(sx(e.s), sy(e.s)); ctx.lineTo(sx(e.t), sy(e.t)); });
    ctx.stroke();
    if (hv && t > 0) {
      ctx.strokeStyle = 'rgba(167,139,250,' + (0.75 * t) + ')';
      ctx.lineWidth = 1.3;
      ctx.beginPath();
      g.edges.forEach(function (e) { if (e.s === hv || e.t === hv) { ctx.moveTo(sx(e.s), sy(e.s)); ctx.lineTo(sx(e.t), sy(e.t)); } });
      ctx.stroke();
    }

    // Nodos: los mas conectados quedan encima.
    var strength = function (n) {
      var v = g.found && !g.found[n.id] ? 0.16 : 1;
      return hv && hv !== n && !near[n.id] ? v * (1 - t * 0.84) : v;
    };
    for (var i = g.byDegree.length - 1; i >= 0; i--) {
      var n = g.byDegree[i], x = sx(n), y = sy(n), r = radius(g, n);
      if (x < -30 || y < -30 || x > g.w + 30 || y > g.h + 30) { continue; }
      ctx.globalAlpha = strength(n);
      ctx.beginPath();
      ctx.arc(x, y, r, 0, Math.PI * 2);
      if (n.kind === 'missing') {
        ctx.fillStyle = TH.bg;
        ctx.fill();
        ctx.strokeStyle = n.color;
        ctx.lineWidth = 1.1;
        ctx.stroke();
      } else {
        ctx.fillStyle = n === hv ? TH.accent : n.color;
        ctx.fill();
        // Aro del color del fondo: separa los puntos que se tocan.
        ctx.strokeStyle = TH.bg;
        ctx.lineWidth = r > 5 ? 1.5 : 0.6;
        ctx.stroke();
      }
      if (n.id === g.focus || (g.found && g.found[n.id])) {
        ctx.strokeStyle = TH.accent;
        ctx.lineWidth = 1.8;
        ctx.beginPath();
        ctx.arc(x, y, r + 3, 0, Math.PI * 2);
        ctx.stroke();
      }
    }
    ctx.globalAlpha = 1;
    drawLabels(g, hv, near, strength, sx, sy);
    if (g.hover) { drawCard(g, g.hover, sx(g.hover), sy(g.hover)); }
  }

  /** Nombres: los nodos grandes siempre; los demas aparecen al acercarse. Sin encimarse. */
  function drawLabels(g, hv, near, strength, sx, sy) {
    var ctx = g.ctx, placed = [], count = 0;
    ctx.textAlign = 'center';
    ctx.textBaseline = 'top';
    ctx.lineJoin = 'round';
    var put = function (n, alpha) {
      var x = sx(n), y = sy(n), r = radius(g, n);
      if (x < -60 || y < -20 || x > g.w + 60 || y > g.h + 10) { return; }
      var big = r > 9 && !g.compact;
      ctx.font = (big ? '600 13px ' : '11.5px ') + FONT;
      var max = g.compact ? 26 : 44;
      var text = n.label.length > max ? n.label.slice(0, max - 1) + '\u2026' : n.label;
      var w = ctx.measureText(text).width / 2 + 4, top = y + r + 4;
      var box = [x - w, top - 1, x + w, top + 15];
      for (var i = 0; i < placed.length; i++) {
        var b = placed[i];
        if (box[0] < b[2] && box[2] > b[0] && box[1] < b[3] && box[3] > b[1]) { return; }
      }
      placed.push(box);
      count++;
      ctx.globalAlpha = alpha;
      ctx.strokeStyle = TH.bg;
      ctx.lineWidth = 3.5;
      ctx.strokeText(text, x, top);
      ctx.fillStyle = n.repealed ? TH.soft : TH.text;
      ctx.fillText(text, x, top);
    };
    if (g.focus && g.map[g.focus]) { put(g.map[g.focus], strength(g.map[g.focus])); }
    for (var i = 0; i < g.byDegree.length && count < 160; i++) {
      var n = g.byDegree[i];
      if (n === hv || n.id === g.focus) { continue; }
      var hot = (g.found && g.found[n.id]) || (hv && near[n.id] && g.glow > 0.5);
      var show = hot ? 1 : (g.compact && g.nodes.length <= 40 ? 1 : clamp((radius(g, n) - 6.2) / 2.2, 0, 1));
      show *= strength(n);
      if (show > 0.2) { put(n, show); }
    }
    ctx.globalAlpha = 1;
    ctx.textAlign = 'left';
  }

  function drawCard(g, n, x, y) {
    var ctx = g.ctx, lines = [];
    lines.push([n.label.length > 70 ? n.label.slice(0, 69) + '\u2026' : n.label, '600 12.5px ' + FONT, TH.text]);
    if (n.kind === 'note') { lines.push([n.folder ? n.folder.split('/').join(' / ') : 'Sin carpeta', '11.5px ' + FONT, TH.soft]); }
    else { lines.push([n.kind === 'missing' ? 'Nota pendiente de crear' : KIND[n.kind].name, '11.5px ' + FONT, TH.soft]); }
    lines.push([n.degree + (n.degree === 1 ? ' conexion' : ' conexiones') + (n.repealed ? '  -  Derogada' : ''), '11.5px ' + FONT, TH.soft]);
    var w = 0;
    lines.forEach(function (l) { ctx.font = l[1]; w = Math.max(w, ctx.measureText(l[0]).width); });
    w += 22;
    var h = lines.length * 17 + 13, r = radius(g, n);
    var bx = clamp(x + r + 10, 6, Math.max(6, g.w - w - 6)), by = clamp(y - h - r - 4, 6, Math.max(6, g.h - h - 6));
    ctx.fillStyle = TH.card;
    ctx.strokeStyle = TH.cardLine;
    ctx.lineWidth = 1;
    ctx.beginPath();
    if (ctx.roundRect) { ctx.roundRect(bx, by, w, h, 8); } else { ctx.rect(bx, by, w, h); }
    ctx.fill();
    ctx.stroke();
    ctx.textBaseline = 'top';
    lines.forEach(function (l, i) { ctx.font = l[1]; ctx.fillStyle = l[2]; ctx.fillText(l[0], bx + 11, by + 9 + i * 17); });
  }

  // ---- raton y dedo

  function toWorld(g, ev) {
    var r = g.canvas.getBoundingClientRect();
    var x = ev.clientX - r.left, y = ev.clientY - r.top;
    return { sx: x, sy: y, x: (x - g.tx) / g.k, y: (y - g.ty) / g.k };
  }

  function hit(g, p) {
    var best = null, bestD = Infinity;
    g.nodes.forEach(function (n) {
      var r = Math.max(6, radius(g, n) + 3), dx = n.x * g.k + g.tx - p.sx, dy = n.y * g.k + g.ty - p.sy, d = Math.sqrt(dx * dx + dy * dy) - r;
      if (d <= 0 && d < bestD) { best = n; bestD = d; }
    });
    return best;
  }

  function setHover(g, n) {
    if (n === g.hover) { return; }
    if (g.hover) { g.last = g.hover; }
    g.hover = n;
    if (n) { g.last = n; }
    g.canvas.style.cursor = n ? 'pointer' : 'grab';
    start(g);
  }

  function bindPointer(g) {
    var c = g.canvas;
    c.addEventListener('pointerdown', function (ev) {
      if (ev.button !== 0) { return; }
      var p = toWorld(g, ev), n = hit(g, p);
      try { c.setPointerCapture(ev.pointerId); } catch (e) { }
      g.drag = { node: n, sx: p.sx, sy: p.sy, tx: g.tx, ty: g.ty, moved: false };
      c.style.cursor = 'grabbing';
      ev.preventDefault();
    });
    c.addEventListener('pointermove', function (ev) {
      var p = toWorld(g, ev), d = g.drag;
      if (!d) { setHover(g, hit(g, p)); return; }
      if (!d.moved && Math.abs(p.sx - d.sx) + Math.abs(p.sy - d.sy) <= 4) { return; }
      d.moved = true;
      g.auto = false;
      if (d.node) {
        d.node.fixed = true;
        d.node.x = p.x; d.node.y = p.y;
        g.alpha = Math.max(g.alpha, 0.12);
        start(g);
      } else {
        g.tx = d.tx + (p.sx - d.sx); g.ty = d.ty + (p.sy - d.sy);
        draw(g);
      }
    });
    var release = function (ev) {
      var d = g.drag;
      if (!d) { return; }
      g.drag = null;
      c.style.cursor = g.hover ? 'pointer' : 'grab';
      if (!d.node) { return; }
      d.node.fixed = false;
      if (!d.moved && ev.type === 'pointerup' && g.dotnet) {
        g.dotnet.invokeMethodAsync('OnGraphNode', d.node.kind || '', d.node.key || '', d.node.noteId || '', d.node.label || '');
      }
    };
    c.addEventListener('pointerup', release);
    c.addEventListener('pointercancel', release);
    c.addEventListener('pointerleave', function () { if (!g.drag) { setHover(g, null); } });
    c.addEventListener('wheel', function (ev) {
      ev.preventDefault();
      g.auto = false;
      var p = toWorld(g, ev), k = clamp(g.k * Math.exp(-clamp(ev.deltaY, -120, 120) * 0.0016), 0.05, 6);
      g.tx = p.sx - p.x * k;
      g.ty = p.sy - p.y * k;
      g.k = k;
      draw(g);
    }, { passive: false });
    c.addEventListener('dblclick', function () { fitGraph(g.el.id); });
  }

  function fitGraph(id) {
    var g = graphs[id];
    if (!g) { return; }
    g.auto = true;
    fit(g);
    draw(g);
  }

  function disposeGraph(id) {
    var g = graphs[id];
    if (!g) { return; }
    delete graphs[id];
    if (g.raf) { cancelAnimationFrame(g.raf); }
    if (g.ro) { try { g.ro.disconnect(); } catch (e) { } }
    g.dotnet = null;
    try { g.el.innerHTML = ''; } catch (e) { }
  }

  // ------------------------------------------------------------------ vista previa: clic en [[enlaces]] y #etiquetas

  function bindPreview(el, dotnet) {
    if (!el) { return; }
    el.__ceDotnet = dotnet;
    if (el.__ceBound) { return; }
    el.__ceBound = true;
    el.addEventListener('click', function (ev) {
      var a = ev.target && ev.target.closest ? ev.target.closest('.ce-wl, .ce-tag') : null;
      if (!a || !el.contains(a) || !el.__ceDotnet) { return; }
      ev.preventDefault();
      el.__ceDotnet.invokeMethodAsync('OnBrainLink', a.getAttribute('data-kind') || '', a.getAttribute('data-key') || '');
    });
  }

  // ------------------------------------------------------------------ editor: autocompletado "[[", Ctrl+S

  var editors = new WeakMap();

  function bindEditor(ta, dotnet) {
    if (!ta) { return; }
    var st = editors.get(ta);
    if (st) { st.dotnet = dotnet; return; }
    st = { dotnet: dotnet, items: [], menu: null, open: false, sel: 0, start: -1, list: [] };
    editors.set(ta, st);

    var menu = document.createElement('div');
    menu.className = 'ce-ac';
    menu.style.display = 'none';
    ta.parentNode.appendChild(menu);
    st.menu = menu;

    function close() { st.open = false; menu.style.display = 'none'; }

    function query() {
      var pos = ta.selectionStart, text = ta.value.slice(0, pos);
      var open = text.lastIndexOf('[[');
      if (open < 0) { return null; }
      var between = text.slice(open + 2);
      if (between.indexOf(']]') >= 0 || between.indexOf('\n') >= 0 || between.indexOf('|') >= 0 || between.length > 80) { return null; }
      return { start: open + 2, q: between.toLowerCase() };
    }

    function render() {
      menu.innerHTML = '';
      st.list.forEach(function (it, i) {
        var row = document.createElement('div');
        row.className = 'ce-ac-item' + (i === st.sel ? ' on' : '');
        var k = document.createElement('span');
        k.className = 'ce-ac-kind k-' + it.kind;
        k.textContent = it.kind === 'missing' ? 'Nueva' : (KIND[it.kind] || KIND.note).name;
        var t = document.createElement('span');
        t.className = 'ce-ac-text';
        t.textContent = it.label;
        row.appendChild(k);
        row.appendChild(t);
        row.addEventListener('mousedown', function (e) { e.preventDefault(); pick(i); });
        menu.appendChild(row);
      });
      menu.style.display = st.list.length ? 'block' : 'none';
    }

    function update() {
      var q = query();
      if (!q) { close(); return; }
      st.start = q.start;
      var words = q.q.split(/\s+/).filter(Boolean);
      st.list = st.items.filter(function (it) {
        var l = (it.label + ' ' + (it.value || '')).toLowerCase();
        return words.every(function (w) { return l.indexOf(w) >= 0; });
      }).slice(0, 12);
      var typed = ta.value.slice(q.start, ta.selectionStart).trim();
      if (typed && !st.items.some(function (it) { return it.label.toLowerCase() === q.q.trim(); })) {
        st.list.push({ kind: 'missing', label: 'Nueva nota: ' + typed, value: typed });
      }
      st.sel = 0;
      st.open = st.list.length > 0;
      render();
    }

    function pick(i) {
      var it = st.list[i];
      if (!it) { close(); return; }
      var value = it.value || it.label;
      var before = ta.value.slice(0, st.start), after = ta.value.slice(ta.selectionStart);
      if (after.indexOf(']]') === 0) { after = after.slice(2); }
      ta.value = before + value + ']]' + after;
      var caret = (before + value + ']]').length;
      ta.setSelectionRange(caret, caret);
      close();
      ta.dispatchEvent(new Event('input', { bubbles: true }));
      ta.focus();
    }

    ta.addEventListener('input', update);
    ta.addEventListener('click', update);
    ta.addEventListener('blur', function () { setTimeout(close, 150); });
    ta.addEventListener('keydown', function (e) {
      if ((e.ctrlKey || e.metaKey) && (e.key === 's' || e.key === 'S')) {
        e.preventDefault();
        ta.dispatchEvent(new Event('input', { bubbles: true }));
        st.dotnet.invokeMethodAsync('OnSaveShortcut');
        return;
      }
      if (!st.open) { return; }
      if (e.key === 'ArrowDown') { e.preventDefault(); st.sel = (st.sel + 1) % st.list.length; render(); }
      else if (e.key === 'ArrowUp') { e.preventDefault(); st.sel = (st.sel - 1 + st.list.length) % st.list.length; render(); }
      else if (e.key === 'Enter' || e.key === 'Tab') { e.preventDefault(); pick(st.sel); }
      else if (e.key === 'Escape') { e.preventDefault(); close(); }
    });
  }

  /** Candidatos del autocompletado: [{kind, label, value}] (value = lo que se inserta). */
  function setCandidates(ta, items) {
    var st = ta ? editors.get(ta) : null;
    if (st) { st.items = items || []; }
  }

  /** Inserta texto en el cursor del editor (y avisa a Blazor con un evento input). */
  function insert(ta, text, block) {
    if (!ta) { return; }
    var s = ta.selectionStart || 0, e = ta.selectionEnd || 0;
    // block: el texto va en su propia linea (adjuntos embebidos ![[...]]).
    if (block) {
      if (s > 0 && ta.value.charAt(s - 1) !== '\n') { text = '\n' + text; }
      if (e < ta.value.length && ta.value.charAt(e) !== '\n') { text = text + '\n'; }
    }
    ta.value = ta.value.slice(0, s) + text + ta.value.slice(e);
    var caret = s + text.length;
    ta.focus();
    ta.setSelectionRange(caret, caret);
    ta.dispatchEvent(new Event('input', { bubbles: true }));
  }

  function focusEnd(ta) {
    if (!ta) { return; }
    ta.focus();
    var n = ta.value.length;
    ta.setSelectionRange(n, n);
  }

  function confirmar(message) { return window.confirm(message); }

  return {
    renderGraphById: function (id, data, dotnet, opts) { return renderGraph(document.getElementById(id), data, dotnet, opts); },
    disposeGraphById: disposeGraph,
    searchGraphById: searchGraph,
    fitGraphById: fitGraph,
    bindPreview: bindPreview,
    bindEditor: bindEditor,
    setCandidates: setCandidates,
    insert: insert,
    focusEnd: focusEnd,
    confirm: confirmar
  };
})();
