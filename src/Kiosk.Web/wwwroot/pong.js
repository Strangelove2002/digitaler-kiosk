'use strict';
// =====================================================================
// Pong 🏓 – Easter Egg: 7× schnell auf die Version klicken.
// Steuerung: Maus, W/S oder Pfeiltasten. Leertaste = Pause, Esc = schließen.
// =====================================================================
function openPong() {
  if (document.getElementById('pong')) return;
  const W = 800, H = 500, PW = 12, PH = 80, R = 8, WIN = 7;
  const canvas = h('canvas', { width: String(W), height: String(H), 'aria-label': 'Pong-Spielfeld' });
  const status = h('p', { class: 'muted small pongstatus' }, 'Maus, W/S oder ↑/↓ · Leertaste = Pause · Esc = Beenden · Erster mit 7 Punkten gewinnt');
  const close = () => { cancelAnimationFrame(raf); document.removeEventListener('keydown', onKey); document.removeEventListener('keyup', onKeyUp);
    document.removeEventListener('visibilitychange', onVis); overlay.remove(); };
  const overlay = h('div', { class: 'pong', id: 'pong', role: 'dialog', 'aria-label': 'Pong' },
    h('div', { class: 'pongbox' },
      h('div', { class: 'ponghead' }, h('strong', {}, '🏓 Pong'),
        h('button', { class: 'btn ghost', type: 'button', 'aria-label': 'Schließen', onclick: () => close() }, '✕')),
      canvas, status));
  document.body.append(overlay);

  const ctx = canvas.getContext('2d');
  const css = getComputedStyle(document.documentElement);
  const col = (n, d) => (css.getPropertyValue(n).trim() || d);
  const C = { bg: col('--card', '#1e212b'), fg: col('--text', '#eee'), acc: col('--primary', '#6c8cff'), mut: col('--muted', '#888') };

  const st = { p: H / 2 - PH / 2, ai: H / 2 - PH / 2, bx: W / 2, by: H / 2, vx: 0, vy: 0, sp: 0, me: 0, cpu: 0,
    paused: false, over: false, keys: new Set(), serveAt: 0 };
  let raf = 0, last = performance.now();

  const serve = (dir) => {
    st.bx = W / 2; st.by = H / 2; st.sp = 6;
    const ang = (Math.random() * 0.8 - 0.4);
    st.vx = Math.cos(ang) * st.sp * dir; st.vy = Math.sin(ang) * st.sp;
    st.serveAt = performance.now() + 700;
  };
  serve(Math.random() < 0.5 ? 1 : -1);

  canvas.addEventListener('mousemove', (e) => {
    const r = canvas.getBoundingClientRect();
    st.p = Math.max(0, Math.min(H - PH, (e.clientY - r.top) * (H / r.height) - PH / 2));
  });
  canvas.addEventListener('touchmove', (e) => {
    const r = canvas.getBoundingClientRect(), t = e.touches[0];
    st.p = Math.max(0, Math.min(H - PH, (t.clientY - r.top) * (H / r.height) - PH / 2)); e.preventDefault();
  }, { passive: false });
  canvas.addEventListener('click', () => { if (st.over) restart(); });
  function onKey(e) {
    if (e.key === 'Escape') { close(); return; }
    if (e.key === ' ') { e.preventDefault(); if (st.over) restart(); else st.paused = !st.paused; return; }
    if (['ArrowUp', 'ArrowDown', 'w', 'W', 's', 'S'].includes(e.key)) { e.preventDefault(); st.keys.add(e.key.toLowerCase()); }
  }
  function onKeyUp(e) { st.keys.delete(e.key.toLowerCase()); }
  function onVis() { if (document.hidden) st.paused = true; }
  document.addEventListener('keydown', onKey);
  document.addEventListener('keyup', onKeyUp);
  document.addEventListener('visibilitychange', onVis);

  function restart() { st.me = 0; st.cpu = 0; st.over = false; st.paused = false; saveRow.replaceChildren(); serve(1); }

  // Nach dem Spiel: Ergebnis freiwillig in die Bestenliste eintragen
  const saveRow = h('div', { class: 'actions pongsave' });
  overlay.querySelector('.pongbox').append(saveRow);
  function offerSave() {
    if (typeof savePongResult !== 'function' || (typeof feat === 'function' && !feat('pongBoard'))) return;
    const me = st.me, cpu = st.cpu;
    const b = h('button', { class: 'btn primary', type: 'button', onclick: async () => {
      b.disabled = true;
      if (await savePongResult(me, cpu)) saveRow.replaceChildren(h('span', { class: 'muted small' }, 'Eingetragen ✓ – siehe Social Hub → Pong'));
      else b.disabled = false;
    } }, `Ergebnis ${me}:${cpu} in die Bestenliste eintragen`);
    saveRow.replaceChildren(b);
  }

  function step(dt) {
    const k = dt / 16.67;
    if (st.keys.has('arrowup') || st.keys.has('w')) st.p -= 8 * k;
    if (st.keys.has('arrowdown') || st.keys.has('s')) st.p += 8 * k;
    st.p = Math.max(0, Math.min(H - PH, st.p));
    // Computer: folgt dem Ball, aber nicht perfekt
    const target = st.by - PH / 2, diff = target - st.ai, maxSp = 4.6 * k;
    if (st.vx > 0) st.ai += Math.max(-maxSp, Math.min(maxSp, diff * 0.12));
    st.ai = Math.max(0, Math.min(H - PH, st.ai));
    if (performance.now() < st.serveAt) return;

    st.bx += st.vx * k; st.by += st.vy * k;
    if (st.by < R) { st.by = R; st.vy = Math.abs(st.vy); }
    if (st.by > H - R) { st.by = H - R; st.vy = -Math.abs(st.vy); }
    const hit = (py, x, dir) => {
      if (st.by + R < py || st.by - R > py + PH) return false;
      const rel = (st.by - (py + PH / 2)) / (PH / 2);   // -1 … 1: wo der Schläger trifft
      st.sp = Math.min(st.sp + 0.45, 14);
      const ang = rel * 0.9;
      st.vx = Math.cos(ang) * st.sp * dir; st.vy = Math.sin(ang) * st.sp; st.bx = x;
      return true;
    };
    if (st.vx < 0 && st.bx - R <= 20 + PW && st.bx > 10) hit(st.p, 20 + PW + R, 1);
    if (st.vx > 0 && st.bx + R >= W - 20 - PW && st.bx < W - 10) hit(st.ai, W - 20 - PW - R, -1);
    if (st.bx < -R) { st.cpu++; point(-1); }
    if (st.bx > W + R) { st.me++; point(1); }
  }
  function point(dir) {
    if (st.me >= WIN || st.cpu >= WIN) { st.over = true; offerSave(); return; }
    serve(dir);
  }
  function draw() {
    ctx.fillStyle = C.bg; ctx.fillRect(0, 0, W, H);
    ctx.fillStyle = C.mut;
    for (let y = 10; y < H; y += 30) ctx.fillRect(W / 2 - 1, y, 2, 16);
    ctx.font = 'bold 48px system-ui, sans-serif'; ctx.textAlign = 'center';
    ctx.fillText(String(st.me), W / 2 - 80, 60); ctx.fillText(String(st.cpu), W / 2 + 80, 60);
    ctx.fillStyle = C.acc; ctx.fillRect(20, st.p, PW, PH);
    ctx.fillStyle = C.fg; ctx.fillRect(W - 20 - PW, st.ai, PW, PH);
    if (!st.over) { ctx.beginPath(); ctx.arc(st.bx, st.by, R, 0, Math.PI * 2); ctx.fillStyle = C.acc; ctx.fill(); }
    if (st.paused || st.over) {
      ctx.fillStyle = C.fg; ctx.font = 'bold 36px system-ui, sans-serif';
      ctx.fillText(st.over ? (st.me > st.cpu ? '🎉 Gewonnen!' : '🤖 Verloren') : 'Pause', W / 2, H / 2);
      ctx.font = '18px system-ui, sans-serif';
      ctx.fillText(st.over ? 'Leertaste oder Klick = neues Spiel' : 'Leertaste = weiter', W / 2, H / 2 + 34);
    }
  }
  function loop(now) {
    const dt = Math.min(50, now - last); last = now;
    if (!st.paused && !st.over) step(dt);
    draw();
    raf = requestAnimationFrame(loop);
  }
  raf = requestAnimationFrame(loop);
}
