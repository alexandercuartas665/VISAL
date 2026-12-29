/* Acomodo del mapa del cerebro (cerebro-mapa.js) en un hilo aparte: la pagina no se congela mientras se calcula.
   Fuerzas en 3D: repulsion por octree (Barnes-Hut), resortes por enlace y un centro por grupo (carpeta), para que cada
   carpeta forme su propia constelacion. En 2D es lo mismo con z aplastada. Sin dependencias. Solo ASCII. */
'use strict';

var total = 0, n = 0, m = 0, flat = false, alpha = 0, timer = 0, held = -1, hx = 0, hy = 0, hz = 0;
var P, V, grp, deg, rank, S, T, K, B, groups = [];
var DECAY = 0.984, REST = 0.006, LINK = 15, CHARGE = 34, SPACE = 8.5;

onmessage = function (ev) {
  var d = ev.data;
  if (d.type === 'init') { init(d); }
  else if (d.type === 'add') { add(d); heat(0.55); }
  else if (d.type === 'flat') { flat = d.flat; place(); heat(0.8); }
  else if (d.type === 'hold') { held = d.i; hx = d.x; hy = d.y; hz = d.z; if (held >= 0) { heat(0.16); } }
};

function init(d) {
  total = d.nodes; n = 0; m = 0; flat = d.flat;
  P = new Float32Array(total * 3); V = new Float32Array(total * 3);
  grp = new Int16Array(total); deg = new Float32Array(total); rank = new Int32Array(total);
  S = new Int32Array(d.edges); T = new Int32Array(d.edges); K = new Float32Array(d.edges); B = new Float32Array(d.edges);
  groups = d.groups.map(function (c) { return { count: c, seen: 0, x: 0, y: 0, z: 0, r: 0 }; });
  place();
}

/** Centro de cada grupo: esferas (o discos) que se empujan hasta no encimarse, juntas alrededor del origen. */
function place() {
  var g = groups, i, j, it;
  g.forEach(function (a, k) {
    a.r = SPACE * (flat ? 0.95 * Math.sqrt(a.count) : 1.15 * Math.cbrt(a.count)) + 6;
    var t = k * 2.399963, h = g.length < 2 ? 0 : 1 - 2 * (k + 0.5) / g.length, s = Math.sqrt(1 - h * h);
    a.x = Math.cos(t) * s * 40; a.y = Math.sin(t) * s * 40; a.z = flat ? 0 : h * 40;
  });
  if (g.length === 1) { g[0].x = g[0].y = g[0].z = 0; return; }
  for (it = 0; it < 400; it++) {
    for (i = 0; i < g.length; i++) {
      var a = g[i], pull = 0.02;
      a.x -= a.x * pull; a.y -= a.y * pull * (flat ? 1.5 : 1.25); a.z -= a.z * pull;
      for (j = i + 1; j < g.length; j++) {
        var b = g[j], dx = b.x - a.x, dy = b.y - a.y, dz = b.z - a.z, d = Math.sqrt(dx * dx + dy * dy + dz * dz) || 0.01;
        var over = (a.r + b.r) * 1.04 + 10 - d;
        if (over <= 0) { continue; }
        var wa = b.count / (a.count + b.count), f = over / d * 0.6;
        a.x -= dx * f * wa; a.y -= dy * f * wa; a.z -= dz * f * wa;
        b.x += dx * f * (1 - wa); b.y += dy * f * (1 - wa); b.z += dz * f * (1 - wa);
      }
    }
  }
}

