'use strict';
// Browsing Spotify: the page of the Browse window, and of the Browse tab in a skin's playlist (then it lives in an iframe and
// talks through the skin's page). All Spotify requests go through the app, which keeps answers for a while (Spotify has quotas).
const $ = id => document.getElementById(id), list = $('list');
const embedded = window.parent !== window;
const args = new URLSearchParams(location.search);
if (embedded || args.get('small')) document.body.classList.add('small');
/** Inside a skin: its playlist's colours. Called again whenever the skin changes them (colour options, scripts). */
window.setColors = (fg, bg, see) => {
  const r = document.documentElement.style;
  if (fg) for (const [k, v] of [['--fg', fg], ['--dim', `color-mix(in srgb, ${fg} 68%, transparent)`], ['--line', `color-mix(in srgb, ${fg} 28%, transparent)`], ['--hover', `color-mix(in srgb, ${fg} 12%, transparent)`], ['--hi', `color-mix(in srgb, ${fg} 30%, ${bg || '#000'})`]]) r.setProperty(k, v);
  if (bg) { r.setProperty('--bg', bg); r.setProperty('--panel', `color-mix(in srgb, ${fg || '#fff'} 6%, ${bg})`); r.setProperty('--hi', `color-mix(in srgb, ${fg || '#fff'} 22%, ${bg})`); }
  // the previous-searches list floats over the results, so it needs a colour you can't see through
  const rgb = String(bg || '').match(/[\d.]+/g), clear = !bg || +see === 1 || (rgb && rgb.length > 3 && +rgb[3] < 0.9);
  const f = String(fg || '').match(/\d+/g), light = f ? (0.3 * f[0] + 0.59 * f[1] + 0.11 * f[2]) > 128 : true;
  r.setProperty('--solid', clear ? `color-mix(in srgb, ${fg || '#fff'} 10%, ${light ? '#16171a' : '#f6f6f6'})` : `color-mix(in srgb, ${fg || '#fff'} 6%, ${bg})`);
  if (fg) { r.setProperty('--onhi', light ? '#fff' : fg); r.setProperty('--onhisub', light ? '#e6e6e6' : `color-mix(in srgb, ${fg} 75%, transparent)`); } // selected rows: readable on light skins too
  if (+see === 1) { r.setProperty('--bg', 'transparent'); r.setProperty('--panel', `color-mix(in srgb, ${fg || '#fff'} 7%, transparent)`); r.setProperty('--hi', `color-mix(in srgb, ${fg || '#fff'} 22%, transparent)`); }
};
if (args.get('fg') || args.get('bg')) setColors(args.get('fg'), args.get('bg'), args.get('see'));
if (args.get('hi')) document.documentElement.style.setProperty('--hi', args.get('hi'));
if (args.get('fs')) document.documentElement.style.setProperty('--fs', args.get('fs') + 'px');
/** The text size chosen in Options: everything grows with it (text, rows, pictures, buttons), as the page is zoomed. */
window.setText = k => { document.documentElement.style.zoom = Math.max(0.5, Math.min(2, +k || 1)); };
setText(args.get('text'));

