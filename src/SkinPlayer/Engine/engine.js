// SMP engine: draws one view of a Windows Media Player skin and runs its scripts.
// See ENGINE-NOTES.md for the WMP behaviour this copies.
(() => {
'use strict';
const host = m => window.chrome.webview.postMessage(m);
const lc = s => String(s).toLowerCase();
const logged = new Set();
const log = m => host({ t: 'log', m: String(m).slice(0, 600) });
const logOnce = m => { if (!logged.has(m) && logged.size < 400) { logged.add(m); log(m); } };
const root = document.getElementById('root');

// Names the browser adds to the global scope. Skins never meant these, so scripts don't see them.
const JS_NAMES = new Set('Object Function Array String Boolean Number Date Math RegExp Error EvalError RangeError ReferenceError SyntaxError TypeError URIError parseInt parseFloat isNaN isFinite NaN Infinity undefined escape unescape encodeURI encodeURIComponent decodeURI decodeURIComponent eval JSON'.split(' '));
const BROWSER_NAMES = new Set();
for (let o = window; o; o = Object.getPrototypeOf(o)) for (const k of Object.getOwnPropertyNames(o)) if (!JS_NAMES.has(k)) BROWSER_NAMES.add(k);

const S = { init: null, themeAttrs: {}, state: {}, stateAt: 0, queue: [], prefs: {}, ready: false, drawing: false, closing: false, event: null, lastInput: -1e9, drag: null, hover: null, press: null, focus: null, resize: null };
let view = null, scope = null, evaluate = null;
const ids = new Map(), all = [], bindings = [], watchers = [];

// ---------------------------------------------------------------- values
const toBool = v => typeof v === 'string' ? !/^\s*(false\b.*|0|no|)\s*$/is.test(v) : typeof v === 'function' ? false : !!v;
const toNum = (v, d = 0) => { if (typeof v === 'boolean') return v ? 1 : 0; const n = typeof v === 'string' ? parseFloat(v) : Number(v); return Number.isFinite(n) ? n : d; };
const colorCtx = document.createElement('canvas').getContext('2d', { willReadFrequently: true });
const colorCache = new Map();
function color(v) { // -> css colour, or null for none
  if (v == null) return null;
  v = lc(v).trim(); if (v === '' || v === 'none' || v === 'auto') return null;
  if (/^[0-9a-f]{6}$/.test(v)) v = '#' + v;
  if (!colorCache.has(v)) { colorCtx.fillStyle = '#010203'; colorCtx.fillStyle = v; colorCache.set(v, colorCtx.fillStyle === '#010203' && v !== '#010203' ? null : colorCtx.fillStyle); }
  return colorCache.get(v);
}
const rgb = v => { const c = color(v); if (!c || c[0] !== '#') return null; const n = parseInt(c.slice(1), 16); return [n >> 16, n >> 8 & 255, n & 255]; };
const timeText = s => { s = Math.max(0, Math.floor(s || 0)); const h = Math.floor(s / 3600), p = n => String(n).padStart(2, '0'); return (h ? h + ':' : '') + p(Math.floor(s / 60) % 60) + ':' + p(s % 60); };
/** COM let scripts call a property like a function: mediacenter.effectType() */
const tidy = code => assignCalls(code.replace(/\b(mediacenter\s*\.\s*\w+)\s*\(\s*\)/gi, '$1'));
/** JScript could also set a property that takes an index: eq.gainLevels(3) = 5. That becomes $put(eq, "gainLevels", [3], 5). */
function assignCalls(code) {
  if (!/\)\s*=(?!=)/.test(code)) return code;
  const skip = i => { // the end of a string or comment that starts here
    const c = code[i]; if (c === '"' || c === "'") { for (let j = i + 1; j < code.length; j++) { if (code[j] === '\\') j++; else if (code[j] === c || code[j] === '\n') return j + 1; } return code.length; }
    if (c === '/' && code[i + 1] === '/') { const e = code.indexOf('\n', i); return e < 0 ? code.length : e; } if (c === '/' && code[i + 1] === '*') { const e = code.indexOf('*/', i + 2); return e < 0 ? code.length : e + 2; } return i; };
  const past = (i, stop) => { for (let d = 0; i < code.length;) { const s = skip(i); if (s > i) { i = s; continue; } const c = code[i]; if (d === 0 && stop.includes(c)) return i; if ('([{'.includes(c)) d++; else if (')]}'.includes(c) && --d < 0) return i; i++; } return i; };
  let out = '', from = 0;
  for (let i = 0; i < code.length;) {
    const s = skip(i); if (s > i) { i = s; continue; }
    const m = /[\w$]/.test(code[i]) && !/[\w$.]/.test(code[i - 1] || '') && /^([\w$]+(?:\s*\.\s*[\w$]+)*)\s*\.\s*([\w$]+)\s*\(/.exec(code.slice(i, i + 200));
    if (!m) { i++; continue; }
    const open = i + m[0].length, close = past(open, ')'), eq = /^\)\s*=(?!=)/.exec(code.slice(close, close + 20)); if (!eq) { i = open; continue; }
    const start = close + eq[0].length, end = past(start, ';\n');
    out += code.slice(from, i) + `$put(${m[1]}, "${m[2]}", [${code.slice(open, close)}], (${code.slice(start, end).trim()}))`; from = i = end;
  }
  return out + code.slice(from);
}
window.$put = (o, name, args, v) => { const n = lc(name); if (n === 'gainlevels' || n === 'gainlevel') o['gainLevel' + toNum(args[0])] = v; else logOnce(`can't set ${name}(${args.join()})`); return v; };
/** A handler that names something but does nothing with it ("panel.;", which JScript refused too) counts as none, so the part can move the window. */
const idle = code => /^\s*[\w$]*\s*\.?\s*;*\s*$/.test(code);
const plain = v => v && typeof v === 'object' ? String(v) : v;

// ---------------------------------------------------------------- definition parser (skins are often not valid XML)
const ENT = { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'", nbsp: '\u00a0' };
const decode = s => s.replace(/&(#x?[0-9a-f]+|\w+);/gi, (m, e) => e[0] === '#' ? String.fromCodePoint(/^#x/i.test(e) ? parseInt(e.slice(2), 16) : parseInt(e.slice(1), 10)) : ENT[lc(e)] ?? m);
function parse(src) {
  const top = { tag: '#top', attrs: {}, kids: [] }, stack = [top]; let i = 0;
  while ((i = src.indexOf('<', i)) >= 0) {
    if (src.startsWith('<!--', i)) { const e = src.indexOf('-->', i + 4); if (e < 0) break; i = e + 3; continue; }
    if (src[i + 1] === '!' || src[i + 1] === '?') { const e = src.indexOf('>', i); if (e < 0) break; i = e + 1; continue; }
    let m = /^<\/\s*([\w:.-]+)[^>]*>?/.exec(src.slice(i, i + 200));
    if (m) { const t = lc(m[1]); for (let k = stack.length - 1; k > 0; k--) if (stack[k].tag === t) { stack.length = k; break; } i += m[0].length; continue; }
    const tagRe = /<([A-Za-z_][\w:.-]*)/y; tagRe.lastIndex = i; m = tagRe.exec(src); if (!m) { i++; continue; }
    const node = { tag: lc(m[1]), attrs: {}, kids: [] }; i = tagRe.lastIndex;
    for (;;) {
      const re = /[\s,;"']*(?:(\/?>)|([\w:.$-]+)\s*(?:=\s*(?:"([^"]*)"|'([^']*)'|([^\s>"']+)))?)/y; re.lastIndex = i;
      const a = re.exec(src);
      if (!a) { i++; if (i >= src.length || src[i] === '<') break; continue; }
      i = re.lastIndex;
      if (a[1]) { node.closed = a[1] === '/>'; break; }
      let name = lc(a[2]), val = decode(a[3] ?? a[4] ?? a[5] ?? '');
      if (/^jscript:/.test(name)) { name = name.slice(8); val = 'jscript:' + val; }
      node.attrs[name] = val;
    }
    stack[stack.length - 1].kids.push(node);
    if (!node.closed) stack.push(node);
  }
  return top;
}

// ---------------------------------------------------------------- images
const MAGENTA = '#ff00ff', MIN_FRAME = 30;
/** WMP only showed the visualiser and video inside the skin's outline, though they may fill holes in it. */
let shapeTimer = 0;
function reshape() { if (S.drawing && !shapeTimer && !S.resize) shapeTimer = setTimeout(() => { shapeTimer = 0; try { cutScreens(); } catch (e) { logOnce('outline: ' + e.message); } }, 60); }
/** The shape a panel's picture gives it; a tiled picture repeats its shape (Joel G's ENA: one tile, the size of the panel). */
function regionOf(p) { const r = cutout(p.backgroundimage, p.transparencycolor); if (!r || !p.backgroundtiled) return r; const W = r.c.width, H = r.c.height; return { a: (x, y) => x < 0 || y < 0 ? 0 : r.a(Math.floor(x) % W, Math.floor(y) % H) }; }
function cutScreens() {
  const shown = e => { for (; e; e = e.parent) if (!e.get('visible')) return false; return true; };
  const screens = all.filter(e => (e.kind === 'effects' || e.kind === 'video') && e.dom && shown(e) && e.size('width') > 0 && e.size('height') > 0); if (!screens.length) return;
  const W = view.size('width'), H = view.size('height'); if (W < 1 || H < 1) return;
  const c = document.createElement('canvas'); c.width = W; c.height = H; const g = c.getContext('2d', { willReadFrequently: true });
  const paint = (el, x, y) => {
    if (!el.dom || !el.get('visible') || screens.includes(el)) return; if (el.kind !== 'view') { x += el.get('left'); y += el.get('top'); }
    const w = el.size('width'), h = el.size('height'), box = el.kind === 'view' || el.kind === 'subview'; g.save();
    if (box && el.dom.style.overflow === 'hidden') { g.beginPath(); g.rect(x, y, w, h); g.clip(); }
    if (box || el.kind === 'list') { const b = color(el.p.backgroundcolor); if (b || el.kind === 'list') { g.fillStyle = b || '#000'; g.fillRect(x, y, w, h); } }
    if (el.cv && el.cv.width > 1) g.drawImage(el.cv, x, y); for (const k of el.kids) paint(k, x, y); g.restore();
  };
  paint(view, 0, 0);
  const d = g.getImageData(0, 0, W, H).data, out = new Uint8Array(W * H), todo = [], add = i => { if (!out[i] && d[i * 4 + 3] < 40) { out[i] = 1; todo.push(i); } };
  for (let x = 0; x < W; x++) { add(x); add((H - 1) * W + x); } for (let y = 0; y < H; y++) { add(y * W); add(y * W + W - 1); }
  while (todo.length) { const i = todo.pop(), x = i % W; if (x) add(i - 1); if (x < W - 1) add(i + 1); if (i >= W) add(i - W); if (i < W * (H - 1)) add(i + W); }
  for (const el of screens) {
    const w = el.size('width'), h = el.size('height'); let X = 0, Y = 0; for (let e = el; e && e.kind !== 'view'; e = e.parent) { X += e.get('left'); Y += e.get('top'); }
    // inside a shaped panel the panel's own outline counts too, unless the screen sits in a hole of the panel
    const pb = (el.get('zindex') >= 0 || el.overPicture) && el.parent.kind === 'subview' && el.parent.p.transparencycolor && !el.parent.p.backgroundtiled ? el.parent.background() : null, ex = el.get('left'), ey = el.get('top');
    let solid = 0, flat = 0, n = 0, first = null; if (pb) for (let y = 0; y < h; y += 4) for (let x = 0; x < w; x += 4) { n++; if (pb.a(ex + x, ey + y)) { solid++; const c = pb.px(ex + x, ey + y); first ??= c; if (String(c) === String(first)) flat++; } }
    const panel = pb && solid < n && (solid > n * 0.5 || (solid > n * 0.2 && flat > solid * 0.95)); // a one-colour shape is a stencil, not a frame
    // Every panel it sits in keeps it inside: within its box when that clips, and within its shape when its picture has a
    // transparencyColor (WMP cut a panel's region by that colour, and everything in the panel with it, whatever the order).
    const within = []; for (let a = el.parent, ox = ex, oy = ey; a && a.kind === 'subview'; ox += a.get('left'), oy += a.get('top'), a = a.parent) {
      const ap = a.p, reg = ap.transparencycolor && ap.backgroundimage ? regionOf(ap) : null;
      const box = a.dom.style.overflow === 'hidden' ? [a.size('width'), a.size('height')] : null;
      // a screen that sits in a hole of a panel's shape (Headspace's face, Vario) shows through the hole: only a screen
      // mostly on the panel is kept inside its shape (Bionic Dot)
      let on = 0, all4 = 0; if (reg) for (let y = 0; y < h; y += 4) for (let x = 0; x < w; x += 4) { all4++; if (reg.a(ox + x, oy + y)) on++; }
      const shape = reg && on >= all4 * 0.25 ? reg : null;
      if (shape || box) within.push({ reg: shape, box, ox, oy });
    }
    const inside = (x, y) => within.every(c => (!c.box || (c.ox + x >= 0 && c.oy + y >= 0 && c.ox + x < c.box[0] && c.oy + y < c.box[1])) && (!c.reg || c.reg.a(c.ox + x, c.oy + y)));
    const m = document.createElement('canvas'); m.width = w; m.height = h; const q = m.getContext('2d'), o = q.createImageData(w, h); let keep = 0;

    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) { const vx = X + x, vy = Y + y; if (vx >= 0 && vy >= 0 && vx < W && vy < H && !out[vy * W + vx] && (!panel || pb.a(ex + x, ey + y)) && inside(x, y)) { o.data[(y * w + x) * 4 + 3] = 255; keep++; } }
    if (S.init.test) (S.screens ??= new Map()).set(el, { X, Y, w, h, W, H, under: d, shown: o.data }); // SkinLab looks whether it covers the frame
    const part = keep / (w * h); if (S.init.test && part < 1) logOnce(`outline: ${el.tag} ${Math.round(part * 100)}% shown`);
    q.putImageData(o, 0, 0); const url = part > 0.995 ? '' : `url(${m.toDataURL()})`; if (el.outline !== url) { el.outline = url; if (url || !el.mask) { el.dom.style.maskImage = url; el.dom.style.maskRepeat = 'no-repeat'; el.dom.style.maskSize = '100% 100%'; } }
  }
}
const anims = new Map(), files = new Map(), bitmaps = new Map(), keyedCache = new Map(), loading = new Map(), waiting = new Map();
const base = n => lc(n).replace(/^.*[\\/]/, '').trim();
const isImage = n => /\.(bmp|gif|png|jpe?g)$/.test(n);
function loadImage(n) { // once per picture; whoever was drawn without it is drawn again
  if (!loading.has(n)) loading.set(n, fetchImage(n).then(() => { const w = waiting.get(n); waiting.delete(n); w?.forEach(e => e.kind === 'part' ? e.parent.redraw() : e.redraw()); }));
  return loading.get(n);
}
const pending = name => { const n = name && typeof name === 'string' ? base(name) : ''; return n && files.has(n) && !bitmaps.has(n) ? n : null; };
async function fetchImage(n) {
  try {
    const r = await fetch('/skin/' + encodeURIComponent(files.get(n))); if (!r.ok) throw new Error(r.status);
    const blob = await r.blob(), bmp = await createImageBitmap(blob, { colorSpaceConversion: 'none', premultiplyAlpha: 'none' });
    if (n.endsWith('.gif') && window.ImageDecoder) try {
      const dec = new ImageDecoder({ data: await blob.arrayBuffer(), type: 'image/gif', colorSpaceConversion: 'none' }); await dec.tracks.ready; await dec.completed;
      const t = dec.tracks.selectedTrack; if (t.frameCount > 1) anims.set(n, { dec, count: t.frameCount, plays: t.repetitionCount === Infinity ? Infinity : Math.max(1, t.repetitionCount), keep: t.frameCount * bmp.width * bmp.height < 2e7, frames: {} }); else dec.close();
    } catch { } // then it stays a still picture
    bitmaps.set(n, bmp);
  } catch (e) { bitmaps.set(n, null); logOnce(`image ${n}: ${e.message || e}`); }
}
/** WMP's built-in picture names for the current album art. */
let art = null;
async function loadArt() {
  const url = S.state.art; let b = null;
  if (url) try { const r = await fetch('/' + url); if (r.ok) b = await createImageBitmap(await r.blob()); } catch { }
  if (url !== S.state.art) return; art = b; for (const k of keyedCache.keys()) if (k.startsWith('wmpimage_')) keyedCache.delete(k);
  for (const e of all) if (/wmpimage_albumart/i.test(e.p.image || e.p.backgroundimage || '')) e.redraw();
}
function artImage(n) {
  if (!art) return null; let im = keyedCache.get(n); if (im) return im;
  const z = n.includes('small') ? 75 : 200, c = document.createElement('canvas'); c.width = c.height = z; c.getContext('2d').drawImage(art, 0, 0, z, z);
  im = keyed(n, c, z, z, []); im.art = true; keyedCache.set(n, im); return im;
}
/** A skin image with the given colours made see-through. a(x,y) is the alpha there, px(x,y) the [r,g,b,a]. */
function image(name, ...keys) {
  if (!name || typeof name !== 'string') return null;
  const n = base(name); if (!n) return null;
  if (n.startsWith('wmpimage_')) return artImage(n);
  if (!files.has(n)) { if (!/^res:/i.test(name)) logOnce('missing image ' + n); return null; }
  if (!bitmaps.has(n)) { loadImage(n); return null; } // a name built by a script
  const b = bitmaps.get(n); if (!b) return null;
  const id = n + '|' + keys.filter(k => k).map(lc).join('|');
  let im = keyedCache.get(id); if (!im) keyedCache.set(id, im = keyed(n, b, b.width, b.height, keys)); return im;
}
/** The part of a picture a clippingColor leaves. See-through parts of a PNG are not cut: the visualiser shows through them. */
function cutout(name, key, mask) { // in a separate mask picture, see-through parts do cut
  const im = image(name, key), slot = mask ? 'cutMask' : 'cut'; if (!im) return null; if (im[slot]) return im[slot];
  const raw = image(name), k = lc(key).trim() === 'auto' ? raw.px(0, 0) : rgb(key); if (!k) return null;
  const c = document.createElement('canvas'); c.width = raw.w; c.height = raw.h; const g = c.getContext('2d'), p = raw.data().data, o = g.createImageData(c.width, c.height), tol = raw.tol;
  for (let i = 0; i < p.length; i += 4) o.data[i + 3] = p[i + 3] === 0 ? (mask ? 0 : 255) : Math.abs(p[i] - k[0]) <= tol && Math.abs(p[i + 1] - k[1]) <= tol && Math.abs(p[i + 2] - k[2]) <= tol ? 0 : 255;
  g.putImageData(o, 0, 0); let any = false; for (let i = 3; i < o.data.length && !any; i += 4) any = o.data[i] > 0;
  return im[slot] = { name: im.name, any, c, w: c.width, h: c.height, a: (x, y) => x < 0 || y < 0 || x >= c.width || y >= c.height ? 0 : o.data[((y | 0) * c.width + (x | 0)) * 4 + 3] };
}
/** A window's picture cuts only where the picture is: what slides out beyond it is seen (Microsoft's Radio, whose drawer opens below its frame). */
function beyond(m, w, h) {
  if (w <= m.w && h <= m.h) return m; const k = w + 'x' + h; if (m.wider?.k === k) return m.wider;
  const c = document.createElement('canvas'); c.width = Math.max(w, m.w); c.height = Math.max(h, m.h); const g = c.getContext('2d'); g.fillRect(0, 0, c.width, c.height); g.clearRect(0, 0, m.w, m.h); g.drawImage(m.c, 0, 0);
  return m.wider = { name: m.name, any: m.any, c, w: c.width, h: c.height, k, a: (x, y) => x >= 0 && y >= 0 && x < c.width && y < c.height && (x >= m.w || y >= m.h) ? 255 : m.a(x, y) };
}
function keyed(n, b, w, h, keys) {
  const c = document.createElement('canvas'); c.width = w; c.height = h;
  const g = c.getContext('2d', { willReadFrequently: true }); g.drawImage(b, 0, 0);
  let d = null; const data = () => d ??= g.getImageData(0, 0, c.width, c.height);
  const tol = /\.jpe?g$/.test(n) ? 24 : 0;
  for (const k of keys) {
    if (!k) continue;
    const p = data().data; if (k === 'corner' && (p[3] < 255 || Math.max(p[0], p[1], p[2]) - Math.min(p[0], p[1], p[2]) < 130)) continue;
    const want = k === 'corner' || lc(k).trim() === 'auto' ? [p[0], p[1], p[2]] : rgb(k); if (!want) continue;
    const [R, G, B] = want;
    for (let i = 0; i < p.length; i += 4) if (Math.abs(p[i] - R) <= tol && Math.abs(p[i + 1] - G) <= tol && Math.abs(p[i + 2] - B) <= tol) p[i + 3] = 0;
    g.putImageData(d, 0, 0);
  }
  const at = (x, y) => x < 0 || y < 0 || x >= c.width || y >= c.height ? -1 : ((y | 0) * c.width + (x | 0)) * 4;
  return { name: n, keys, c, w: c.width, h: c.height, tol, data,
    a: (x, y) => { const i = at(x, y); return i < 0 ? 0 : data().data[i + 3]; },
    px: (x, y) => { const i = at(x, y), p = data().data; return i < 0 ? null : [p[i], p[i + 1], p[i + 2], p[i + 3]]; } };
}

// ---------------------------------------------------------------- player commands
/** Skins may only control Spotify right after the user clicked or typed, never on their own (e.g. while loading). */
const userActing = () => !!S.drag || performance.now() - S.lastInput < 1500;
function command(name, arg) { if (userActing()) host(arg === undefined ? { t: 'cmd', name } : { t: 'cmd', name, arg }); }
const pos = () => { const s = S.state; const p = s.stopped ? 0 : s.playing ? s.pos + (performance.now() - S.stateAt) / 1000 * (s.rate || 1) : s.pos; return s.dur > 0 ? Math.min(p, s.dur) : p || 0; };
const hasTrack = () => !!S.state.title;
const playState = () => !S.state.found || !hasTrack() ? 10 : S.state.playing ? 3 : S.state.stopped ? 1 : 2;
function available(name) {
  const ps = playState(); name = lc(name).replace(/^.*\./, '');
  switch (name) {
    case 'play': return hasTrack() && ps !== 3;
    case 'pause': return ps === 3;
    case 'stop': return ps === 3 || ps === 2;
    case 'next': case 'previous': case 'currentposition': case 'currentitem': return hasTrack();
    case 'volume': case 'mute': case 'balance': return true;
    default: return false;
  }
}

// ---------------------------------------------------------------- objects the scripts talk to (names are case-insensitive, like COM)
/** Stands in for anything WMP had that we don't: can be read, called and chained without breaking the script. */
const nothing = new Proxy(function () {}, {
  get: (t, k) => k === Symbol.toPrimitive ? h => h === 'number' ? 0 : '' : k === 'count' || k === 'length' ? 0 : k === 'toString' ? () => '' : typeof k === 'symbol' ? undefined : nothing,
  set: () => true, apply: () => nothing, construct: () => nothing });