function add(d) {
  var i, k, count = d.group.length;
  for (k = 0; k < count; k++) {
    i = n + k;
    grp[i] = d.group[k];
    var g = groups[grp[i]], r = g.seen++;
    // Llegan de mas a menos conectadas: las primeras quedan cerca del centro de su grupo (espiral de angulo aureo).
    var t = r * 2.399963, h = 1 - 2 * ((r * 0.618034) % 1), s = Math.sqrt(1 - h * h);
    var rad = g.r * (flat ? Math.sqrt((r + 0.3) / g.count) : Math.cbrt((r + 0.3) / g.count));
    P[i * 3] = g.x + Math.cos(t) * rad * (flat ? 1 : s);
    P[i * 3 + 1] = g.y + Math.sin(t) * rad * (flat ? 1 : s);
    P[i * 3 + 2] = flat ? 0 : g.z + h * rad;
  }
  n += count;
  for (k = 0; k + 1 < d.edges.length; k += 2) { S[m] = d.edges[k]; T[m] = d.edges[k + 1]; deg[S[m]]++; deg[T[m]]++; m++; }
  for (k = 0; k < m; k++) {
    K[k] = 1 / Math.min(deg[S[k]], deg[T[k]]);
    if (grp[S[k]] !== grp[T[k]]) { K[k] *= 0.12; } // entre carpetas el resorte es flojo: no deshace las constelaciones
    B[k] = deg[S[k]] / (deg[S[k]] + deg[T[k]]);
  }
  send();
}

function heat(a) { alpha = Math.max(alpha, a); if (!timer) { timer = setTimeout(run, 0); } }

function run() {
  timer = 0;
  var end = Date.now() + 26;
  do { tick(); } while (Date.now() < end && alpha > REST);
  send();
  if (alpha > REST || held >= 0) { timer = setTimeout(run, held >= 0 ? 12 : 4); }
  else { postMessage({ type: 'rest' }); }
}

function send() {
  var out = P.slice(0, n * 3);
  postMessage({ type: 'pos', p: out }, [out.buffer]);
}

// ---- octree en arreglos planos: hijos consecutivos (kid = primero de 8, 0 = hoja)

var cap = 0, kid, leaf, mass, cx, cy, cz, size, used = 0, stack = new Int32Array(1024);

function room(c) {
  if (c <= cap) { return; }
  var next = Math.max(c, cap * 2, 4096);
  var grow = function (Type, old) { var a = new Type(next); if (old) { a.set(old); } return a; };
  kid = grow(Int32Array, kid); leaf = grow(Int32Array, leaf); mass = grow(Float32Array, mass);
  cx = grow(Float32Array, cx); cy = grow(Float32Array, cy); cz = grow(Float32Array, cz); size = grow(Float32Array, size);
  cap = next;
}

function cell(s) {
  var q = used++;
  kid[q] = 0; leaf[q] = -1; mass[q] = 0; cx[q] = cy[q] = cz[q] = 0; size[q] = s;
  return q;
}

function put(q, x, y, z) {
  var w = mass[q] + 1;
  cx[q] += (x - cx[q]) / w; cy[q] += (y - cy[q]) / w; cz[q] += (z - cz[q]) / w; mass[q] = w;
}

function build() {
  var i, lo = [Infinity, Infinity, Infinity], hi = [-Infinity, -Infinity, -Infinity];
  for (i = 0; i < n * 3; i++) { var a = i % 3; if (P[i] < lo[a]) { lo[a] = P[i]; } if (P[i] > hi[a]) { hi[a] = P[i]; } }
  var side = Math.max(hi[0] - lo[0], hi[1] - lo[1], hi[2] - lo[2], 1) + 1;
  used = 0;
  room(4096);
  cell(side);
  for (i = 0; i < n; i++) {
    var x = P[i * 3], y = P[i * 3 + 1], z = P[i * 3 + 2], q = 0, ox = lo[0], oy = lo[1], oz = lo[2], s = side, depth = 0;
    for (; ;) {
      if (!kid[q] && mass[q] === 0) { leaf[q] = i; put(q, x, y, z); break; }
      if (!kid[q] && depth > 22) { leaf[q] = -1; put(q, x, y, z); break; }
      var h = s / 2;
      if (!kid[q]) {
        room(used + 8);
        var first = used, c;
        for (c = 0; c < 8; c++) { cell(h); }
        kid[q] = first;
        var j = leaf[q];
        leaf[q] = -1;
        if (j >= 0) {
          c = first + (P[j * 3] >= ox + h ? 1 : 0) + (P[j * 3 + 1] >= oy + h ? 2 : 0) + (P[j * 3 + 2] >= oz + h ? 4 : 0);
          leaf[c] = j; put(c, P[j * 3], P[j * 3 + 1], P[j * 3 + 2]);
        }
      }
      put(q, x, y, z);
      var rx = x >= ox + h ? 1 : 0, ry = y >= oy + h ? 1 : 0, rz = z >= oz + h ? 1 : 0;
      q = kid[q] + rx + ry * 2 + rz * 4;
      ox += rx * h; oy += ry * h; oz += rz * h; s = h; depth++;
    }
  }
}

