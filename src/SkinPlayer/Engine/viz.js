// Visualisers: what listens to the music and draws. Used by skins (engine.js) and by the visualiser chooser (chooser.js).
(() => {
'use strict';
const TAU = Math.PI * 2, clamp = (v, a, b) => Math.max(a, Math.min(b, v));
const host = m => window.chrome?.webview?.postMessage(m);

// ---------------------------------------------------------------- sound: the latest 2048 samples, kept up to date by the app
const N = 1024, BANDS = 40;
const sound = {
  l: new Float32Array(N), r: new Float32Array(N), m: new Float32Array(N), bytes: new Uint8Array(N).fill(128), bytesL: new Uint8Array(N).fill(128), bytesR: new Uint8Array(N).fill(128),
  spectrum: new Float32Array(N / 2), bands: new Float32Array(BANDS), caps: new Float32Array(BANDS), capV: new Float32Array(BANDS), bass: 0, mid: 0, treble: 0, level: 0, beat: 0,
  pretend: false, playing: true, head: null, data: null, at: -1, quiet: 0, live: false,
  attach(buffer) { this.head = new Int32Array(buffer, 0, 4); this.data = new Int16Array(buffer, 16, 4096); },
  /** Once per frame, however many visualisers there are. */
  update(now) {
    if (now === this.at) return; const dt = clamp((now - this.at) / 1000, 0.001, 0.1); this.at = now;
    const d = this.data, live = this.live = !!(d && this.head[1]); this.quiet = live ? 0 : this.quiet + dt;
    for (let i = 0; i < N; i++) {
      let a = 0, b = 0;
      if (live) { a = d[1024 + i] / 32768; b = d[3072 + i] / 32768; }
      else if (this.pretend) { const t = now / 1000 + i / 44100; [a, b] = imagine(t); }
      this.l[i] = a; this.r[i] = b; const m = this.m[i] = (a + b) / 2; this.bytes[i] = 128 + m * 127; this.bytesL[i] = 128 + a * 127; this.bytesR[i] = 128 + b * 127;
    }
    fft(this.m, this.spectrum);
    let sum = 0; for (let i = 0; i < N; i += 4) sum += this.m[i] * this.m[i]; this.level += (Math.sqrt(sum / (N / 4)) - this.level) * Math.min(1, dt * 12);
    for (let b = 0; b < BANDS; b++) { // every band is a slice of the notes we hear, so higher ones are wider
      const f0 = 40 * Math.pow(350, b / BANDS), f1 = 40 * Math.pow(350, (b + 1) / BANDS), i0 = f0 / 44100 * N, i1 = Math.max(i0 + 1, f1 / 44100 * N); let v = 0;
      for (let i = Math.floor(i0); i < i1 && i < N / 2; i++) v = Math.max(v, this.spectrum[i]);
      v = clamp((Math.log10(v * (1 + b / 9) + 1e-5) + 2.3) / 2.1, 0, 1); const o = this.bands[b]; this.bands[b] = v > o ? o + (v - o) * Math.min(1, dt * 30) : Math.max(v, o - dt * 1.6);
      if (this.bands[b] >= this.caps[b]) { this.caps[b] = this.bands[b]; this.capV[b] = 0; } else { this.capV[b] += dt * 1.1; this.caps[b] = Math.max(0, this.caps[b] - this.capV[b] * dt); }
    }
    const part = (a, z) => { let s = 0; for (let i = a; i < z; i++) s += this.bands[i]; return s / (z - a); };
    const was = this.bass; this.bass = part(0, 10); this.mid = part(10, 26); this.treble = part(26, 40); this.beat = Math.max(this.beat * Math.pow(0.02, dt), this.bass - was > 0.06 ? 1 : 0);
  },
};
/** A made-up tune for previews when nothing plays: a kick, a bass line and some chords. */
function imagine(t) {
  const beat = t * 2 % 1, bar = Math.floor(t / 2) % 4, root = [110, 87.31, 130.81, 98][bar], kick = Math.sin(TAU * (50 * beat + 30 * (1 - Math.exp(-beat * 18)) / 18 * 3)) * Math.exp(-beat * 7) * 0.7;
  const hat = (Math.sin(t * 91234.5) * Math.sin(t * 47111.3)) * Math.exp(-((t * 4 + 0.5) % 1) * 14) * 0.25, arp = root * [2, 2.5, 3, 4][Math.floor(t * 8) % 4], pluck = Math.exp(-(t * 8 % 1) * 3) * 0.22;
  let c = 0, p = 0; for (let k = 1; k < 9; k++) { c += Math.sin(TAU * arp * k * t) / k; p += Math.sin(TAU * root * 4 * k * 1.003 * t + k) / (k + 1); } c *= pluck; // with overtones, so that all bands have something to do
  const a = kick + hat + Math.sin(TAU * root / 2 * t) * 0.2 + p * 0.07 * (0.6 + 0.4 * Math.sin(t * 1.7)); return [a + c * 0.9 + Math.sin(TAU * root * 1.5 * t) * 0.08, a + c * 0.5 + Math.sin(TAU * root * 2 * t + 1) * 0.1];
}
const win = Float32Array.from({ length: N }, (_, i) => 0.5 - 0.5 * Math.cos(TAU * i / N)), re = new Float32Array(N), im = new Float32Array(N);
function fft(x, out) {
  for (let i = 0, j = 0; i < N; i++) { re[j] = x[i] * win[i]; im[j] = 0; let b = N >> 1; while (j & b) { j ^= b; b >>= 1; } j |= b; }
  for (let len = 2; len <= N; len <<= 1) {
    const a = -TAU / len, cr = Math.cos(a), ci = Math.sin(a), half = len >> 1;
    for (let i = 0; i < N; i += len) for (let k = 0, wr = 1, wi = 0; k < half; k++) { const p = i + k, q = p + half, tr = re[q] * wr - im[q] * wi, ti = re[q] * wi + im[q] * wr; re[q] = re[p] - tr; im[q] = im[p] - ti; re[p] += tr; im[p] += ti; const t = wr * cr - wi * ci; wi = wr * ci + wi * cr; wr = t; }
  }
  for (let i = 0; i < N / 2; i++) out[i] = Math.hypot(re[i], im[i]) * 4 / N;
}

// ---------------------------------------------------------------- remakes of the visualisers that came with Windows Media Player
const hsl = (h, s, l, a = 1) => `hsl(${((h % 360) + 360) % 360} ${s}% ${l}% / ${a})`;
/** Draws the last picture again, a little changed. This is what all the flowing ones are made of. */
function again(v, zoom, turn, fade, dx = 0, dy = 0) {
  const { g, w, h } = v, b = v.back; if (b.width !== w || b.height !== h) { b.width = w; b.height = h; } const k = b.getContext('2d'); k.globalCompositeOperation = 'copy'; k.drawImage(g.canvas, 0, 0);
  g.globalCompositeOperation = 'source-over'; g.globalAlpha = 1; g.fillStyle = '#000'; g.fillRect(0, 0, w, h); g.save(); g.translate(w / 2 + dx, h / 2 + dy); g.rotate(turn); g.scale(zoom, zoom); g.globalAlpha = fade; g.drawImage(b, -w / 2, -h / 2); g.restore(); g.globalAlpha = 1;
}
function wave(v, data, y, size, from = 0, to = v.w) { const { g } = v, n = Math.min(400, Math.max(60, to - from)); g.beginPath(); for (let i = 0; i <= n; i++) { const a = data[Math.floor(i / n * (N - 1))]; g.lineTo(from + (to - from) * i / n, y - a * size); } g.stroke(); }
function ring(v, radius, size, data, turn = 0, n = 180) { const { g, w, h } = v; g.beginPath(); for (let i = 0; i < n; i++) { const a = i / n * TAU + turn, f = i < n * 0.1 ? i / (n * 0.1) : 1, x = data[Math.floor(i / n * 1000)] * f + data[Math.floor((i / n + 1) * 1000) % 1000] * (1 - f), r = Math.max(1, radius + x * size); g.lineTo(w / 2 + Math.cos(a) * r, h / 2 + Math.sin(a) * r); } g.closePath(); g.stroke(); }
const line = w => Math.max(1, w / 220);
const CLASSICS = {
  Bars: {
    'Bars'(v) {
      const { g, w, h } = v, n = clamp(Math.round(w / 9), 12, BANDS), bw = w / n, gap = bw > 5 ? Math.max(1, Math.round(bw * 0.18)) : 0; g.fillStyle = '#000'; g.fillRect(0, 0, w, h);
      const c = g.createLinearGradient(0, h, 0, 0); c.addColorStop(0, '#0a3fa8'); c.addColorStop(0.5, '#19b4e0'); c.addColorStop(1, '#b8fbff');
      for (let i = 0; i < n; i++) { const b = Math.floor(i * BANDS / n), x = Math.round(i * bw), bh = sound.bands[b] * h * 0.95; g.fillStyle = c; g.fillRect(x, h - bh, Math.max(1, Math.round(bw) - gap), bh); g.fillStyle = '#fff'; g.fillRect(x, h - sound.caps[b] * h * 0.95 - Math.max(1, h / 90), Math.max(1, Math.round(bw) - gap), Math.max(1, h / 90)); }
    },
    'Ocean Mist'(v) {
      const { g, w, h } = v; again(v, 1.004, 0, 0.93, 0, -h * 0.006); g.globalCompositeOperation = 'lighter';
      const c = g.createLinearGradient(0, h, 0, h * 0.1); c.addColorStop(0, 'rgb(0 50 90 / .16)'); c.addColorStop(0.6, 'rgb(20 120 150 / .1)'); c.addColorStop(1, 'rgb(190 240 255 / .12)'); g.fillStyle = c;
      g.beginPath(); g.moveTo(0, h); for (let i = 0; i <= 60; i++) { const p = i / 60 * (BANDS - 1), b = Math.floor(p), f = p - b, a = sound.bands[b] * (1 - f) + (sound.bands[b + 1] || 0) * f; g.lineTo(i / 60 * w, h - a * h * 0.8 - Math.sin(v.t * 1.5 + i / 5) * h * 0.015); } g.lineTo(w, h); g.fill();
    },
    'Fire Storm'(v) {
      const { g, w, h } = v; again(v, 1.012, 0, 0.9, Math.sin(v.t * 2) * w * 0.003, -h * 0.022); g.globalCompositeOperation = 'lighter'; const n = 30, bw = w / n;
      for (let i = 0; i < n; i++) { const a = sound.bands[Math.floor(i * BANDS / n)], bh = a * h * 0.6; if (bh < 1) continue; const c = g.createLinearGradient(0, h, 0, h - bh); c.addColorStop(0, 'rgb(255 200 60 / .55)'); c.addColorStop(0.5, 'rgb(230 70 0 / .4)'); c.addColorStop(1, 'rgb(110 0 0 / 0)'); g.fillStyle = c; g.beginPath(); g.moveTo(i * bw - bw * 0.4, h); g.quadraticCurveTo(i * bw + bw / 2 + Math.sin(v.t * 9 + i) * bw * 0.6, h - bh * 1.6, (i + 1) * bw + bw * 0.4, h); g.fill(); }
    },
    'Scope'(v) { const { g, w, h } = v; g.fillStyle = 'rgb(0 0 0 / .45)'; g.fillRect(0, 0, w, h); g.lineWidth = line(w) * 3; g.strokeStyle = 'rgb(0 160 90 / .35)'; wave(v, sound.m, h / 2, h * 0.48); g.lineWidth = line(w); g.strokeStyle = '#9dffc4'; wave(v, sound.m, h / 2, h * 0.48); },
  },
  Battery: {
    'Rings'(v) { const { g, w, h } = v, s = Math.min(w, h); again(v, 1.03 + sound.bass * 0.05, 0.012, 0.955); g.globalCompositeOperation = 'lighter'; g.lineWidth = line(w) * 1.5; g.strokeStyle = hsl(v.t * 40, 95, 55, 0.8); ring(v, s * (0.1 + sound.bass * 0.15), s * 0.18, sound.m, v.t); },
    'Embers'(v) {
      const { g, w, h } = v; again(v, 1.02, Math.sin(v.t / 5) * 0.02, 0.95, 0, -h * 0.004); g.globalCompositeOperation = 'lighter';
      for (let i = 0; i < 14; i++) { const a = sound.bands[i * 2], t = v.t * (0.4 + i * 0.03) + i * 2.4, x = w / 2 + Math.cos(t) * w * 0.35 * Math.sin(t * 0.37), y = h / 2 + Math.sin(t * 1.3) * h * 0.35; if (a < 0.05) continue; g.fillStyle = hsl(10 + i * 4, 100, 50, 0.5 * a + 0.1); g.beginPath(); g.arc(x, y, Math.max(1, a * a * Math.min(w, h) * 0.07), 0, TAU); g.fill(); }
    },
    'Prism'(v) {
      const { g, w, h } = v, s = Math.min(w, h); again(v, 1.045, -0.03 - sound.mid * 0.04, 0.94); g.globalCompositeOperation = 'lighter'; g.lineWidth = line(w) * 1.4;
      for (let k = 0; k < 6; k++) { g.save(); g.translate(w / 2, h / 2); g.rotate(k * TAU / 6 + v.t * 0.3); g.strokeStyle = hsl(v.t * 30 + k * 60, 90, 60, 0.7); g.beginPath(); for (let i = 0; i < 60; i++) g.lineTo(i / 60 * s * 0.4, sound.m[i * 16] * s * 0.22 * Math.sin(i / 60 * Math.PI)); g.stroke(); g.restore(); }
    },
    'Pulse'(v) { const { g, w, h } = v, s = Math.min(w, h); again(v, 1.06, 0.005, 0.93); g.globalCompositeOperation = 'lighter'; const r = s * (0.06 + sound.bass * 0.3), c = g.createRadialGradient(w / 2, h / 2, 0, w / 2, h / 2, r); c.addColorStop(0, hsl(v.t * 25, 90, 70, 0.15 + sound.beat * 0.6)); c.addColorStop(1, hsl(v.t * 25 + 60, 90, 40, 0)); g.fillStyle = c; g.fillRect(0, 0, w, h); g.strokeStyle = hsl(v.t * 25 + 180, 90, 65, 0.25 + sound.beat * 0.7); g.lineWidth = line(w) * 2; g.beginPath(); g.arc(w / 2, h / 2, r, 0, TAU); g.stroke(); },
  },
  Ambience: {
    'Water'(v) {
      const { g, w, h } = v; again(v, 1.002, 0, 0.965, Math.sin(v.t) * w * 0.003, Math.cos(v.t * 0.7) * h * 0.003); g.globalCompositeOperation = 'lighter'; g.lineWidth = line(w);
      for (let k = 0; k < 3; k++) { g.strokeStyle = hsl(195 + k * 14, 90, 45 + k * 8, 0.22); g.beginPath(); for (let i = 0; i <= 70; i++) g.lineTo(i / 70 * w, h * (0.3 + k * 0.2) + Math.sin(i / 9 + v.t * (1 + k * 0.4)) * h * 0.05 + sound.m[i * 14] * h * 0.28); g.stroke(); }
    },
    'Swirl'(v) { const { g, w, h } = v, s = Math.min(w, h); again(v, 0.985, 0.05 + sound.mid * 0.05, 0.97); g.globalCompositeOperation = 'lighter'; g.lineWidth = line(w) * 1.3; g.strokeStyle = hsl(260 + Math.sin(v.t / 4) * 70, 85, 60, 0.55); ring(v, s * 0.42, s * 0.2, sound.m, v.t * 0.4); },
    'Bubble'(v) {
      const { g, w, h } = v; again(v, 1.004, 0, 0.9, 0, -h * 0.004); g.globalCompositeOperation = 'lighter'; v.bubbles ??= []; const s = Math.min(w, h);
      if (sound.bass > 0.25 && v.bubbles.length < 40 && (sound.beat > 0.8 || Math.random() < sound.level)) v.bubbles.push({ x: Math.random(), y: 1.1, r: 0.02 + Math.random() * 0.07, p: Math.random() * 9, c: 170 + Math.random() * 80 });
      v.bubbles = v.bubbles.filter(b => (b.y -= v.dt * (0.12 + sound.level * 0.4) / (0.6 + b.r * 8)) > -0.2);
      for (const b of v.bubbles) { const x = (b.x + Math.sin(v.t * 1.5 + b.p) * 0.02) * w, y = b.y * h, r = b.r * s * (1 + sound.bass * 0.5), c = g.createRadialGradient(x - r * 0.3, y - r * 0.3, r * 0.1, x, y, r); c.addColorStop(0, hsl(b.c, 80, 85, 0.35)); c.addColorStop(0.8, hsl(b.c, 90, 50, 0.08)); c.addColorStop(1, hsl(b.c, 90, 70, 0.3)); g.fillStyle = c; g.beginPath(); g.arc(x, y, r, 0, TAU); g.fill(); }
    },
    'Warp'(v) { const { g, w, h } = v; again(v, 1.09, Math.sin(v.t * 0.3) * 0.03, 0.9); g.globalCompositeOperation = 'lighter'; for (let i = 0; i < 26; i++) { const a = sound.bands[i % BANDS], t = i * 2.399 + v.t * 0.2, r = Math.min(w, h) * (0.03 + 0.12 * ((i * 0.618) % 1)); g.fillStyle = hsl(200 + i * 5 + v.t * 10, 90, 75, 0.15 + a * 0.8); const z = Math.max(1, a * Math.min(w, h) * 0.012); g.fillRect(w / 2 + Math.cos(t) * r, h / 2 + Math.sin(t) * r, z, z); } },
  },
  Spikes: {
    'Spike'(v) {
      const { g, w, h } = v, s = Math.min(w, h); g.fillStyle = 'rgb(0 0 0 / .35)'; g.fillRect(0, 0, w, h); g.save(); g.translate(w / 2, h / 2); g.rotate(v.t * 0.25); const n = BANDS * 2, r0 = s * (0.1 + sound.bass * 0.06);
      for (let i = 0; i < n; i++) { const a = sound.bands[i < BANDS ? i : n - 1 - i], t = i / n * TAU, r = r0 + a * s * 0.38, d = TAU / n * 0.45; g.fillStyle = hsl(200 + a * 160 + v.t * 12, 95, 35 + a * 35); g.beginPath(); g.moveTo(Math.cos(t - d) * r0, Math.sin(t - d) * r0); g.lineTo(Math.cos(t) * r, Math.sin(t) * r); g.lineTo(Math.cos(t + d) * r0, Math.sin(t + d) * r0); g.fill(); } g.restore();
    },
    'Amoeba'(v) {
      const { g, w, h } = v, s = Math.min(w, h), n = 48; g.fillStyle = 'rgb(0 0 0 / .25)'; g.fillRect(0, 0, w, h);
      for (let k = 2; k >= 0; k--) { const p = []; for (let i = 0; i < n; i++) { const a = i / n * TAU, b = sound.bands[Math.floor(Math.abs(i / n * 2 - 1) * 24)], r = s * (0.13 + k * 0.06) * (1 + Math.sin(a * 3 + v.t * (1 + k / 3)) * 0.14) + b * s * (0.12 + k * 0.035); p.push([w / 2 + Math.cos(a + v.t * 0.1) * r, h / 2 + Math.sin(a + v.t * 0.1) * r]); } g.fillStyle = hsl(100 + k * 35 + v.t * 8, 85, 22 + (2 - k) * 16, 0.6); g.beginPath(); for (let i = 0; i <= n; i++) { const a = p[i % n], b = p[(i + 1) % n], x = (a[0] + b[0]) / 2, y = (a[1] + b[1]) / 2; if (i) g.quadraticCurveTo(a[0], a[1], x, y); else g.moveTo(x, y); } g.fill(); }
    },
  },
};
class Classic {
  constructor(canvas, id) { const [, group, name] = id.split('/'); this.draw = CLASSICS[group]?.[name] || CLASSICS.Bars.Bars; this.g = canvas.getContext('2d'); this.back = document.createElement('canvas'); this.t = 0; this.last = 0; }
  frame(now, w, h) { const dt = Math.min(0.1, (now - this.last) / 1000); if (dt < 0.022) return; this.last = now; this.dt = dt; this.t += dt; this.w = w; this.h = h; this.g.globalCompositeOperation = 'source-over'; this.g.globalAlpha = 1; this.draw(this); }
  stop() { }
}

// ---------------------------------------------------------------- MilkDrop, by way of Butterchurn
let butter = null, converter = null, pictures = null; const presets = new Map();
const script = (src, name) => new Promise((ok, no) => { if (window[name]) return ok(window[name]); const s = document.createElement('script'); s.src = src; s.onload = () => ok(window[name]); s.onerror = () => no(new Error('could not load ' + src)); document.head.appendChild(s); });
async function preset(id) {
  const r = await fetch('/viz/' + encodeURIComponent(id)); if (!r.ok) throw new Error('the file is gone'); const text = await r.text();
  if (text.trimStart()[0] === '{') return JSON.parse(text);
  converter ??= script('/engine/milkdrop-preset-converter.min.js', 'milkdropPresetConverter'); const c = await converter;
  return await c.convertPreset(fixMilk(text));
}
const loadPreset = id => { if (!presets.has(id)) { const p = preset(id); presets.set(id, p); p.catch(() => presets.delete(id)); if (presets.size > 60) presets.delete(presets.keys().next().value); } return presets.get(id); };
class Milk {
  constructor(canvas, id, fail) { this.canvas = canvas; this.fail = fail; this.ready = false; this.set(id); }
  async set(id, blend = 0) {
    this.id = id;
    try {
      butter ??= import('/engine/butterchurn.min.js'); pictures ??= script('/engine/imageData.min.js', 'imageData').catch(() => null);
      const [b, p, pics] = [await butter, await loadPreset(id), await pictures]; if (this.over || this.id !== id) return;
      if (!this.v) { const w = this.canvas.width, h = this.canvas.height; this.v = b.default.createVisualizer(null, this.canvas, { width: w, height: h, meshWidth: 48, meshHeight: 36, pixelRatio: 1, textureRatio: 1 }); this.size = w + 'x' + h; if (pics) this.v.loadExtraImages(pics.default || pics); blend = 0; }
      await this.v.loadPreset(p, blend); this.ready = true; this.fine?.();
    } catch (e) { if (this.id === id) this.fail?.(e); }
  }
  frame(now, w, h) {
    if (!this.ready || this.over) return; const size = w + 'x' + h; if (size !== this.size) { this.size = size; this.v.setRendererSize(w, h); }
    const dt = this.last ? Math.min(0.1, (now - this.last) / 1000) : 1 / 60; this.last = now;
    try { this.v.render({ elapsedTime: dt, audioLevels: { timeByteArray: sound.bytes, timeByteArrayL: sound.bytesL, timeByteArrayR: sound.bytesR } }); this.bad = 0; } catch (e) { if ((this.bad = (this.bad || 0) + 1) > 60) { this.bad = 0; this.ready = false; this.fail?.(e); } } // some presets can't work out a frame now and then
  }
  stop() { this.over = true; try { this.v?.loseGLContext(); } catch { } this.v = null; }
}

// ---------------------------------------------------------------- original visualiser files, drawn by a helper program that hands over its pictures
const films = new Map(); // name -> { head, data }
class Film {
  constructor(canvas, id, fail) { this.g = canvas.getContext('2d'); this.id = id; this.seen = 0; this.fail = fail; }
  frame(now, w, h) {
    if (this.over) return; if (now - (this.asked || -1e9) > 1500 || this.size !== w + 'x' + h) { this.asked = now; this.size = w + 'x' + h; host({ t: 'film', id: this.id, w, h, demo: sound.pretend }); }
    const f = films.get('film'); if (!f || f.head[0] === this.seen) return; const fw = f.head[1], fh = f.head[2]; if (!fw || f.head[3] !== hash(this.id)) return; this.seen = f.head[0]; if (fw < 0) { this.over = true; this.fail?.(new Error('the original stopped working')); return; }
    if (this.im?.width !== fw || this.im.height !== fh) { this.im = new ImageData(fw, fh); this.c = document.createElement('canvas'); this.c.width = fw; this.c.height = fh; }
    this.im.data.set(new Uint8Array(f.buffer, 16, fw * fh * 4)); this.c.getContext('2d').putImageData(this.im, 0, 0); this.g.imageSmoothingEnabled = true; this.g.drawImage(this.c, 0, 0, w, h);
  }
  stop() { host({ t: 'film', id: '' }); }
}
/** The same sum as in the app, to see whose pictures these are. */
function hash(s) { let h = 0; for (let i = 0; i < s.length; i++) h = Math.imul(h, 31) + s.charCodeAt(i) | 0; return h; }

// ---------------------------------------------------------------- one place on screen that shows a visualiser
class Screen {
  constructor(parent, most = 1024) { this.parent = parent; this.most = most; }
  show(id, onFail) {
    if (this.id === id) return; const milk = id.startsWith('milk/'); this.id = id; this.broken = '';
    const fail = e => { this.broken = String(e?.message || e); onFail?.(id, this.broken); };
    if (milk && this.v instanceof Milk) { this.v.fail = fail; this.v.set(id, this.blend ?? 1.2); return; }
    this.v?.stop(); this.canvas?.remove(); const c = this.canvas = document.createElement('canvas'); c.className = 'viz'; c.width = 64; c.height = 48; this.fit(); this.parent.appendChild(c);
    this.v = milk ? new Milk(c, id, fail) : id.startsWith('film/') ? new Film(c, id, fail) : new Classic(c, id); this.v.fine = () => { this.good = true; };
  }
  fit() { const k = Math.min(window.devicePixelRatio || 1, 2), w = Math.max(8, this.parent.clientWidth * k), h = Math.max(8, this.parent.clientHeight * k), s = Math.min(1, this.most / Math.max(w, h)), W = Math.round(w * s), H = Math.round(h * s), c = this.canvas; if (c.width !== W || c.height !== H) { c.width = W; c.height = H; } }
  frame(now) {
    if (!this.v) return; sound.update(now); if (sound.quiet > 4 && !sound.pretend && now - (this.slow || 0) < 120) return; this.slow = now; // nearly still while nothing plays
    this.fit(); this.v.frame(now, this.canvas.width, this.canvas.height);
  }
  stop() { this.v?.stop(); this.canvas?.remove(); this.v = this.canvas = this.id = null; }
}
let wanted = -1e9;
/** Call while something is on screen: the app only listens to the music as long as it is told to. */
const alive = now => { if (now - wanted > 2000) { wanted = now; host({ t: 'vizAlive' }); } };
window.chrome?.webview?.addEventListener('sharedbufferreceived', e => { const b = e.getBuffer(), what = e.additionalData?.what; if (what === 'sound') sound.attach(b); else films.set(what, { buffer: b, head: new Int32Array(b, 0, 4) }); });
window.SkinViz = { sound, Screen, alive, loadPreset, classics: Object.entries(CLASSICS).flatMap(([g, o]) => Object.keys(o).map(n => ({ id: `classic/${g}/${n}`, name: n, group: g }))) };
})();
