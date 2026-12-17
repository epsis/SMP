
// ---------------------------------------------------------------- SkinLab: added to the end of the player's engine by the tool
{
  const WMP = __WMP__; // { owner: { a: [...], m: [...], e: [...] } }, '!spotify': [...], '!harmless': [...]
  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const FAMILY = t => /^(play|pause|stop|next|prev|mute|shuffle|repeat|minimize|close|return)button$/.test(t) ? 'button' : /element$/.test(t) && t !== 'element' ? 'buttonelement' : t === 'customslider' ? t : /slider$/.test(t) || t === 'progressbar' ? 'slider'
    : /text$/.test(t) ? 'text' : t === 'wmpeffects' ? 'effects' : t === 'wmpvideo' ? 'video' : t === 'itemsplaylist' ? 'playlist' : t === 'popup' ? 'listbox' : t;
  const DATA = { player: 'player', controls: 'controls', settings: 'settings', network: 'network', currentmedia: 'media', currentplaylist: 'playlist_object', mediacenter: 'mediacenter' };
  const NEXT = { player: { controls: 'controls', settings: 'settings', currentmedia: 'media', currentplaylist: 'playlist_object', network: 'network', dvd: 'dvd', error: 'error', closedcaption: 'closedcaption', mediacollection: 'mediacollection', cdromcollection: 'cdromcollection', playlistcollection: 'playlistcollection' }, controls: { currentitem: 'media' } };
  const COM = { playlist_object: 'playlist', mediacollection: 'mediaCollection', playlistcollection: 'playlistCollection', cdromcollection: 'cdromCollection', closedcaption: 'closedCaption' };
  const ownerOf = o => o[0] === '~' ? (o === '~playlist' ? 'playlist_object' : lc(o.slice(1))) : FAMILY(o), touchedAs = k => { const i = k.indexOf('.'); return [ownerOf(k.slice(0, i)), k.slice(i + 1)]; };
  const lists = (o, k) => WMP[o]?.[k] || [], inAny = (list, o, n) => WMP[list].includes(o + '.' + n) || WMP[list].includes(o + '.*') || WMP[list].includes('any.' + n);
  const empty = f => { const s = Function.prototype.toString.call(f).replace(/\s+/g, ' '); return /\{ ?\}$/.test(s) || /=> ?\(?(0|''|""|false|true|nothing|emptyPlaylist|undefined)\)?$/.test(s); };
  const fires = new Set([...El.toString().matchAll(/fire\('(\w+)'/g), ...[release, setHover, key, dragSlider, closeView, startTimer, resizeEvent, startResize].flatMap(f => [...String(f).matchAll(/fire\('(\w+)'/g)])].map(m => m[1]).concat('onload', 'onclose', 'onresize', 'onmousedown', 'ondblclick', 'ondragbegin', 'onkeydown', 'onkeypress', 'onkeyup', 'onendmove', 'onendalphablend', 'ontimer'));

  /** How well the engine does one thing a skin can use: ok, part (always the same answer), stub (accepted, does nothing), none, spotify (can't be done), skin (WMP doesn't have it either). */
  function support(owner, name) {
    const n = lc(name); if (inAny('!spotify', owner, n)) return 'spotify'; if (inAny('!harmless', owner, n)) return 'ok'; if (owner === 'event') return !lists('event', 'a').includes(n) ? 'skin' : /element$/.test(n) ? 'none' : 'ok'; if (owner === 'mediacenter') return 'ok';
    for (const s of ['none', 'stub']) if (WMP['!' + s].includes(owner + '.' + n) || WMP['!' + s].includes('any.' + n)) return s;
    const com = owner === 'playlist' || owner === 'error' && !LAB.coms.error ? null : LAB.coms[COM[owner] || owner];
    if (com) {
      const d = new Map(Object.entries(Object.getOwnPropertyDescriptors(com)).map(([k, v]) => [lc(k), v])).get(n);
      if (d) return d.get ? (d.set && empty(d.set) && n === 'url' ? 'part' : 'ok') : typeof d.value === 'function' ? (empty(d.value) ? 'stub' : 'ok') : typeof d.value === 'object' ? 'ok' : 'part';
      const base = n.replace(/_onchange$/, ''); if (base !== n && support(owner, base) !== 'none' && support(owner, base) !== 'skin') return 'ok'; if (WATCH[n] || WATCH[owner + '.' + n]) return 'ok';
      return ['a', 'm', 'e'].some(k => lists(owner, k).includes(n)) ? 'none' : 'skin';
    }
    if (/_onchange$/.test(n)) { const b = support(owner, n.slice(0, -9)); return b === 'skin' || b === 'spotify' ? b : 'ok'; }
    if (/^on/.test(n)) return fires.has(n) ? 'ok' : lists(owner, 'e').includes(n) || lists('any', 'e').includes(n) ? 'none' : 'skin';
    const kind = kindOf(owner === 'buttonelement' ? 'playelement' : owner), ms = METHODS[kind] || BASE_METHODS, known = lists(owner, 'a').includes(n) || lists('any', 'a').includes(n), method = lists(owner, 'm').includes(n) || lists('any', 'm').includes(n);
    if (ms[n]) return empty(ms[n]) ? 'stub' : 'ok'; if (method) return 'none';
    if (owner === 'theme' || owner === 'view' && ['scriptfile', 'titlebar', 'title'].includes(n)) return 'ok';
    if (!known) return 'skin';
    return LAB.words.has(n) || (kind === 'eq' && /^gainlevel/.test(n)) || /^(min|max)(width|height)$/.test(n) ? 'ok' : 'none';
  }
  LAB.sdk = () => Object.entries(WMP).filter(([o]) => o[0] !== '!' && o !== 'event').flatMap(([o, l]) => ['a', 'm', 'e'].flatMap(k => (l[k] || []).map(n => [o, n, o === 'any' ? support('button', n) : support(o, n)])));

  /** Asking for what the engine does anyway isn't a gap. */
  const AS_IS = { slide: 'false', columnsvisible: 'false', playlistitemsvisible: 'true', checkboxesvisible: 'false', allowitemediting: 'false', allowcolumnsorting: 'false', toolbarvisible: 'false', editbuttonvisible: 'false', multiselect: 'false', popup: 'false', sorted: 'false', readonly: 'false', justification: 'left', wordwrap: 'false', scrollingdirection: 'left', fullscreen: 'false' };
  /** Everything the whole skin mentions, also in parts that were never opened. */
  function scan(m) {
    const uses = {}, tags = new Map(), add = (o, n, where, v) => { let same; if (AS_IS[lc(n)] !== undefined && lc(v ?? '') === AS_IS[lc(n)]) same = true; const any = !lists(o, 'a').concat(lists(o, 'm'), lists(o, 'e')).includes(lc(n)) && ['a', 'm', 'e'].some(k => lists('any', k).includes(lc(n))) && !(o in DATA); const k = (any ? 'any' : o) + '.' + lc(n); const u = uses[k] ??= { status: 'ok', n: 0, where }; const st = same ? 'ok' : support(o, n); if (st !== 'ok' && u.status === 'ok') { u.status = st; u.where = where; } u.n++; };
    const tree = parse(m.wms), code = []; const unknown = {};
    const walk = n => {
      if (n.tag !== '#top' && n.tag !== 'theme') {
        const o = DATA[n.tag] || FAMILY(n.tag); if (n.attrs.id) { const l = tags.get(lc(n.attrs.id)) || new Set(); l.add(o); tags.set(lc(n.attrs.id), l); }
        if (!WMP[o] && o !== 'mediacenter') unknown[n.tag] = (unknown[n.tag] || 0) + 1;
        else for (const [k, v] of Object.entries(n.attrs)) { if (k !== 'id') add(o, k, `<${n.tag}${n.attrs.id ? ' id=' + n.attrs.id : ''}>`, String(v).trim()); if (/^on|_onchange$/.test(k) || /^\s*(jscript|javascript|wmpprop|wmpenabled|wmpdisabled):/i.test(v) || DATA[n.tag]) code.push([`<${n.tag}> ${k}`, v.replace(/^\s*(jscript|javascript|wmpprop|wmpenabled|wmpdisabled):/i, '')]); }
      }
      n.kids.forEach(walk);
    }; walk(tree);
    const used = new Set((lc(JSON.stringify(tree)).match(/[\w.-]+\.js\b/g) || []).concat(base(m.wmsName || '').replace(/\.wms$/, '.js')));
    for (const [n, s] of Object.entries(m.scripts)) if (used.has(lc(n))) code.push([n, s]);
    for (const [where, src] of code) {
      const clean = src.replace(/\/\*[\s\S]*?\*\//g, ' ').replace(/(^|[^:'"])\/\/[^\n]*/g, '$1 ');
      for (const x of clean.matchAll(/(?<![\w$.])([A-Za-z_$][\w$]*)((?:\s*\.\s*[A-Za-z_]\w*)+)/g)) {
        const root = lc(x[1]), chain = x[2].split('.').map(s => s.trim()).filter(Boolean); let owners = root === 'view' ? ['view'] : root === 'player' || root === 'theme' || root === 'event' ? [root] : root === 'mediacenter' ? [] : [...(tags.get(root) || [])];
        for (const c of chain) { if (!owners.length) break; for (const o of owners) if (o !== 'mediacenter') add(o, c, where); owners = owners.map(o => NEXT[o]?.[lc(c)]).filter(Boolean); }
      }
    }
    const ids = {}, vs = tree.kids.flatMap(k => k.tag === 'theme' ? k.kids : [k]).filter(k => k.tag === 'view'); vs.forEach((v, i) => { const w = n => { if (n.attrs.id) (ids[lc(n.attrs.id)] ??= []).push(v.attrs.id || 'window ' + (i + 1)); n.kids.forEach(w); }; w(v); });
    const defined = new Set(); for (const [, src] of Object.entries(m.scripts)) for (const x of src.matchAll(/(?:\bfunction\s+|\bvar\s+|,\s*|^\s*)([A-Za-z_$][\w$]*)\s*(?=\(|=[^=]|,|;|$)/gm)) defined.add(x[1]);
    for (const [k, u] of Object.entries(uses)) if (/^(equalizersettings\.|settings\.(balance|rate)$)/.test(k) && u.status === 'spotify') u.status = 'ok'; // heard on the user's own files
    return { uses, ids, defined: [...defined], special: lc(m.skin) in TWEAKS, unknownTags: unknown,
 views: tree.kids.flatMap(k => k.tag === 'theme' ? k.kids : [k]).filter(k => k.tag === 'view').map(v => v.attrs.id || '') };
  }

  // ---- where things are
  const shown = el => { for (let e = el; e; e = e.parent) { if (e.dom || e.kind === 'part') { if (!e.get('visible')) return false; if (e.kind !== 'part' && e.kind !== 'view' && toNum(e.p.alphablend, 255) < 8) return false; } } return true; };
  const boxOf = el => { let x = 0, y = 0; const b = el.kind === 'part' ? el.parent : el; for (let e = b; e && e.kind !== 'view'; e = e.parent) { x += e.get('left'); y += e.get('top'); } return { x, y, w: b.size('width'), h: b.size('height') }; };
  const name = el => `${el.tag}${el.id ? '#' + el.id : ''}`;
  /** Points of the window where the mouse reaches it, and what is in the way where it doesn't. */
  const inside = (el, box) => { for (let e = el.parent; e; e = e.parent) if (e === box) return true; return false; };
  const called = e => name(e) + (e.id ? '' : ` (${e.p.backgroundimage || e.p.image || e.p.mappingimage || 'no picture'} at ${e.get('left')},${e.get('top')})`);
  /** Why the mouse falls through it: its map has no such colour, or a box around it cuts it away. */
  function fallsThrough(el) {
    const own = [];
    if (el.kind === 'part') { const q = groupParts(el.parent).find(q => q.el === el); if (q) for (let i = 0; i < q.d.data.length / 4; i++) if (q.d.data[i * 4 + 3]) own.push([i % q.d.width, (i / q.d.width) | 0]); if (!own.length) return { why: 'has no area in its map picture' }; }
    else for (let i = 1; i < 20; i++) for (let j = 1; j < 20; j++) own.push([el.size('width') * i / 20, el.size('height') * j / 20]);
    if (el.kind === 'custom' && own.every(([i, j]) => sliderValueAt(el, i, j) === null)) return { why: 'has no area in its map picture' };
    const b = boxOf(el);
    for (let e = el.parent; e && e.kind !== 'view'; e = e.parent) if (e.kind === 'subview') { const o = boxOf(e); let cut = 0; for (const [i, j] of own) { const px = b.x + i - o.x, py = b.y + j - o.y; if (px < 0 || py < 0 || px >= o.w || py >= o.h ? e.dom.style.overflow === 'hidden' : e.mask && !e.mask.a(px, py)) cut++; } if (cut === own.length) return { why: 'is cut away by the box around it', by: called(e) }; }
    return { why: 'is see-through everywhere' };
  }
  function reach(el) {
    const b = boxOf(el), W = view.size('width'), H = view.size('height'), x0 = Math.max(0, Math.ceil(b.x)), y0 = Math.max(0, Math.ceil(b.y)), x1 = Math.min(W, b.x + b.w), y1 = Math.min(H, b.y + b.h);
    if (b.w < 1 || b.h < 1) return { why: 'has no size' }; if (x1 <= x0 || y1 <= y0) return { why: 'is outside the window' };
    const step = Math.max(1, Math.floor(Math.sqrt((x1 - x0) * (y1 - y0) / 700))), pts = [], over = {};
    const look = (s, ox = 0) => { for (let y = y0 + ox; y < y1; y += s) for (let x = x0 + ox; x < x1; x += s) { const r = hit(view, x, y); if (r?.el === el) pts.push([x, y, r.x, r.y]); else { const k = r?.el ? (inside(el, r.el) ? 'see-through' : name(r.el) + (r.el.id ? "" : ` (${r.el.p.backgroundimage || r.el.p.image || "no picture"} at ${r.el.get("left")},${r.el.get("top")})`)) : 'see-through'; over[k] = (over[k] || 0) + 1; } } };
    look(step); if (!pts.length && step > 1) look(Math.max(1, step >> 1), 1);
    if (pts.length) return { pts }; const top = Object.entries(over).sort((a, b) => b[1] - a[1])[0]?.[0];
    if (el.kind === 'group' && el.kids.some(k => called(k) === top)) return { own: true }; return top === 'see-through' ? fallsThrough(el) : { why: 'is covered', by: top };
  }
  /** Looking for a way to something covered takes a quarter of a second, so it is done again only when something in the window has moved, opened or changed its picture. */
  const WHERE = ['visible', 'left', 'top', 'width', 'height', 'zindex', 'alphablend', 'enabled', 'image', 'backgroundimage', 'mappingimage', 'passthrough'], blocked = new Map();
  const arrangement = () => { let s = ''; for (const e of all) if (e.dom || e.kind === 'part') { for (const k of WHERE) s += e.p[k] + ','; s += e.kind === 'text' ? '' : e.size('width') + 'x' + e.size('height') + ';'; } return s; };
  const find = el => { const now = arrangement(), was = blocked.get(el); if (was?.now === now) return was.at; const at = reach(el); if (at.pts) blocked.delete(el); else blocked.set(el, { now, at }); return at; };
  const middle = (el, pts) => pts.find(p => [[2, 0], [-2, 0], [0, 2], [0, -2]].every(([a, b]) => hit(view, p[0] + a, p[1] + b)?.el === el)) || pts[pts.length >> 1];
  const mouse = (type, x, y, buttons) => root.dispatchEvent(new PointerEvent(type, { clientX: x, clientY: y, screenX: x, screenY: y, button: type === 'pointermove' ? -1 : 0, buttons, bubbles: true, cancelable: true, pointerId: 1, isPrimary: true }));

  // ---- what changes
  const noise = new Set(), SKIP = new Set(['tooltip', 'uptooltip', 'downtooltip']);
  const snap = () => { const s = new Map(); all.forEach((e, i) => { for (const k in e.p) { const v = e.p[k]; if (!SKIP.has(k) && typeof v !== 'object' && typeof v !== 'function') s.set(i + '.' + k, v); } if (e.items) s.set(i + '.items', e.items.join('|')); }); return s; };
  const diff = (a, b) => { const d = []; for (const [k, v] of b) if (!noise.has(k) && a.get(k) !== v) d.push(k); return d; };
  const busy = () => all.some(e => e.anims && Object.keys(e.anims).length);
  const LESS = /^\$(eq|mc\.|balance|rate)/;
  /** Says what came of pressing something. */
  function judge(el, at, before) {
    const msgs = LAB.msgs.slice(at.msgs), errs = LAB.errors.slice(at.errors), ds = diff(before, snap()), own = all.indexOf(el), views = LAB.views || [];
    const unheard = k => /^(equalizersettings|videosettings)$/.test(all[k.split('.')[0]].tag), others = ds.filter(k => k !== own + '.down' && k !== own + '.value' && !unheard(k)), did = [];
    for (const m of msgs) {
      if (m.t === 'cmd') did.push('player: ' + m.name); else if (m.t === 'url') did.push('web page'); else if (m.t === 'closed') did.push('close'); else if (m.t === 'min') did.push('minimise'); else if (m.t === 'return') did.push('main window');
      else if (m.t === 'resizing' && m.on) did.push('resize'); else if (m.t === 'openLibrary') did.push('opens the Local tab'); else if (m.t === 'far') did.push('other window: ' + m.id + '.' + (m.call || m.set)); else if (m.t === 'viz') did.push('visualiser'); else if (m.t === 'pref' && !LESS.test(m.k)) did.push('remembers ' + m.k);
      else if (/^(openView|closeView|currentView)$/.test(m.t)) { if (views.some(v => lc(v) === lc(m.id))) did.push((m.t === 'closeView' ? 'closes ' : 'opens ') + m.id); else errs.push({ message: `window "${m.id}" is not in the skin` }); }
    }
    if (others.length) { const [i, k] = others[0].split('.'); did.push(`changes ${name(all[i])}.${k}` + (others.length > 1 ? ` and ${others.length - 1} more` : '')); }
    const stubs = Object.keys(LAB.touched).filter(k => !LAB.steady.has(k) && LAB.touched[k] !== at.touched[k]).map(touchedAs).map(([o, n]) => [o, n, support(o, n)]).filter(x => /none|stub|spotify/.test(x[2]));
    const only = msgs.some(m => m.t === 'pref' && LESS.test(m.k)) || ds.length > 0;
    const r = { did, stubs: [...new Set(stubs.map(s => `${s[2]}:${s[0]}.${s[1]}`))] };
    if (errs.length) return { ...r, out: 'error', error: errs[0].message, where: errs[0].where, file: errs[0].file, line: errs[0].line, text: errs[0].text };
    if (did.length) return { ...r, out: 'works' }; const real = stubs.filter(s => s[2] !== 'spotify');
    if (real.length) return { ...r, out: 'stub' }; if (stubs.length || ds.some(unheard) || msgs.some(m => m.t === 'pref' && LESS.test(m.k))) { const ear = ds.some(k => all[k.split('.')[0]].tag === 'equalizersettings') || msgs.some(m => m.t === 'pref' && /^\$(eq|balance|rate)/.test(m.k)); return { ...r, did: ear ? ['changes the equaliser'] : did, out: ear ? 'works' : 'spotify' }; }
    return { ...r, out: only ? 'self' : 'nothing' };
  }
  async function act(el, how) {
    LAB.now = 'pressing ' + name(el); const at = { msgs: LAB.msgs.length, errors: LAB.errors.length, touched: { ...LAB.touched } }, before = snap(); S.lastInput = performance.now();
    await how(); let r = null;
    for (let t = 0; t < 14; t++) { await sleep(40); r = judge(el, at, before); if (r.out === 'works' || r.out === 'error') break; }
    for (let t = 0; t < 30 && busy(); t++) await sleep(50);
    if (S.closing) { S.closing = false; startTimer(); } S.resize = null; S.press = null; S.drag = null; document.getElementById('pop')?.remove();
    if (!S.state.playing) { LAB.post({ t: 'cmd', name: 'play' }); for (let t = 0; t < 15 && !S.state.playing; t++) await sleep(40); }
    LAB.now = 'idle'; return r;
  }
  const pressable = el => (el.kind === 'button' || el.kind === 'part' || el.kind === 'text' || el.kind === 'group' || el.kind === 'subview' || el.kind === 'effects') && !!(el.ev.onclick || el.ev.onmousedown || el.ev.onmouseup || el.action) && !(el.kind === 'group' && el.kids.length && !el.ev.onclick);
  const slides = el => (el.kind === 'slider' || el.kind === 'custom') && Object.keys(el.ev).length > 0 && (el.tag !== 'progressbar' || /currentposition/i.test(Object.values(el.ev).join()));
  const codeOf = el => ['onmousedown', 'onmouseup', 'onclick', 'ondragend', 'onpositionchange', 'value_onchange'].filter(k => el.ev[k]).map(k => k + ': ' + el.ev[k].replace(/\s+/g, ' ').trim()).join('  ').slice(0, 300);
  const describe = (el, r) => { const b = boxOf(el); return { n: all.indexOf(el), el: name(el), kind: el.kind, label: el.p.uptooltip || el.p.tooltip || (el.kind === 'text' ? String(el.get('value')).slice(0, 40) : ''), code: codeOf(el), action: el.action || undefined, box: [b.x, b.y, b.w, b.h].map(Math.round), ...r }; };

  /** What is drawn over an element: what lies higher in each panel it sits in, and the panel's own picture when it is numbered below zero. */
  function above(el, W, H) {
    const c = document.createElement('canvas'); c.width = W; c.height = H; const g = c.getContext('2d', { willReadFrequently: true });
    const paint = (e, x, y) => {
      if (!e.dom || !e.get('visible') || e.kind === 'effects' || e.kind === 'video') return; x += e.get('left'); y += e.get('top'); const b = color(e.p.backgroundcolor); g.save(); g.globalAlpha *= Math.min(1, Math.max(0, toNum(getComputedStyle(e.dom).opacity, 1)));
      if (e.kind === 'list' || (e.kind === 'subview' && b)) { g.fillStyle = b || '#000'; g.fillRect(x, y, e.size('width'), e.size('height')); } if (e.cv && e.cv.width > 1) g.drawImage(e.cv, x, y); for (const k of e.kids) paint(k, x, y); g.restore();
    };
    for (let e = el; e.parent; e = e.parent) {
      const p = e.parent; let x = 0, y = 0; for (let a = p; a && a.kind !== 'view'; a = a.parent) { x += a.get('left'); y += a.get('top'); }
      if (e.order() < 0 && p.cv && p.cv.width > 1) g.drawImage(p.cv, x, y);
      const at = p.kids.indexOf(e); p.kids.forEach((k, i) => { if (k !== e && k.dom && (k.order() > e.order() || (k.order() === e.order() && i > at))) paint(k, x, y); });
    }
    return g.getImageData(0, 0, W, H).data;
  }
  /**
   * How much of a visualiser lies over the skin's frame: from just outside its box, the colour of what is there is followed
   * inwards. Where that goes on under the visualiser, the frame is covered. When everything is one colour nothing can be told.
   */
  function overFrame(v, el) {
    const { X, Y, w, h, W, H, under: d, shown: s } = v, seen = new Uint8Array(w * h), todo = [], px = (x, y) => { const i = (y * W + x) * 4; return x < 0 || y < 0 || x >= W || y >= H || d[i + 3] < 200 ? null : i; };
    const n = new Map(); let top = 0, main = null; for (let y = 0; y < h; y += 2) for (let x = 0; x < w; x += 2) { const i = px(X + x, Y + y); if (i == null) continue; const k = d[i] >> 3 << 10 | d[i + 1] >> 3 << 5 | d[i + 2] >> 3, c = (n.get(k) || 0) + 1; n.set(k, c); if (c > top) { top = c; main = i; } } // the screen itself: the commonest colour under it
    const screen = i => main != null && Math.abs(d[i] - d[main]) + Math.abs(d[i + 1] - d[main + 1]) + Math.abs(d[i + 2] - d[main + 2]) <= 24;
    const near = (a, b) => a != null && b != null && Math.abs(d[a] - d[b]) + Math.abs(d[a + 1] - d[b + 1]) + Math.abs(d[a + 2] - d[b + 2]) <= 9;
    const go = (x, y, from) => { if (x < 0 || y < 0 || x >= w || y >= h || seen[y * w + x]) return; const i = px(X + x, Y + y); if (near(from, i) && !screen(i)) { seen[y * w + x] = 1; todo.push([x, y, i]); } };
    for (let x = 0; x < w; x++) { go(x, 0, px(X + x, Y - 1)); go(x, h - 1, px(X + x, Y + h)); } for (let y = 0; y < h; y++) { go(0, y, px(X - 1, Y + y)); go(w - 1, y, px(X + w, Y + y)); }
    while (todo.length) { const [x, y, i] = todo.pop(); go(x + 1, y, i); go(x - 1, y, i); go(x, y + 1, i); go(x, y - 1, i); }
    const top4 = above(el, W, H), cuts = []; for (let a = el.parent, ox = el.get('left'), oy = el.get('top'); a && a.kind === 'subview'; ox += a.get('left'), oy += a.get('top'), a = a.parent) if (a.mask?.a) cuts.push({ m: a.mask, ox, oy }); // a panel's clippingColor cuts what is in it
    const hid = i => { const x = X + i % w, y = Y + Math.floor(i / w); if (cuts.some(q => !q.m.a(q.ox + x - X, q.oy + y - Y))) return true; return x < 0 || y < 0 || x >= W || y >= H || top4[(y * W + x) * 4 + 3] > 100; };
    let all4 = 0, over = 0; for (let i = 0; i < w * h; i++) if (s[i * 4 + 3] && !hid(i)) { all4++; if (seen[i]) over++; } return all4 ? over / all4 : 0;
  }
  function layout() {
    const W = view.size('width'), H = view.size('height'), out = []; let n = 0;
    for (const el of all) {
      if (!el.dom || el.kind === 'view' || !shown(el)) continue; n++; const b = boxOf(el), say = (what, more) => out.push({ el: name(el), what, more, box: [b.x, b.y, b.w, b.h].map(Math.round) });
      const pic = el.p.image || el.p.backgroundimage || el.p.mappingimage;
      if ((b.w < 1 || b.h < 1) && el.kind !== 'text' && pic) { say('no size', pic); continue; }
      if (b.x >= W || b.y >= H || b.x + b.w <= 0 || b.y + b.h <= 0) { if (b.w > 0 && b.h > 0) say(el.kind === 'effects' ? 'visualiser outside the window' : 'outside the window', `${Math.round(b.x)},${Math.round(b.y)}`); continue; }
      if (el.kind === 'text' && !el.p.scrolling && !el.p.wordwrap && el.get('value') !== '' && el.p.width !== undefined) { const m = measure(el); if (m > b.w + 3) say('text cut off', `"${String(el.get('value')).slice(0, 40)}" needs ${m}, has ${Math.round(b.w)}`); }
      if (el.kind === 'text' && el.p.height !== undefined && el.get('value') !== '' && b.h < fontPx(el) * 0.8) say('text too tall for its place', `${Math.round(fontPx(el))} in ${Math.round(b.h)}`);
      const im = el.kind === 'button' ? el.img('image') : el.kind === 'subview' ? el.background() : null, raw = im && (el.p.transparencycolor || el.p.clippingcolor) ? image(el.kind === 'button' ? el.p.image : el.p.backgroundimage) : null;
      if (im && raw && !im.art && im.w * im.h < 2e6) { const a = d => { const p = d.data().data; for (let i = 3; i < p.length; i += 4) if (p[i] > 8) return true; return false; }; if (im.seen ??= a(im) ? 1 : 2, im.seen === 2 && !/transparen|blank|empty/i.test(im.name) && a(raw) && !/\.gif$/i.test(im.name)) say('picture all see-through', im.name); }
    }
    try { cutScreens(); } catch { }
    for (const [el, v] of S.screens || []) { if (el.kind !== 'effects' || !shown(el)) continue; const o = overFrame({ ...v, X: Math.round(v.X), Y: Math.round(v.Y), w: Math.floor(v.w), h: Math.floor(v.h), W: Math.floor(v.W), H: Math.floor(v.H) }, el), b = boxOf(el); if (o > 0.015 && o < 0.6) out.push({ el: name(el), what: 'visualiser over the frame', more: Math.round(o * 1000) / 10 + '% of it', box: [b.x, b.y, b.w, b.h].map(Math.round) }); }
    return { checked: n, faults: out };
  }
  const moving = () => all.filter(e => e.dom && shown(e) && (e.kind === 'effects' || e.kind === 'video' || e.kind === 'text' || e.kind === 'list' || e.kind === 'slider' || e.kind === 'custom' || (e.an && e.an.name))).map(boxOf).map(b => [b.x, b.y, b.w, b.h].map(Math.round));

  async function run(budget, only) { // only: the numbers of the elements left over from the first time, tried in a fresh window before anything else has been opened
    const r = LAB.result = { id: view?.id, w: view?.size('width') || 0, h: view?.size('height') || 0, readyMs: LAB.readyMs, elements: all.length, controls: [], lists: [], layout: { checked: 0, faults: [] } }, end = performance.now() + budget;
    if (!view || !S.ready) { r.notReady = true; return; }
    LAB.now = 'idle'; const first = snap(); const touched0 = { ...LAB.touched }; for (let i = 0; i < 6; i++) { await sleep(250); for (const k of diff(first, snap())) noise.add(k); }
    LAB.steady = new Set(Object.keys(LAB.touched).filter(k => LAB.touched[k] !== touched0[k])); // what the skin asks all the time, whatever is pressed
    r.w = view.size('width'); r.h = view.size('height'); r.layout = layout(); r.moving = moving();
    const done = new Map(), wanted = only && new Set(only), todo = () => all.filter(e => (pressable(e) || slides(e)) && !done.has(e) && (!wanted || wanted.has(all.indexOf(e))) && shown(e));
    const sweep = async () => { for (let pass = 0, any = true; any && pass < 12 && performance.now() < end; pass++) {
      any = false; await sleep(0); // the window has to be able to answer between two long looks
      // closing and turning the player off come last, as they end things
      for (const el of todo().sort((a, b) => /close|exit|quit/i.test(codeOf(a) + a.id) - /close|exit|quit/i.test(codeOf(b) + b.id))) {
        if (performance.now() > end) { r.outOfTime = true; break; } if (!shown(el) || done.has(el)) continue; if (el.get('enabled') === false) continue;
        await sleep(0); const at = find(el); if (!at.pts) continue; any = true; let out;
        if (pressable(el)) { const [x, y] = middle(el, at.pts); out = await act(el, async () => { mouse('pointermove', x, y, 0); await sleep(20); mouse('pointerdown', x, y, 1); await sleep(40); mouse('pointerup', x, y, 0); mouse('click', x, y, 0); }); }
        else {
          const a = el.get('min'), z = el.get('max'), rank = { works: 0, error: 1, stub: 2, spotify: 3, self: 4, nothing: 5 };
          for (const f of [0.25, 0.7]) {
            const now = reach(el).pts; if (!now) break; let best = null, gap = 9; for (const p of now) { const v = sliderValueAt(el, p[2], p[3]); if (v === null) continue; const d = Math.abs((v - a) / (z - a || 1) - f); if (d < gap) { gap = d; best = p; } }
            if (!best) { out ??= { out: 'nothing', did: [], stubs: [] }; continue; } const [x, y] = best;
            const o = await act(el, async () => { mouse('pointermove', x, y, 0); await sleep(20); mouse('pointerdown', x, y, 1); await sleep(40); mouse('pointermove', x + 1, y, 1); await sleep(60); mouse('pointerup', x, y, 0); }); if (!out || rank[o.out] < rank[out.out]) out = o; if (el.eqBand) (r.eq ??= []).push([el.eqBand, name(el), vertical(el) || el.size('height') > el.size('width') ? 'v' : 'h', Math.round(x), Math.round(y), toNum(S.prefs['$eq' + el.eqBand])]); if (o.out === 'error') { out = o; break; }
          }
        }
        done.set(el, { ...describe(el, out) }); if (pressable(el) && out?.did.some(d => d.startsWith('changes '))) openers.push(el); mouse('pointermove', -5, -5, 0);
      }
    } };
    const openers = [], left = () => all.some(e => (pressable(e) || slides(e)) && !done.has(e) && !(shown(e) && e.get('enabled') === false)), press = async el => { const at = shown(el) && el.get('enabled') !== false && pressable(el) && reach(el); if (!at?.pts) return; const [x, y] = middle(el, at.pts); await act(el, async () => { mouse('pointermove', x, y, 0); await sleep(20); mouse('pointerdown', x, y, 1); await sleep(40); mouse('pointerup', x, y, 0); mouse('click', x, y, 0); }); mouse('pointermove', -5, -5, 0); };
    if (r.w > 1 && r.h > 1 && wanted) await sweep();
    else if (r.w > 1 && r.h > 1) {
      await sweep();
      // what is still hidden or covered may be behind something that was opened and closed again: press those once more
      for (let round = 0; round < 2 && left() && performance.now() < end; round++) for (const el of [...openers]) { if (!left() || performance.now() > end) break; const n = done.size; await press(el); await sweep(); if (done.size === n && left()) { await press(el); await sweep(); } if (done.size > n) round = 0; } // pressed back, so that of two drawers that are both open one at a time gets shut
      // "Show info" does nothing while info shows: try again after each of the others
      const idle = () => [...done].filter(([e, d]) => (d.out === 'nothing' || d.out === 'self') && pressable(e)).map(([e]) => e), again = async (twice = true, one = null) => { for (const el of one ? [one] : idle()) { const at = shown(el) && el.get('enabled') !== false && reach(el); if (!at?.pts || performance.now() > end) continue; const [x, y] = middle(el, at.pts), out = await act(el, async () => { mouse('pointermove', x, y, 0); await sleep(20); mouse('pointerdown', x, y, 1); await sleep(40); mouse('pointerup', x, y, 0); mouse('click', x, y, 0); }); mouse('pointermove', -5, -5, 0); if (out.out !== 'nothing' && out.out !== 'self') done.set(el, describe(el, out)); else if (twice) await again(false, el); } };
      if (idle().length) { await again(); for (const el of [...openers].slice(0, 14)) { if (!idle().length || performance.now() > end) break; await press(el); await again(); } }
      S.lastInput = performance.now(); LAB.post({ t: 'cmd', name: 'pause' }); for (let t = 0; t < 20 && S.state.playing; t++) await sleep(40); await sleep(150); await sweep(); // Play can only be pressed while paused
      LAB.post({ t: 'cmd', name: 'play' }); await sleep(200);
    }
    for (const el of wanted ? [] : all.filter(e => (pressable(e) || slides(e)) && !done.has(e))) {
      if (!shown(el)) done.set(el, describe(el, { out: 'hidden' })); else if (el.get('enabled') === false) done.set(el, describe(el, { out: 'disabled' }));
      else { await sleep(0); const at = find(el); if (at.own) continue; done.set(el, describe(el, at.pts ? { out: 'untried' } : { out: 'unreachable', why: at.why, by: at.by })); }
    }
    r.controls = [...done.values()];
    for (const el of all) if (el.kind === 'list' && shown(el) && String(el.p.playlistitemsvisible) !== 'false') r.lists.push({ el: name(el), tag: el.tag, rows: el.dom.querySelectorAll('.row').length, w: Math.round(el.size('width')), h: Math.round(el.size('height')) });
    if (!wanted && view.get('resizable') && r.w > 1) { LAB.now = 'resizing'; S.lastInput = -1e9; const w = r.w, h = r.h; view.set('width', w + 120); view.set('height', h + 90); await sleep(500); r.resized = [view.size('width'), view.size('height')]; view.set('width', w); view.set('height', h); await sleep(300); LAB.now = 'idle'; }
  }
  LAB.begin = (budget, only) => { run(budget, only).catch(e => { LAB.result ??= {}; LAB.result.labError = e.stack || String(e); }).finally(() => { LAB.done = true; }); return 'started'; };
  /** After the player events at the end: everything this view taught us. */
  LAB.finish = () => {
    const handlers = all.flatMap(e => Object.keys(e.ev).map(k => e.tag + '#' + e.id + ' ' + k));
    return { ...LAB.result, errors: LAB.errors.map(({ key, ...e }) => e), logs: [...new Set(LAB.logs)], handlers: new Set(handlers).size, handlersRun: Object.keys(LAB.ranOk).length, unknown: Object.entries(LAB.touched).map(([k, n]) => { const [f, m] = touchedAs(k); return [f + '.' + m, support(f, m), n]; }).filter(x => x[1] !== 'ok') };
  };
  LAB.scan = () => scan(S.init);
  LAB.setViews = v => { LAB.views = v; };
}
