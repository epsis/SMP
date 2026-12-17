// Gets .milk files ready for the converter. Version 0.1.2 of that reads "a*b + c" in shaders as "a*b && c": every second
// operator in a row goes wrong unless there are brackets. So the shaders get brackets around everything first.
(() => {
'use strict';
const RANK = { '||': 1, '&&': 2, '|': 3, '^': 4, '&': 5, '==': 6, '!=': 6, '<': 7, '>': 7, '<=': 7, '>=': 7, '<<': 8, '>>': 8, '+': 9, '-': 9, '*': 10, '/': 10, '%': 10 };
const TOKEN = /\s+|(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?[fFhHuUlL]?|[A-Za-z_]\w*|\+\+|--|<<=|>>=|[-+*\/%&|^=!<>]=|&&|\|\||<<|>>|[\s\S]/g;
const TYPE = /^(?:(?:float|half|double|int|uint|bool)(?:[1-4](?:x[1-4])?)?)$/, operand = t => t !== undefined && /^[\w.(]/.test(t) && t !== '.';

function brackets(code) {
  const t = code.match(TOKEN)?.filter(x => x.trim()) ?? []; let i = 0, out = '';
  const list = end => { let s = ''; while (i < t.length && t[i] !== end) s += any(end); i++; return s; }; // what is between two brackets
  /** Something with everything that belongs to it: f(x).xyz[0], -a, (float3)b, i++. */
  function one() {
    const x = t[i]; if (x === '-' || x === '+' || x === '!' || x === '~' || x === '++' || x === '--') { i++; return x.length === 2 ? x + one() : `(${x}${one()})`; }
    let s; i++; if (x === '(') { const inside = list(')'); if (TYPE.test(inside.trim()) && (operand(t[i]) || t[i] === '-')) return `((${inside})${one()})`; s = `(${inside})`; } else s = x;
    for (;;) { const n = t[i]; if (n === '(' && /^[A-Za-z_]/.test(x)) { i++; s += `(${list(')')})`; } else if (n === '[') { i++; s += `[${list(']')}]`; } else if (n === '.') { i += 2; s += '.' + t[i - 1]; } else if (n === '++' || n === '--') { i++; s += n; } else return s; }
  }
  function sum(rank) { let a = one(); for (let r; (r = RANK[t[i]]) && r >= rank;) { const op = t[i++]; a = `(${a} ${op} ${sum(r + 1)})`; } return a; }
  function any() { const x = t[i]; if (operand(x) || x === '-' || x === '!' || x === '~' || x === '+' || x === '++' || x === '--') return sum(1) + ' '; i++; return x + (x === ';' || x === '{' || x === '}' ? '\n' : ' '); }
  while (i < t.length) out += any(); return out;
}
function shader(code) {
  code = code.replace(/\/\*[\s\S]*?\*\//g, ' ').replace(/\/\/[^\n]*/g, ''); const first = [];
  code = code.replace(/^[ \t]*#(.*)$/gm, (_, d) => { const m = /^\s*define\s+(\w+(?:\([^)]*\))?)\s+(.+)$/.exec(d); first.push('#' + (m ? `define ${m[1]} ${/[;{}=]/.test(m[2]) ? m[2] : brackets(blurs(m[2])).trim()}` : d)); return ''; });
  return (first.length ? first.join('\n') + '\n' : '') + brackets(blurs(code));
}
/** The converter's own GetBlur has the same trouble, so it is written out here. */
function blurs(c) {
  for (let m, at = 0; (m = /\bGetBlur([123])\s*\(/.exec(c.slice(at)));) { const a = at + m.index, b = a + m[0].length; let z = b, deep = 1; while (z < c.length && deep) { if (c[z] === '(') deep++; if (c[z] === ')') deep--; z++; } c = `${c.slice(0, a)}((tex2D(sampler_blur${m[1]},${c.slice(b, z - 1)}).xyz*scale${m[1]})+bias${m[1]})${c.slice(z)}`; at = a + 1; }
  return c;
}
window.fixMilk = text => {
  text = text.replace(/\r\n?/g, '\n'); if ((text.match(/^\s*\w+=/gm) || []).length < 5) throw new Error('this is not a MilkDrop preset');
  for (const part of ['warp', 'comp']) {
    const lines = [], line = new RegExp(`^${part}_(\\d+)=\`?(.*)$`, 'gm'), rest = text.replace(line, (_, n, s) => { lines.push([+n, s]); return ''; }); if (!lines.length) continue;
    const code = shader(lines.sort((a, b) => a[0] - b[0]).map(l => l[1]).join('\n')); text = rest.trimEnd() + '\n' + code.split('\n').filter(l => l.trim()).map((l, i) => `${part}_${i + 1}=\`${l}`).join('\n') + '\n';
  }
  return /\[preset00\]/i.test(text) ? text.replace(/\[preset00\]/i, '[preset00]') : '[preset00]\n' + text;
};
})();
