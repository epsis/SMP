// Tooltips: see WebTips.cs. Runs in every page before its own scripts. A "title" is taken off a part as the mouse gets there.
(() => {
  const host = m => { try { window.top.chrome.webview.postMessage(m); } catch { } };
  let who = null, text = '', at = null;
  const send = () => {
    const w = at && (at.tipWho || at), t = at?.dataset.tip || ''; if (w === who && t === text) return;
    const same = w === who && !!text; who = w; text = t; host({ t: 'tip', v: t, same });
  };
  const look = n => {
    n = n?.closest?.('[title],[data-tip]') || null;
    if (n?.hasAttribute('title')) { n.dataset.tip = n.title; if (!n.hasAttribute('aria-label') && !n.textContent.trim()) n.setAttribute('aria-label', n.title); n.removeAttribute('title'); }
    at = n?.tagName === 'IFRAME' ? null : n; send(); // a page in the page speaks for itself
  };
  document.addEventListener('mousemove', e => look(e.target), true);
  document.addEventListener('mouseleave', () => look(null));
  for (const k of ['mousedown', 'wheel', 'keydown']) document.addEventListener(k, () => host({ t: 'tip', v: '', same: false }), { capture: true, passive: true }); // gone until the mouse is on something else
  /** For the skin engine, whose parts are not page parts: what the mouse is on, and its tip. */
  window.skinTip = (part, tip) => { const b = document.body; b.tipWho = part; b.dataset.tip = tip; if (!at || at === b) { at = b; send(); } };
})();