function com(label, members) {
  const map = new Map(), extra = new Map();
  const desc = Object.getOwnPropertyDescriptors(members); for (const k of Object.keys(desc)) map.set(lc(k), desc[k]);
  const text = () => map.has('$text') ? map.get('$text').value() : '[' + label + ']';
  return new Proxy({}, {
    get(t, k) {
      if (k === Symbol.toPrimitive) return text;
      if (typeof k === 'symbol') return undefined;
      const l = lc(k), d = map.get(l);
      if (d) return d.get ? d.get() : d.value;
      if (extra.has(l)) return extra.get(l);
      if (l === 'tostring') return text; if (l === 'valueof') return undefined;
      logOnce(`unknown ${label}.${k}`); return nothing;
    },
    set(t, k, v) {
      const d = map.get(lc(k));
      if (d?.set) d.set(v); else if (!d) { logOnce(`unknown ${label}.${String(k)} (set)`); extra.set(lc(k), v); }
      return true;
    },
    has: (t, k) => typeof k === 'string' && map.has(lc(k)),
  });
}
const savePref = (k, v) => { k = String(k); v = String(v); if (S.prefs[k] !== v) { S.prefs[k] = v; host({ t: 'pref', k, v }); } };

/** A song's details by WMP's names. */
function infoOf(track, n) {
    n = lc(n); if (n[0] === '#') return n.slice(1);
    switch (n) {
      case 'title': case 'name': return track.title || '';
      case 'author': case 'artist': case 'wm/albumartist': case 'displayartist': return track.artist || '';
      case 'album': case 'wm/albumtitle': return track.album || '';
      case 'genre': case 'wm/genre': return track.genre || '';
      case 'duration': return String(track.dur || 0);
      case 'sourceurl': return track.uri || '';
      case 'mediatype': return 'audio'; case 'wm/tracknumber': return track.no ? String(track.no) : '';
      default: return '';
    }
}
function mediaObject(track) { // track: {title, artist, album, dur, uri, genre, no}
  const info = n => infoOf(track, n);
  const o = com('media', {
    get name() { return track.title || ''; }, set name(v) {}, get duration() { return track.dur || 0; }, get durationString() { return timeText(track.dur); },
    get sourceURL() { return track.uri || ''; }, imageSourceWidth: 0, imageSourceHeight: 0, attributeCount: 3, markerCount: 0,
    getItemInfo: info, getItemInfoByAtom: i => info(['title', 'author', 'album'][i] || ''), getAttributeName: i => ['Title', 'Author', 'Album'][i] || '',
    setItemInfo() {}, isIdentical: o => !!o && o.sourceURL === (track.uri || ''), isReadOnlyItem: () => true, getMarkerName: () => '', getMarkerTime: () => 0,
    $text: () => track.title || '' });
  songOf.set(o, track); return o;
}
const nowTrack = () => ({ ...S.state });
const libLists = new WeakMap(); // the playlist objects scripts hold, and the songs behind them
const songOf = new WeakMap(); // the same for songs
const findSong = (songs, m) => { const q = songOf.get(m); let i = songs.indexOf(q); if (i < 0) { const u = q?.uri || m?.sourceURL; i = songs.findIndex(s => u ? s.uri === u : !!q && s.title === q.title && s.artist === q.artist); } return i; };
/** A playlist as scripts see it. edit: what adding, moving and taking out do to the list behind it. */
const playlistObject = (name, list, edit = {}) => com('playlist', {
  get count() { return list().length; }, get name() { return name(); }, set name(v) { edit.rename?.(String(v).trim()); }, attributeCount: 1,
  item: i => mediaObject(list()[toNum(i)] || {}), getItemInfo: k => /title|name/i.test(k) ? name() : edit.info?.[lc(k)] ?? '', setItemInfo(k, v) { if (/^(title|name)$/i.test(k)) edit.rename?.(String(v).trim()); else if (edit.info) edit.info[lc(k)] = String(v); }, attributeName: i => toNum(i) === 0 ? 'Title' : '',
  appendItem(m) { edit.insert?.(1e9, m); }, insertItem(i, m) { edit.insert?.(toNum(i), m); }, removeItem(m) { edit.remove?.(m); }, moveItem(a, b) { edit.move?.(toNum(a), toNum(b)); }, clear() { edit.clear?.(); },
  isIdentical: o => !!o && toNum(o.count) === list().length && list().every((q, i) => o.item(i).isIdentical(mediaObject(q))), $text: () => name() });
const sourceName = () => S.context || S.state.album || '';
/**
 * What plays now and next. Songs a script adds join SMP's queue, and those can be moved and taken out again. Spotify has no
 * way to take out the rest, so for scripts such a song is gone (a loop that empties the list must come to an end) but it still plays.
 */
const currentPlaylist = playlistObject(sourceName, () => (hasTrack() ? [nowTrack(), ...S.queue] : []).filter(q => !S.gone?.has(keyOf(q))), {
  insert(i, m) {
    const q = songOf.get(m) || { uri: m?.sourceURL, title: m?.name, artist: '' }; if (!userActing() || !/^(spotify:(track|episode):|file:)/.test(q.uri || '')) return;
    const n = S.queue.filter(x => x.held).length; command('hold', { songs: [{ title: q.title || '', artist: q.artist || '', uri: q.uri }] }); const to = Math.max(0, i - 1 - (firstHeld() < 0 ? n : firstHeld())); if (to < n) command('moveHeld', { from: n, to });
  },
  remove(m) { const i = findSong(S.queue, m), q = S.queue[i] || songOf.get(m); if (i >= 0 && S.queue[i].held && userActing()) unqueue(i); else if (q) (S.gone ??= new Set()).add(keyOf(q)); },
  move(a, b) { if (userActing()) moveHeld(a - 1, b - 1); },
  clear() { if (userActing()) clearHeld(); for (const q of [S.state, ...S.queue]) (S.gone ??= new Set()).add(keyOf(q)); } });
/** Moves a song of SMP's own queue; false when Spotify decides where it is. */
function moveHeld(a, b) { if (a === b || !S.queue[a]?.held || !S.queue[b]?.held) return false; const base = firstHeld(), [q] = S.queue.splice(a, 1); S.queue.splice(b, 0, q); command('moveHeld', { from: a - base, to: b - base }); redrawLists(); return true; }
/** Plays a song of the playlist: index 0 is the one playing now, which starts over. */
function playSong(i) { if (i === 0) { controls.currentPosition = 0; command('play'); } else if (S.queue[i - 1]) command('playItem', { index: i - 1, uri: S.queue[i - 1].uri }); }
function playMedia(m) {
  const uri = m?.sourceURL; if (!uri || typeof uri !== 'string') return; const i = [S.state, ...S.queue].findIndex(q => q.uri === uri);
  if (i >= 0 && (i > 0 || !S.state.playing)) playSong(i);
  else if (i < 0 && uri.startsWith('file:')) command('playLibrary', { uris: [uri], at: 0 }); // a song of your own Library
}
/** A playlist of its own that scripts can fill and empty. Your files and Spotify's playlists are never changed by it. */
function makeList(name, songs = [], changed) {
  const l = { name, songs }, done = () => { changed?.(); for (const e of all) if (e.kind === 'list' && e.src === l) e.redraw(); };
  l.obj = playlistObject(() => l.name, () => l.songs, { info: {}, rename(v) { l.name = v; done(); },
    insert(i, m) { const q = songOf.get(m) || (m?.sourceURL ? { uri: m.sourceURL, title: m.name } : null); if (q) { l.songs.splice(Math.max(0, i), 0, q); done(); } },
    remove(m) { const i = findSong(l.songs, m); if (i >= 0) { l.songs.splice(i, 1); done(); } }, move(a, b) { if (l.songs[a] && b >= 0 && b < l.songs.length) { l.songs.splice(b, 0, ...l.songs.splice(a, 1)); done(); } }, clear() { l.songs.length = 0; done(); } });
  libLists.set(l.obj, l); return l;
}
/** Your own music (SMP's Library) as WMP's media library: skins with library views of their own list it. */
const libList = (name, songs) => makeList(name, [...songs]).obj;
const strings = values => com('stringCollection', { get count() { return values.length; }, item: i => values[toNum(i)] ?? '' });
function libByAttribute(attr, value) { const v = lc(String(value ?? '')); return libList(String(value ?? ''), (S.library || []).filter(s => lc(infoOf(s, attr)) === v)); }
const mediaCollection = com('mediaCollection', {
  get count() { return (S.library || []).length; },
  getAll: () => libList('All music', S.library || []), getByName: n => libByAttribute('title', n), getByAttribute: libByAttribute,
  getByAuthor: v => libByAttribute('author', v), getByAlbum: v => libByAttribute('album', v), getByGenre: v => libByAttribute('genre', v),
  getAttributeStringCollection: attr => strings([...new Set((S.library || []).map(s => infoOf(s, attr)).filter(x => x))].sort((a, b) => a.localeCompare(b))),
  getMediaAtom: n => ({ title: 0, author: 1, album: 2 })[lc(n)] ?? 99, add: u => { const q = (S.library || []).find(s => s.uri === String(u)); return q ? mediaObject(q) : nothing; }, remove() {}, setDeleted() {}, isDeleted: () => false,
  getByDriveSpecifier: () => nothing, newPlaylist: n => makeList(String(n ?? '').trim()).obj, item: i => mediaObject((S.library || [])[toNum(i)] || {}) });
/** Plays a list a script made or got from the library (by setting player.currentPlaylist to it). */
function playLibList(o) { const l = libLists.get(o); if (l?.songs.length && userActing()) playFrom(l, 0); }
/** Playlists made by the skin's scripts (WMP's playlistCollection). They are kept with the skin's settings. */
const userLists = []; let listsSaved = 0;
function saveLists() {
  clearTimeout(listsSaved); listsSaved = setTimeout(() => { let n = 0; const a = []; for (const l of userLists) { n += l.songs.length; if (n > 5000) { logOnce('too many songs in playlists made by the skin: not all are kept'); break; } a.push([l.name, l.songs.map(q => [q.uri, q.title, q.artist, q.album, Math.round(q.dur || 0)])]); } savePref('$lists', JSON.stringify(a)); }, 400);
}
function loadLists() {
  let a = []; try { a = JSON.parse(S.prefs.$lists || '[]'); } catch { } userLists.length = 0;
  for (const [name, songs] of a) userLists.push(makeList(name, songs.map(([uri, title, artist, album, dur]) => ({ uri, title, artist, album, dur })), saveLists));
}
const listArray = a => com('playlistArray', { get count() { return a.length; }, item: i => a[toNum(i)]?.obj || emptyPlaylist });
const playlistCollection = com('playlistCollection', {
  getAll: () => listArray([...userLists]), getByName: n => listArray(userLists.filter(l => lc(l.name) === lc(String(n)))),
  newPlaylist(n) { const l = makeList(String(n ?? '').trim(), [], saveLists); userLists.push(l); saveLists(); return l.obj; },
  importPlaylist(o) { const l = makeList(String(o?.name ?? ''), [...(libLists.get(o)?.songs || (o === currentPlaylist ? [nowTrack(), ...S.queue] : []))], saveLists); userLists.push(l); saveLists(); return l.obj; },
  remove(o) { const i = userLists.findIndex(l => l.obj === o); if (i >= 0) { userLists.splice(i, 1); saveLists(); } }, setDeleted(o) { playlistCollection.remove(o); }, isDeleted: o => libLists.has(o) && !userLists.some(l => l.obj === o) });
const emptyPlaylist = playlistObject(() => '', () => []);
const emptyList = label => com(label, { count: 0, item: () => emptyPlaylist, getByName: () => emptyList(label), getAll: () => emptyPlaylist,
  getByAttribute: () => emptyPlaylist, getByAuthor: () => emptyPlaylist, getByAlbum: () => emptyPlaylist, getByGenre: () => emptyPlaylist, getMediaAtom: n => ({ title: 0, author: 1, album: 2 })[lc(n)] ?? 99,
  getAttributeStringCollection: () => emptyList('strings'), newPlaylist: () => emptyPlaylist, add: () => emptyPlaylist, remove() {}, setDeleted() {}, isDeleted: () => false, getByDriveSpecifier: () => nothing });

// WMP keeps the volume number while muted, and many volume sliders un-mute when that number changes
const isMuted = () => !!S.state.muted;
const settings = com('settings', {
  get volume() { return S.state.volume ?? 50; },
  set volume(v) { v = Math.min(100, Math.max(0, Math.round(toNum(v)))); if (v !== (S.state.volume ?? 50) && userActing()) { S.state.volume = v; S.state.muted = false; command('volume', v); } },
  get mute() { return isMuted(); },
  set mute(v) { v = toBool(v); if (v !== isMuted() && userActing()) { S.state.muted = v; command('mute', v); } },
  get balance() { return toNum(S.prefs.$balance); }, set balance(v) { v = toNum(v, NaN); if (Number.isFinite(v) && userActing()) savePref('$balance', Math.max(-100, Math.min(100, Math.round(v)))); },
  get rate() { return toNum(S.prefs.$rate, 1) || 1; }, set rate(v) { v = toNum(v, NaN); if (Number.isFinite(v) && userActing()) savePref('$rate', Math.max(0.5, Math.min(2, Math.round(v * 100) / 100))); }, // your own files only, like the equaliser
  autoStart: true, playCount: 1, enableErrorDialogs: false, invokeURLs: true, baseURL: '', defaultFrame: '',
  isAvailable: n => /volume|mute|balance|rate/i.test(n),
  getMode: m => { m = lc(m); return m === 'shuffle' ? !!S.state.shuffle : m === 'loop' ? !!S.state.loop : false; },
  setMode: (m, v) => { m = lc(m); v = toBool(v); if ((m === 'shuffle' || m === 'loop') && userActing() && !!S.state[m] !== v) { S.state[m] = v; command(m, v); } } });
const controls = com('controls', {
  play() { command('play'); }, pause() { command('pause'); }, stop() { command('stop'); }, next() { command('next'); }, previous() { command('previous'); },
  fastForward() {}, fastReverse() {}, playItem: playMedia, step() {},
  get currentPosition() { return pos(); },
  set currentPosition(v) { v = toNum(v); if (userActing() && Math.abs(v - pos()) > 0.5) { S.state.pos = v; S.state.stopped = false; S.stateAt = performance.now(); S.seekAt = S.stateAt; command('seek', v); } },
  get currentPositionString() { return hasTrack() ? timeText(pos()) : ''; },
  get currentItem() { return mediaObject(nowTrack()); }, set currentItem(m) { playMedia(m); }, currentMarker: 0, isAvailable: available });
const network = com('network', { downloadProgress: 100, bufferingProgress: 100, bandWidth: 0, bitRate: 0, receptionQuality: 100, lostPackets: 0, receivedPackets: 0, recoveredPackets: 0, sourceProtocol: '', framesSkipped: 0, maxBandwidth: 0, bufferingCount: 0, encodedFrameRate: 0, frameRate: 0 });
const player = com('player', {
  controls, settings, network,
  get currentMedia() { return mediaObject(nowTrack()); }, set currentMedia(m) { playMedia(m); }, get currentPlaylist() { return currentPlaylist; }, set currentPlaylist(v) { playLibList(v); },
  get playState() { return playState(); }, get openState() { return hasTrack() ? 13 : 0; },
  get status() { const ps = playState(), a = { 1: 'Stopped', 2: 'Paused' }[ps]; return ps === 3 ? `Playing '${S.state.title}'` : a || 'Ready'; },
  get URL() { return S.state.uri || ''; }, set URL(v) { if (v) playMedia({ sourceURL: String(v) }); }, versionInfo: '11.0.5721.5145', isOnline: true, enabled: true, fullScreen: false, stretchToFit: false, uiMode: 'custom', enableContextMenu: true,
  playlistCollection, mediaCollection, cdromCollection: emptyList('cdromCollection'),
  dvd: com('dvd', { isAvailable: () => false, domain: '' }), closedCaption: com('closedCaption', { SAMIFileName: '', SAMIStyle: '', SAMILang: '', captioningId: '' }), error: com('error', { errorCount: 0, clearErrorQueue() {}, item: () => nothing }),
  launchURL(u) { if (userActing()) host({ t: 'url', url: String(u) }); },
  close() {}, openPlayer() {}, newPlaylist: n => makeList(String(n ?? '').trim()).obj, newMedia: () => mediaObject({}) });
const mediacenter = new Proxy({}, { // just remembers whatever the skin stores
  get(t, k) { if (typeof k === 'symbol') return undefined; k = lc(k); if (S.viz.current && k === 'effecttype') return S.viz.current.group; if (S.viz.current && k === 'effectpreset') return Math.max(0, vizIndex()); const v = S.prefs['$mc.' + k]; if (v !== undefined) return v === 'true' ? true : v === 'false' ? false : /^-?\d+$/.test(v) ? +v : v; return { videozoom: 100, effecttype: 'bars', effectpreset: 0 }[k] ?? false; },
  set(t, k, v) { savePref('$mc.' + lc(k), typeof v === 'function' ? '' : plain(v)); return true; }, has: () => true });
const theme = com('theme', {
  loadPreference: k => S.prefs[String(k)] ?? '--', savePreference: savePref,
  openView(id) { host({ t: 'openView', id: String(id) }); return nothing; }, openViewRelative(id) { host({ t: 'openView', id: String(id) }); return nothing; }, closeView(id) { host({ t: 'closeView', id: String(id) }); },
  get currentViewID() { return view.id; }, set currentViewID(v) { host({ t: 'currentView', id: String(v) }); },
  playSound(f) { const n = base(f); if (files.has(n) && !S.init.test) { const a = new Audio('/skin/' + encodeURIComponent(files.get(n))); a.volume = 0.5; a.play().catch(() => {}); } },
  openDialog() { if (userActing()) host({ t: 'openLibrary' }); return ''; } /* "Open file": the Library takes its place */, loadString: s => String(s), showHelp() {}, showErrorDialog() {}, logString: m => log('skin says: ' + m),
  get title() { return S.themeAttrs.title || S.init.skin; }, get author() { return S.themeAttrs.author || ''; }, get copyright() { return S.themeAttrs.copyright || ''; }, get id() { return S.themeAttrs.id || ''; } });

const CONST = {};
'Undefined PlaylistChanging PlaylistLocating PlaylistConnecting PlaylistLoading PlaylistOpening PlaylistOpenNoMedia PlaylistChanged MediaChanging MediaLocating MediaConnecting MediaLoading MediaOpening MediaOpen BeginCodecAcquisition EndCodecAcquisition BeginLicenseAcquisition EndLicenseAcquisition BeginIndividualization EndIndividualization MediaWaiting OpeningUnknownURL'.split(' ').forEach((n, i) => { CONST['os' + n] = i; });
'Undefined Stopped Paused Playing ScanForward ScanReverse Buffering Waiting MediaEnded Transitioning Ready Reconnecting'.split(' ').forEach((n, i) => { CONST['ps' + n] = i; });

// ---------------------------------------------------------------- element tables
const NUM = new Set('left top width height zindex alphablend min max bordersize fontsize scrollingdelay scrollingamount minwidth minheight maxwidth maxheight timerinterval foregroundprogress textlimit currentposition currentpreset splinetension'.split(' '));
const GEO = new Set(['left', 'top', 'width', 'height', 'zindex']);
const BOOL = new Set('visible enabled sticky down passthrough backgroundtiled tiled scrolling wordwrap titlebar resizable showbackground useforegroundprogress tabstop slide enhancedaudio crossfade enablesplinetension bypass columnsvisible dropdownvisible playlistitemsvisible resizebackgroundimage fullscreen'.split(' '));
const DEFAULTS = { left: 0, top: 0, zindex: 0, visible: true, enabled: true, alphablend: 255, down: false, sticky: false, passthrough: false, tooltip: '', uptooltip: '', downtooltip: '', value: '', tabstop: false, cursor: '', image: '', hoverimage: '', downimage: '', disabledimage: '', backgroundimage: '', backgroundcolor: 'none', foregroundcolor: 'black', horizontalalignment: 'left', verticalalignment: 'top', scrolling: false, title: '', min: 0, max: 100, minwidth: 0, minheight: 0, timerinterval: 0, resizable: false, titlebar: true };
const NUMERIC_VALUE = new Set(['slider', 'customslider', 'seekslider', 'volumeslider', 'balanceslider', 'progressbar']);
const ACTIONS = { play: 'play', pause: 'pause', stop: 'stop', next: 'next', prev: 'previous' };
const actionOf = tag => ACTIONS[tag.replace(/(button|element)$/, '')] || null;
const DATA_TAGS = { player: () => player, controls: () => controls, settings: () => settings, network: () => network, currentmedia: () => player.currentMedia, currentplaylist: () => currentPlaylist, mediacenter: () => mediacenter };
const PRESET = { // attributes these tags come with
  volumeslider: { min: '0', max: '100', value: 'wmpprop:player.settings.volume', value_onchange: 'player.settings.volume=value;', tooltip: 'Volume' },
  balanceslider: { min: '-100', max: '100', value: 'wmpprop:player.settings.balance', value_onchange: 'player.settings.balance=value;', tooltip: 'Balance' },
  seekslider: { min: '0', max: 'wmpprop:player.currentMedia.duration', value: 'wmpprop:player.controls.currentPosition', ondragend: 'player.controls.currentPosition=value;', tooltip: 'Seek' },
  currentpositiontext: { value: 'wmpprop:player.controls.currentPositionString' }, statustext: { value: 'wmpprop:player.status' }, tracknametext: { value: 'wmpprop:player.currentMedia.name' },
  minimizebutton: { onclick: 'view.minimize();', uptooltip: 'Minimize' }, closebutton: { onclick: 'view.close();', uptooltip: 'Close' }, returnbutton: { onclick: 'view.returnToMediaCenter();', uptooltip: 'Return to main window' },
  mutebutton: { sticky: 'true', down: 'wmpprop:player.settings.mute', onclick: 'player.settings.mute=down;', uptooltip: 'Mute' },
  shufflebutton: { sticky: 'true', down: "wmpprop:player.settings.getMode('shuffle')", onclick: "player.settings.setMode('shuffle',down);", uptooltip: 'Shuffle' },
  repeatbutton: { sticky: 'true', down: "wmpprop:player.settings.getMode('loop')", onclick: "player.settings.setMode('loop',down);", uptooltip: 'Repeat' },
  dropdownplaylist: { playlistitemsvisible: 'false' }, itemsplaylist: { dropdownvisible: 'false' },
  playbutton: { uptooltip: 'Play' }, pausebutton: { uptooltip: 'Pause' }, stopbutton: { uptooltip: 'Stop' }, nextbutton: { uptooltip: 'Next' }, prevbutton: { uptooltip: 'Previous' },
  playelement: { uptooltip: 'Play' }, pauseelement: { uptooltip: 'Pause' }, stopelement: { uptooltip: 'Stop' }, nextelement: { uptooltip: 'Next' }, prevelement: { uptooltip: 'Previous' } };
const kindOf = tag => tag === 'view' || tag === 'subview' ? tag : tag === 'buttongroup' ? 'group' : /element$/.test(tag) ? 'part' : /button$/.test(tag) ? 'button' : tag === 'customslider' ? 'custom'
  : /slider$/.test(tag) || tag === 'progressbar' ? 'slider' : /text$/.test(tag) ? 'text' : tag === 'effects' || tag === 'wmpeffects' ? 'effects' : tag === 'video' || tag === 'wmpvideo' ? 'video'
  : tag === 'playlist' || tag === 'itemsplaylist' || tag === 'dropdownplaylist' || tag === 'listbox' ? 'list' : tag === 'editbox' ? 'edit' : tag === 'equalizersettings' ? 'eq' : tag === 'popup' || tag === 'automenu' ? 'menu' : 'data';
const HAS_CANVAS = new Set(['view', 'subview', 'button', 'group', 'custom', 'slider', 'effects']);