function repel(i, f) {
  var x = P[i * 3], y = P[i * 3 + 1], z = P[i * 3 + 2], ax = 0, ay = 0, az = 0, top = 0;
  stack[top++] = 0;
  while (top > 0) {
    var q = stack[--top];
    if (mass[q] === 0 || leaf[q] === i) { continue; }
    var dx = x - cx[q], dy = y - cy[q], dz = z - cz[q], d2 = dx * dx + dy * dy + dz * dz;
    if (kid[q] && size[q] * size[q] > d2 * 0.85) { for (var c = 0; c < 8; c++) { stack[top++] = kid[q] + c; } continue; }
    if (d2 > 160000) { continue; }
    if (d2 < 0.01) { dx = ((i * 7) % 5) - 2.1; dy = ((i * 3) % 5) - 1.9; dz = flat ? 0 : ((i * 11) % 5) - 2.2; d2 = 9; }
    var w = f * mass[q] / Math.max(d2, 9);
    ax += dx * w; ay += dy * w; az += dz * w;
  }
  V[i * 3] += ax; V[i * 3 + 1] += ay; V[i * 3 + 2] += az;
}

function tick() {
  var i, e, a = alpha;
  if (n === 0) { alpha = 0; return; }
  build();
  for (i = 0; i < n; i++) { repel(i, CHARGE * a); }
  for (e = 0; e < m; e++) {
    var s = S[e] * 3, t = T[e] * 3;
    var dx = P[t] + V[t] - P[s] - V[s], dy = P[t + 1] + V[t + 1] - P[s + 1] - V[s + 1], dz = P[t + 2] + V[t + 2] - P[s + 2] - V[s + 2];
    var d = Math.sqrt(dx * dx + dy * dy + dz * dz) || 0.01, f = (d - LINK) / d * a * K[e] * 0.8;
    dx *= f; dy *= f; dz *= f;
    V[t] -= dx * B[e]; V[t + 1] -= dy * B[e]; V[t + 2] -= dz * B[e];
    V[s] += dx * (1 - B[e]); V[s + 1] += dy * (1 - B[e]); V[s + 2] += dz * (1 - B[e]);
  }
  for (i = 0; i < n; i++) {
    var g = groups[grp[i]], p = i * 3;
    if (i === held) { P[p] = hx; P[p + 1] = hy; P[p + 2] = hz; V[p] = V[p + 1] = V[p + 2] = 0; continue; }
    // Dentro de su esfera el centro tira suave; afuera, mas fuerte.
    var gx = g.x - P[p], gy = g.y - P[p + 1], gz = g.z - P[p + 2], out = Math.sqrt(gx * gx + gy * gy + gz * gz) / g.r;
    var pull = a * (out > 1 ? 0.12 : 0.035);
    V[p] = lim((V[p] + gx * pull) * 0.62); V[p + 1] = lim((V[p + 1] + gy * pull) * 0.62);
    V[p + 2] = flat ? -P[p + 2] * 0.14 : lim((V[p + 2] + gz * pull) * 0.62);
    P[p] += V[p]; P[p + 1] += V[p + 1]; P[p + 2] += V[p + 2];
  }
  alpha = a * DECAY;
}

function lim(v) { return v < -30 ? -30 : (v > 30 ? 30 : v); }
