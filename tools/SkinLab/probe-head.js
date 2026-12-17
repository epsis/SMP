// SkinLab: put in front of the player's engine by the tool (never part of the player itself). Watches what the skin asks for.
const LAB = window.__lab = {
  block: __BLOCK__, words: new Set(__WORDS__), msgs: [], logs: [], errors: [], ranOk: {}, touched: {}, coms: {}, code: [], t0: performance.now(), readyMs: null, handed: false, done: false, result: null, now: 'loading',
  stop: new Set(['closed', 'min', 'return', 'openView', 'currentView', 'closeView', 'url', 'resizing', 'drag', 'menu', 'openLibrary', 'far']),
  host(m) {
    this.msgs.push(m); if (m.t === 'log') { this.logs.push(m.m); return this.post(m); }
    if (m.t === 'loaded') this.readyMs ??= Math.round(performance.now() - this.t0);
    if (m.t === 'closed') this.handed = true;
    if (this.block && this.stop.has(m.t)) return;
    this.post(m);
  },
  post: m => window.chrome.webview.postMessage(m),
  touch(owner, name) { const k = owner + '.' + name; this.touched[k] = (this.touched[k] || 0) + 1; }, // owner: an element's tag, or ~ and the name of a WMP object
  ran(el, name) { const k = el.tag + '#' + el.id + ' ' + name; this.ranOk[k] = (this.ranOk[k] || 0) + 1; },
  err(e, el, name) {
    const where = el ? el.tag + (el.id ? '#' + el.id : '') + ' ' + name : name, at = this.place(e, el, name), key = where + '|' + e.message;
    const was = this.errors.find(x => x.key === key); if (was) { was.n++; return; } this.errors.push({ key, n: 1, where, message: e.message, ...at, during: this.now });
  },
  /** File and line of a script error: the engine runs all of a view's scripts as one piece, with 3 lines before them. */
  place(e, el, name) {
    for (const f of String(e.stack || '').split('\n').slice(1)) {
      const m = /<anonymous>:(\d+):(\d+)\)?$/.exec(f.trim()); if (!m || /at eval \(|\$out\.ev/.test(f)) continue; let line = +m[1] - 4 + 1;
      for (const [file, src] of this.code) { const lines = src.split('\n'); if (line >= 1 && line <= lines.length) return { file, line, text: lines[line - 1].trim().slice(0, 160) }; line -= lines.length + 1; if (line < 1) break; }
    }
    return el && el.ev[name] ? { file: 'in the .wms', text: String(el.ev[name]).replace(/\s+/g, ' ').trim().slice(0, 160) } : {};
  },
};