// ---------------------------------------------------------------- methods scripts can call on elements
function animate(el, key, ms, step, done) {
  el.anims ??= {}; ms = toNum(ms); const t0 = performance.now(), run = el.anims[key] = {};
  const frame = () => { if (el.anims[key] !== run) return; const f = ms <= 0 ? 1 : Math.min(1, (performance.now() - t0) / ms); if (f >= 1) delete el.anims[key]; step(f); if (f >= 1) done(); else onFrame(frame); };
  onFrame(frame);
}
function fitArt(g, i, w, h) { const k = Math.min(w / i.w, h / i.h); g.fillStyle = '#000'; g.fillRect(0, 0, w, h); g.drawImage(i.c, (w - i.w * k) / 2, (h - i.h * k) / 2, i.w * k, i.h * k); }
/** The next screen refresh, or soon anyway if the window isn't being shown. */
function onFrame(f) { let t = 0; const r = requestAnimationFrame(() => { clearTimeout(t); f(); }); t = setTimeout(() => { cancelAnimationFrame(r); f(); }, 60); }
const methodsOf = (m, proto = null) => { const o = Object.create(proto); for (const k of Object.keys(m)) o[lc(k)] = m[k]; return o; };
const BASE_METHODS = methodsOf({
  moveTo(x, y, ms) { const x0 = this.get('left'), y0 = this.get('top'); x = toNum(x); y = toNum(y); animate(this, 'move', ms, f => { this.set('left', x0 + (x - x0) * f); this.set('top', y0 + (y - y0) * f); }, () => this.fire('onendmove')); },
  moveSizeTo(x, y, w, h, ms) { const a = ['left', 'top', 'width', 'height'], o = a.map(k => this.get(k)), n = [x, y, w, h].map(v => toNum(v)); animate(this, 'move', ms, f => a.forEach((k, i) => this.set(k, o[i] + (n[i] - o[i]) * f)), () => this.fire('onendmove')); },
  slideTo(v, ms) { const a = toNum(this.get('value')); v = toNum(v); animate(this, 'slide', ms, f => this.set('value', a + (v - a) * f), () => {}); },
  alphaBlendTo(v, ms) { const a = this.get('alphablend'); v = toNum(v); animate(this, 'alpha', ms, f => this.set('alphablend', a + (v - a) * f), () => this.fire('onendalphablend')); },
  setFocus() { S.focus = this; this.input?.focus(); } });
const noops = names => Object.fromEntries(names.split(' ').map(n => [n, () => 0]));
const METHODS = {
  view: methodsOf({ close() { closeView(); }, minimize() { host({ t: 'min' }); }, maximize() {}, restore() {}, returnToMediaCenter() { host({ t: 'return' }); }, size(dir) { startResize(String(dir || 'bottomright')); }, savePreference: savePref }, BASE_METHODS),
  effects: methodsOf({ next() { effectStep(this, 1); }, previous() { effectStep(this, -1); }, nextPreset() { effectStep(this, 1); }, previousPreset() { effectStep(this, -1); }, nextEffect() { effectStep(this, 1, true); }, previousEffect() { effectStep(this, -1, true); },
    settings() {}, effectTitle: i => EFFECTS[i] || '', effectType: i => lc(EFFECTS[i] || ''), presetTitle: (t, i) => S.viz.cycle[toNum(i ?? t)]?.name || '' }, BASE_METHODS),
  videosettings: methodsOf({ reset() { for (const k of ['brightness', 'contrast', 'hue', 'saturation']) this.set(k, 0); } }, BASE_METHODS),
  slider: methodsOf({ reset() { this.set('value', Math.max(this.get('min'), Math.min(this.get('max'), 0))); } }, BASE_METHODS), // not WMP's, but two skins' "Reset" calls it on the balance
  menu: methodsOf({ appendItem(t) { (this.items ??= []).push(String(t)); }, insertItem(i, t) { (this.items ??= []).splice(toNum(i), 0, String(t)); }, deleteItem(i) { this.items?.splice(toNum(i), 1); }, deleteAll() { this.items = []; }, getItem(i) { return this.items?.[toNum(i)] ?? ''; },
    show() { if (!userActing()) return; if (this.tag === 'automenu') host({ t: 'openLibrary' }); else openMenu(this); }, dismiss() { closeDrop(); } }, BASE_METHODS), // <automenu> was WMP's Quick Access menu of playlists: the Local tab takes its place
  eq: methodsOf({ reset() { this.set('currentpreset', 0); }, nextPreset() { this.set('currentpreset', (this.get('currentpreset') + 1) % EQ.length); }, previousPreset() { this.set('currentpreset', (this.get('currentpreset') + EQ.length - 1) % EQ.length); },
    presetTitle: i => EQ[toNum(i)]?.[0] || '', nextSpeaker() { this.set('speaker', (this.get('speaker') + 1) % 3); }, gainLevels(i) { return this.get('gainlevel' + toNum(i)); } }, BASE_METHODS),
  list: methodsOf({ ...noops('addSelected removeSelected copy abortCopy next previous getEditItem deletePlaylist showItem popUp dismiss'), // (copying is for CDs)
    setColumnResizeMode(i, m) { (this.modes ??= {})[toNum(i)] = lc(String(m)); if (this.widths) delete this.widths[toNum(i)]; this.redraw(); }, setColumnWidth(i, w) { (this.widths ??= {})[toNum(i)] = Math.max(0, toNum(w)); this.redraw(); }, sortColumn(i) { sortBy(this, toNum(i)); },
    itemMedia(i) { return mediaObject(shownSongs(this)[toNum(i)] || {}); }, itemPlaylist() { return this.get('playlist'); },
    getNextSelectedItem(i) { const s = shownSongs(this); for (let n = toNum(i) + 1; n < s.length; n++) if (this.sel?.has(keyOf(s[n]))) return n; return -1; }, getNextSelectedItem2(i) { return this.methods.getnextselecteditem.call(this, i); },
    setSelectedState(i, on = true) { const s = shownSongs(this); this.sel ??= new Set(); for (const q of toNum(i) < 0 ? s : s.slice(toNum(i), toNum(i) + 1)) toBool(on) ? this.sel.add(keyOf(q)) : this.sel.delete(keyOf(q)); this.redraw(); }, setSelectedState2(i, on) { this.methods.setselectedstate.call(this, i, on); },
    getNextCheckedItem(i) { const s = shownSongs(this); for (let n = toNum(i) + 1; n < s.length; n++) if (this.ticks?.has(keyOf(s[n]))) return n; return -1; }, getNextCheckedItem2(i) { return this.methods.getnextcheckeditem.call(this, i); },
    setCheckedState(i, on = true) { const s = shownSongs(this); this.ticks ??= new Set(); for (const q of toNum(i) < 0 ? s : s.slice(toNum(i), toNum(i) + 1)) toBool(on) ? this.ticks.add(keyOf(q)) : this.ticks.delete(keyOf(q)); return true; }, setCheckedState2(i, on) { return this.methods.setcheckedstate.call(this, i, on); },
    deleteSelected() { const o = this.get('playlist'); for (const q of shownSongs(this).filter(q => this.sel?.has(keyOf(q)))) o.removeItem(mediaObject(q)); this.sel = null; this.redraw(); }, deleteSelectedFromLibrary() { this.methods.deleteselected.call(this); }, // your files are never deleted
    moveSelectedUp() { moveSelected(this, -1); }, moveSelectedDown() { moveSelected(this, 1); }, addSelectedToPlaylist(o) { for (const q of shownSongs(this).filter(q => this.sel?.has(keyOf(q)))) o?.appendItem?.(mediaObject(q)); },
    appendItem(t) { (this.items ??= []).push(String(t)); this.redraw(); }, insertItem(i, t) { (this.items ??= []).splice(toNum(i), 0, String(t)); this.redraw(); }, deleteItem(i) { this.items?.splice(toNum(i), 1); this.redraw(); }, deleteAll() { this.items = []; this.redraw(); },
    getItem(i) { return this.items?.[toNum(i)] ?? ''; }, replaceItem(i, t) { if (this.items) this.items[toNum(i)] = String(t); this.redraw(); }, findItem(i, t) { return (this.items || []).findIndex(x => lc(x).startsWith(lc(t))); } }, BASE_METHODS) };

// ---------------------------------------------------------------- skins that need a little help of their own
const TWEAKS = {
  quicksilver: { played(el) { if (lc(el.id) === 'shutterbut') el.parent.set('visible', false); } }, // the opened shutter ends on a solid frame in front of the display


  ice: { layout() { if (lc(view.id) === 'plview') for (const e of all) if (/^pl-xp/i.test(e.p.backgroundimage || '')) e.p.left -= 24; } } // the foot stuck out past the frame
};
const tweak = (what, el) => TWEAKS[lc(S.init.skin || '')]?.[what]?.(el);

// ---------------------------------------------------------------- elements
class El {
  constructor(node, parent) {
    const tag = this.tag = node.tag; let kind = kindOf(tag);
    if (parent && tag in DATA_TAGS) kind = 'data';
    this.kind = kind; this.methods = METHODS[tag === 'videosettings' ? tag : kind] || BASE_METHODS;
    this.parent = parent; this.kids = []; this.p = {}; this.ev = {}; this.late = []; this.state = 'up'; this.id = node.attrs.id || '';
    this.action = kind === 'part' || kind === 'button' ? actionOf(tag) : null;
    for (const [k, v] of Object.entries({ ...PRESET[tag], ...node.attrs })) {
      if (tag in DATA_TAGS ? k !== 'id' : /^on/.test(k) || /_onchange$/.test(k)) { const code = v.replace(/^\s*(jscript|javascript|wmpprop):/i, ''); if (!idle(code)) this.ev[k] = code; continue; }
      const m = /^\s*(jscript|javascript|wmpprop|wmpenabled|wmpdisabled):([\s\S]*)$/i.exec(v);
      if (m) this.late.push([k, lc(m[1]), m[2]]); else if (!(GEO.has(k) && !v.trim())) this.p[k] = this.coerce(k, v); // height="" is as good as none (Beck, Spider-man)
    }
    if (kind !== 'data' && kind !== 'eq' && kind !== 'part' && kind !== 'menu') this.makeDom();
    this.px = new Proxy(this, {
      get: (t, k) => k === Symbol.toPrimitive ? () => '[' + t.tag + ']' : typeof k === 'symbol' ? undefined : t.get(lc(k), k),
      set: (t, k, v) => { t.set(lc(k), v); return true; }, has: (t, k) => typeof k === 'string' && t.knows(lc(k)) });
    if (this.p.clippingimage && !this.p.clippingcolor) this.p.clippingcolor = 'auto';
    // a panel numbered below the panel it is in goes behind that one's picture and shows through its holes (shutters rely on it)
    if (kind === 'subview' && parent?.kind === 'subview' && parent.p.backgroundimage && node.attrs.zindex !== undefined && this.p.zindex >= 0 && this.p.zindex < parent.z0) { if (S.init.test) logOnce(`under: ${parent.id}(${parent.z0}) > ${tag}#${this.id}(${this.p.zindex})`); this.under = true; } this.z0 = toNum(node.attrs.zindex);
    // texts with nothing but a value hold translations for the scripts; they are not meant to be seen
    if (kind === 'text' && this.id && Object.keys(node.attrs).every(k => k === 'id' || k === 'value' || k === 'tooltip')) this.p.visible = false;
    this.eqBand = +/gainlevels?\D?(\d+)/i.exec((node.attrs.value_onchange || '') + (node.attrs.value || ''))?.[1] || 0; this.eqSlider = /gainlevel/i.test((node.attrs.value || '') + (node.attrs.value_onchange || ''));
    if (this.id) { if (!ids.has(this.id)) ids.set(this.id, this); // two parts with the same name: scripts get the first (The Sentinel's drawer pieces and its sliders are both "eq1")
      if (!ids.has(lc(this.id))) ids.set(lc(this.id), this); }
    all.push(this);
    for (const n of node.kids) { const c = new El(n, this); this.kids.push(c); if (c.dom) (this.dom || parent?.dom || root).appendChild(c.dom); }
    if (kind === 'eq') for (let i = 1; i <= 10; i++) this.p['gainlevel' + i] = toNum(S.prefs['$eq' + i]);
  }
  coerce(k, v) {
    // not a number (empty, or "--" for a setting not saved yet): WMP leaves the transparency as it was, so nothing disappears
    if (k === 'alphablend' && !Number.isFinite(typeof v === 'string' ? parseFloat(v) : Number(v ?? NaN))) return this.p[k] ?? 255;
    if (k === 'value' ? NUMERIC_VALUE.has(this.tag) : NUM.has(k)) { const n = toNum(v); return GEO.has(k) ? Math.round(n) : n; }
    if (BOOL.has(k)) return toBool(v);
    if (k === 'value' || k === 'tooltip' || k === 'uptooltip') return v == null || typeof v === 'function' ? '' : String(v);
    return typeof v === 'function' ? '' : v;
  }
  knows(k) {
    return k in this.p || k in DEFAULTS || k in this.methods || k === 'width' || k === 'height' || k === 'id' || k === 'textwidth'
      || (this.kind === 'eq' && (/^(gainlevel\d+|currentpreset|currentpresettitle|currentspeakername|currentspeaker)$/.test(k) || k in EQ_PREF)) || (this.kind === 'effects' && /^current(effect|preset)/.test(k));
  }

  // ---- reading
  get(k, original) {
    const m = this.methods[k]; if (m) return m.bind(this);
    switch (k) {
      case 'width': case 'height': return this.size(k);
      case 'id': return this.id; case 'elementtype': return this.tag;
      case 'playlist': if (this.kind === 'list') return this.src ? this.src.obj ??= playlistObject(() => this.src?.name || '', () => this.src?.songs || []) : currentPlaylist; break;
      case 'columncount': if (this.kind === 'list') return columnsOf(this)?.length || 2; break; case 'copying': if (this.kind === 'list') return false; break;
      case 'textwidth': return this.kind === 'text' ? measure(this) : 0;
      case 'enabled': if (this.action && !available(this.action)) return false; break;
    }
    if (this.kind === 'effects') { const v = effectGet(this, k); if (v !== undefined) return v; }
    if (this.kind === 'eq') { const v = eqGet(this, k); if (v !== undefined) return v; }
    if (k in this.p) return this.p[k];
    if (k === 'value' && NUMERIC_VALUE.has(this.tag)) return 0;
    if (k in DEFAULTS) return DEFAULTS[k];
    if (this.tag === 'videosettings') return 0;
    if (k === 'itemcount') return this.tag === 'listbox' ? this.items?.length || 0 : shownSongs(this).length;
    if (k === 'tostring') return () => '[' + this.tag + ']';
    logOnce(`unknown ${this.tag}.${original || k}`);
    return this.kind === 'list' || this.kind === 'video' ? nothing : undefined;
  }
  size(k) {
    const v = this.p[k]; if (v !== undefined) return v < 0 ? 0 : v;
    const i = k === 'width' ? 'w' : 'h';
    switch (this.kind) {
      case 'view': return this.background()?.[i] ?? this.extent(k);
      case 'subview': return this.background()?.[i] ?? (!this.parent ? 0 : color(this.p.backgroundcolor) && (this.p.width === undefined) !== (this.p.height === undefined) ? Math.min(this.extent(k), this.parent.size(k)) : this.parent.size(k)); // a coloured box missing one side fits what is in it
      case 'button': return this.img('image')?.[i] || 0;
      case 'group': return (this.img('mappingimage') || this.img('image'))?.[i] || 0;
      case 'custom': return this.frames()?.[i] || 0;
      case 'slider': return Math.max(...['backgroundimage', 'foregroundimage', 'thumbimage'].map(n => this.img(n)?.[i] || 0));
      case 'text': return k === 'width' ? measure(this) + 2 : Math.ceil(fontPx(this) * 1.25);
      case 'list': return 100;
      default: return 0;
    }
  }
  extent(k) { // a view with no size and no picture is as big as what it shows
    let m = 0; const o = k === 'width' ? 'left' : 'top';
    for (const c of this.kids) if (c.dom && c.get('visible') && (c.kind === 'subview' ? c.background() || c.p[k] !== undefined : c.kind !== 'text' && c.kind !== 'video')) m = Math.max(m, c.get(o) + c.size(k));
    return m;
  }
  // Magenta was the usual "nothing here" colour, and some skins forget to declare theirs
  background() { return this.live(this.kept('backgroundimage', image(this.p.backgroundimage, this.p.transparencycolor, this.p.clippingimage ? null : this.p.clippingcolor, MAGENTA))); }
  /** While a new picture is still loading, go on showing the one before it. */
  kept(k, im) {
    if (im) { (this.lastIm ??= {})[k] = im; return im; }
    const n = pending((this.p[k] ?? this.parent?.p[k])); if (!n) return null;
    if (!waiting.has(n)) waiting.set(n, new Set()); waiting.get(n).add(this); return this.lastIm?.[k] || null;
  }
  img(k) {
    const g = this.kind === 'part' ? this.parent.p : this.p; if (k === 'mappingimage') return image(g[k]);
    return this.kept(k, image(g[k], g.transparencycolor, g.clippingimage ? null : g.clippingcolor, MAGENTA, !g.transparencycolor && !g.clippingcolor && this.kind === 'button' ? 'corner' : null));
  }
  /** The current frame of an animated GIF. It starts when the picture is first drawn, set again, or shown again. */
  live(im) {
    if (!im || !anims.has(im.name) || !this.dom) return im;
    if (this.an?.name !== im.name) { const a = this.an = { name: im.name, im }; if (S.ready) this.play(a, im.keys); else this.an = null; }
    return this.an?.im || im;
  }
  async play(a, keys) {
    const A = anims.get(a.name), { dec, count, plays } = A, wait = ms => new Promise(r => setTimeout(r, ms)), frames = A.frames[keys.join()] ??= [];
    let due = performance.now();
    try {
      for (let n = 0; n < plays; n++) for (let i = 0; i < count; i++) {
        let f = frames[i];
        if (!f) { const { image: v } = await dec.decode({ frameIndex: i }); f = { im: keyed(a.name, v, v.displayWidth, v.displayHeight, keys), ms: Math.max(MIN_FRAME, (v.duration || 0) / 1000) }; v.close(); if (A.keep) frames[i] = f; }
        if (this.an !== a) return;
        due += f.ms; const left = due - performance.now(); if (left <= 0 && !(n === plays - 1 && i === count - 1)) continue; // running late: skip ahead, so it ends on time
        a.im = f.im; this.tryDraw(); await wait(Math.max(0, left));
        while (this.an === a && !this.get('visible')) { await wait(100); due = performance.now(); }
      }
      if (this.an === a) tweak('played', this);
    } catch (e) { logOnce(`animation ${a.name}: ${e.message}`); }
  }
  replay(k, same) {
    // clocks set the same animated digit many times a second; that must not start it over each time
    const now = performance.now(), last = this.setAt?.[k] || 0; (this.setAt ??= {})[k] = now; if (same && k !== 'visible' && now - last < 1500) return;
    if (this.an && (k === 'visible' ? this.p.visible : k === 'image' || k === 'backgroundimage')) { this.an = null; this.redraw(); }
  }
  uncut(x, y) { const p = this.p; return !p.clippingimage || !p.clippingcolor || !!(cutout(p.clippingimage, p.clippingcolor, true)?.a(x, y) ?? 1); }

  /** Where this comes among its neighbours: its own negative numbers first, then parts behind the panel's picture, then the rest. */
  order() { const z = toNum(this.get('zindex')); return this.under && z >= 0 ? z - 9999 : z < 0 ? (this.overPicture ? (this.buttonsOn() ? 0 : 1) : z * 10000) : z; }
  /** A visualiser numbered below zero that was lifted over the picture: are there buttons of the skin on it? (Pharaoh) */
  buttonsOn() { const l = this.get('left'), t = this.get('top'), r = l + this.size('width'), b = t + this.size('height'); return !!this.parent?.kids.some(k => k !== this && (k.kind === 'button' || k.kind === 'group' || k.kind === 'slider' || k.kind === 'custom') && toNum(k.get('zindex')) >= 0 && k.get('left') < r && k.get('top') < b && k.get('left') + k.size('width') > l && k.get('top') + k.size('height') > t); }

  // ---- writing
  set(k, v, quiet) {
    if (k === 'playlist' && this.kind === 'list') { // skins store all sorts here; only a real playlist changes what the list shows
      if (this.lastList === v) return; this.lastList = v; const l = libLists.get(v); if (l || v === currentPlaylist) { this.src = l || null; this.sel = null; this.redraw(); } return;
    }
    v = plain(v);
    if (k === 'value' && !sliding && (this.kind === 'slider' || this.kind === 'custom') && this.held()) return; // skins keep writing the position into a slider the user is holding
    if (this.kind === 'view' && (k === 'width' || k === 'height')) { if (!Number.isFinite(toNum(v, NaN))) return; v = this.clampSize(k, toNum(v)); }
    if (this.kind === 'effects' && effectSet(this, k, v)) return;
    if (this.kind === 'eq' && eqSet(this, k, v)) return;
    const old = k === 'enabled' ? this.p.enabled ?? true : k === 'width' || k === 'height' ? this.p[k] ?? this.size(k) : this.knows(k) ? this.get(k) : undefined;
    const tw = this.ev.textwidth_onchange && k === 'value' ? measure(this) : 0;
    v = this.coerce(k, v); this.p[k] = v; this.replay(k, v === old);
    if (v === old) return;
    if (k === 'visible' && v && this.kids.length && S.drawing) { const again = e => e.kids.forEach(c => { if (c.an) { c.an = null; c.redraw(); } again(c); }); again(this); } // animations inside start over too
    if (S.ready && k === 'width') this.resized(v - old, 0); else if (S.ready && k === 'height') this.resized(0, v - old);
    this.apply(k);
    if (this.kind === 'view' && (k === 'width' || k === 'height')) resizeEvent();
    if (quiet) return;
    this.fire(k + '_onchange');
    if (this.ev.textwidth_onchange && k === 'value' && measure(this) !== tw) this.fire('textwidth_onchange');
  }
  held() { return S.drag?.el === this || performance.now() < (this.heldUntil || 0); }
  clampSize(k, v) { const a = toNum(this.p['min' + k]), b = toNum(this.p['max' + k]); return Math.max(a, b > 0 ? Math.min(b, v) : v); }
  /**
   * Keeps children with horizontalAlignment/verticalAlignment attached to their edge. Each place is worked out from where the child
   * was and how big this was then, not step by step, so many quick changes can't add up to a drift. Sizes may go below zero for
   * a while, so that growing back ends up right again. When a script moves a child, that becomes its new starting point.
   */
  resized(dw, dh) {
    const raw = (c, k) => c.p[k] ?? c.get(k);
    const keep = (c, mode, pos, size, now, by) => {
      if (!by || !/^(right|bottom|stretch|center)$/.test(mode)) return; const stretch = mode === 'stretch', k = stretch ? size : pos;
      if (stretch && c.p[size] === undefined && !c.background()) return;
      const cur = stretch ? raw(c, k) : c.get(k), a0 = c.anchor?.[k], a = a0 && a0.last === cur ? a0 : ((c.anchor ??= {})[k] = { base: cur, from: now - by });
      const v = a.base + (mode === 'center' ? Math.round((now - a.from) / 2) : now - a.from); a.last = v; c.set(k, v);
    };
    const W = toNum(this.p.width ?? this.size('width')), H = toNum(this.p.height ?? this.size('height'));
    for (const c of this.kids) { keep(c, lc(c.p.horizontalalignment || ''), 'left', 'width', W, dw); keep(c, lc(c.p.verticalalignment || ''), 'top', 'height', H, dh); }
  }
  apply(k) {
    if (this.kind === 'part') { this.parent.redraw(); return; }
    if (!this.dom) return;
    const s = this.dom.style; if (k === 'left' || k === 'top' || k === 'visible' || k === 'alphablend') { placeLists(); if (this.kind === 'list') return; }
    switch (k) {
      case 'left': if (this.kind !== 'view') s.left = this.p.left + 'px'; reshape(); return; case 'top': if (this.kind !== 'view') s.top = this.p.top + 'px'; reshape(); return;
      case 'zindex': s.zIndex = this.order(); return; case 'visible': s.display = this.p.visible ? '' : 'none'; if (S.hover) rehover(); reshape(); if (this.kind === 'effects') for (const e of all) if (e.kind === 'video') e.redraw(); return;
      case 'alphablend': s.opacity = Math.max(0, Math.min(255, this.p.alphablend)) / 255; return;
      case 'hueshift': s.filter = toNum(this.p.hueshift) ? `hue-rotate(${toNum(this.p.hueshift)}deg)` : ''; return;
      case 'title': if (this.kind === 'view') host({ t: 'title', v: String(this.p.title) }); return;
      case 'timerinterval': if (this.kind === 'view') startTimer(); return;
      case 'tooltip': case 'uptooltip': case 'downtooltip': if (S.hover === this) showTip(this); return;
    }
    this.redraw();
  }