// ---- talking to the app
let lastId = 0; const waiting = new Map();
// ---- your own music (the Library): the same page, asking the app's Library instead of Spotify
const LIB = args.get('lib') === '1'; let libMode = LIB;
const LIB_LISTS = [['albums', 'Albums'], ['artists', 'Artists'], ['songs', 'Songs'], ['genres', 'Genres'], ['folders', 'Folders']];
{
  const side = $('side'), libButtons = LIB_LISTS.map(([k, t]) => { const b = document.createElement('button'); b.textContent = t; b.dataset.list = k; b.dataset.lib = '1'; return b; });
  if (LIB) { side.textContent = ''; side.setAttribute('aria-label', 'Your music'); side.append(...libButtons); }
  else if (!embedded) { // the browser window: Spotify, then your own music
    side.prepend(Object.assign(document.createElement('div'), { className: 'cap', textContent: 'Spotify' }));
    side.append(Object.assign(document.createElement('div'), { className: 'cap', textContent: 'Your music' }), ...libButtons);
  }
}
function setLib(on) {
  libMode = on; const q = $('q'), t = on ? 'Search your music' : 'Search all of Spotify';
  q.placeholder = t; q.setAttribute('aria-label', t); $('types').querySelector('[data-type=playlist]').hidden = on;
  if (on && searchType === 'playlist') searchType = 'track';
}
function ask(req) {
  if (libMode || /^(lib|file):/.test(req.uri || '')) req.lib = true;
  return new Promise(done => {
    const id = ++lastId; waiting.set(id, done); req.id = id;
    if (embedded) parent.browseAsk?.(req, window); else window.chrome.webview.postMessage({ t: 'browse', req });
    setTimeout(() => { if (waiting.has(id)) { waiting.delete(id); done({ error: 'Spotify took too long to answer.' }); } }, 30000);
  });
}
window.browseReply = (id, data) => { const f = waiting.get(id); waiting.delete(id); f?.(data); };
if (!embedded) window.chrome.webview.addEventListener('message', ({ data: m }) => { if (m.t === 'browse') browseReply(m.id, m.data); else if (m.t === 'now') nowPlaying(m.uri); else if (m.t === 'skin') applySkin(m.p); });

// ---- the Spotify browser window wears the skin's look: its playlist's colours, font and background picture
const rgbOf = c => { const m = String(c || '').match(/[\d.]+/g); return m && m.length >= 3 ? { r: +m[0], g: +m[1], b: +m[2], a: m.length > 3 ? +m[3] : 1 } : null; };
const lum = ({ r, g, b }) => { const f = v => { v /= 255; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; }; return 0.2126 * f(r) + 0.7152 * f(g) + 0.0722 * f(b); };
const contrast = (a, b) => { const x = lum(a), y = lum(b); return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05); };
/** The average colour of a picture, to judge whether text reads on it. */
const averageOf = url => new Promise(done => { const i = new Image(); i.onload = () => { try { const c = document.createElement('canvas'); c.width = c.height = 8; const x = c.getContext('2d'); x.drawImage(i, 0, 0, 8, 8); const d = x.getImageData(0, 0, 8, 8).data; let r = 0, g = 0, b = 0; for (let k = 0; k < d.length; k += 4) { r += d[k]; g += d[k + 1]; b += d[k + 2]; } done({ r: r / 64, g: g / 64, b: b / 64 }); } catch { done(null); } }; i.onerror = () => done(null); i.src = url; });
let skinAt = 0;
async function applySkin(p) {
  const mine = ++skinAt, fg = rgbOf(p?.fg); if (!fg) return neutral();
  let bg = rgbOf(p.bg); if (bg && bg.a < 0.9) bg = null;
  let tex = null;
  if (p.img) { const avg = await averageOf(p.img); if (mine !== skinAt) return; if (avg && contrast(fg, avg) >= 3.5) tex = p.img; if (!bg && avg) bg = avg; }
  if (!bg) bg = lum(fg) > 0.4 ? { r: 24, g: 25, b: 28 } : { r: 244, g: 244, b: 244 }; // a plain one that the text reads on
  if (contrast(fg, bg) < 3) return neutral(); // nothing readable: the usual look
  const c = v => `rgb(${Math.round(v.r)}, ${Math.round(v.g)}, ${Math.round(v.b)})`, F = c(fg), B = c(bg), r = document.documentElement.style;
  setColors(F, B, 0);
  r.setProperty('--scroll', `color-mix(in srgb, ${F} 45%, ${B})`);
  const body = document.body; body.classList.toggle('textured', !!tex); body.style.backgroundImage = tex ? `url("${tex}")` : '';
  if (tex) { r.setProperty('--bg', 'transparent'); r.setProperty('--panel', `color-mix(in srgb, ${B} 72%, transparent)`); r.setProperty('--solid', B); }
  const font = String(p.font || '').trim(); body.style.fontFamily = font ? `${font}, "Segoe UI", Tahoma, sans-serif` : '';
}
function neutral() {
  const r = document.documentElement.style; for (const k of ['--fg', '--dim', '--line', '--hover', '--hi', '--bg', '--panel', '--solid', '--scroll', '--onhi', '--onhisub']) r.removeProperty(k);
  document.body.classList.remove('textured'); document.body.style.backgroundImage = ''; document.body.style.fontFamily = '';
}
window.applySkin = applySkin;
window.browseNow = uri => nowPlaying(uri);

