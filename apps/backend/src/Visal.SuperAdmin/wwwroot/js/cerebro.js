/* Modulo Cerebros (portado de ECOREX maqueta-cerebro.js): grafo de notas, clic en los [[enlaces]] de la vista previa y
   autocompletado al escribir "[[" en el editor. SIN dependencias: ECOREX usaba ECharts (serie graph/force); aqui el grafo
   es un layout de fuerzas propio sobre <canvas> (repulsion + resortes + gravedad), con zoom (rueda), paneo y arrastre
   de nodos. Los textos se pintan en el canvas (nunca como HTML). Solo ASCII. */
window.visalCerebro = (function () {
  'use strict';

  var KIND = {
    note: { name: 'Nota', color: '#7c3aed' },
    tag: { name: 'Etiqueta', color: '#16a34a' },
    missing: { name: 'Pendiente', color: '#94a3b8' },
    file: { name: 'Adjunto', color: '#64748b' }
  };
  var LEGEND = ['note', 'tag', 'missing'];
  var graphs = {};

  // ------------------------------------------------------------------ grafo (layout de fuerzas en canvas)

  function nodeRadius(n, compact) {
    var r = (compact ? 4 : 5) + Math.sqrt(n.degree || 0) * (compact ? 2 : 3);
    return Math.min(compact ? 13 : 22, r);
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

    var old = {};
    g.nodes.forEach(function (n) { old[n.id] = n; });
    var nodes = ((data && data.nodes) || []).map(function (d, i) {
      var prev = old[d.id];
      var angle = i * 2.399963; // angulo aureo: siembra en espiral, sin aleatoriedad
      var rad = 12 * Math.sqrt(i + 1);
      return {
        id: d.id, kind: KIND[d.kind] ? d.kind : 'note', label: String(d.label || ''), degree: d.degree || 0,
        noteId: d.noteId || '', key: d.key || '',
        x: prev ? prev.x : Math.cos(angle) * rad, y: prev ? prev.y : Math.sin(angle) * rad,
        vx: 0, vy: 0, fixed: false
      };
    });
    var map = {};
    nodes.forEach(function (n) { map[n.id] = n; });
    var edges = [];
    ((data && data.edges) || []).forEach(function (e) {
      var s = map[e.source], t = map[e.target];
      if (s && t && s !== t) { edges.push({ s: s, t: t }); }
    });
    var adj = {};
    nodes.forEach(function (n) { adj[n.id] = {}; });
    edges.forEach(function (e) { adj[e.s.id][e.t.id] = true; adj[e.t.id][e.s.id] = true; });

    g.nodes = nodes;
    g.edges = edges;
    g.map = map;
    g.adj = adj;
    g.many = nodes.length > 80;
    g.hover = null;

    // Pre-calculo sincronico (layout estable antes de pintar) y encuadre.
    var pre = Math.max(40, Math.min(300, Math.floor(60000 / Math.max(1, nodes.length * 2))));
    g.alpha = 1;
    for (var i = 0; i < pre; i++) { tick(g); }
    fit(g);
    g.alpha = 0.3;
    start(g);
    return true;
  }

  function createGraph(el) {
    el.innerHTML = '';
    var canvas = document.createElement('canvas');
    canvas.className = 'ce-graph-canvas';
    canvas.style.width = '100%';
    canvas.style.height = '100%';
    canvas.style.display = 'block';
    canvas.style.cursor = 'grab';
    el.appendChild(canvas);
    var g = {
      el: el, canvas: canvas, ctx: canvas.getContext('2d'), nodes: [], edges: [], map: {}, adj: {},
      tx: 0, ty: 0, k: 1, alpha: 0, raf: 0, dotnet: null, compact: false, focus: null, many: false,
      hover: null, drag: null, w: 0, h: 0, dpr: 1
    };
    resize(g);
    g.ro = new ResizeObserver(function () { resize(g); draw(g); });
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

  function tick(g) {
    var nodes = g.nodes, n = nodes.length, a = g.alpha;
    if (n === 0) { return; }
    var repulsion = g.compact ? 900 : (g.many ? 1400 : 2200);
    var springLen = g.compact ? 45 : 80;
    var i, j, p, q, dx, dy, d2, d, f;
    // Repulsion entre todos (O(n^2); con muchos nodos se muestrea por pares vecinos en el arreglo).
    var step = n > 700 ? Math.ceil(n / 350) : 1;
    for (i = 0; i < n; i++) {
      p = nodes[i];
      for (j = i + 1; j < n; j += step) {
        q = nodes[j];
        dx = p.x - q.x; dy = p.y - q.y;
        d2 = dx * dx + dy * dy;
        if (d2 < 0.01) { dx = (i % 7) - 3 + 0.1; dy = (j % 5) - 2 + 0.1; d2 = dx * dx + dy * dy; }
        if (d2 > 250000) { continue; }
        f = repulsion * a / d2;
        p.vx += dx * f; p.vy += dy * f;
        q.vx -= dx * f; q.vy -= dy * f;
      }
    }
    // Resortes de los enlaces.
    g.edges.forEach(function (e) {
      dx = e.t.x - e.s.x; dy = e.t.y - e.s.y;
      d = Math.sqrt(dx * dx + dy * dy) || 0.01;
      f = (d - springLen) / d * 0.08 * a;
      e.s.vx += dx * f; e.s.vy += dy * f;
      e.t.vx -= dx * f; e.t.vy -= dy * f;
    });
    // Gravedad al centro, amortiguacion y movimiento.
    var grav = (g.compact ? 0.02 : 0.012) * a;
    for (i = 0; i < n; i++) {
      p = nodes[i];
      p.vx -= p.x * grav; p.vy -= p.y * grav;
      p.vx *= 0.6; p.vy *= 0.6;
      if (p.fixed) { p.vx = 0; p.vy = 0; continue; }
      var sp = Math.sqrt(p.vx * p.vx + p.vy * p.vy);
      if (sp > 30) { p.vx = p.vx / sp * 30; p.vy = p.vy / sp * 30; }
      p.x += p.vx; p.y += p.vy;
    }
    g.alpha = a * 0.985;
  }

  function fit(g) {
    if (g.nodes.length === 0) { g.tx = g.w / 2; g.ty = g.h / 2; g.k = 1; return; }
    var minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    g.nodes.forEach(function (n) {
      if (n.x < minX) { minX = n.x; } if (n.y < minY) { minY = n.y; }
      if (n.x > maxX) { maxX = n.x; } if (n.y > maxY) { maxY = n.y; }
    });
    var pad = g.compact ? 30 : 60;
    var bw = Math.max(1, maxX - minX), bh = Math.max(1, maxY - minY);
    var k = Math.min((g.w - pad * 2) / bw, (g.h - pad * 2) / bh);
    k = Math.max(0.2, Math.min(g.compact ? 1.6 : 2, k));
    g.k = k;
    g.tx = g.w / 2 - (minX + bw / 2) * k;
    g.ty = g.h / 2 - (minY + bh / 2) * k;
  }

  function start(g) {
    if (g.raf) { return; }
    var loop = function () {
      g.raf = 0;
      if (!graphs[g.el.id]) { return; }
      if (g.alpha > 0.005 || g.drag) { tick(g); }
      draw(g);
      if (g.alpha > 0.005 || g.drag) { g.raf = requestAnimationFrame(loop); }
    };
    g.raf = requestAnimationFrame(loop);
  }

  function labelVisible(g, n) {
    if (g.compact) { return true; }
    if (g.hover && (g.hover === n || g.adj[g.hover.id][n.id])) { return true; }
    if (g.focus && n.id === g.focus) { return true; }
    if (g.k >= 1.4) { return true; }
    return !g.many || n.degree >= 3;
  }

  function cssVar(name, fallback) {
    try {
      var v = getComputedStyle(document.documentElement).getPropertyValue(name);
      return (v && v.trim()) || fallback;
    } catch (e) { return fallback; }
  }

  function draw(g) {
    var ctx = g.ctx;
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.clearRect(0, 0, g.canvas.width, g.canvas.height);
    ctx.setTransform(g.dpr * g.k, 0, 0, g.dpr * g.k, g.dpr * g.tx, g.dpr * g.ty);
    var ink = cssVar('--foreground', '#1e1b2e');
    var hv = g.hover;

    ctx.lineWidth = 1 / g.k;
    g.edges.forEach(function (e) {
      var on = hv && (e.s === hv || e.t === hv);
      ctx.strokeStyle = on ? 'rgba(124,58,237,.75)' : (hv ? 'rgba(148,163,184,.25)' : 'rgba(148,163,184,.6)');
      ctx.lineWidth = (on ? 2 : 1) / g.k;
      ctx.beginPath();
      ctx.moveTo(e.s.x, e.s.y);
      ctx.lineTo(e.t.x, e.t.y);
      ctx.stroke();
    });

    var fontPx = (g.compact ? 10 : 12) / g.k;
    ctx.font = fontPx + 'px system-ui, -apple-system, Segoe UI, sans-serif';
    ctx.textBaseline = 'middle';
    g.nodes.forEach(function (n) {
      var r = nodeRadius(n, g.compact);
      var dim = hv && hv !== n && !g.adj[hv.id][n.id];
      var color = KIND[n.kind].color;
      ctx.globalAlpha = dim ? 0.3 : 1;
      ctx.beginPath();
      ctx.arc(n.x, n.y, r, 0, Math.PI * 2);
      if (n.kind === 'missing') {
        ctx.fillStyle = 'rgba(148,163,184,.15)';
        ctx.fill();
        ctx.setLineDash([3 / g.k, 2 / g.k]);
        ctx.strokeStyle = color;
        ctx.lineWidth = 1.5 / g.k;
        ctx.stroke();
        ctx.setLineDash([]);
      } else {
        ctx.fillStyle = color;
        ctx.fill();
      }
      if (g.focus && n.id === g.focus) {
        ctx.strokeStyle = ink;
        ctx.lineWidth = 2.5 / g.k;
        ctx.beginPath();
        ctx.arc(n.x, n.y, r + 3 / g.k, 0, Math.PI * 2);
        ctx.stroke();
      }
      if (labelVisible(g, n)) {
        ctx.fillStyle = ink;
        var text = n.label.length > 40 ? n.label.slice(0, 39) + '...' : n.label;
        ctx.fillText(text, n.x + r + 4 / g.k, n.y);
      }
    });
    ctx.globalAlpha = 1;

    // Leyenda y tooltip en coordenadas de pantalla.
    ctx.setTransform(g.dpr, 0, 0, g.dpr, 0, 0);
    ctx.font = '12px system-ui, -apple-system, Segoe UI, sans-serif';
    if (!g.compact) {
      var x = 10;
      LEGEND.forEach(function (k) {
        ctx.fillStyle = KIND[k].color;
        ctx.beginPath();
        ctx.arc(x + 5, g.h - 14, 5, 0, Math.PI * 2);
        ctx.fill();
        ctx.fillStyle = ink;
        ctx.fillText(KIND[k].name, x + 14, g.h - 14);
        x += 24 + ctx.measureText(KIND[k].name).width;
      });
    }
    if (hv) {
      var sx = hv.x * g.k + g.tx, sy = hv.y * g.k + g.ty;
      var line1 = hv.label.length > 60 ? hv.label.slice(0, 59) + '...' : hv.label;
      var line2 = KIND[hv.kind].name + ' - ' + hv.degree + (hv.degree === 1 ? ' conexion' : ' conexiones');
      var tw = Math.max(ctx.measureText(line1).width, ctx.measureText(line2).width) + 16;
      var bx = Math.min(g.w - tw - 4, sx + 12), by = Math.max(4, sy - 44);
      ctx.fillStyle = 'rgba(255,255,255,.96)';
      ctx.strokeStyle = 'rgba(148,163,184,.8)';
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.rect(bx, by, tw, 38);
      ctx.fill();
      ctx.stroke();
      ctx.fillStyle = ink;
      ctx.fillText(line1, bx + 8, by + 12);
      ctx.fillStyle = KIND[hv.kind].color;
      ctx.fillText(line2, bx + 8, by + 27);
    }
  }

  function toWorld(g, ev) {
    var r = g.canvas.getBoundingClientRect();
    var sx = ev.clientX - r.left, sy = ev.clientY - r.top;
    return { sx: sx, sy: sy, x: (sx - g.tx) / g.k, y: (sy - g.ty) / g.k };
  }

  function hit(g, p) {
    var best = null, bestD = Infinity;
    for (var i = g.nodes.length - 1; i >= 0; i--) {
      var n = g.nodes[i];
      var r = nodeRadius(n, g.compact) + 3 / g.k;
      var dx = n.x - p.x, dy = n.y - p.y, d = dx * dx + dy * dy;
      if (d <= r * r && d < bestD) { best = n; bestD = d; }
    }
    return best;
  }

  function bindPointer(g) {
    var c = g.canvas;
    c.addEventListener('mousedown', function (ev) {
      if (ev.button !== 0) { return; }
      var p = toWorld(g, ev);
      var n = hit(g, p);
      g.drag = { node: n, sx: p.sx, sy: p.sy, tx: g.tx, ty: g.ty, moved: false };
      if (n) { n.fixed = true; g.alpha = Math.max(g.alpha, 0.2); start(g); }
      c.style.cursor = 'grabbing';
      ev.preventDefault();
    });
    window.addEventListener('mousemove', g.onMove = function (ev) {
      if (!graphs[g.el.id]) { return; }
      var p = toWorld(g, ev);
      if (g.drag) {
        if (Math.abs(p.sx - g.drag.sx) + Math.abs(p.sy - g.drag.sy) > 3) { g.drag.moved = true; }
        if (g.drag.node) { g.drag.node.x = p.x; g.drag.node.y = p.y; }
        else { g.tx = g.drag.tx + (p.sx - g.drag.sx); g.ty = g.drag.ty + (p.sy - g.drag.sy); draw(g); }
        return;
      }
      if (ev.target !== c) { if (g.hover) { g.hover = null; draw(g); } return; }
      var n = hit(g, p);
      if (n !== g.hover) { g.hover = n; c.style.cursor = n ? 'pointer' : 'grab'; draw(g); }
    });
    window.addEventListener('mouseup', g.onUp = function () {
      if (!g.drag) { return; }
      var d = g.drag;
      g.drag = null;
      c.style.cursor = g.hover ? 'pointer' : 'grab';
      if (d.node) {
        d.node.fixed = false;
        if (!d.moved && g.dotnet) {
          var n = d.node;
          g.dotnet.invokeMethodAsync('OnGraphNode', n.kind || '', n.key || '', n.noteId || '', n.label || '');
        }
      }
    });
    c.addEventListener('mouseleave', function () { if (g.hover && !g.drag) { g.hover = null; draw(g); } });
    c.addEventListener('wheel', function (ev) {
      ev.preventDefault();
      var p = toWorld(g, ev);
      var k = Math.max(0.15, Math.min(5, g.k * (ev.deltaY < 0 ? 1.12 : 1 / 1.12)));
      g.tx = p.sx - p.x * k;
      g.ty = p.sy - p.y * k;
      g.k = k;
      draw(g);
    }, { passive: false });
    c.addEventListener('dblclick', function () { fit(g); draw(g); });
  }

  function disposeGraph(id) {
    var g = graphs[id];
    if (!g) { return; }
    delete graphs[id];
    if (g.raf) { cancelAnimationFrame(g.raf); }
    if (g.ro) { try { g.ro.disconnect(); } catch (e) { } }
    if (g.onMove) { window.removeEventListener('mousemove', g.onMove); }
    if (g.onUp) { window.removeEventListener('mouseup', g.onUp); }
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
    bindPreview: bindPreview,
    bindEditor: bindEditor,
    setCandidates: setCandidates,
    insert: insert,
    focusEnd: focusEnd,
    confirm: confirmar
  };
})();