  // ---- drawing
  makeDom() {
    const d = this.dom = document.createElement('div'); d.className = 'el'; d.style.isolation = 'isolate';
    if (HAS_CANVAS.has(this.kind)) { this.cv = document.createElement('canvas'); this.cv.className = 'bg'; d.appendChild(this.cv); }
    if (this.kind === 'text') { d.className += ' txt'; this.span = document.createElement('span'); d.appendChild(this.span); }
    if (this.kind === 'list') d.className += ' list native';
    if (this.kind === 'edit') { d.className += ' native'; this.input = document.createElement('input'); this.input.style.cssText = 'width:100%;height:100%;box-sizing:border-box;border:0;background:transparent;font:inherit;color:inherit'; this.input.oninput = () => { this.p.value = this.input.value; }; d.appendChild(this.input); }
  }
  place() { const s = this.dom.style; if (this.kind !== 'view') { s.left = this.get('left') + 'px'; s.top = this.get('top') + 'px'; } s.zIndex = this.order(); s.display = this.get('visible') ? '' : 'none'; s.opacity = this.get('alphablend') / 255; }
  canvas(w, h) { w = Math.max(1, Math.round(w)); h = Math.max(1, Math.round(h)); if (this.cv.width !== w) this.cv.width = w; if (this.cv.height !== h) this.cv.height = h; const g = this.cv.getContext('2d'); g.clearRect(0, 0, w, h); return g; }
  redraw() { if (this.dom && S.drawing && !this.dirty) { this.dirty = true; queueMicrotask(() => { this.dirty = false; this.tryDraw(); }); } }
  tryDraw() { try { this.draw(); } catch (e) { logOnce(`draw ${this.tag}${this.id ? '#' + this.id : ''}: ${e.message}`); } }
  draw() {
    const w = this.size('width'), h = this.size('height'), s = this.dom.style, p = this.p;
    s.width = w + 'px'; s.height = h + 'px';
    switch (this.kind) {
      case 'view': case 'subview': {
        const b = this.background(), sized = p.width !== undefined || p.height !== undefined || b || this.kind === 'view';
        s.overflow = sized ? 'hidden' : 'visible'; s.backgroundColor = color(p.backgroundcolor) || (this.kind === 'view' && !b && this.get('titlebar') && p.backgroundcolor === undefined ? '#fff' : 'transparent');
        const g = this.canvas(b ? w : 1, b ? h : 1);
        if (b) { if (p.backgroundtiled) { g.fillStyle = g.createPattern(b.c, 'repeat'); g.fillRect(0, 0, w, h); } else if (b.art) fitArt(g, b, w, h); else if (p.resizebackgroundimage) g.drawImage(b.c, 0, 0, w, h); else g.drawImage(b.c, 0, 0); }
        if (this.shapeKey !== `${b?.name}|${w}|${h}`) { this.shapeKey = `${b?.name}|${w}|${h}`; reshape(); placeLists(); }
        this.clip(); if (this.kind === 'view') { root.style.width = w + 'px'; root.style.height = h + 'px'; if (this.sentW !== w || this.sentH !== h) { this.sentW = w; this.sentH = h; host({ t: 'size', w, h }); } }
        break; }
      case 'button': { const g = this.canvas(w, h), i = this.live(this.buttonImage()); if (i?.art) fitArt(g, i, w, h); else if (i) g.drawImage(i.c, 0, 0); this.cut(g); break; }
      case 'group': drawGroup(this, this.canvas(w, h)); this.cut(this.cv.getContext('2d')); break;
      case 'custom': { const g = this.canvas(w, h), f = this.frames(); if (f) { const n = Math.round(this.fraction() * (f.n - 1)), src = (S.hover === this && this.img('hoverimage')) || f.im; g.drawImage(src.c, f.across ? n * f.w : 0, f.across ? 0 : n * f.h, f.w, f.h, 0, 0, f.w, f.h); } break; }
      case 'slider': drawSlider(this, this.canvas(w, h), w, h); this.cut(this.cv.getContext('2d')); break;
      case 'text': if (p.width === undefined) s.width = 'max-content'; drawText(this, w); break;
      case 'effects': this.canvas(w, h); s.backgroundColor = color(p.backgroundcolor) || '#000'; s.mixBlendMode = this.kids.some(k => k.tag === 'bars' && toBool(k.p.transparent)) ? 'screen' : ''; /* <bars transparent>: what is behind shows through (5kin) */  s.overflow = 'hidden'; this.clip(); this.inShape(w, h); drawArt(this, showArt()); break;
      case 'video': { // Spotify's videos can't be shown here, so this spot holds the album art, unless the visualiser is using it
        const taken = this.shared = this.parent.kids.some(e => e.kind === 'effects' && e.get('visible') && e.get('left') < this.get('left') + w && this.get('left') < e.get('left') + e.size('width') && e.get('top') < this.get('top') + h && this.get('top') < e.get('top') + e.size('height'));
        s.visibility = taken ? 'hidden' : ''; s.backgroundColor = color(p.backgroundcolor) || '#000'; s.overflow = 'hidden'; drawArt(this, !taken); break; }
      case 'list': drawList(this); placeLists(); break;
      case 'edit': s.font = fontCss(this); s.color = color(p.foregroundcolor) || '#000'; s.backgroundColor = color(p.backgroundcolor) || '#fff'; if (this.input.value !== String(p.value ?? '')) this.input.value = p.value ?? ''; break;
    }
  }
  clip() { // clippingColor cuts the element and everything inside it
    const p = this.p; if (!p.clippingcolor || (p.backgroundtiled && !p.clippingimage)) return;
    let m = p.clippingimage ? cutout(p.clippingimage, p.clippingcolor, true) : this.kind === 'effects' ? null : cutout(p.backgroundimage, p.clippingcolor);
    if (m && !p.clippingimage && !m.any) m = null; // a picture that is nothing but the clipping colour is a placeholder: it cuts nothing
    if (m && this.kind === 'view' && !p.clippingimage) m = beyond(m, this.size('width'), this.size('height'));
    if (this.mask === m) return; this.mask = m;
    const s = this.dom.style; s.maskImage = m ? `url(${m.url ??= m.c.toDataURL()})` : ''; s.maskRepeat = 'no-repeat';
  }
  /**
   * A visualiser inside a panel whose picture has a shape (its transparencyColor, or see-through parts) is cut to that shape,
   * as WMP did. And a visualiser numbered below zero goes behind the panel's picture only when the picture is see-through at
   * its middle (a screen with a hole: Headspace); where the picture is solid there (only a shape: Bionic Dot) it goes on top,
   * or the picture would hide it.
   */
  inShape(w, h) {
    const s = this.dom.style, par = this.parent, pp = par?.p;
    const shape = par && par.kind === 'subview' && pp.backgroundimage && !pp.backgroundtiled ? cutout(pp.backgroundimage, pp.transparencycolor || '#ff00ff', true) : null;
    const x = this.get('left'), y = this.get('top'), over = !!shape && shape.a(x + w / 2, y + h / 2) > 0;
    if (over !== !!this.overPicture) { this.overPicture = over; s.zIndex = this.order(); reshape(); } // cutScreens then cuts it to the shape
  }
  cut(g) { // the same for buttons and sliders, which have nothing inside them
    const p = this.p, m = p.clippingimage && p.clippingcolor && cutout(p.clippingimage, p.clippingcolor, true); if (!m) return;
    g.save(); g.globalCompositeOperation = 'destination-in'; g.drawImage(m.c, 0, 0); g.restore();
  }
  buttonImage() {
    const up = this.img('image'); if (!this.get('enabled')) return this.img('disabledimage') || up;
    const hover = S.hover === this, pressed = this.state === 'down' && hover;
    if (pressed || this.p.down) return (hover && !pressed && this.img('hoverdownimage')) || this.img('downimage') || up;
    return (hover && this.img('hoverimage')) || up;
  }
  frames() { const i = this.img('image'), m = image(this.p.positionimage); if (!i) return null; if (!m) return { im: i, n: 1, w: i.w, h: i.h, across: true }; const across = i.w > m.w; return { im: i, n: Math.max(1, Math.floor(across ? i.w / m.w : i.h / m.h)), w: m.w, h: m.h, across }; }
  fraction() { const a = this.get('min'), b = this.get('max'), v = toNum(this.get('value')), f = b > a ? Math.min(1, Math.max(0, (v - a) / (b - a))) : 0; return upsideDown(this) ? 1 - f : f; }

  // ---- scripts
  fire(name, args) {
    const code = this.ev[name]; if (!code || !S.ready) return false;
    const f = this.compiled ??= {}, before = S.event; 
    try {
      f[name] ??= evaluate(`(function($el){with($el){return function(event,NewState,OldState){${tidy(code)}\n}}})`)(this.px);
      S.event = args?.event || S.event || eventObject({}); f[name].call(this.px, S.event, args?.NewState, args?.OldState);
    } catch (e) { logOnce(`${this.tag}${this.id ? '#' + this.id : ''} ${name}: ${e.message}`); }
    finally { S.event = before; }
    return true;
  }
  expr(code) {
    code = tidy(code).trim().replace(/;+\s*$/, ''); const make = body => evaluate(`(function($el){with($el){return function(){${body}\n}}})`)(this.px); let f;
    try { f = make(`return (${code}\n)`); } catch { f = make(code); } // a few attributes hold statements, not a value
    return () => f.call(this.px);
  }
}

// ---- text
const fontPx = el => Math.max(6, toNum(el.p.fontsize, 8) || 8) * 96 / 72 * (el.fit ?? S.text ?? 1);
const fontCss = el => { const st = lc((el === S.hover && el.p.hoverfontstyle) || el.p.fontstyle || ''); return `${/italic/.test(st) ? 'italic ' : ''}${/bold/.test(st) || toNum(el.p.fontweight) >= 600 ? 'bold ' : ''}${fontPx(el)}px "${String(el.p.fontface || el.p.fonttype || 'Tahoma').replace(/["\\]/g, '')}", Tahoma, "Segoe UI", sans-serif`; };
const measureCtx = document.createElement('canvas').getContext('2d');
function measure(el) { measureCtx.font = fontCss(el); return Math.ceil(measureCtx.measureText(String(el.get('value') ?? '')).width); }
function drawText(el, w) {
  const s = el.dom.style, p = el.p, t = String(el.get('value') ?? ''), hover = el === S.hover;
  el.fit = null; // a bigger text size must still fit its place: shrink back towards the skin's own size where it doesn't
  if ((S.text ?? 1) > 1 && !p.scrolling && !p.wordwrap && t !== '' && w > 0) { const m = measure(el); if (m > w) el.fit = Math.max(1, S.text * w / m); }
  if ((S.text ?? 1) > 1 && p.height !== undefined && !p.wordwrap) { const h = el.size('height'), base = fontPx({ p, fit: 1 }); if (base * 1.2 * (el.fit ?? S.text) > h) el.fit = Math.max(1, Math.min(el.fit ?? S.text, h / 1.2 / base)); } // nor grow out of its height
  s.font = fontCss(el); s.lineHeight = '1.2'; s.textDecoration = /underline/i.test((hover && p.hoverfontstyle) || p.fontstyle || '') ? 'underline' : '';
  s.color = color((!el.get('enabled') && p.disabledforegroundcolor) || (hover && p.hoverforegroundcolor) || p.foregroundcolor) || '#000';
  s.backgroundColor = color(p.backgroundcolor) || 'transparent'; s.textAlign = lc(p.justification || 'left');
  el.dom.classList.toggle('wrap', !!p.wordwrap);
  const sc = !!p.scrolling && !p.wordwrap && t !== '' && measure(el) > w, key = sc + '|' + t + '|' + w + '|' + s.font;
  if (sc) s.textAlign = 'left';
  if (el.textKey === key) return; el.textKey = key; el.roll?.cancel(); el.roll = null;
  if (!sc) { el.span.textContent = t; return; }
  const gap = '      '; el.span.textContent = t + gap + t;
  measureCtx.font = fontCss(el); const dist = measureCtx.measureText(t + gap).width;
  const speed = Math.min(50, Math.max(15, toNum(p.scrollingamount ?? p.scrollingammount, 2) / Math.max(5, toNum(p.scrollingdelay ?? p.scrolingdelay, 80)) * 1000));
  el.roll = el.span.animate([{ transform: 'translateX(0)' }, { transform: `translateX(${-dist}px)` }], { duration: dist / speed * 1000, iterations: Infinity });
}

// ---- button groups: one picture, with a colour map saying which pixels belong to which button
function groupParts(el) {
  const map = image(el.p.mappingimage); if (!map) return []; if (el.partsFor === map) return el.parts;
  const d = map.data().data, parts = el.kids.filter(k => k.kind === 'part').map(k => ({ el: k, c: rgb(k.p.mappingcolor), n: 0 })), tol = map.tol ? 40 : 0;
  for (const q of parts) { q.mask = document.createElement('canvas'); q.mask.width = map.w; q.mask.height = map.h; q.g = q.mask.getContext('2d'); q.d = q.g.createImageData(map.w, map.h); }
  for (let i = 0; i < d.length; i += 4) { if (!d[i + 3]) continue; for (const q of parts) if (q.c && Math.abs(d[i] - q.c[0]) <= tol && Math.abs(d[i + 1] - q.c[1]) <= tol && Math.abs(d[i + 2] - q.c[2]) <= tol) { q.d.data[i + 3] = 255; q.n++; break; } }
  for (const q of parts) { q.g.putImageData(q.d, 0, 0); if (!q.n) logOnce(`${map.name}: no pixels for ${q.el.p.mappingcolor}`); }
  el.partsFor = map; return el.parts = parts;
}
const scratch = document.createElement('canvas');
function drawGroup(el, g) {
  const up = el.img('image'); if (el.p.showbackground && up) g.drawImage(up.c, 0, 0);
  for (const q of groupParts(el)) {
    if (!q.el.get('visible')) continue; const im = q.el.buttonImage(); if (!im) continue;
    scratch.width = q.mask.width; scratch.height = q.mask.height; const s = scratch.getContext('2d'); s.drawImage(q.mask, 0, 0); s.globalCompositeOperation = 'source-in'; s.drawImage(im.c, 0, 0);
    g.drawImage(scratch, 0, 0);
  }
}
// ---- sliders
const vertical = el => /^v/i.test(el.p.direction || '');
function drawSlider(el, g, w, h) {
  const bg = el.img('backgroundimage'), fg = el.img('foregroundimage'), v = vertical(el), b = toNum(el.p.bordersize), len = (v ? h : w) - 2 * b, along = b + el.fraction() * len;
  const put = i => { // a picture shorter than the slider keeps its ends (borderSize) and stretches or tiles its middle
    const L = v ? h : w, l = v ? i.h : i.w, off = Math.round(v ? (w - i.w) / 2 : (h - i.h) / 2);
    const part = (from, n, to, m) => { if (n > 0 && m > 0) v ? g.drawImage(i.c, 0, from, i.w, n, off, to, i.w, m) : g.drawImage(i.c, from, 0, n, i.h, to, off, m, i.h); };
    if (l >= L) { part(0, l, 0, l); return; }
    const e = Math.min(b, Math.floor((l - 1) / 2)), mid = l - 2 * e; part(0, e, 0, e); part(l - e, e, L - e, e);
    if (el.p.tiled) for (let x = e; x < L - e; x += mid) part(e, Math.min(mid, L - e - x), x, Math.min(mid, L - e - x)); else part(e, mid, e, L - 2 * e);
  };
  const back = color(el.p.backgroundcolor), front = color(el.p.foregroundcolor);
  if (bg) put(bg); else if (back) { g.fillStyle = back; g.fillRect(0, 0, w, h); }
  if (fg || front) {
    const upTo = toBool(el.p.useforegroundprogress) ? b + Math.min(100, toNum(el.p.foregroundprogress)) / 100 * len : along;
    g.save(); g.beginPath(); if (v) g.rect(0, h - upTo, w, upTo); else g.rect(0, 0, upTo, h); g.clip();
    if (fg) put(fg); else { g.fillStyle = front; g.fillRect(0, 0, w, h); } g.restore();
  }
  const th = (!el.get('enabled') && el.img('thumbdisabledimage')) || (S.drag?.el === el && el.img('thumbdownimage')) || (S.hover === el && el.img('thumbhoverimage')) || el.img('thumbimage');
  if (th) { const c = v ? h - along : along, at = (p, t, l) => Math.round(Math.max(0, Math.min(l - t, p - t / 2))); g.drawImage(th.c, v ? Math.round((w - th.w) / 2) : at(c, th.w, w), v ? at(c, th.h, h) : Math.round((h - th.h) / 2)); }
}
/** An equaliser band whose maker drew it the wrong way round (Ice: the top of its map is the lowest value, and a full bar means quietest): up is louder, as everywhere else. */
function upsideDown(el) {
  if (el.kind !== 'custom' || !el.eqBand) return false; const m = image(el.p.positionimage, el.p.transparencycolor); if (!m) return false; if (el.mapSeen === m) return el.turned;
  const grey = y => { for (let x = 0; x < m.w; x++) { const c = m.px(x, y); if (c && c[3] && Math.abs(c[0] - c[1]) <= 8 && Math.abs(c[1] - c[2]) <= 8) return c[0]; } return null; };
  let top = null, low = null; if (m.h > m.w * 3) { for (let y = 0; y < m.h && top === null; y++) top = grey(y); for (let y = m.h - 1; y >= 0 && low === null; y--) low = grey(y); }
  el.mapSeen = m; return el.turned = top !== null && low !== null && low - top > 128;
}
function sliderValueAt(el, x, y) {
  const a = el.get('min'), z = el.get('max'); let f;
  if (el.kind === 'custom') { const m = image(el.p.positionimage, el.p.transparencycolor)?.px(x, y); if (!m || !m[3] || Math.abs(m[0] - m[1]) > 8 || Math.abs(m[1] - m[2]) > 8) return null; f = m[0] / 255; if (upsideDown(el)) f = 1 - f; }
  else { const v = vertical(el), b = toNum(el.p.bordersize), len = Math.max(1, (v ? el.size('height') : el.size('width')) - 2 * b); f = ((v ? el.size('height') - y : x) - b) / len; }
  return a + Math.min(1, Math.max(0, f)) * (z - a);
}
// ---- equaliser and sound effects: the app applies them to your own files (Library/Equaliser.cs, SoundStage.cs); Spotify offers no way to
// change its sound. One setting for all skins, kept by the app as preferences. The presets are the same as in Equaliser.cs.
const EQ = [['Default', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], ['Rock', 5, 4, 2, -1, -2, -1, 2, 4, 5, 5], ['Jazz', 3, 2, 1, 2, -1, -1, 0, 1, 2, 3], ['Classical', 4, 3, 2, 0, -1, -1, 0, 2, 3, 4], ['Dance', 6, 5, 2, 0, 0, -2, -2, 0, 3, 4], ['Acoustic', 3, 3, 2, 1, 1, 1, 2, 2, 2, 1], ['Rap', 6, 5, 3, 1, -1, -1, 1, 0, 2, 3], ['Grunge', 4, 3, 0, -2, -1, 1, 3, 4, 3, 1], ['Metal', 5, 4, 1, -2, -3, -1, 2, 4, 5, 4], ['Techno', 6, 5, 1, -1, -2, 0, 1, 3, 4, 5], ['Country', 2, 2, 1, 0, 0, 1, 2, 3, 3, 2], ['Folk', 2, 2, 2, 1, 0, 0, 1, 2, 1, 0], ['New Age', 3, 2, 1, 0, 0, 0, 0, 1, 3, 4], ['Blues', 3, 3, 2, 1, 0, 0, 1, 2, 2, 1], ['Oldies', 1, 2, 2, 1, 1, 1, 1, 0, -2, -4], ['Reggae', 5, 4, 1, -1, -2, 0, 1, 2, 2, 2], ['Opera', 0, 0, 1, 2, 1, 1, 2, 2, 1, 1], ['Swing', 3, 2, 1, 1, -1, -1, 0, 2, 3, 3], ['Speech', -8, -6, -2, 1, 2, 4, 4, 3, 0, -3], ['Custom', 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]];
const SPEAKERS = ['Normal Speakers', 'Large Speakers', 'Headphones'];
/** WMP's names for what the app keeps: preference, and whether it is an on/off. */
const EQ_PREF = { bypass: ['$eqoff', 1], enhancedaudio: ['$eqsrs', 1], crossfade: ['$eqfade', 1], normalization: ['$eqnorm', 1], normalisation: ['$eqnorm', 1], wowlevel: ['$eqwow'], trubasslevel: ['$eqbass'], crossfadewindow: ['$eqfadems'], speakersize: ['$eqspk'], currentspeaker: ['$eqspk'], speaker: ['$eqspk'] };
const eqRange = { $eqwow: [0, 100], $eqbass: [0, 100], $eqfadems: [500, 20000], $eqspk: [0, 2] };
function eqGet(el, k) {
  if (k === 'currentpreset') return toNum(S.prefs.$eqp); if (k === 'currentpresettitle') return EQ[toNum(S.prefs.$eqp)]?.[0] || 'Custom';
  if (k === 'currentspeakername') return SPEAKERS[toNum(S.prefs.$eqspk)] || SPEAKERS[0]; if (k === 'presetcount') return EQ.length;
  if (k === 'speakersize' && el.p.speakersize === -1) return -1; // skins go round with: if 2, then -1; then one more
  const p = EQ_PREF[k]; if (p) return p[1] ? toNum(S.prefs[p[0]]) !== 0 : toNum(S.prefs[p[0]]);
  if (k === 'enable') return el.p[k] ?? true; if (k === 'enablesplinetension') return el.p[k] ?? false; if (k === 'splinetension') return el.p[k] ?? 0;
}
/** Another window of the skin, or Options, changed the equaliser: this window's sliders follow. */
function eqTold(k) {
  const n = /^\$eq(\d+)$/.exec(k)?.[1], names = Object.keys(EQ_PREF).filter(x => EQ_PREF[x][0] === k);
  for (const el of all) if (el.kind === 'eq') {
    if (n) { el.p['gainlevel' + n] = toNum(S.prefs[k]); el.fire('gainlevel' + n + '_onchange'); } else if (k === '$eqp') el.fire('currentpreset_onchange'); else for (const x of names) el.fire(x + '_onchange');
  }
}
/** A band; mine: the user's doing, so it becomes their own preset. */
function eqBand(el, n, v, mine) {
  const k = 'gainlevel' + n; v = Math.max(-14, Math.min(14, toNum(v))); if (el.p[k] === v) return; const by = v - toNum(el.p[k]);
  el.p[k] = v; savePref('$eq' + n, v); el.fire(k + '_onchange'); if (!mine) return;
  // WMP's "loose" and "tight": the bands beside the one being dragged come along
  const pull = el.get('enablesplinetension') && toNum(el.get('splinetension')) > 0 && S.drag?.el.eqBand === n ? Math.min(0.8, 0.3 + toNum(el.get('splinetension')) * 0.045) : 0;
  if (pull) for (let i = 1; i <= 10; i++) if (i !== n) eqBand(el, i, Math.round((toNum(el.p['gainlevel' + i]) + by * pull ** Math.abs(i - n)) * 10) / 10, false);
  if (toNum(S.prefs.$eqp) !== EQ.length - 1) { savePref('$eqp', EQ.length - 1); el.fire('currentpreset_onchange'); }
  savePref('$eqc', Array.from({ length: 10 }, (_, i) => toNum(el.p['gainlevel' + (i + 1)])).join());
}
function eqSet(el, k, v) {
  const m = /^gainlevel(\d+)$/.exec(k); if (m) { if (Number.isFinite(toNum(v, NaN))) eqBand(el, +m[1], v, true); return true; }
  if (k === 'currentpreset') {
    v = Math.max(0, Math.min(EQ.length - 1, Math.round(toNum(v)))); const own = String(S.prefs.$eqc || '').split(',');
    for (let i = 1; i <= 10; i++) eqBand(el, i, v < EQ.length - 1 ? EQ[v][i] : toNum(own[i - 1]), false);
    savePref('$eqp', v); el.fire('currentpreset_onchange'); return true;
  }
  const p = EQ_PREF[k]; if (!p) return false;
  if (k === 'speakersize') el.p.speakersize = toNum(v); if (k === 'speakersize' && toNum(v) === -1) return true;
  // a skin that sets these by itself when it opens doesn't change what the user chose
  if (!p[1] && !Number.isFinite(toNum(v, NaN)) || !userActing()) return true; const r = eqRange[p[0]], to = p[1] ? (toBool(v) ? 1 : 0) : Math.max(r[0], Math.min(r[1], Math.round(toNum(v))));
  if (String(S.prefs[p[0]] ?? '') !== String(to)) { savePref(p[0], to); el.fire(k + '_onchange'); if (p[0] === '$eqspk') el.fire('currentspeakername_onchange'); }
  return true;
}
// ---- visualiser: viz.js draws; here is what skins can ask and do. Their next and previous buttons go through the user's favourites.
const EFFECTS = ['Bars', 'Battery', 'Spikes', 'Ambience'], classicsOf = group => SkinViz.classics.filter(c => lc(c.group) === lc(group));
let typeSetAt = -1e9;
/** What is shown now: the user's choice for this skin, or else what the skin itself asks for. */
const vizOf = el => S.viz.current || (list => list[toNum(el?.p.currentpreset) % list.length])(classicsOf(el?.p.currenteffecttype ?? 'bars').concat(classicsOf(el?.p.currenteffecttype ?? 'bars').length ? [] : SkinViz.classics));
const vizIndex = el => S.viz.cycle.findIndex(c => c.id === vizOf(el).id);
function effectGet(el, k) {
  switch (k) {
    case 'currenteffecttype': case 'currenteffecttitle': return vizOf(el).group; case 'currentpresettitle': return vizOf(el).name;
    case 'currentpreset': return S.viz.current ? Math.max(0, vizIndex(el)) : toNum(el.p[k]);
    case 'currenteffectpresetcount': return S.viz.cycle.length; case 'effectcount': return EFFECTS.length; case 'currenteffect': return nothing; case 'effectcangofullscreen': case 'fullscreen': return false;
  }
}
function effectSet(el, k, v) {
  if (k !== 'currenteffecttype' && k !== 'currentpreset') return false; const now = performance.now(), type = k === 'currenteffecttype';
  if (type ? typeof v === 'string' && lc(v) === lc(effectGet(el, k)) : toNum(v) === effectGet(el, k)) { if (type && userActing()) typeSetAt = now; return true; }
  if (!S.ready || !userActing()) { if (!S.viz.current) { el.p[k] = type ? (typeof v === 'string' ? v : 'bars') : Math.max(0, toNum(v)); if (S.ready) el.fire(k + '_onchange'); } return true; } // scripts putting back an old choice
  if (type) { const item = S.viz.cycle.find(c => lc(c.group) === lc(v)) || classicsOf(v)[0]; if (item) { typeSetAt = now; pickViz(item); } }
  else { const item = now - typeSetAt < 50 ? classicsOf(vizOf(el).group)[toNum(v)] : S.viz.cycle[toNum(v)]; if (item) pickViz(item); }
  return true;
}
function effectStep(el, d, group) {
  const c = S.viz.cycle; if (!c.length) return; let i = vizIndex(el); const from = vizOf(el).group; if (i < 0 && d < 0) i = 0;
  for (let n = 0; n < c.length; n++) { i = ((i + d) % c.length + c.length) % c.length; if (!group || c[i].group !== from) break; } pickViz(c[i]);
}
function pickViz(item, told) {
  const el = all.filter(e => e.kind === 'effects'), before = el.map(e => [effectGet(e, 'currenteffecttype'), vizOf(e).id]); S.viz.current = item; if (!told) host({ t: 'viz', id: item.id });
  el.forEach((e, i) => { if (before[i][0] !== item.group) e.fire('currenteffecttype_onchange'); if (before[i][1] !== item.id) e.fire('currentpreset_onchange'); }); S.vizAt = performance.now();
}
let effectsAt = 0;
function drawEffects(now) {
  requestAnimationFrame(drawEffects); if (S.resize || S.hidden || now - effectsAt < 14) return; effectsAt = now; let any = false;
  for (const el of all) {
    if (el.kind !== 'effects' || !el.dom) continue;
    if (showArt() || !el.dom.offsetParent || el.dom.clientWidth < 2) { if (el.viz && now - el.vizSeen > (showArt() ? 0 : 3000)) { el.viz.stop(); el.viz = null; } continue; }
    const item = vizOf(el); el.viz ??= new SkinViz.Screen(el.dom); el.vizSeen = now; any = true;
    if (el.viz.id !== item.id) el.viz.show(item.id, (id, why) => { logOnce(`visualiser "${item.name}" can't be shown: ${why}`); const to = SkinViz.classics[0]; el.viz?.show(to.id); el.viz && (el.viz.id = id); });
    SkinViz.sound.pretend = (!!S.init.test || !!S.state.remote) && S.state.playing; el.viz.frame(now); // playing elsewhere: no sound reaches this PC, so the demo tune moves it
  }
  if (any) { SkinViz.alive(now); if (S.viz.every > 0 && S.state.playing && now - (S.vizAt ??= now) > S.viz.every * 1000) { const el = all.find(e => e.viz); if (el) effectStep(el, 1); } }
}
const showArt = () => S.prefs.$art === '1';
function drawArt(el, on) {
  const url = on && S.state.art ? '/' + S.state.art : '';
  if (!url) { el.artImg?.remove(); el.artImg = null; return; }
  if (!el.artImg) { el.artImg = new Image(); el.artImg.className = 'art'; el.artImg.style.zIndex = 1; el.dom.appendChild(el.artImg); el.artUrl = ''; }
  if (el.artUrl !== url) { el.artUrl = url; el.artImg.src = url; }
}
// ---- playlists: the skin's own columns, headings, colours, drop-down and status line, filled with what Spotify will play next
// (the song playing now, what the user queued, then the rest of the album or playlist), or with a playlist chosen in the drop-down
const keyOf = q => q.uri || q.title + '|' + q.artist;
/** What each column of a skin's playlist shows. Columns Spotify can't fill are left out when they would be empty all the way down. */
const COLUMN = {
  name: q => q.title, title: q => q.title, artist: q => q.artist, author: q => q.artist, 'wm/albumartist': q => q.artist, displayartist: q => q.artist, album: q => q.album, 'wm/albumtitle': q => q.album,
  genre: q => q.genre, 'wm/genre': q => q.genre, duration: q => q.dur > 0 ? timeText(q.dur) : '', time: q => q.dur > 0 ? timeText(q.dur) : '', 'wm/tracknumber': q => q.no > 0 ? q.no : '', originalindex: q => q.no > 0 ? q.no : '',
  filetype: q => /^file:/.test(q.uri || '') ? (/\.(\w+)$/.exec(q.uri) || [])[1] || '' : '', sourceurl: q => /^file:/.test(q.uri || '') ? decodeURI(q.uri) : '', mediatype: () => 'audio' };