// ---- what is on screen: a stack, so Back works
const stack = []; let page = null, searchType = 'track', searchTimer = 0, busy = 0;
function say(text, bad) { const s = $('status'); s.textContent = text || ''; s.className = bad ? 'bad' : ''; clearTimeout(say.t); if (text && !bad) say.t = setTimeout(() => { s.textContent = ''; }, 6000); }

async function show(view, push = true, fresh = false) {
  $('menu').hidden = true; if (push && page) stack.push(page);
  const mine = ++busy; page = { ...view, items: [], more: null };
  drawHead(); list.textContent = ''; $('note').textContent = ''; $('empty').textContent = 'Loading…';
  for (const b of document.querySelectorAll('#side button')) b.setAttribute('aria-pressed', String(view.op === 'list' && b.dataset.list === view.what && !!b.dataset.lib === !!view.lib));
  for (const b of document.querySelectorAll('#types button')) b.setAttribute('aria-pressed', String(view.op === 'search' && b.dataset.type === view.type));
  const r = await ask({ ...view.req, fresh }); if (mine !== busy) return;
  take(r);
}
function take(r) {
  if (r.error) { $('empty').textContent = ''; say(r.error, true); if (!page.items.length) $('empty').textContent = r.error; return; }
  if (r.head) page.head = r.head; if (r.context) page.context = r.context; if (r.note) $('note').textContent = r.note;
  const start = page.items.length; page.items.push(...(r.items || [])); page.more = r.more ?? null;
  drawHead(); for (let i = start; i < page.items.length; i++) list.appendChild(rowOf(page.items[i], i));
  $('empty').textContent = page.items.length || r.note ? '' : page.op === 'search' ? 'Nothing found' : 'Nothing here yet';
  if (!start && page.items.length && document.activeElement !== $('q')) select(0, false);
  if (page.op === 'search' && page.items.length) remember(page.req.q, page.req.type, true);
  setTimeout(fill, 50);
}
/** More rows come by themselves near the bottom of the list ("Show more" is gone); one page at a time, as Spotify has quotas. */
let loadingMore = false;
const nearEnd = () => list.scrollTop + list.clientHeight > list.scrollHeight - 120;
function fill() { if (page?.more != null && !loadingMore && nearEnd()) more(); }
async function more() {
  if (page?.more == null || loadingMore) return; const mine = busy; loadingMore = true; $('loading').hidden = false;
  try { const r = await ask({ ...page.req, more: page.more }); if (mine !== busy) return; take(r); }
  finally { loadingMore = false; $('loading').hidden = true; }
}
function drawHead() {
  const h = page?.head, t = $('title');
  t.querySelector('b').textContent = h ? h.name : page?.label || '';
  t.querySelector('span').textContent = h ? h.sub || '' : page?.op === 'search' ? 'Search results' : '';
  const art = $('art'); if (h?.art) { art.src = h.art; art.hidden = false; } else art.hidden = true;
  $('back').disabled = !stack.length;
  const lh = $('likehead'); lh.hidden = !(h?.kind === 'album' && h.liked != null);
  if (!lh.hidden) { lh.className = 'like' + (h.liked ? ' yes' : ''); lh.textContent = h.liked ? '♥︎' : '♡︎'; lh.title = h.liked ? 'Remove album from your library' : 'Like album (save it to your library)'; lh.setAttribute('aria-label', lh.title); }
  const k = h?.kind; $('playall').hidden = !k; $('queueall').hidden = !(k === 'album' || (k === 'playlist' && page.items.length) || (h?.lib && page.items.length));
}

