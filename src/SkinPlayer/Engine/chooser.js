// The window "Choose a visualiser": still pictures for everything, moving ones for what the mouse is on and what is selected.
(() => {
'use strict';
const $ = id => document.getElementById(id), host = m => window.chrome.webview.postMessage(m), grid = $('grid'), sheet = $('all'), V = SkinViz;
let items = [], shown = [], filter = 'all', selected = null, inUse = null, cols = 1, tw = 170, th = 170;
const tiles = new Map(), broken = new Map(), fresh = new Set(), noPicture = new Set();
const kinds = { all: () => true, star: i => i.star, wmp: i => /^(classic|film)\/(?!plug-)/.test(i.id), milk: i => i.id.startsWith('milk/'), plug: i => i.id.startsWith('film/plug-') }; // WinAmp: the MilkDrop presets, built-in and added
const bench = document.createElement('div'); bench.style.cssText = 'position:fixed;left:-900px;top:0;width:240px;height:180px;overflow:hidden'; document.body.appendChild(bench);
const big = new V.Screen($('big'), 720), small = new V.Screen(null, 400), maker = new V.Screen(bench, 320); maker.blend = 0; small.blend = 0;

// ---- the grid: only the tiles in view exist
function fill(keep) {
  const q = $('search').value.trim().toLowerCase().split(/\s+/).filter(Boolean);
  shown = items.filter(i => kinds[filter](i) && q.every(w => (i.name + ' ' + i.group).toLowerCase().includes(w)));
  for (const b of document.querySelectorAll('nav button')) b.setAttribute('aria-pressed', b.dataset.f === filter);
  small.stop(); for (const t of tiles.values()) t.remove(); tiles.clear(); if (!keep) grid.scrollTop = 0; place(); counts();
}
function counts() {
  const stars = items.filter(i => i.star).length, searching = $('search').value.trim();
  $('count').textContent = shown.length ? `${shown.length} of ${items.length} visualisers, ${stars} ${stars === 1 ? 'favourite' : 'favourites'}` : filter === 'star' && !stars ? 'No favourites yet. Click the star on the ones you like.' : 'Nothing found.';
  $('hint').textContent = stars ? 'The next and previous buttons of a skin go through your favourites.' : 'Star the ones you like. The next and previous buttons of a skin then go through only those; without favourites they go through all.';
}
function place() {
  cols = Math.max(1, Math.floor(grid.clientWidth / 160)); tw = Math.floor(grid.clientWidth / cols); th = Math.round((tw - 22) * 0.75) + 60; sheet.style.height = Math.ceil(shown.length / cols) * th + 'px';
  const a = Math.max(0, Math.floor(grid.scrollTop / th) - 1) * cols, z = Math.min(shown.length, (Math.ceil((grid.scrollTop + grid.clientHeight) / th) + 1) * cols), keep = new Set();
  for (let i = a; i < z; i++) {
    const it = shown[i]; keep.add(it.id); let t = tiles.get(it.id); if (!t) { t = tile(it); tiles.set(it.id, t); sheet.appendChild(t); }
    t.style.cssText = `left:${i % cols * tw}px;top:${Math.floor(i / cols) * th}px;width:${tw - 8}px;height:${th - 8}px`;
  }
  for (const [id, t] of tiles) if (!keep.has(id)) { if (small.parent && t.contains(small.parent)) small.stop(); t.remove(); tiles.delete(id); }
}
function tile(it) {
  const make = (tag, cls, text) => { const e = document.createElement(tag); e.className = cls; if (text) e.textContent = text; return e; }, t = make('div', 'tile'); t.it = it; t.id = 't' + items.indexOf(it); t.title = it.name; t.setAttribute('role', 'option'); t.setAttribute('aria-label', it.name);
  const s = make('button', 'star'); s.tabIndex = -1; s.onclick = e => { e.stopPropagation(); star(it); }; s.ondblclick = e => e.stopPropagation();
  t.append(make('div', 'pic'), make('div', 'name', it.name), make('div', 'grp', it.group), s); t.onclick = () => select(it); t.ondblclick = () => use(it);
  t.onmouseenter = () => { hovering = it; hoverAt = performance.now(); }; t.onmouseleave = () => { if (hovering === it) { hovering = null; small.stop(); } }; picture(t); mark(t); return t;
}
function picture(t) {
  const p = t.firstChild, it = t.it; if (broken.has(it.id)) { p.textContent = "Can't be shown"; return; } const url = '/thumb/' + encodeURIComponent(it.id).replace(/'/g, '%27') + '?' + (it.at || 0);
  if (fresh.has(it.id)) { p.style.backgroundImage = `url("${url}")`; return; } if (noPicture.has(it.id)) return;
  const im = new Image(); im.onload = () => { fresh.add(it.id); p.style.backgroundImage = `url("${url}")`; }; im.onerror = () => noPicture.add(it.id); im.src = url;
}
function mark(t) {
  const it = t.it, s = t.lastChild; t.classList.toggle('on', it === selected); t.setAttribute('aria-selected', it === selected);
  s.textContent = it.star ? '★' : '☆'; s.classList.toggle('on', !!it.star); s.title = it.star ? 'Remove from favourites' : 'Add to favourites'; s.setAttribute('aria-label', s.title + ': ' + it.name);
}

// ---- what the user does
function star(it) { it.star = !it.star; host({ t: 'star', id: it.id, on: it.star }); if (filter === 'star') fill(true); else { const t = tiles.get(it.id); if (t) mark(t); counts(); } side(); }
function select(it, scroll) {
  const was = selected; selected = it; for (const i of [was, it]) { const t = i && tiles.get(i.id); if (t) mark(t); } side(); const n = shown.indexOf(it);
  if (scroll && n >= 0) { const y = Math.floor(n / cols) * th; if (y < grid.scrollTop) grid.scrollTop = y; else if (y + th > grid.scrollTop + grid.clientHeight) grid.scrollTop = y + th - grid.clientHeight; place(); }
  const t = tiles.get(it.id); if (t) grid.setAttribute('aria-activedescendant', t.id);
}
function side() {
  const it = selected, used = it && inUse === it.id, why = it && broken.get(it.id); $('what').textContent = it?.name || ''; $('from').textContent = !it ? '' : why ? "Can't be shown: " + why.slice(0, 120) : it.group + (used ? ' · in use' : '');
  $('use').disabled = !it || used || !!why; $('use').textContent = used ? 'In use' : 'Use this one'; $('fav').disabled = !it; $('fav').textContent = it?.star ? '★ Favourite' : '☆ Favourite';
}
function use(it) { if (!it || broken.has(it.id)) return; inUse = it.id; host({ t: 'use', id: it.id }); side(); }
function fail(id, why) { broken.set(id, why); const t = tiles.get(id); if (t) picture(t); if (selected?.id === id) side(); }

// ---- moving pictures
let hovering = null, hoverAt = 0, making = null, madeAt = 0, waitedSince = 0, heard = -1e9, frames = 0;
/** One at a time, the pictures that are still missing for what is in view. */
function make(now) {
  if (!making) {
    const t = [...tiles.values()].find(({ it }) => noPicture.has(it.id) && !broken.has(it.id) && (!it.id.startsWith('film/') || !big.id?.startsWith('film/') || big.id === it.id)); // originals run one at a time
    if (!t) { maker.stop(); return; } making = t.it; madeAt = 0; waitedSince = now; maker.show(making.id, (id, why) => { fail(id, why); if (making?.id === id) making = null; }); return;
  }
  maker.frame(now); const ready = making.id.startsWith('film/') ? maker.v?.seen > 0 : !making.id.startsWith('milk/') || maker.v?.ready;
  if (!ready) { if (now - waitedSince > 20000) { fail(making.id, 'it takes too long'); making = null; } return; }
  madeAt ||= now; if (now - madeAt < chooser.time) return;
  const c = document.createElement('canvas'); c.width = 240; c.height = 180; const g = c.getContext('2d'); g.fillRect(0, 0, 240, 180); g.drawImage(maker.canvas, 0, 0, 240, 180); const it = making; making = null;
  host({ t: 'thumb', id: it.id, data: c.toDataURL('image/jpeg', 0.8).split(',')[1] }); noPicture.delete(it.id); fresh.add(it.id); it.at = Math.floor(now); setTimeout(() => { const t = tiles.get(it.id); if (t) picture(t); }, 250);
}
function frame(now) {
  requestAnimationFrame(frame); if (document.hidden) return; frames++; const s = V.sound; if (s.live) heard = now; s.pretend = now - heard > 1500;
  const label = s.pretend ? 'Nothing is playing: moving to a built-in demo tune' : 'Moving to your music'; if ($('hear').textContent !== label) $('hear').textContent = label;
  if (selected && !broken.has(selected.id)) { if (big.id !== selected.id) big.show(selected.id, fail); big.frame(now); } else big.stop();
  if (hovering && now - hoverAt > 180 && hovering !== selected && !broken.has(hovering.id) && !hovering.id.startsWith('film/')) {
    const t = tiles.get(hovering.id); if (t) { if (small.parent !== t.firstChild) { small.stop(); small.parent = t.firstChild; } small.show(hovering.id, fail); small.canvas.style.opacity = small.v.ready === false ? 0 : 1; small.frame(now); }
  }
  make(now); V.alive(now);
}

$('search').oninput = () => fill(); $('use').onclick = () => use(selected); $('fav').onclick = () => selected && star(selected); $('every').onchange = e => host({ t: 'every', s: +e.target.value });
$('folders').onclick = () => { const r = $('folders').getBoundingClientRect(); host({ t: 'folders', x: r.left, y: r.bottom }); };
for (const b of document.querySelectorAll('nav button')) b.onclick = () => { filter = b.dataset.f; fill(); };
grid.onscroll = place; new ResizeObserver(place).observe(grid);
grid.onkeydown = e => {
  const i = shown.indexOf(selected), d = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -cols, ArrowDown: cols, Home: -i, End: shown.length - 1 - i }[e.key];
  if (d !== undefined && shown.length) { select(shown[Math.max(0, Math.min(shown.length - 1, i < 0 ? 0 : i + d))], true); e.preventDefault(); } else if (e.key === 'Enter') use(selected); else if (e.key === ' ' && selected) { star(selected); e.preventDefault(); }
};
window.chrome.webview.addEventListener('message', ({ data: m }) => {
  if (m.t === 'new') { filter = 'all'; $('search').value = ''; fill(); const it = items.find(i => i.id === m.ids[0]); if (it) select(it, true); for (const id of m.ids) { noPicture.add(id); fresh.delete(id); } for (const t of tiles.values()) picture(t); return; } // pictures for them right away
  if (m.t !== 'list') return; items = m.items; inUse = m.current; $('every').value = String(m.every); const id = selected?.id || m.current; fill(true); const it = items.find(i => i.id === id) || items[0]; if (it) select(it, true);
});
window.chooser = { time: 1500, broken, noPicture, items: () => items, shown: () => shown, frames: () => frames, pick: id => select(items.find(i => i.id === id), true), star, use, show(f) { filter = f; fill(); }, hover(id) { hovering = items.find(i => i.id === id); hoverAt = 0; }, big, small };
requestAnimationFrame(frame); host({ t: 'ready' });
})();