/** In Up next the number column counts the songs: track numbers of different albums mean nothing there. */
const cell = (c, q, i) => c.place ? String(i + 1) : String(COLUMN[c.key]?.(q) ?? '');
const NARROW = new Set(['duration', 'time', 'wm/tracknumber', 'originalindex', 'filetype']);
/** The columns the skin asks for, in its order; null when it leaves them to us. */
function columnsOf(el) {
  const p = el.p; let c = String(p.columns || '').split(';').map(s => s.trim()).filter(Boolean).map((s, i) => { const at = s.indexOf('='), db = at < 0 ? s : s.slice(0, at); return { key: lc(db.trim()), label: at < 0 ? db : s.slice(at + 1).trim(), i, place: !el.src && /^(wm\/tracknumber|originalindex)$/.test(lc(db.trim())) }; });
  if (!c.length) { if (p.columnsvisible !== true) return null; c = [['name', 'Title'], ['artist', 'Artist'], ['duration', 'Length']].map(([key, label], i) => ({ key, label, i })); }
  const order = String(p.columnorder || '').split(';').filter(s => /^\s*\d+\s*$/.test(s)).map(Number); if (order.length) c = [...order.map(i => c[i]).filter(Boolean), ...c.filter(x => !order.includes(x.i))];
  return c;
}
const listRuler = document.createElement('canvas').getContext('2d');
/** Column widths the way the skin set them (setColumnResizeMode, setColumnWidth, or dragged by the user), as a CSS grid. */
function gridOf(el, cols, songs, W, font, head) {
  const tail = ' .7em 1.2em'; if (!cols) return 'minmax(0,3fr) minmax(0,2fr)' + tail;
  listRuler.font = font; const wide = t => listRuler.measureText(t).width, some = songs.slice(0, 400), mode = c => el.modes?.[c.i] || (c.key === 'name' || c.key === 'title' ? 'stretches' : 'autosizeheader');
  const free = cols.filter(c => el.widths?.[c.i] == null), stretch = free.some(c => mode(c) === 'stretches') ? null : free.find(c => c.key === 'name' || c.key === 'title') || free.find(c => !NARROW.has(c.key));
  let set = 0; for (const c of cols) set += el.widths?.[c.i] ?? 0; const fit = Math.min(1, Math.max(20, W - 50 - free.length * 36) / (set || 1)); // set widths hold, as long as the rest keeps some room
  return cols.map(c => {
    if (el.widths?.[c.i] != null) return `${Math.max(0, Math.round(el.widths[c.i] * fit))}px`;
    let n = 0; for (const q of some) n = Math.max(n, wide(cell(c, q, songs.length - 1))); if (head && mode(c) !== 'autosizedata') n = Math.max(n, wide(c.label) + (el.sort?.i === c.i ? 12 : 0)); n = Math.ceil(n) + 2;
    if (mode(c) === 'stretches' || c === stretch) return `minmax(${Math.round(Math.min(n, set ? 30 : W * 0.3))}px,1fr)`;
    return NARROW.has(c.key) ? `${n}px` : `minmax(${Math.min(n, 30)}px,${Math.min(n, 360)}px)`;
  }).join(' ') + tail;
}
const shownSongs = el => el.src ? el.src.songs : hasTrack() ? [S.state, ...S.queue] : [];
/** Songs with their place in the playlist, in the order they are shown: sorted by a heading, or as they will play. */
function viewOf(el) {
  const a = shownSongs(el).map((q, i) => ({ q, i })), s = el.sort, c = s && columnsOf(el)?.find(x => x.i === s.i); if (!c) return a;
  if (c.place) return s.dir > 0 ? a : a.reverse();
  const num = { duration: q => q.dur || 0, time: q => q.dur || 0, 'wm/tracknumber': q => q.no || 0, originalindex: q => q.no || 0 }[c.key];
  return a.sort((x, y) => s.dir * (num ? num(x.q) - num(y.q) : cell(c, x.q).localeCompare(cell(c, y.q), undefined, { numeric: true, sensitivity: 'base' })) || x.i - y.i);
}
function sortBy(el, i, user) {
  if (el.p.allowcolumnsorting !== undefined && !toBool(el.p.allowcolumnsorting)) return; const s = el.sort;
  el.sort = !s || s.i !== i ? { i, dir: 1 } : s.dir === 1 ? { i, dir: -1 } : user ? null : { i, dir: 1 }; el.redraw(); // a third click: back to the playing order
}
const node = (cls, text, tag = 'div') => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
/** A background picture of stripes (alternating rows): its two colours, else null. Finer lines and real pictures aren't stripes. */
function stripesOf(b) {
  if (!b || b.stripes !== undefined) return b?.stripes ?? null; b.stripes = null; const w = b.w, h = b.h; if (h < 24 || h > 2000 || w < 2) return null;
  const c = document.createElement('canvas'); c.width = w; c.height = h; const g = c.getContext('2d', { willReadFrequently: true }); g.drawImage(b.c, 0, 0); const d = g.getImageData(0, 0, w, h).data, near = (a, b) => Math.abs(a[0] - b[0]) + Math.abs(a[1] - b[1]) + Math.abs(a[2] - b[2]) <= 6;
  const bands = []; for (let y = 0; y < h; y++) { const o = y * w * 4, p = [d[o], d[o + 1], d[o + 2]]; for (let x = 0; x < w; x += Math.max(1, w >> 4)) { const q = o + x * 4; if (d[q + 3] < 250 || !near(p, [d[q], d[q + 1], d[q + 2]])) return null; } const l = bands.at(-1); if (l && near(l.p, p)) l.n++; else bands.push({ p, n: 1 }); }
  const full = bands.slice(1, -1); if (full.length < 2 || full.some(x => x.n < 8 || x.n > 40 || Math.abs(x.n - full[0].n) > 2) || bands.some((x, i) => i > 1 && !near(x.p, bands[i - 2].p))) return null;
  return b.stripes = [full[0].p, full[1].p].map(p => `rgb(${p})`);
}
/** Draws the songs of a list into box. */
function songRows(el, box, W, pop) {
  const songs = shownSongs(el), src = el.src; let cols = pop ? null : columnsOf(el); if (cols && songs.length) { const full = cols.filter(c => c.key === 'name' || c.key === 'title' || c.place || songs.some(q => cell(c, q))); if (full.length) cols = full; }
  const cs = getComputedStyle(el.dom), head = cols && el.p.columnsvisible !== false; box.style.setProperty('--cols', gridOf(el, cols, songs, W, `${cs.fontStyle} ${cs.fontWeight} ${cs.fontSize} ${cs.fontFamily}`, head));
  const use = cols || [{ key: 'name' }, { key: 'artist', dim: true }], view = viewOf(el), sorted = !!(el.sort && cols);
  if (head) {
    const h = node('cols'), can = el.p.allowcolumnsorting === undefined || toBool(el.p.allowcolumnsorting);
    cols.forEach(c => {
      const s = node('', c.label, 'span'); if (can) { s.title = 'Sort this view (a third click puts it back in playing order)'; s.onclick = e => { e.stopPropagation(); sortBy(el, c.i, true); }; } if (el.sort?.i === c.i) s.append(node('arrow', el.sort.dir > 0 ? '▴' : '▾', 'i'));
      const g = node('grip', null, 'i'); g.onclick = e => e.stopPropagation(); g.onpointerdown = e => { if (e.button) return; e.stopPropagation(); e.preventDefault(); colDrag = { el, c, x: e.clientX, w: s.getBoundingClientRect().width }; }; s.append(g); h.append(s);
    });
    h.append(node('', null, 'span'), node('', null, 'span')); box.append(h);
  }
  const playing = keyOf(S.state);
  const add = ({ q, i }) => {
    const r = node('row'); r.dataset.i = i; r.title = [q.title, q.artist, q.album].filter(Boolean).join(' - ') + (q.off ? "\nThis song can't be played" : '');
    if (src ? hasTrack() && keyOf(q) === playing : !i) r.classList.add('now'); if (q.off) r.classList.add('off'); if (el.sel?.has(keyOf(q))) r.classList.add('on');
    if (!src && q.queued) r.classList.add('queued');
    for (const c of use) r.append(node((c.key === 'name' || c.key === 'title' ? 't' : '') + (c.dim ? ' a' : '') + (c.key === 'duration' || c.key === 'time' ? ' r' : ''), cell(c, q, i), 'span'));
    const x = node('x', '', 'span'); if (!src && q.held) { x.textContent = '×'; x.title = 'Take out of the queue'; x.dataset.i = i; if (!sorted) r.classList.add('held'); } else x.classList.add('none'); r.append(x);
    const h = node('like', '', 'span'); if (q.liked != null) { if (!q.liked) h.classList.add('no'); h.textContent = q.liked ? HEART : HOLLOW; h.title = q.liked ? 'Remove from Liked Songs' : 'Add to Liked Songs'; h.dataset.i = i; } else h.classList.add('no', 'none'); r.append(h);
    box.append(r);
  };
  const group = (text, cls = '') => { const g = node('group' + cls, null); g.append(node('', text, 'span')); box.append(g); return g; }, limit = el.limit || 300;
  if (src || sorted) {
    if (!src && sorted) group('Sorted view. The playing order stays the same.');
    view.slice(0, limit).forEach(add); if (src?.loading) group('Loading…'); if (src?.note) group(src.note); else if (src && !src.loading && !songs.length) group('No songs in this playlist');
    box.onscroll = () => { if (box.scrollTop + box.clientHeight < box.scrollHeight - 200) return; if (limit < view.length) { el.limit = limit + 300; el.redraw(); } else if (src?.more && !src.loading) moreSongs(el); };
  } else {
    box.onscroll = null; if (hasTrack()) add(view[0]);
    // Spotify's own queue plays first, then the songs held by SMP, then the album or playlist
    const held = S.queue.filter(q => q.held).length, queued = S.queue.filter(q => q.queued && !q.held).length;
    if (S.cleared && performance.now() - S.cleared.at < 5000) group(`Removed ${S.cleared.n} from the queue`, ' undo').append(node('clr', 'Undo', 'span')); // "Remove all" can be undone for a few seconds
    if (queued) group(held ? 'Queued in Spotify' : 'Queued');
    S.queue.forEach((q, i) => {
      if (held && i === queued) { const c = node('clr', 'Remove all', 'span'); c.title = `Take all ${held} out of SMP's queue (songs queued in Spotify itself can't be taken out by apps)`; group('Queued in SMP · drag to reorder', ' held-head').append(c); }
      if ((held || queued) && i === held + queued) group(S.sure && S.context ? 'Next from ' + S.context : 'Next up');
      add({ q, i: i + 1 });
    });
    if (!S.state.signedIn) box.append(node('head', 'Link Spotify (Options > Account) to see what it plays next'));
  }
  if (el.stripes) { // the stripes belong to the rows, so they scroll along; below the last song they go on
    box.classList.add('zebra'); box.style.setProperty('--z0', el.stripes[0]); box.style.setProperty('--z1', el.stripes[1]); let n = 0, tall = 0; for (const r of box.children) if (!r.classList.contains('cols')) { r.classList.add('z' + n++ % 2); if (r.classList.contains('row')) tall ||= r.offsetHeight; }
    const f = node('fill'); tall ||= 14; f.style.background = `repeating-linear-gradient(var(--z${n % 2}) 0 ${tall}px,var(--z${(n + 1) % 2}) ${tall}px ${tall * 2}px)`; box.append(f);
  }
  box.onmousedown = e => {
    if (!e.button && e.target.closest('.clr')) { e.stopPropagation(); if (e.target.closest('.undo')) { S.cleared = null; command('undoClearHeld'); } else clearHeld(); return; }
    const r = e.target.closest('.row[data-i]'); if (!r || e.button || e.target.closest('.like')) return; const i = +r.dataset.i, q = shownSongs(el)[i]; if (!q) return;
    if (e.target.closest('.x')) { if (q.held && !src) { e.stopPropagation(); unqueue(i - 1); } return; }
    const k = keyOf(q); if (e.ctrlKey && el.sel) el.sel.has(k) ? el.sel.delete(k) : el.sel.add(k); else el.sel = new Set([k]);
    for (const o of box.querySelectorAll('.row')) o.classList.toggle('on', el.sel.has(keyOf(shownSongs(el)[+o.dataset.i] || {}))); S.picked = !src && i && q.uri; statusLine(el);
    if (r.classList.contains('held')) listDrag = { d: box, from: i - 1, y: e.clientY, row: r, to: null };
  };
}
/** Dragging the edge of a heading makes that column wider or narrower. */
let colDrag = null;
window.addEventListener('pointermove', e => { if (!colDrag) return; if (!(e.buttons & 1)) { colDrag = null; return; } const { el, c, x, w } = colDrag; (el.widths ??= {})[c.i] = Math.max(12, Math.round(w + e.clientX - x)); el.redraw(); });
window.addEventListener('pointerup', () => { colDrag = null; });
/** The line under the songs: the skin's leftStatus and rightStatus with their %words% filled in. */
function statusText(el, t) {
  const all = shownSongs(el), sel = all.filter(q => el.sel?.has(keyOf(q))), sum = a => timeText(a.reduce((n, q) => n + (q.dur || 0), 0)), total = a => (a.some(q => !(q.dur > 0)) ? 'Estimated Time: ' : 'Total Time: ') + sum(a);
  return String(t || '').replace(/%(\w+)%/g, (m, k) => { switch (lc(k)) { case 'count': return all.length; case 'duration': return sum(all); case 'durationstring': return total(all); case 'selectedcount': return sel.length; case 'selectedduration': return sum(sel);
    case 'checkedcount': return 0; case 'checkedduration': return sum([]); case 'checkeddurationstring': return total([]); case 'title': case 'name': return dropName(el); default: return ''; } });
}
function statusLine(el) { const s = el.dom?.querySelector('.status'); if (s) { s.children[0].textContent = statusText(el, el.p.leftstatus); s.children[1].textContent = statusText(el, el.p.rightstatus); } }
const dropName = el => el.src?.name || sourceName() || 'Now playing';
/** The skin's drop-down: the playlist being shown, with the skin's own pictures when it has them. */
function dropButton(el) {
  const p = el.p, b = node('drop', null, 'button'), a = image(p.dropdownimage, p.transparencycolor), t = p.dropdowntooltip === undefined ? 'Choose a playlist' : String(p.dropdowntooltip); if (t) b.title = t; b.setAttribute('aria-haspopup', 'menu');
  b.append(node('src', dropName(el), 'span')); if (a) { const i = new Image(); i.src = a.url ??= a.c.toDataURL(); i.alt = ''; b.append(i); } else b.append(node('', '▾', 'span'));
  b.onpointerdown = e => e.stopPropagation(); b.onclick = e => { e.stopPropagation(); openDrop(el, b); }; return b;
}
function dropBack(el, bar) { const b = image(el.p.dropdownbackgroundimage, el.p.transparencycolor); if (b) { bar.style.backgroundImage = `url(${b.url ??= b.c.toDataURL()})`; bar.style.backgroundSize = '100% 100%'; } }
function closeDrop() { document.getElementById('drop')?.remove(); }
function openDrop(el, at) {
  if (document.getElementById('drop')) { closeDrop(); return; }
  const m = node('el list native menu'); m.id = 'drop'; m.setAttribute('role', 'menu'); const from = getComputedStyle(el.dom), a = at.getBoundingClientRect(), L = el.dom.getBoundingClientRect(), W = view.size('width'), H = view.size('height'), w = Math.min(W, Math.max(160, Math.min(280, L.width)));
  const below = H - a.bottom, up = below < 110 && a.top > below; m.style.cssText = `left:${Math.max(0, Math.min(W - w, a.right - w))}px;${up ? `bottom:${Math.max(0, root.clientHeight - a.top)}px` : `top:${a.bottom}px`};width:${w}px;max-height:${Math.max(60, Math.min(320, up ? a.top : below))}px;z-index:99999;color:${from.color};font:${from.font};background:${solidOf(el)}`;
  const item = (name, go, on) => { const b = node('item' + (on ? ' on' : ''), name, 'button'); b.setAttribute('role', 'menuitem'); b.onclick = e => { e.stopPropagation(); closeDrop(); go(); }; m.append(b); return b; }, title = t => m.append(node('group', t));
  item('Up next', () => choose(el, null), !el.src);
  if (S.library?.length || userLists.length) { title('Your music'); if (S.library?.length) item('All music', () => choose(el, { name: 'All music', songs: [...S.library] }), el.src?.name === 'All music'); for (const l of userLists) item(l.name, () => choose(el, l), el.src === l); }
  if (S.state.signedIn) {
    title('Spotify'); item('Liked Songs', () => choose(el, { name: 'Liked Songs', ask: { op: 'list', what: 'liked' }, songs: [] }), el.src?.name === 'Liked Songs'); const wait = node('group', 'Loading your playlists…'); m.append(wait);
    ask({ op: 'list', what: 'playlists' }).then(r => { if (!m.isConnected) return; wait.remove(); if (r?.error) title(r.error); for (const x of r?.items || []) item(x.name, () => choose(el, { name: x.name, uri: x.uri, ask: { op: 'open', uri: x.uri }, songs: [] }), el.src?.uri === x.uri); });
  }
  root.appendChild(m);
}
/** A skin's own <popup>: a menu of the lines its script put in. Choosing one sets selectedItem. */
function openMenu(el) {
  if (document.getElementById('drop')) { closeDrop(); return; } if (!el.items?.length) return;
  let X = el.get('left'), Y = el.get('top'); for (let e = el.parent; e && e.kind !== 'view'; e = e.parent) { X += e.get('left'); Y += e.get('top'); }
  const m = node('el list native menu'), W = view.size('width'), H = view.size('height'), w = Math.min(W, 170), h = Math.min(H, el.items.length * 20 + 8, 320); m.id = 'drop'; m.setAttribute('role', 'menu');
  m.style.cssText = `left:${Math.max(0, Math.min(W - w, X))}px;top:${Math.max(0, Math.min(H - h, Y))}px;width:${w}px;max-height:${h}px;z-index:99999;color:#000;font:12px Tahoma,sans-serif;background:#fff`;
  el.items.forEach((t, i) => { const b = node('item' + (toNum(el.p.selecteditem, -1) === i ? ' on' : ''), t, 'button'); b.setAttribute('role', 'menuitem'); b.onclick = e => { e.stopPropagation(); closeDrop(); S.lastInput = performance.now(); el.set('selecteditem', i); }; m.append(b); });
  root.appendChild(m);
}
/** The list's background as a solid colour, for parts that lie over the songs. */
function solidOf(el) { const b = getComputedStyle(el.dom).backgroundColor, m = b.match(/[\d.]+/g)?.map(Number) || []; if (m.length === 3 || m[3] === 1) return b; const f = rgb(el.p.foregroundcolor) || [255, 255, 255]; return f[0] * .3 + f[1] * .59 + f[2] * .11 > 128 ? '#101010' : '#f4f4f4'; }
/** Shows a playlist in the list. Where the skin hides the songs (only a drop-down), choosing one plays it, as in WMP. */
function choose(el, src) {
  if (el.p.playlistitemsvisible === false) { if (!src) return; if (src.uri) ask({ op: 'play', uri: src.uri, name: src.name }); else if (src.songs.length) playFrom(src, 0); else if (src.ask) loadSongs(src).then(() => playFrom(src, 0)); el.src = src; el.redraw(); return; }
  el.src = src; el.sel = null; el.sort = null; el.limit = 0; el.browsing = false; const box = el.dom.querySelector('.rows'); if (box) box.scrollTop = 0; el.redraw(); tick(); if (src?.ask && !src.songs.length) moreSongs(el);
}
const ask = req => new Promise(done => window.browseAsk({ ...req, id: 0 }, { browseReply: (i, data) => done(data) }));
async function loadSongs(src) {
  src.loading = true; const r = await ask({ ...src.ask, more: src.more || '' }) || {}; src.loading = false; src.more = r.more || null; src.context = r.context; src.note = r.error || r.note || '';
  src.songs.push(...(r.items || []).filter(x => x.kind === 'track').map(x => ({ title: x.name, artist: x.sub, album: x.albumName, dur: (x.ms || 0) / 1000, no: x.no, uri: x.uri, liked: x.liked, off: x.off })));
}
async function moreSongs(el) { const s = el.src; const p = loadSongs(s); el.redraw(); await p; if (el.src === s) { el.redraw(); tick(); } }
/** Plays a song of a shown playlist, with the rest of it following. */
function playFrom(src, i) {
  const q = src.songs[i]; if (!q?.uri || q.off) return;
  if (q.uri.startsWith('file:')) { const files = src.songs.filter(s => s.uri?.startsWith('file:')), k = files.indexOf(q), a = k < 450 ? 0 : k - 50; command('playLibrary', { uris: files.slice(a, a + 500).map(s => s.uri), at: k - a }); return; }
  const c = src.context || src.uri || ''; ask({ op: 'play', uri: q.uri, name: q.title, sub: q.artist, ...(/^spotify:(album|playlist):/.test(c) ? { context: c } : { uris: src.songs.slice(i, i + 50).map(s => s.uri).filter(u => u?.startsWith('spotify:')) }) });
}
// ---- songs queued from SMP can be dragged into another order, or taken out (× or Delete)
let listDrag = null;
const firstHeld = () => S.queue.findIndex(q => q.held);
function clearHeld() {
  const n = S.queue.filter(q => q.held).length; if (!n) return;
  S.queue = S.queue.filter(q => !q.held); S.cleared = { n, at: performance.now() }; command('clearHeld'); S.picked = null; redrawLists();
  setTimeout(() => { if (S.cleared && performance.now() - S.cleared.at >= 4900) { S.cleared = null; redrawLists(); } }, 5000);
}
function unqueue(i) { if (!S.queue[i]?.held) return; const at = i - firstHeld(); S.queue.splice(i, 1); command('removeHeld', { index: at }); S.picked = null; redrawLists(); }
function moveSelected(el, by) { const a = shownSongs(el), at = a.map((q, i) => el.sel?.has(keyOf(q)) ? i : -1).filter(i => i >= 0); if (by > 0) at.reverse(); const o = el.get('playlist'); for (const i of at) if (a[i + by]) o.moveItem(i, i + by); el.redraw(); }
/** Where a dragged song would go: before row k of the held ones (k = their count: after the last). */
function heldTarget(y) {
  const rows = [...listDrag.d.querySelectorAll('.row.held')]; let k = rows.length;
  for (let n = 0; n < rows.length; n++) { const b = rows[n].getBoundingClientRect(); if (y < b.top + b.height / 2) { k = n; break; } }
  return { rows, k };
}
window.addEventListener('pointermove', e => {
  if (!listDrag) return; if (!(e.buttons & 1)) { listDrag = null; return; }
  if (listDrag.to == null && Math.abs(e.clientY - listDrag.y) < 4) return;
  const { rows, k } = heldTarget(e.clientY), from = listDrag.from - firstHeld(); listDrag.to = k > from ? k - 1 : k;
  for (const r of rows) r.classList.remove('drop-above', 'drop-below', 'dragging'); listDrag.row.classList.add('dragging');
  if (k !== from && k !== from + 1) { if (k < rows.length) rows[k].classList.add('drop-above'); else rows[rows.length - 1].classList.add('drop-below'); }
  const b = listDrag.d.getBoundingClientRect(); if (e.clientY < b.top + 14) listDrag.d.scrollTop -= 8; else if (e.clientY > b.bottom - 14) listDrag.d.scrollTop += 8;
});
window.addEventListener('pointerup', () => {
  const g = listDrag; listDrag = null; if (!g || g.to == null) return;
  for (const r of g.d.querySelectorAll('.row.held')) r.classList.remove('drop-above', 'drop-below', 'dragging');
  const base = firstHeld(), from = g.from - base; if (g.to === from) return;
  const [q] = S.queue.splice(g.from, 1); S.queue.splice(base + g.to, 0, q); // shown at once; the app's answer follows
  command('moveHeld', { from, to: g.to }); redrawLists();
});
window.addEventListener('keydown', e => { if (e.key === 'Delete' && S.picked) { const i = S.queue.findIndex(q => q.held && q.uri === S.picked); if (i >= 0) unqueue(i); } });
// ---- likes: a heart on every song of a playlist, and one next to the song title while the mouse is over it
const HEART = '♥︎', HOLLOW = '♡︎';
function like(q) {
  if (!q?.uri || q.liked == null) return;
  q.liked = !q.liked; command('like', { uri: q.uri, on: q.liked }); // shown at once; the answer puts it right if Spotify refuses
  for (const o of [S.state, ...S.queue, ...all.flatMap(e => e.src?.songs || [])]) if (o !== q && o.uri === q.uri && o.liked != null) o.liked = q.liked;
  redrawLists(); showHeart();
}
/** The part of a text that can be seen, and where its own left and top edges are. */
function seenBox(el) {
  let X = 0, Y = 0; for (let e = el; e; e = e.parent) { if (!e.get('visible') || e.get('alphablend') < 40) return null; if (e.kind !== 'view') { X += e.get('left'); Y += e.get('top'); } }
  let l = X, t = Y, r = X + el.size('width'), b = Y + el.size('height'), x = X, y = Y;
  for (let e = el; e.parent; e = e.parent) { x -= e.get('left'); y -= e.get('top'); const q = e.parent; if (q.kind === 'view' || q.dom?.style.overflow === 'hidden') { l = Math.max(l, x); t = Math.max(t, y); r = Math.min(r, x + q.size('width')); b = Math.min(b, y + q.size('height')); } }
  return r > l && b > t ? { l, t, r, b, X, Y } : null;
}
function titleAt(x, y) {
  if (!S.hearts || S.state.liked == null || !hasTrack() || x < 0) return null; const title = lc(S.state.title);
  for (const el of all) {
    if (el.kind !== 'text' || !el.dom || !lc(String(el.get('value') ?? '')).includes(title)) continue;
    const b = seenBox(el); if (!b || x < b.l || y < b.t || x >= b.r || y >= b.b) continue;
    // many skins let clicks through their title, so first see what is below it: a like mustn't get in the way of seeking
    const through = el.p.passthrough, below = hit(view, x, y)?.el; if (through && /slider|custom/.test(below?.kind)) continue;
    el.p.passthrough = false;
    try {
      if (hit(view, x, y)?.el !== el) continue;
      const mid = b.t + Math.min(b.b - b.t, fontPx(el) * 1.3) / 2; while (b.r > b.l && hit(view, b.r - 1, mid)?.el !== el) b.r -= 2; // pictures often cover the ends
    } finally { el.p.passthrough = through; }
    return { el, b };
  }
  return null;
}
let hearted = null, heartedAt = null;
function showHeart() {
  let h = document.getElementById('heart'); const onIt = h && lastMove.target === h && hearted && S.hearts && S.state.liked != null && seenBox(hearted) && lc(String(hearted.get('value') ?? '')).includes(lc(S.state.title));
  const at = heartedAt = S.press || S.drag || S.resize ? null : onIt ? heartedAt : titleAt(lastMove.clientX, lastMove.clientY);
  if (hearted && hearted !== at?.el) { hearted.dom.style.maskImage = ''; hearted = null; }
  if (!at) { h?.remove(); return; }
  const { el, b } = at, px = fontPx(el), size = Math.max(10, Math.min(22, px * 1.15)), w = el.size('width'), words = measure(el), how = lc(el.p.justification || 'left');
  if (b.r - b.l < size * 3) { h?.remove(); return; }
  // after the words when there is room, else at the right edge with the words fading out before it
  let x = b.X + (how === 'center' ? (w + words) / 2 : how === 'right' ? w : words) + 3; const tight = el.p.wordwrap || x + size > b.r; if (tight) x = b.r - size;
  hearted = el; const cut = x - b.X; el.dom.style.maskImage = tight ? `linear-gradient(to right, #000 ${cut - 8}px, transparent ${cut - 1}px)` : '';
  if (!h) { h = document.createElement('div'); h.id = 'heart'; h.className = 'like'; root.appendChild(h); requestAnimationFrame(() => h.classList.add('in')); }
  h.textContent = S.state.liked ? HEART : HOLLOW; h.title = S.state.liked ? 'Remove from Liked Songs' : 'Add to Liked Songs'; h.dataset.i = 0;
  h.style.cssText = `left:${x}px;top:${b.t}px;width:${size}px;height:${b.b - b.t}px;line-height:${Math.min(b.b - b.t, px * 1.3)}px;font-size:${size * 0.95}px;color:${getComputedStyle(el.dom).color}`;
}
/** Asks for a fresh list while one is on screen, as songs queued in Spotify itself don't announce themselves. */
function watchQueue(hover) {
  const at = performance.now(); if (at - (S.queueAsked ?? -1e9) < (hover ? 8000 : 30000) || !(hover || S.state.playing)) return;
  if (hover || document.getElementById('pop') || all.some(e => e.kind === 'list' && e.tag !== 'listbox' && e.box)) { S.queueAsked = at; host({ t: 'queueWatched' }); }
}
function drawList(el) {
  const d = el.dom, s = d.style, p = el.p, box = el.tag === 'listbox', set = (k, v) => v ? s.setProperty(k, v) : s.removeProperty(k);
  s.color = color(p.foregroundcolor) || (box ? '#000' : '#fff'); s.backgroundColor = color(p.backgroundcolor) || (p.backgroundimage ? 'transparent' : box ? '#fff' : '#000');
  s.fontSize = (p.fontsize ? fontPx(el) : 11 * (S.text ?? 1)) + 'px'; // rows follow the text size, so their height does too
  const face = String(p.fontface || p.fonttype || '').replace(/["\\]/g, ''); s.fontFamily = face ? `"${face}", Tahoma, "Segoe UI", sans-serif` : ''; s.fontWeight = /bold/i.test(p.fontstyle || '') ? 'bold' : ''; s.fontStyle = /italic/i.test(p.fontstyle || '') ? 'italic' : '';
  notePalette();
  if (lc(p.backgroundimage || '') === 'gradient') s.backgroundImage = `linear-gradient(${color(p.backgroundcolor) || '#000'},${color(p.statuscolor) || color(p.backgroundcolor) || '#000'})`;
  else { const b = image(p.backgroundimage), z = !box && stripesOf(b); el.stripes = z; if (z) { s.backgroundImage = ''; s.backgroundColor = z[0]; } else s.backgroundImage = b ? `url(${b.url ??= b.c.toDataURL()})` : ''; }
  // the skin's colours for the song playing, songs that can't be played, and the selected ones
  set('--now', color(p.itemplayingcolor)); set('--nowb', color(p.itemplayingbackgroundcolor)); set('--off', color(p.disableditemcolor)); d.classList.toggle('offcol', !!color(p.disableditemcolor));
  const sc = color(p.itemselectedcolor), sb = color(p.itemselectedbackgroundcolor); set('--sel', sc); set('--selb', sb); set('--lost', color(p.itemselectedfocuslostcolor) || sc); set('--lostb', color(p.itemselectedbackgroundfocuslostcolor) || sb); d.classList.toggle('selcol', !!(sc || sb));
  const w = el.size('width'), h = el.size('height'), bare = !box && p.playlistitemsvisible === false, tiny = !box && !bare && h < 48; s.cursor = tiny ? 'pointer' : '';
  d.onclick = tiny ? () => popList(el) : null;
  const big = !box && !tiny && !bare && w >= 220 && h >= 150; if (!big || el.browsing === 'lib' && S.tabs?.local === false || el.browsing === 'spotify' && S.tabs?.browse === false) el.browsing = false;
  d.classList.toggle('browsing', !!el.browsing);
  if (el.browsing && d.querySelector('iframe')?.dataset.mode === el.browsing) { browseColours(el, d.querySelector('iframe')); return; } // browsing goes on undisturbed while the queue changes; colours follow the skin's
  const top = d.querySelector('.rows')?.scrollTop || 0; d.textContent = '';
  if (box) {
    const rows = node('rows'); (el.items || []).forEach((t, i) => { const r = node('row one'); r.append(node('t', t, 'span')); r.onclick = () => { el.set('selecteditem', i); el.redraw(); }; if (toNum(p.selecteditem, -1) === i) r.style.background = 'rgba(128,128,128,.45)'; rows.append(r); });
    d.append(rows); rows.scrollTop = top; return;
  }
  const drop = p.dropdownvisible !== false;
  if (tiny) { const t = node('head', '▾ ' + dropName(el)); if (drop) dropBack(el, t); d.append(t); return; }
  if (bare) { const t = node('head dropbar'); t.append(dropButton(el)); dropBack(el, t); d.append(t); return; }
  if (big) { // three tabs: what's playing next, the whole of Spotify, and your own music
    const t = node('head tabs'); t.setAttribute('role', 'tablist'); d.append(t);
    for (const [name, on] of [['Up next', ''], ['Browse', 'spotify'], ['Local', 'lib']]) {
      if (on === 'spotify' && S.tabs?.browse === false || on === 'lib' && S.tabs?.local === false) continue;
      const b = node('', name, 'button'); b.setAttribute('role', 'tab'); b.setAttribute('aria-selected', String((el.browsing || '') === on && (!!on || !el.src)));
      b.title = on === 'lib' ? 'Your own music files' : on ? 'Spotify: your library and search' : 'What plays next';
      b.onclick = e => { e.stopPropagation(); if (!on && el.src) choose(el, null); else if ((el.browsing || '') !== on) { el.browsing = on; el.redraw(); } }; b.onpointerdown = e => e.stopPropagation(); t.append(b);
    }
    if (!el.browsing) if (drop) { const b = dropButton(el); dropBack(el, b); t.append(b); } else t.append(node('src', dropName(el), 'span'));
    else {
      const f = document.createElement('iframe'); f.title = el.browsing === 'lib' ? 'Your music' : 'Spotify browser'; f.dataset.mode = el.browsing;
      // the playlist's own colours; with a background picture the page is see-through, so the picture stays
      const cs = getComputedStyle(d), q = new URLSearchParams({ fg: cs.color, bg: cs.backgroundColor, see: s.backgroundImage ? 1 : 0, fs: Math.max(10, Math.min(14, (parseFloat(cs.fontSize) || 11) / (S.text ?? 1))), text: S.text ?? 1 }); // the page grows by the text size itself
      if (el.browsing === 'lib') q.set('lib', '1');
      f.dataset.pal = palette(d).join('|'); f.src = '/engine/browse.html?' + q; f.setAttribute('allowtransparency', 'true'); d.append(f); return;
    }
  } else if (drop) { const t = node('head dropbar'); t.append(dropButton(el)); dropBack(el, t); d.append(t); }
  const rows = node('rows'); rows.style.setProperty('--solid', solidOf(el)); d.append(rows); songRows(el, rows, w);
  if ((p.leftstatus || p.rightstatus) && h >= 90) { const t = node('status'); t.style.backgroundColor = color(p.statuscolor) || ''; t.style.color = color(p.statustextcolor) || ''; t.append(node('', '', 'span'), node('', '', 'span')); d.append(t); statusLine(el); }
  rows.scrollTop = top;
}

/**
 * The look the Spotify browser window takes from this skin: its playlist's text and background colours, font and background
 * picture; with no playlist, the colour of its texts. Told to the app whenever it changes.
 */
function skinPalette() {
  const l = all.find(e => e.kind === 'list' && e.dom && e.tag !== 'listbox') || all.find(e => e.kind === 'list' && e.dom);
  if (l) { const cs = getComputedStyle(l.dom), img = l.dom.style.backgroundImage; return { fg: cs.color, bg: cs.backgroundColor, font: cs.fontFamily, img: img ? img.replace(/^url\(["']?|["']?\)$/g, '') : '' }; }
  const t = all.find(e => e.kind === 'text' && e.p.foregroundcolor && e.dom && e.get('visible')) || all.find(e => e.kind === 'text' && e.dom && e.get('visible'));
  if (!t) return null; const cs = getComputedStyle(t.dom);
  return { fg: cs.color, bg: '', font: cs.fontFamily, img: '' };
}
window.skinPalette = () => skinPalette(); // for tests
let paletteDue = false;
function notePalette() {
  if (paletteDue || S.closing) return; paletteDue = true;
  setTimeout(() => { paletteDue = false; let p = null; try { p = skinPalette(); } catch (e) { logOnce('palette: ' + e); } const k = JSON.stringify(p); if (p && k !== S.palette) { S.palette = k; host({ t: 'palette', p }); } }, 50);
}
/** The colours the Browse tab takes from its playlist: text, background, and whether a picture shows through. */
const palette = d => { const cs = getComputedStyle(d); return [cs.color, cs.backgroundColor, d.style.backgroundImage ? 1 : 0]; };
/** When a skin changes its playlist's colours (colour options, scripts), the Browse tab inside takes them at once. */
function browseColours(el, f) {
  const p = palette(el.dom), k = p.join('|'); if (f.dataset.pal === k) return; f.dataset.pal = k;
  try { f.contentWindow.setColors?.(...p); } catch { }
}
/** Browse inside a playlist tucks its bars away while scrolling down; the tabs above it go too. */
window.browseTucked = on => { for (const t of document.querySelectorAll('.list.browsing .tabs')) t.classList.toggle('tucked', on); };
/** In WMP a playlist was a window of its own, so it was always in front of the skin's pictures, whatever its zIndex. */
let listsDue = false;
function placeLists() { if (S.drawing && !listsDue) { listsDue = true; queueMicrotask(() => { listsDue = false; layLists(); }); } }
function layLists() {
  for (const el of all) if (el.kind === 'list' && el.dom) {
    if (el.dom.parentNode !== root) root.appendChild(el.dom);
    let X = 0, Y = 0, seen = true, alpha = 1; for (let e = el; e; e = e.parent) { if (!e.get('visible')) seen = false; alpha *= Math.max(0, Math.min(255, e.get('alphablend'))) / 255; if (e.kind !== 'view') { X += e.get('left'); Y += e.get('top'); } }
    const w = el.size('width'), h = el.size('height'); let l = X, t = Y, r = X + w, b = Y + h, x = X, y = Y;
    for (let e = el; e.parent; e = e.parent) { x -= e.get('left'); y -= e.get('top'); const q = e.parent; if (q.dom?.style.overflow === 'hidden') { l = Math.max(l, x); t = Math.max(t, y); r = Math.min(r, x + q.size('width')); b = Math.min(b, y + q.size('height')); } }
    el.box = seen && alpha > 0.1 && r > l && b > t ? { l, t, r, b, X, Y } : null;
    const s = el.dom.style; s.left = X + 'px'; s.top = Y + 'px'; s.zIndex = 9000; s.opacity = alpha; s.display = el.box ? '' : 'none';
    s.clipPath = l > X || t > Y || r < X + w || b < Y + h ? `inset(${t - Y}px ${X + w - r}px ${Y + h - b}px ${l - X}px)` : '';
  }
}

/** Some skins only have room for a one-line playlist, which WMP opened as a drop-down. */
function popList(el) {
  const old = document.getElementById('pop'); if (old) { old.remove(); return; } if (performance.now() - (S.popClosed || -1e9) < 400) return;
  const d = document.createElement('div'); d.id = 'pop'; d.className = 'el list native'; const W = view.size('width'), H = view.size('height'); let X = 0, Y = 0; for (let e = el; e && e.kind !== 'view'; e = e.parent) { X += e.get('left'); Y += e.get('top'); }
  const w = Math.min(W, Math.max(200, el.size('width'))), h = Math.min(H, 170), below = Y + el.size('height');
  d.style.cssText = `left:${Math.max(0, Math.min(X, W - w))}px;top:${below + h <= H ? below : Math.max(0, Y - h)}px;width:${w}px;height:${h}px;z-index:99999;color:${getComputedStyle(el.dom).color};background:${solidOf(el)};border:1px solid #777`;
  for (const v of ['--now', '--nowb', '--off', '--sel', '--selb', '--lost', '--lostb']) d.style.setProperty(v, el.dom.style.getPropertyValue(v)); S.popEl = el; root.appendChild(d); fillPop(d); watchQueue(true);
}
function fillPop(d) { const top = d.querySelector('.rows')?.scrollTop || 0; d.textContent = ''; const r = node('rows'); d.append(r); songRows(S.popEl, r, d.clientWidth, true); r.scrollTop = top; }
function redrawLists() { for (const el of all) if (el.kind === 'list') el.redraw(); const pop = document.getElementById('pop'); if (pop) fillPop(pop); }

// ---------------------------------------------------------------- mouse and keyboard
const eventObject = e => com('event', { keyCode: e.keyCode || 0, x: e.clientX || 0, y: e.clientY || 0, clientX: e.clientX || 0, clientY: e.clientY || 0, offsetX: e.clientX || 0, offsetY: e.clientY || 0, screenX: e.screenX || 0, screenY: e.screenY || 0, screenWidth: screen.width, screenHeight: screen.height, button: e.button === 2 ? 2 : 1, shiftKey: !!e.shiftKey, ctrlKey: !!e.ctrlKey, altKey: !!e.altKey, srcElement: nothing });
/** Finds what is really under the mouse, ignoring see-through pixels. Buttons that are always off are only pictures, so what is below them wins. */
let decor = null, faint = null, inert = null;
/**
 * WMP's rules: a button gets clicks on its see-through parts too, only clippingColor takes parts away. Here such a press goes first to
 * a control that can be seen there, and to the see-through button when there is none. The same for controls marked passThrough.
 */
function hit(el, x, y) {
  if (el.kind !== 'view') return hitIn(el, x, y);
  decor = faint = inert = null; const r = hitIn(el, x, y); return r && answers(r.el) ? r : faint || inert || r || decor;
}
const isControl = el => el.kind === 'slider' || el.kind === 'custom' || el.kind === 'part' || el.kind === 'list' || el.kind === 'edit', answers = el => isControl(el) || (el.kind !== 'view' && !!clickable(el));
/** True while looking for any visible part, "passThrough" or not: pressing such a part moves the window, as in WMP. */
let seeThrough = false;
function hitIn(el, x, y) {
  const through = el.p.passthrough && !seeThrough;
  if (!el.dom || !el.get('visible') || (el.kind === 'video' && el.shared)) return null;
  if (el.kind === 'view') { for (const e of all) if (e.kind === 'list' && e.box && x >= e.box.l && y >= e.box.t && x < e.box.r && y < e.box.b) return { el: e, x: x - e.box.X, y: y - e.box.Y }; }
  else { if (el.kind === 'list') return null; x -= el.get('left'); y -= el.get('top'); }
  const w = el.size('width'), h = el.size('height'), inside = x >= 0 && y >= 0 && x < w && y < h, found = (e = el) => ({ el: e, x, y });
  if (el.kind === 'view' || el.kind === 'subview') {
    if (el.dom.style.overflow === 'hidden' && !inside) return null;
    if (el.mask && !el.mask.a(x, y)) return null;
    const kids = el.kids.filter(k => k.dom).map((k, i) => k.overPicture && (!clickable(k) || k.buttonsOn()) ? { k, z: 0, i: -1 } : { k, z: k.order(), i }).sort((a, b) => b.z - a.z || b.i - a.i);
    const take = r => r && (!through || answers(r.el)) ? r : null; // what only decorates a passThrough panel lets clicks through as well
    for (const o of kids) if (o.z >= 0) { const r = take(hit(o.k, x, y)); if (r) return r; }
    const b = el.background(); if (!through && inside && b && (el.p.backgroundtiled ? b.a(x % b.w, y % b.h) : b.a(x, y))) return found();
    for (const o of kids) if (o.z < 0) { const r = take(hit(o.k, x, y)); if (r) return r; }
    return !through && inside && color(el.p.backgroundcolor) ? found() : null;
  }
  if (!inside) return null;
  if (through) { if ((el.kind === 'slider' || (el.kind === 'custom' && sliderValueAt(el, x, y) !== null) || (el.kind === 'button' && clickable(el) && el.uncut(x, y)))) faint ??= found(); return null; }
  switch (el.kind) {
    case 'button': if (!el.uncut(x, y)) return null; if (!el.img('image')?.a(x, y)) { if (clickable(el) && el.get('enabled')) faint ??= found(); return null; } if (el.p.enabled === false && !el.action && !el.ev.onclick && !el.late.some(l => l[0] === 'enabled')) { decor ??= found(); return null; } return found();
    case 'group': { if (!el.uncut(x, y)) return null; for (const q of groupParts(el)) if (x < q.d.width && y < q.d.height && q.el.get('visible') && q.d.data[((y | 0) * q.d.width + (x | 0)) * 4 + 3]) return found(q.el); return el.p.showbackground && el.img('image')?.a(x, y) ? found() : null; }
    case 'custom': return sliderValueAt(el, x, y) !== null ? found() : null;
    case 'text': if (el.get('value') === '') return null; if (seeThrough || clickable(el) || el.ev.onmouseup || el.ev.ondblclick) return found(); inert ??= found(); return null; // words that do nothing let clicks through to a button or slider they lie on
    default: return el.mask && !el.mask.a(x, y) ? null : found(); // a visualiser or video cut to a shape
  }
}
/** For tests: how evenly pictures change on screen over the next ms, and whether anything goes blank in between. */
function watchFrames(ms) {
  const t0 = performance.now(), seen = new Map(), els = all.filter(e => e.dom), out = window.frames_ = { changes: 0, blanks: 0, gap: 0, refresh: 0, by: {} }; let last = t0;
  const step = () => {
    const now = performance.now(); out.refresh = Math.max(out.refresh, Math.round(now - last)); last = now;
    for (const e of els) {
      const name = e.p.backgroundimage || e.p.image; if (!name || !e.get('visible') || !files.has(base(name))) continue;
      const im = e.kind === 'button' ? e.img('image') : e.kind === 'subview' ? e.background() : undefined; if (im === undefined) continue; const now2 = e.an?.im || im;
      if (!now2) { out.blanks++; continue; } const b = seen.get(e); if (b && b.im !== now2) { const r = out.by[e.id || e.tag] ??= { n: 0, gap: 0 }; r.n++; if (b.n) r.gap = Math.max(r.gap, Math.round(now - b.t)); seen.set(e, { im: now2, t: now, n: 1 }); out.changes++; } else if (!b) seen.set(e, { im: now2, t: now, n: 0 });
    }
    if (now - t0 < ms) requestAnimationFrame(step);
  };
  requestAnimationFrame(step); return 'watching';
}
/** For tests: a point where the mouse reaches this element; for sliders, one close to the given fraction. */
function spot(el, f) {
  if (typeof el === 'string' && el[0] === '~') { // "~mute": the first reachable control that has to do with muting
    const re = new RegExp(el.slice(1), 'i'); for (const e of all) if (/button|group|part|slider|custom/.test(e.kind) && re.test([e.id, e.tag, e.ev.onclick, e.ev.onmouseup, e.ev.ondragend, e.ev.value_onchange].join(' ')) && (f === undefined) === !/slider|custom/.test(e.kind)) { const p = spot(e, f); if (p) return p; } return null; }
  if (typeof el === 'string') el = ids.get(el) || ids.get(lc(el)); const W = view.size('width'), H = view.size('height'); let best = null, gap = 9;
  for (let y = 1; y < H; y += 2) for (let x = 1; x < W; x += 2) { const r = hit(view, x, y); if (r?.el !== el) continue; if (f === undefined) { const n = [[2, 0], [-2, 0], [0, 2], [0, -2]].filter(([a, b]) => hit(view, x + a, y + b)?.el === el).length; if (n === 4) return [x, y]; best ??= [x, y]; continue; }
    const v = sliderValueAt(el, r.x, r.y); if (v === null) continue; const a = el.get('min'), z = el.get('max'), d = Math.abs((v - a) / (z - a) - f); if (d < gap) { gap = d; best = [x, y]; } }
  return best;
}
const DRAGS_WINDOW = new Set(['view', 'subview', 'text', 'effects', 'video', 'group']);
const clickable = el => el.ev.onclick || el.ev.onmousedown || el.action;
const tipOf = el => { const t = String((el.p.down && el.p.downtooltip) || el.p.uptooltip || el.p.tooltip || ''); return (el.kind === 'slider' || el.kind === 'custom') && el.eqSlider ? (t ? t + '\n' : '') + 'Equaliser for your own files; it can\'t change Spotify' : t; };
const showTip = el => window.skinTip?.(el, el ? tipOf(el) : ''); // shown by the window, next to the mouse (tips.js, WebTips.cs)
const redrawPart = el => el && (el.kind === 'part' ? el.parent : el).redraw();
const CURSORS = { hand: 'pointer', arrow: 'default', ibeam: 'text', sizenwse: 'nwse-resize', sizenesw: 'nesw-resize', sizewe: 'ew-resize', sizens: 'ns-resize', sizeall: 'move', cross: 'crosshair', help: 'help', no: 'not-allowed', wait: 'wait' };
function setHover(el, e) {
  if (S.hover !== el) { const old = S.hover; S.hover = el; redrawPart(old); redrawPart(el); if (old) old.fire('onmouseout', { event: eventObject(e) }); if (el) el.fire('onmouseover', { event: eventObject(e) }); }
  else if (el) el.fire('onmousemove', { event: eventObject(e) });
  showTip(el); document.body.style.cursor = el ? CURSORS[lc(el.p.cursor || (el.kind === 'part' && el.parent.p.cursor) || '')] || (el.ev.onclick && el.kind === 'text' ? 'pointer' : 'default') : 'default';
}
let lastMove = { clientX: -1, clientY: -1 }, sliding = false;
const rehover = () => queueMicrotask(() => { if (!S.press && view) setHover(hit(view, lastMove.clientX, lastMove.clientY)?.el || null, lastMove); });
function dragSlider(e) {
  const d = S.drag, x = e.clientX - d.ox, y = e.clientY - d.oy; let v = sliderValueAt(d.el, x, y);
  // the mouse may wander off a curved slider: use the nearest point on it, but never leap from one end to the other
  if (v === null && d.el.kind === 'custom') for (let r = 3; r <= 60 && v === null; r += 3) for (let i = 0; i < 24 && v === null; i++) v = sliderValueAt(d.el, x + r * Math.cos(i * Math.PI / 12), y + r * Math.sin(i * Math.PI / 12));
  if (v === null) return; const span = Math.abs(d.el.get('max') - d.el.get('min')); if (d.el.kind === 'custom' && d.last !== undefined && Math.abs(v - d.last) > span * 0.6) return; d.last = v;
  S.lastInput = performance.now(); sliding = true; try { d.el.set('value', v); } finally { sliding = false; } d.el.redraw(); d.el.fire('onpositionchange', { event: eventObject(e) }); showTip(d.el);
}
/**
 * Double-clicks are recognised here, because the browser misses most of them: WebView2's WPF control passes on the second press
 * twice, so the click count goes 1, 3. Songs are compared by address, as the list may be drawn again between the two clicks.
 */
/** The song under the mouse in a playlist, and the list it is in. */
function songAt(t) { const r = t.closest?.('.row[data-i]'), d = r?.closest('.list'); if (!r) return null; const el = d.id === 'pop' ? S.popEl : all.find(e => e.dom === d), q = el && shownSongs(el)[+r.dataset.i]; return q ? { el, q, i: +r.dataset.i } : null; }
let lastPress = null, pressedAt = -1e9, playedAt = -1e9;
function secondPress(e) {
  const song = songAt(e.target), i = song ? song.i : -1, what = song ? song.q.uri || 'song ' + i : hit(view, e.clientX, e.clientY)?.el;
  const p = lastPress, again = !!p && !!what && p.what === what && e.timeStamp - p.at < 600 && (song || Math.hypot(e.clientX - p.x, e.clientY - p.y) < 8);
  lastPress = again ? null : { what, at: e.timeStamp, x: e.clientX, y: e.clientY };
  if (song && e.timeStamp - playedAt < 900) { lastPress = null; return false; } // still clicking after it started: the list has just moved up
  if (again && song) { playedAt = e.timeStamp; log(`double-click on song ${i}`); if (song.el.src) playFrom(song.el.src, i); else if (!song.q.off) playSong(i); document.getElementById('pop')?.remove(); return true; }
  if (again) S.double = what;
  return false;
}
window.addEventListener('pointerdown', e => {
  if (e.button === 0 && e.timeStamp - pressedAt < 15) { e.stopImmediatePropagation(); return; } // the same press once more
  if (e.button === 0) pressedAt = e.timeStamp;
  if (!S.ready) return; S.lastInput = performance.now(); lastMove = e; S.double = null;
  if (S.resize?.native) { e.preventDefault(); e.stopImmediatePropagation(); return; } // the click that ends a resize from the menu
  if (e.button === 0 && S.edge) { e.preventDefault(); e.stopImmediatePropagation(); beginEdge(S.edge); return; }
  const heart = e.button === 0 && e.target.closest?.('.like'); if (heart) { e.preventDefault(); e.stopImmediatePropagation(); lastPress = null; like(songAt(heart)?.q || S.state); return; }
  const inList = e.target.closest?.('.list'); for (const l of document.querySelectorAll('.list')) l.classList.toggle('has', l === inList);
  if (e.target.closest?.('#drop')) return; closeDrop();
  if (e.button === 0 && secondPress(e)) return;
  if (e.target.closest?.('#pop')) return; const pop = document.getElementById('pop'); if (pop) { pop.remove(); S.popClosed = performance.now(); }
  if (e.button === 2) { const r = e.target.closest?.('.row.held[data-i]'); host(r ? { t: 'menu', held: +r.dataset.i - 1 - firstHeld() } : { t: 'menu' }); return; } if (e.button !== 0) return;
  const r = hit(view, e.clientX, e.clientY), el = r?.el; if (el && (el.kind === 'list' || el.kind === 'edit') && e.target.closest?.('.native')) { S.focus = el; return; }
  e.preventDefault();
  if (!el) { seeThrough = true; try { if (hit(view, e.clientX, e.clientY)) host({ t: 'drag' }); } finally { seeThrough = false; } return; } // only "passThrough" parts here
  try { root.setPointerCapture(e.pointerId); } catch { } setHover(el, e); S.focus = el;
  if (el.get('enabled')) {
    S.press = el; el.state = 'down'; redrawPart(el); el.fire('onmousedown', { event: eventObject(e) }); if (S.resize) return;
    if ((el.kind === 'slider' || el.kind === 'custom') && (el.tag !== 'progressbar' || /currentposition/i.test(Object.values(el.ev).join()))) { S.drag = { el, ox: e.clientX - r.x, oy: e.clientY - r.y }; el.fire('ondragbegin', { event: eventObject(e) }); dragSlider(e); return; }
  }
  if (DRAGS_WINDOW.has(el.kind) && !clickable(el)) { S.press = null; el.state = 'up'; host({ t: 'drag' }); }
}, true);
window.addEventListener('pointermove', e => {
  if (!S.ready) return; lastMove = e; showEdge(edgeAt(e)); if (S.resize?.native) return; if (S.resize) { const r = S.resize; r.e = e; if (!r.busy) { r.busy = true; onFrame(() => { r.busy = false; if (S.resize === r) doResize(r.e); }); } return; } if (S.drag) { dragSlider(e); return; }
  const r = hit(view, e.clientX, e.clientY)?.el || null; setHover(S.press && r !== S.press ? null : r, e); if (r?.kind === 'list') watchQueue(true); showHeart();
}, true);
function release(e, click) {
  const el = S.press, d = S.drag; if (S.resize) { doResize(e); host({ t: 'resizing', on: false }); } const sized = S.resize; S.press = S.drag = S.resize = null; if (sized) reshape(); if (!el) return; S.lastInput = performance.now(); const ev = { event: eventObject(e) };
  el.state = 'up'; if (d) { el.heldUntil = performance.now() + 900; el.fire('ondragend', ev); }
  el.fire('onmouseup', ev);
  if (click && !d && hit(view, e.clientX, e.clientY)?.el === el) {
    if (el.get('sticky')) el.set('down', !el.get('down'), true);
    const code = el.ev.onclick || ''; el.fire('onclick', ev); if (el.action && !/player\s*\.\s*controls/i.test(code)) command(el.action);
  }
  redrawPart(el); rehover();
}
window.addEventListener('pointerup', e => { if (e.button === 0) release(e, true); }, true);
window.addEventListener('pointercancel', e => release(e, false), true);
document.documentElement.addEventListener('pointerleave', e => { if (!S.press && S.ready) { lastMove = { clientX: -1, clientY: -1 }; setHover(null, e); showHeart(); } });
window.addEventListener('click', e => { const el = S.double; S.double = null; if (S.ready && el) el.fire('ondblclick', { event: eventObject(e) }); });
window.addEventListener('contextmenu', e => e.preventDefault());
window.addEventListener('blur', () => { for (const l of document.querySelectorAll('.list.has')) l.classList.remove('has'); closeDrop(); });
window.addEventListener('wheel', e => { if (e.ctrlKey) { e.preventDefault(); if (e.deltaY) host({ t: 'zoomStep', by: e.deltaY < 0 ? 1 : -1 }); } }, { passive: false, capture: true });
window.addEventListener('dragstart', e => e.preventDefault());
function key(name, e, code) {
  if (!S.ready) return; S.lastInput = performance.now();
  const ev = { event: eventObject({ shiftKey: e.shiftKey, ctrlKey: e.ctrlKey, altKey: e.altKey, clientX: lastMove.clientX, clientY: lastMove.clientY, keyCode: code }) };
  if (S.focus && S.focus !== view && S.focus.fire(name, ev)) return; view.fire(name, ev);
}
window.addEventListener('keydown', e => { key('onkeydown', e, e.keyCode); if (e.key.length === 1 || e.key === 'Enter' || e.key === 'Escape') key('onkeypress', e, e.key.length === 1 ? e.key.charCodeAt(0) : e.keyCode); });
window.addEventListener('keyup', e => key('onkeyup', e, e.keyCode));

// ---------------------------------------------------------------- view: resize, timer, close
// ---- every window can be resized: by its right or bottom edge. One WMP made resizable gets a new layout; any other is scaled.
const EDGE = 6, CORNER = 14; // corners are easier to catch
function edgeAt(e) {
  if (S.press || S.drag || S.resize || e.buttons || !view || S.init?.test && !S.edges) return '';
  const w = view.size('width'), h = view.size('height'), x = e.clientX, y = e.clientY;
  if (x < -1 || y < -1 || x > w + 1 || y > h + 1) return '';
  const near = (v, size, d) => v <= d ? -1 : v >= size - d ? 1 : 0;
  let cx = near(x, w, CORNER), cy = near(y, h, CORNER);
  if (!(cx && cy)) { cx = near(x, w, EDGE); cy = near(y, h, EDGE); if (cx && cy) { /* tiny window */ } else if (cx) cy = 0; else if (cy) cx = 0; else return ''; }
  const on = hit(view, x, y)?.el; if (on && on.kind !== 'subview' && on !== view) return ''; // a button at the edge keeps its clicks
  return (cy < 0 ? 'top' : cy > 0 ? 'bottom' : '') + (cx < 0 ? 'left' : cx > 0 ? 'right' : '');
}
const EDGE_CURSORS = { right: 'e', left: 'e', top: 's', bottom: 's', bottomright: 'se', topleft: 'se', topright: 'ne', bottomleft: 'ne' };
function showEdge(dir) {
  if (S.edge === dir) return; S.edge = dir; const c = document.documentElement.classList, k = EDGE_CURSORS[dir] || '';
  for (const n of ['se', 'ne', 'e', 's']) c.toggle('edge-' + n, k === n);
}
function beginEdge(dir, click) {
  showEdge('');
  if (view.get('resizable')) { startResize(dir, click); return; }
  host({ t: 'resizing', on: true, click: !!click }); S.resize = { scale: true, dir, x: lastMove.screenX, y: lastMove.screenY, w: view.size('width'), h: view.size('height'), z0: S.zoom };
}
/** Scales the window with the mouse, keeping its shape: the further of the two edges leads. */
function doScale(e) {
  const r = S.resize, px = r.px ?? (e.screenX - r.x) * S.zoom, py = r.py ?? (e.screenY - r.y) * S.zoom, W = r.w * r.z0, H = r.h * r.z0;
  const fx = r.dir.includes('right') ? (W + px) / W : r.dir.includes('left') ? (W - px) / W : 0, fy = r.dir.includes('bottom') ? (H + py) / H : r.dir.includes('top') ? (H - py) / H : 0;
  const z = Math.min(4, Math.max(0.25, r.z0 * Math.max(fx, fy, 0.05))); if (Math.abs(z - (r.sent ?? r.z0)) < 0.004) return;
  r.sent = z; host({ t: 'scale', z, dir: r.dir }); // from the left or top: the app keeps the other side where it is
}
function startResize(dir, click) { host({ t: 'resizing', on: true, click: !!click }); S.resize = { dir: lc(dir), x: lastMove.screenX, y: lastMove.screenY, w: view.size('width'), h: view.size('height') }; }
/** Skins lay out some of their tiles in onResize, so it also has to come when a script changes the size. */
let resizeDue = false, inResize = false;
function resizeEvent() { if (!S.ready || S.resize || resizeDue || inResize) return; resizeDue = true; queueMicrotask(() => { resizeDue = false; inResize = true; try { view.fire('onresize'); } finally { inResize = false; } }); }
function doResize(e) {
  if (S.resize.scale) return doScale(e);
  const r = S.resize, dx = (e.screenX - r.x) / S.zoom, dy = (e.screenY - r.y) / S.zoom; let w = r.w, h = r.h;
  if (r.dir.includes('right')) w += dx; if (r.dir.includes('left')) w -= dx; if (r.dir.includes('bottom')) h += dy; if (r.dir.includes('top')) h -= dy;
  w = Math.max(w, view.get('minwidth') || 60); h = Math.max(h, view.get('minheight') || 40); if (view.p.maxwidth) w = Math.min(w, view.p.maxwidth); if (view.p.maxheight) h = Math.min(h, view.p.maxheight);
  const left = r.dir.includes('left'), top = r.dir.includes('top'); if (left || top) host({ t: 'moveBy', x: left ? view.size('width') - w : 0, y: top ? view.size('height') - h : 0 });
  view.set('width', w); view.set('height', h); view.fire('onresize'); refreshBindings();
}
let timer = 0;
function startTimer() { clearInterval(timer); const ms = view.get('timerinterval'); if (ms > 0 && view.ev.ontimer) timer = setInterval(() => view.fire('ontimer'), Math.max(30, ms)); }
function closeView() { if (S.closing) return; S.closing = true; clearInterval(timer); view?.fire('onclose'); host({ t: 'closed' }); }

// ---------------------------------------------------------------- live values
function tick() {
  if (!S.ready) return; watchQueue(false); refreshBindings(); if (far.mine.length) farReport();
  for (const w of watchers) { let v; try { v = w.f(); } catch { continue; } if (v !== w.last) { const old = w.last; w.last = v; w.el.fire(w.ev, { NewState: v, OldState: old }); } }
}
/** Works out every "jscript:" and "wmpprop:" value again. Also straight after each resize step, so edges follow at once. */
function followsParent(el, k, code) {
  if ((el.kind !== 'effects' && el.kind !== 'video') || !/^(width|height)$/.test(k) || !el.parent) return false;
  const m = /^\s*([\w$]+)\s*\.\s*(width|height)\s*;?\s*$/i.exec(code); return !!m && lc(m[2]) === k && lc(m[1]) === lc(el.parent.id);
}
function refreshBindings() {
  for (const b of bindings) {
    if (b.k === 'value' && b.el.held()) continue;
    let v; try { v = plain(b.f()); } catch (e) { logOnce(`${b.el.tag} ${b.k}: ${e.message}`); continue; }
    if (v !== b.last) { b.last = v; b.el.set(b.k, v); }
  }
}
const trackKey = () => S.state.title + '|' + S.state.artist + '|' + S.state.album;
const WATCH = { playstatechange: playState, openstatechange: trackKey, modechange: () => S.state.shuffle + '|' + S.state.loop, mediachange: trackKey, currentplaylistchange: () => S.state.album, currentitemchange: trackKey, statuschange: () => player.status,
  'player.openstate_onchange': trackKey, 'player.currentmedia_onchange': trackKey, 'player.currentplaylist_onchange': () => trackKey() + S.queue.map(q => q.uri).join(), 'controls.currentitem_onchange': trackKey, 'controls.currentposition_onchange': () => Math.floor(pos() * 4) };
function watch(el) {
  if (el.kind === 'list' && el.ev.playlist_onchange) { const f = () => el.src ? 'chosen ' + el.src.name + el.src.songs.length : sourceName(); watchers.push({ el, ev: 'playlist_onchange', f, last: f() }); }
  const get = DATA_TAGS[el.tag]; if (!get) return;
  for (const ev of Object.keys(el.ev)) {
    let f = WATCH[el.tag + '.' + ev] || WATCH[ev]; const m = /^(.*)_onchange$/.exec(ev);
    if (!f && m) f = () => { const v = get()[m[1]]; return typeof v === 'function' ? null : plain(v); };
    if (f) watchers.push({ el, ev, f, last: f() });
  }
}

// ---------------------------------------------------------------- start
/**
 * Scripts may name elements of the skin's other windows (View3.visible, eq.wowLevel). Every window runs on its own here, so it keeps
 * a copy: what the skin's file says, overlaid with what the other window reports. Setting and calling goes there through the app.
 */
const far = { defs: new Map(), vals: {}, open: new Set(), mine: [], sent: {}, px: new Map() };
function prepareFar(views, node, scripts) {
  const idsOf = v => { const m = new Map(), walk = n => { if (n.attrs.id && !m.has(lc(n.attrs.id))) m.set(lc(n.attrs.id), n); n.kids.forEach(walk); }; walk(v); return m; };
  const own = idsOf(node), mine = new Set(), me = lc(node.attrs.id || '');
  for (const v of views) {
    if (v === node) continue; const theirs = idsOf(v), vid = lc(v.attrs.id || '');
    for (const [id, n] of theirs) if (!own.has(id) && !far.defs.has(id)) far.defs.set(id, { view: vid, node: n });
    const text = JSON.stringify(v) + (v.attrs.scriptfile || '').split(';').map(s => scripts[base(s.trim())] || '').join('\n');
    for (const m of text.matchAll(/([A-Za-z_]\w*)\s*\.\s*([A-Za-z_]\w*)\s*(?!\w|\()/g)) if (own.has(lc(m[1])) && !theirs.has(lc(m[1]))) mine.add(lc(m[1]) + '.' + lc(m[2]));
  }
  if (me) far.mine = [...mine].map(k => k.split('.')).slice(0, 300);
}
function farElement(id) {
  const d = far.defs.get(id); if (!d) return null; let px = far.px.get(id); if (px) return px;
  const { node: { tag, attrs }, view: v } = d, kind = kindOf(tag), methods = METHODS[tag === 'videosettings' ? tag : kind] || BASE_METHODS, vals = () => far.vals[v] || {}, put = (k, x) => { (far.vals[v] ??= {})[id + '.' + k] = x; };
  const code = x => /^\s*(jscript|javascript|wmpprop|wmpenabled|wmpdisabled):/i.test(x);
  px = new Proxy({}, {
    get(t, k) {
      if (k === Symbol.toPrimitive) return () => '[' + tag + ']'; if (typeof k === 'symbol') return undefined; const l = lc(k);
      if (methods[l]) return (...a) => { host({ t: 'far', view: v, id, call: l, args: a.map(x => plain(x) ?? null) }); return 0; };
      if (l === 'visible' && kind === 'view') return far.open.has(v); if (kind === 'eq') { const g = /^gainlevel\d+$/.test(l) ? toNum(S.prefs['$eq' + l.slice(9)]) : eqGet({ p: vals() }, l); if (l in (EQ_OWN)) return vals()[id + '.' + l] ?? (attrs[l] !== undefined && !code(attrs[l]) ? attrs[l] : g); if (g !== undefined) return g; }
      const now = vals()[id + '.' + l]; if (now !== undefined) return now;
      const a = attrs[l]; if (a !== undefined && !code(a)) return NUM.has(l) ? toNum(a) : BOOL.has(l) ? toBool(a) : a;
      return l === 'id' ? attrs.id : DEFAULTS[l] ?? (l === 'width' || l === 'height' ? 0 : '');
    },
    set(t, k, x) { if (typeof k === 'string') { const l = lc(k); x = plain(x); put(l, x); if (userActing() || S.ready) host({ t: 'far', view: v, id, set: l, v: x ?? null }); } return true; },
    has: (t, k) => typeof k === 'string' });
  far.px.set(id, px); return px;
}
const EQ_OWN = { splinetension: 1, enablesplinetension: 1 };
/** Another window asks for something here. */
function farAsked(m) {
  const el = ids.get(m.id) || ids.get(lc(m.id)) || (view && lc(view.id) === m.id ? view : null); if (!el || !S.ready) return;
  try { if (m.call) el.methods[m.call]?.apply(el, m.args || []); else el.px[m.set] = m.v; } catch (e) { logOnce('from another window: ' + e.message); }
}
function farReport() {
  const out = {}; let any = false;
  for (const [id, k] of far.mine) { const el = ids.get(id); if (!el || !el.knows(k) || el.methods[k]) continue; let v; try { v = plain(el.get(k)); } catch { continue; } if (typeof v === 'function' || v === undefined || far.sent[id + '.' + k] === v) continue; far.sent[id + '.' + k] = out[id + '.' + k] = v; any = true; }
  if (any) host({ t: 'farState', vals: out });
}
function makeScope() {
  const store = Object.create(null), objects = { player, theme, mediacenter };
  const find = k => {
    if (k in store) return [store[k]];
    const e = ids.get(k) || ids.get(lc(k)), l = lc(k);
    if (e) return [e.tag in DATA_TAGS ? DATA_TAGS[e.tag]() : e.px];
    if (l in objects) return [objects[l]]; if (l === 'view') return [view.px]; if (l === 'event') return [S.event]; if (k in CONST) return [CONST[k]];
    const f = !BROWSER_NAMES.has(k) && farElement(l); return f ? [f] : null;
  };
  return new Proxy({}, {
    has: (t, k) => typeof k === 'string' && k[0] !== '$' && k !== 'arguments' && (!!find(k) || BROWSER_NAMES.has(k)),
    get: (t, k) => typeof k === 'symbol' ? undefined : find(k)?.[0],
    set: (t, k, v) => { store[k] = v; return true; } });
}
function compile(list) {
  const good = []; for (let [name, src] of list) { try { src = tidy(src); new Function(src); good.push(src); } catch (e) { log(`script ${name}: ${e.message}`); } }
  const out = {}, wrap = code => new Function('$scope', '$out', `with($scope){(function(){$out.ev=function($c){return eval($c)};\n${code}\n}).call($scope)}`)(scope, out);
  try { wrap(good.join('\n;\n')); } catch (e) { log('script: ' + e.message); } // the evaluator is handed over first, so handlers still work if a script fails half way
  if (!out.ev) wrap('');
  evaluate = out.ev;
}
/** The Local tab (your own music) of a playlist here that has room for one. The app asks every window, and opens the browser window when none has. */
window.showLibrary = () => { if (S.tabs?.local === false) return false; const el = all.find(e => e.kind === 'list' && e.tag !== 'listbox' && e.box && e.size('width') >= 220 && e.size('height') >= 150); if (!el) return false; if (el.browsing !== 'lib') { el.browsing = 'lib'; el.redraw(); } return true; };
/** For previews: makes time pass faster, so opening animations are over sooner. */
function speedUp(n) {
  const now = performance.now.bind(performance), t0 = now(), later = window.setTimeout.bind(window), every = window.setInterval.bind(window);
  performance.now = () => t0 + (now() - t0) * n; window.setTimeout = (f, ms, ...a) => later(f, (ms || 0) / n, ...a); window.setInterval = (f, ms, ...a) => every(f, Math.max(10, (ms || 0) / n), ...a);
}
async function start(m) {
  if (m.speed > 1) speedUp(m.speed);
  S.hearts = m.hearts; S.tabs = m.tabs; S.viz = { cycle: m.viz.cycle, current: m.viz.current, every: m.viz.every };
  S.init = m; if (m.test) Object.assign(window, { cutout, image }); S.prefs = m.prefs || {}; setState(m.state); setQueue(m); S.zoom = m.zoom || 1; S.text = m.text || 1;
  for (const f of m.files) files.set(base(f), f);
  const tree = parse(m.wms), themeNode = tree.kids.find(k => k.tag === 'theme') || tree; S.themeAttrs = themeNode.attrs;
  const views = themeNode.kids.filter(k => k.tag === 'view'), named = views.find(v => lc(v.attrs.id || '') === lc(m.view)), node = m.view ? named : views[0];
  if (!node) { log(m.view ? `view ${m.view} not found` : 'no view to show'); host({ t: 'loaded' }); host({ t: 'closed' }); return; }
  const bare = /false|no|0/i.test(node.attrs.titlebar ?? 'true');
  host({ t: 'view', id: node.attrs.id || 'view' + views.indexOf(node), titleBar: !bare, views: views.map(v => v.attrs.id || '') });
  host({ t: 'title', v: (!bare && node.attrs.title) || S.themeAttrs.title || m.skin });
  const own = base(m.wmsName || '').replace(/\.wms$/, '.js'); // a view that names no script uses the one called like the skin
  const scripts = (node.attrs.scriptfile || (m.scripts[own] !== undefined ? own : '')).split(';').map(s => s.trim()).filter(s => s && !/^res:/i.test(s)).map(s => [base(s), m.scripts[base(s)]]).filter(([n, s]) => s !== undefined || (log('missing script ' + n), false));
  const text = lc(JSON.stringify(node) + scripts.map(s => s[1]).join('\n')); // only load pictures this view mentions
  await Promise.all([...files.keys()].filter(n => isImage(n) && text.includes(n)).map(loadImage));
  // pictures whose names a script puts together ("shutter_f" + n + ".png") follow in the background
  const parts = [...new Set([...text.matchAll(/["']([\w][\w .-]*)["']/g)].map(x => x[1]))].filter(x => x.length > 1 && !isImage(x));
  const later = [...files.keys()].filter(n => isImage(n) && !loading.has(n) && parts.some(x => n.startsWith(x))).sort((a, b) => a.localeCompare(b, 'en', { numeric: true }));
  (async () => { for (let i = 0; i < later.length; i += 6) await Promise.all(later.slice(i, i + 6).map(loadImage)); })();

  view = new El(node, null); root.appendChild(view.dom); loadArt();

  loadLists(); prepareFar(views, node, m.scripts); for (const [v, vals] of Object.entries(m.far || {})) { far.open.add(v); far.vals[v] = vals; }
  scope = makeScope(); compile(scripts);
  // a window's own saved transparency that makes it invisible can only lock the user out: forget it
  for (const [k, , code] of view.late) {
    const m = k === 'alphablend' && /loadPreference\s*\(\s*['"]([^'"]+)/i.exec(code);
    if (m && S.prefs[m[1]] !== undefined && toNum(S.prefs[m[1]], 255) < 10) { log(`saved transparency ${S.prefs[m[1]]} would hide the window, ignored`); delete S.prefs[m[1]]; }
  }
  const once = [];
  for (const el of all) for (const [k, kind, code] of el.late) {
    try {
      if (kind === 'wmpenabled' || kind === 'wmpdisabled') { const n = code.trim().replace(/[;()]/g, ''); bindings.push({ el, k, f: () => available(n) === (kind === 'wmpenabled') }); }
      // a visualiser or video sized "JScript:svVideo.width;" to the subview it sits in: WMP keeps such a window the size of its
      // subview as that stretches, so it follows here too
      else (kind === 'wmpprop' || followsParent(el, k, code) ? bindings : once).push({ el, k, f: el.expr(code) });
    } catch (e) { logOnce(`${el.tag} ${k}="${code.slice(0, 80)}": ${e.message}`); }
  }
  const put = (b, report) => { try { b.last = plain(b.f()); if (b.last !== undefined) b.el.p[b.k] = b.el.coerce(b.k, b.last); } catch (e) { if (report) logOnce(`${b.el.tag} ${b.k}: ${e.message}`); } };
  if (view.p.visible === false && !Object.values(S.init.scripts || {}).some(t => /\bview\s*\.\s*visible/i.test(t))) view.p.visible = true; // WMP opened it all the same (gnome)
  // jscript: attributes may refer to elements further down, so settle them in a few passes
  const hasList = e => e.kind === 'list' || e.kids.some(hasList);
  // overlays tied to a part this skin doesn't have would cover things up, so they stay hidden
  const orphans = () => bindings.forEach(b => { if (b.k !== 'visible' || b.el.kind !== 'subview' || b.last !== undefined || hasList(b.el)) return; try { b.f(); } catch { b.el.p.visible = false; } });
  bindings.forEach(b => put(b)); for (let i = 0; i < 3; i++) once.forEach(b => put(b, i === 2)); bindings.forEach(b => put(b)); orphans(); tweak('layout');
  for (const el of all) { // centred things without a position start in the middle
    if (!el.parent || !el.dom) continue;
    if (/center/i.test(el.p.horizontalalignment || '') && el.p.left === undefined) el.p.left = Math.round((el.parent.size('width') - el.size('width')) / 2);
    if (/center/i.test(el.p.verticalalignment || '') && el.p.top === undefined) el.p.top = Math.round((el.parent.size('height') - el.size('height')) / 2);
  }
  // a drawer's picture listed after its own sliders, with the same zIndex, would hide them: it goes behind (Plus! HueShifter's equaliser)
  for (const g of all) if (g.kind === 'group' && g.p.showbackground && g.parent) {
    const kids = g.parent.kids, has = e => e.kind === 'slider' || e.kind === 'custom' || e.kids.some(has), l = g.get('left'), t = g.get('top'), at = kids.indexOf(g);
    const first = kids.findIndex((k, i) => i < at && k.dom && k.get('zindex') === g.get('zindex') && has(k) && k.get('left') >= l && k.get('top') >= t && k.get('left') + k.size('width') <= l + g.size('width') && k.get('top') + k.size('height') <= t + g.size('height'));
    if (first >= 0) { kids.splice(at, 1); kids.splice(first, 0, g); g.dom.parentNode.insertBefore(g.dom, kids[first + 1].dom); }
  }
  S.ready = true; // the layout was drawn up for the size in the file; if that is below the skin's own minimum, stretch it from there
  for (const k of ['width', 'height']) if (view.p[k] !== undefined && view.clampSize(k, view.p[k]) !== view.p[k]) view.set(k, view.p[k], true);
  all.forEach(watch); setTimeout(() => all.forEach(e => e.redraw()), 0); // now animated pictures may play
  view.fire('onload');
  if (S.closing) return;
  S.drawing = true; for (const el of all) if (el.dom) { el.place(); el.tryDraw(); } reshape();
  if (m.test) window.engine = { hitThrough: (x, y) => { seeThrough = true; try { return hit(view, x, y); } finally { seeThrough = false; } }, seenBox, hit: (x, y) => hit(view, x, y), S, all, ids, view, evaluate, anims, bitmaps, loading, files, pos, image, spot, player, watchFrames, hit0: (x, y, e) => { const c = {}; for (let j = 0; j < e.size('height'); j += 2) for (let i = 0; i < e.size('width'); i += 2) { const h = hit(view, x + i, y + j)?.el, k = h ? h.tag + '#' + h.id + ' ' + (h.p.backgroundimage || h.p.image || '') : 'none'; c[k] = (c[k] || 0) + 1; } return JSON.stringify(c); } };
  // WMP reported the current state to a newly loaded skin, so bound texts and player events fire once
  for (const b of bindings) if (b.el.kind === 'text' && b.k === 'value') b.el.fire('value_onchange');
  for (const w of watchers) if (/^(open|play)state|^currentmedia|^status/.test(w.ev)) w.el.fire(w.ev, { NewState: w.f(), OldState: 0 });
  if (S.closing) return; resizeEvent();
  startTimer(); setInterval(tick, 100); requestAnimationFrame(drawEffects);
  setInterval(notePalette, 1000); // colour options of a skin change its look at any time: the Spotify browser window follows
  host({ t: 'loaded' }); notePalette();
}
function setQueue(m) { S.gone = null; S.queue = m.queue || []; S.context = m.context || ''; S.sure = !!m.sure; }
window.libraryTest = () => ({ count: mediaCollection.count, albums: mediaCollection.getAttributeStringCollection('album').count, firstAlbum: mediaCollection.getAttributeStringCollection('album').item(0), inIt: mediaCollection.getByAlbum(mediaCollection.getAttributeStringCollection('album').item(0)).count, play: (playLibList(mediaCollection.getByAlbum('Red Album')), 'asked') }); // for tests
function setState(s) {
  const old = S.state, at = performance.now(); s = { ...s };
  if (old.title === s.title && old.artist === s.artist && S.seekAt && at - S.seekAt < 5000) { // right after a seek, late reports still say the old position, or briefly a wrong length
    if (s.dur !== old.dur && old.dur > 0) s.dur = old.dur;
    const here = pos(); if (at - S.seekAt < 2500 && Math.abs(s.pos - here) > 1.5) s.pos = here;
  } else S.seekAt = 0;
  S.state = s; S.stateAt = at; const changed = old.art !== s.art; if (changed && view) loadArt(); return changed;
}
// ---- the Browse tab of playlists: its page asks the app through here
const browsing = new Map(); let browseIds = 0;
window.browseAsk = (req, from) => { const id = ++browseIds; browsing.set(id, { from, id: req.id }); host({ t: 'browse', req: { ...req, id } }); };
function browseAnswer(m) { const b = browsing.get(m.id); browsing.delete(m.id); try { b?.from?.browseReply(b.id, m.data); } catch { } }
window.chrome.webview.addEventListener('message', ev => {
  const m = ev.data;
  switch (m.t) {
    case 'far': farAsked(m); break;
    case 'farState': far.open.add(m.view); far.vals[m.view] = { ...far.vals[m.view], ...m.vals }; tick(); break;
    case 'farGone': far.open.delete(m.view); delete far.vals[m.view]; tick(); break;
    case 'library': S.library = m.items || []; break;
    case 'init': S.library = m.library || []; start(m).catch(e => { log('could not load: ' + (e.stack || e)); host({ t: 'loaded' }); }); break;
    case 'state': {
      const before2 = S.state.liked, before = trackKey() + playState(), art = setState(m.state); if (!S.ready) break;
      const changed = before !== trackKey() + playState();
      for (const el of all) if ((art && (el.kind === 'video' || el.kind === 'effects')) || (changed && (el.kind === 'list' || el.kind === 'group' || el.kind === 'button'))) el.redraw();
      if (changed && document.getElementById('pop')) fillPop(document.getElementById('pop'));
      else if (before2 !== S.state.liked) redrawLists();
      for (const f of document.querySelectorAll('.list iframe')) try { f.contentWindow.browseNow?.(S.state.uri); } catch { }
      tick(); showHeart(); break; }
    case 'queue': { const before = JSON.stringify([S.queue, S.context, S.sure]); setQueue(m); if (S.ready && before !== JSON.stringify([S.queue, S.context, S.sure])) redrawLists(); break; }
    case 'viz': S.viz.cycle = m.cycle; S.viz.every = m.every; if (m.current && m.current.id !== S.viz.current?.id) { if (S.ready) pickViz(m.current, true); else S.viz.current = m.current; } break;
    case 'browse': browseAnswer(m); break;
    case 'resizeMove': case 'resizeEnd': { // the app follows the mouse while resizing, also outside the window
      const r = S.resize; if (!r) break; r.native = true; const k = window.devicePixelRatio || 1; r.px = m.dx / k; r.py = m.dy / k;
      const e = { screenX: r.x + m.dx / k * S.zoom, screenY: r.y + m.dy / k * S.zoom, clientX: lastMove.clientX, clientY: lastMove.clientY, button: 0, buttons: m.t === 'resizeEnd' ? 0 : 1, shiftKey: false, ctrlKey: false, altKey: false };
      if (m.t === 'resizeEnd') { release(e, false); break; }
      r.e = e; if (!r.busy) { r.busy = true; onFrame(() => { r.busy = false; if (S.resize === r) doResize(r.e); }); } break; }
    case 'hidden': S.hidden = m.on; break;
    case 'zoom': S.zoom = m.v; break;
    case 'edgeResize': beginEdge(m.dir || 'bottomright', true); break; // "Resize this window…" in the menu: the mouse moves it until a click
    case 'text': S.text = m.v; for (const e of all) if (e.kind === 'text') { e.textKey = null; e.redraw(); } redrawLists();
      for (const f of document.querySelectorAll('.list iframe')) try { f.contentWindow.setText?.(S.text); } catch { } // Browse goes on undisturbed, only bigger
      break;
    case 'tabs': if (JSON.stringify(S.tabs) !== JSON.stringify(m.v)) { S.tabs = m.v; for (const e of all) if (e.kind === 'list') e.redraw(); } break;
    case 'hearts': S.hearts = m.on; showHeart(); break;
    case 'pref': S.prefs[m.k] = m.v; if (/^\$eq/.test(m.k)) eqTold(m.k); if (m.k === '$lists') loadLists(); if (m.k === '$art') all.forEach(el => { if (el.kind === 'effects') el.redraw(); }); break;
    case 'dragEnd': S.press = null; rehover(); break;
    case 'close': closeView(); break;
  }
});
window.addEventListener('error', e => logOnce('engine: ' + e.message));
host({ t: 'ready' });
})();