function len(ms) { if (!ms) return ''; const s = Math.round(ms / 1000); return Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0'); }
function rowOf(it, i) {
  const r = document.createElement('div'); r.className = 'row ' + it.kind; r.dataset.i = i; r.setAttribute('role', 'option'); r.id = 'r' + i;
  r.setAttribute('aria-label', `${it.name}, ${it.sub || it.kind}`);
  const pic = it.art ? Object.assign(document.createElement('img'), { src: it.art, alt: '', loading: 'lazy' }) : Object.assign(document.createElement('span'), { className: 'ph' });
  const txt = document.createElement('div'); txt.className = 'txt';
  txt.append(Object.assign(document.createElement('div'), { className: 'name', textContent: it.name }), Object.assign(document.createElement('div'), { className: 'sub', textContent: it.sub || '' }));
  r.append(pic, txt, Object.assign(document.createElement('span'), { className: 'len', textContent: len(it.ms) }));
  if ((it.kind === 'track' || it.kind === 'album') && it.liked != null) { const h = button('like' + (it.liked ? ' yes' : ''), it.liked ? '♥︎' : '♡︎', likeLabel(it), () => like(i)); r.append(h); } else r.append(document.createElement('span'));
  r.append(it.kind === 'artist' && !it.lib ? document.createElement('span') : button('add', '+', it.kind === 'track' ? 'Add to queue' : 'Add all its songs to the queue', () => queue(it)));
  return r;
}
function button(cls, text, title, act) { const b = document.createElement('button'); b.className = cls; b.textContent = text; b.title = title; b.setAttribute('aria-label', title); b.tabIndex = -1; b.onclick = e => { e.stopPropagation(); act(); }; b.ondblclick = e => e.stopPropagation(); return b; }

// ---- choosing
let sel = -1;
function select(i, scroll = true) {
  list.querySelector('.row.on')?.classList.remove('on'); sel = i; const r = $('r' + i); if (!r) return;
  r.classList.add('on'); list.setAttribute('aria-activedescendant', r.id); if (scroll) r.scrollIntoView({ block: 'nearest' });
}
function open(it) {
  if (it.kind === 'track') return play(it);
  show({ op: 'open', label: it.name, head: it, req: { op: 'open', uri: it.uri } });
}
async function play(it) {
  const req = { op: 'play', uri: it.uri, name: it.name, sub: it.sub };
  if (it.kind === 'track') {
    const ctx = it.ctx || page.context || '';
    if (ctx.startsWith('spotify:album:') || ctx.startsWith('spotify:playlist:') || ctx.startsWith('lib:')) req.context = ctx;
    else { const songs = page.items.filter(x => x.kind === 'track'); const at = songs.indexOf(it); req.uris = songs.slice(Math.max(0, at), at + 50).map(x => x.uri); }
  }
  say('Starting ' + it.name + '…'); const r = await ask(req);
  say(r.error || 'Playing ' + it.name, !!r.error);
}
async function queue(it) {
  say(it.kind === 'track' ? 'Adding to the queue…' : 'Adding its songs to the queue…');
  const r = await ask({ op: 'queue', uri: it.uri, name: it.name });
  say(r.error || (r.n > 1 ? `${r.n} songs added to the queue` : `${it.name} added to the queue`), !!r.error);
}
const likeLabel = it => it.kind === 'album' ? (it.liked ? 'Remove album from your library' : 'Like album (save it to your library)') : it.liked ? 'Remove from Liked Songs' : 'Add to Liked Songs';
/** Likes a song or album of the list (i), or the album on top (i = -1), or takes the like back. */
async function like(i) {
  const it = i < 0 ? page.head : page.items[i]; if (!it) return; const on = !it.liked;
  const show = v => { it.liked = v; if (i >= 0) { $('r' + i)?.replaceWith(rowOf(it, i)); if (sel === i) select(i, false); } else drawHead(); };
  show(on);
  const r = await ask({ op: 'like', uri: it.uri, on });
  if (r.error) { show(!on); say(r.error, true); }
  else say(it.kind === 'album' ? (on ? `Liked album “${it.name}” (saved to your library)` : `Removed album “${it.name}” from your library`) : on ? 'Added to Liked Songs' : 'Removed from Liked Songs');
}
function nowPlaying(uri) { for (const r of list.querySelectorAll('.row')) r.style.fontWeight = page.items[r.dataset.i]?.uri === uri ? '600' : ''; }

// ---- menu
function menu(it, x, y) {
  const m = $('menu'); m.textContent = '';
  const item = (text, act) => { const b = document.createElement('button'); b.textContent = text; b.setAttribute('role', 'menuitem'); b.onclick = () => { m.hidden = true; act(); }; m.appendChild(b); };
  item(it.kind === 'track' ? 'Play' : 'Play all', () => play(it));
  if (it.kind !== 'artist' || it.lib) item(it.kind === 'track' ? 'Add to queue' : 'Add all songs to queue', () => queue(it));
  if (it.kind !== 'track' && it !== page.head) item('Open', () => open(it));
  if (it.kind === 'track' && it.album && page.head?.uri !== it.album) item('Go to album', () => show({ op: 'open', label: 'Album', req: { op: 'open', uri: it.album } }));
  if (it.kind === 'track' && it.liked != null) item(it.liked ? 'Remove from Liked Songs' : 'Add to Liked Songs', () => like(page.items.indexOf(it)));
  if (it.kind === 'album' && it.liked != null) item(it.liked ? 'Remove album from library' : 'Like album', () => like(it === page.head ? -1 : page.items.indexOf(it)));
  m.hidden = false; const w = m.offsetWidth, h = m.offsetHeight;
  m.style.left = Math.max(0, Math.min(x, innerWidth - w - 2)) + 'px'; m.style.top = Math.max(0, Math.min(y, innerHeight - h - 2)) + 'px'; m.querySelector('button').focus();
}
addEventListener('mousedown', e => { if (!e.target.closest('#menu')) $('menu').hidden = true; });
addEventListener('keydown', e => { if (e.key === 'Escape') $('menu').hidden = true; });
addEventListener('contextmenu', e => e.preventDefault());

const rowAt = e => e.target.closest('.row');
// Double-clicks are told apart here: inside skins the browser's own dblclick doesn't always come.
let lastPress = { i: -1, at: 0 };
list.onmousedown = e => {
  const r = rowAt(e); if (!r || e.button !== 0 || e.target.closest('button')) return; const i = +r.dataset.i; select(i, false);
  const now = performance.now(); if (lastPress.i === i && now - lastPress.at < 500) { lastPress = { i: -1, at: 0 }; open(page.items[i]); } else lastPress = { i, at: now };
};
addEventListener('mouseup', e => { if (e.button === 3) { e.preventDefault(); back(); } }); // the mouse's back button
list.oncontextmenu = e => { const r = rowAt(e); if (!r) return; select(+r.dataset.i, false); menu(page.items[r.dataset.i], e.clientX, e.clientY); };
list.onkeydown = e => {
  const n = page?.items.length || 0; if (!n) return;
  if (e.key === 'ArrowDown') select(Math.min(n - 1, sel + 1)); else if (e.key === 'ArrowUp') select(Math.max(0, sel - 1));
  else if (e.key === 'Home') select(0); else if (e.key === 'End') select(n - 1);
  else if (e.key === 'Enter' && sel >= 0) open(page.items[sel]);
  else if ((e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey)) && sel >= 0) { const b = $('r' + sel).getBoundingClientRect(); menu(page.items[sel], b.left + 40, b.bottom); }
  else if (e.key === 'Backspace') back();
  else return; e.preventDefault();
};
let lastTop = 0, travel = 0;
/** In a skin, the playlist's own "Up next | Browse" tabs tuck away too. */
const setTuck = on => { if (document.body.classList.contains('tuck') === on) return; document.body.classList.toggle('tuck', on); try { if (parent !== window) parent.browseTucked?.(on); } catch { } };
/** Tucks the bars away after scrolling down a little, and brings them back after scrolling up a little (or at the top). */
function tuck() {
  const t = list.scrollTop, d = t - lastTop; lastTop = t;
  if (document.activeElement === $('q') || !document.getElementById('menu').hidden) { setTuck(false); travel = 0; return; }
  travel = Math.sign(d) === Math.sign(travel) ? travel + d : d;
  if (t < 8) setTuck(false);
  else if (travel > 40 && list.scrollHeight - list.clientHeight > 160) setTuck(true);
  else if (travel < -30) setTuck(false);
}
list.addEventListener('scroll', tuck);
$('q').addEventListener('focus', () => setTuck(false));
let fillTimer = 0;
list.onscroll = () => { clearTimeout(fillTimer); fillTimer = setTimeout(fill, 120); };

// ---- previous searches: shown under the search box while it is empty (or matches what is typed), styled like the rows
const RECENT = 'browse.recent', TYPE_NAMES = { track: 'Songs', album: 'Albums', artist: 'Artists', playlist: 'Playlists' };
const recent = () => { try { return JSON.parse(localStorage.getItem(RECENT)) || []; } catch { return []; } };
const keepRecent = all => { try { localStorage.setItem(RECENT, JSON.stringify(all.slice(0, 8))); } catch { } };
/** Remembers a search. While typing ("ra", "rai", "rain") the longer one replaces the shorter. */
function remember(q, type, typing) {
  q = (q || '').trim(); if (q.length < 2) return;
  const lq = q.toLowerCase(), all = recent().filter(r => { const o = r.q.toLowerCase(); return !(o === lq || (typing && (lq.startsWith(o) || o.startsWith(lq)) && Date.now() - r.at < 20000)); });
  keepRecent([{ q, type, at: Date.now() }, ...all]);
}
function forget(q) { keepRecent(recent().filter(r => r.q !== q)); drawRecent(); }
function drawRecent() {
  const box = $('recent'), typed = $('q').value.trim().toLowerCase();
  const items = document.activeElement === $('q') ? recent().filter(r => !typed || (r.q.toLowerCase().includes(typed) && r.q.toLowerCase() !== typed)) : [];
  box.textContent = ''; box.hidden = !items.length; if (!items.length) return;
  const q = $('q'); box.style.left = q.offsetLeft + 'px'; box.style.top = q.offsetTop + q.offsetHeight + 2 + 'px'; // just under the search box, as wide as it
  box.style.width = Math.max(q.offsetWidth, 200) + 'px'; box.style.maxHeight = Math.max(44, innerHeight / (parseFloat(document.documentElement.style.zoom) || 1) - q.getBoundingClientRect().bottom - 10) + 'px';
  box.append(Object.assign(document.createElement('div'), { className: 'cap', textContent: typed ? 'Previous searches' : 'Previous searches' }));
  for (const r of items) {
    const row = document.createElement('div'); row.className = 'r'; row.setAttribute('role', 'option'); row.title = `Search for “${r.q}”`;
    row.append(Object.assign(document.createElement('span'), { className: 'q', textContent: r.q }));
    const x = button('x', '×', `Forget “${r.q}”`, () => forget(r.q)); row.append(x);
    row.onmousedown = e => { e.preventDefault(); if (e.button || e.target.closest('.x')) return; $('q').value = r.q; box.hidden = true; search(true); remember(r.q, searchType); }; // in the kind of search chosen now (Songs, Albums…)
    box.append(row);
  }
}
$('recent').onmousedown = e => e.preventDefault(); // the search box keeps the focus
addEventListener('mousedown', e => { if (!e.target.closest('#recent') && e.target !== $('q')) $('recent').hidden = true; }); // a click anywhere else closes it
$('q').addEventListener('mousedown', () => setTimeout(drawRecent, 0)); // only a click in the box or typing shows them, never the box getting focus by itself
$('q').addEventListener('blur', () => setTimeout(() => { $('recent').hidden = true; }, 0));
$('q').addEventListener('input', drawRecent);

function back() { if (stack.length) { busy++; page = stack.pop(); if (!LIB && !embedded) setLib(!!page.lib); drawHead(); list.textContent = ''; $('note').textContent = ''; page.items.forEach((it, i) => list.appendChild(rowOf(it, i))); $('empty').textContent = page.items.length ? '' : 'Nothing here yet';
  for (const b of document.querySelectorAll('#side button')) b.setAttribute('aria-pressed', String(page.op === 'list' && b.dataset.list === page.what && !!b.dataset.lib === !!page.lib));
  for (const b of document.querySelectorAll('#types button')) b.setAttribute('aria-pressed', String(page.op === 'search' && b.dataset.type === page.type)); } }
$('back').onclick = back;

$('refresh').onclick = () => page && show({ ...page, items: undefined }, false, true);
$('playall').onclick = () => page?.head && play(page.head);
$('likehead').onclick = () => like(-1);
$('head').addEventListener('contextmenu', e => { if (page?.head?.kind === 'album' && !e.target.closest('button')) menu(page.head, e.clientX, e.clientY); });
$('queueall').onclick = () => page?.head && queue(page.head);

const LABELS = { playlists: 'Your playlists', liked: 'Liked Songs', albums: 'Saved albums', artists: 'Artists you follow', recent: 'Recently played' };
const LIB_LABELS = { albums: 'Your albums', artists: 'Your artists', songs: 'Your songs', genres: 'Genres', folders: 'Your music folders' };
const library = (what, fresh) => show({ op: 'list', what, lib: libMode, label: (libMode ? LIB_LABELS : LABELS)[what], req: { op: 'list', what } }, true, fresh);
for (const b of document.querySelectorAll('#side button')) b.onclick = () => { stack.length = 0; page = null; setLib(!!b.dataset.lib); library(b.dataset.list); };
function search(now) {
  clearTimeout(searchTimer); const q = $('q').value.trim(); if (!q) return;
  searchTimer = setTimeout(() => { if (page?.op === 'search') { page = stack.pop() || null; } show({ op: 'search', type: searchType, lib: libMode, label: '“' + q + '”', req: { op: 'search', q, type: searchType } }); }, now ? 0 : 400);
}
$('q').oninput = () => search(false);
$('q').onkeydown = e => { if (e.key === 'Escape' && !$('recent').hidden) { $('recent').hidden = true; e.preventDefault(); return; } if (e.key === 'Enter') { search(true); remember($('q').value, searchType); $('recent').hidden = true; } else if (e.key === 'ArrowDown') { list.focus(); select(Math.max(0, sel)); e.preventDefault(); } };
for (const b of document.querySelectorAll('#types button')) b.onclick = () => { $('recent').hidden = true; searchType = b.dataset.type; if ($('q').value.trim()) search(true); else { $('q').focus(); $('recent').hidden = true; } /* ready to type, without the previous searches in the way */ for (const o of document.querySelectorAll('#types button')) o.setAttribute('aria-pressed', String(o === b)); };
$('types').querySelector('[data-type=track]').setAttribute('aria-pressed', 'true');

// for tests
window.browse = { show, open, play, queue, like, more, back, search, library, page: () => page, select, menu, recent, remember, drawRecent, setLib };
window.goTo = s => { setLib(s.startsWith('lib-')); library(s.replace(/^lib-/, '')); };
setLib(LIB || args.get('start')?.startsWith('lib-'));
library((args.get('start') || (LIB ? 'albums' : 'playlists')).replace(/^lib-/, ''));
