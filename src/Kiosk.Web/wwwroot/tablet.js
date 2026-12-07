'use strict';
// =====================================================================
// Kiosk-Tablet: Selbstbedienung am Kiosk. Namen antippen → PIN → Artikel wählen → fertig.
// Das Gerät wird einmalig von einem Admin eingerichtet (Geräte-Token im Browser gespeichert).
// =====================================================================
(() => {
  const root = document.getElementById('tb');
  const eur = new Intl.NumberFormat('de-DE', { style: 'currency', currency: 'EUR' });
  const IDLE_MS = 60_000;
  const TOKEN_KEY = 'kiosk.tabletToken';
  const st = { token: null, device: '', people: [], catalog: null, user: null, session: null, cart: new Map(), cat: 'all', filter: '' };
  let idleTimer = 0;

  try { st.token = localStorage.getItem(TOKEN_KEY); } catch { /* privates Fenster */ }

  function h(tag, attrs, ...children) {
    const el = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === null || v === undefined || v === false) continue;
      if (k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2), v);
      else if (k === 'value') el.value = v;
      else el.setAttribute(k, v === true ? '' : String(v));
    }
    for (const c of children.flat(Infinity)) {
      if (c === null || c === undefined || c === false) continue;
      el.append(c instanceof Node ? c : document.createTextNode(String(c)));
    }
    return el;
  }

  async function api(path, method = 'GET', body) {
    const headers = { 'X-Kiosk': '1' };
    if (st.token) headers['X-Tablet-Token'] = st.token;
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    const res = await fetch('/api/tablet' + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body), credentials: 'omit' });
    let data = null;
    try { data = await res.json(); } catch { /* leer */ }
    if (!res.ok) {
      const err = new Error((data && data.error) || 'Das hat leider nicht geklappt.');
      err.status = res.status;
      throw err;
    }
    return data;
  }

  const initials = (n) => n.split(/\s+/).filter(Boolean).slice(0, 2).map((x) => x[0].toUpperCase()).join('') || '?';
  function avatar(p, cls) {
    const fallback = () => h('span', { class: `tb-avatar ${cls}`, 'aria-hidden': 'true' }, initials(p.name));
    if (!p.avatarVersion) return fallback();
    // Bilder brauchen das Geräte-Token → per fetch laden
    const img = h('img', { class: `tb-avatar ${cls}`, alt: '' });
    const ph = fallback();
    fetch(`/api/tablet/avatar/${p.userId}?v=${encodeURIComponent(p.avatarVersion)}`, { headers: { 'X-Tablet-Token': st.token || '' }, credentials: 'omit' })
      .then((r) => r.ok ? r.blob() : Promise.reject())
      .then((b) => { img.src = URL.createObjectURL(b); ph.replaceWith(img); })
      .catch(() => { /* Initialen bleiben */ });
    return ph;
  }

  function toast(text, kind) {
    const t = h('div', { class: 'tb-toast' + (kind ? ' ' + kind : ''), role: 'status' }, text);
    document.body.append(t);
    setTimeout(() => t.remove(), 3500);
  }

  // ---------- Inaktivität: zurück zur Namensauswahl ----------
  function armIdle() {
    clearTimeout(idleTimer);
    if (st.user || document.querySelector('.tb-pin')) idleTimer = setTimeout(() => { toast('Zeit abgelaufen – abgemeldet.'); reset(); }, IDLE_MS);
  }
  ['pointerdown', 'keydown'].forEach((ev) => document.addEventListener(ev, armIdle, { passive: true }));

  async function reset() {
    if (st.session) { api('/logout', 'POST', { session: st.session }).catch(() => {}); }
    st.user = null; st.session = null; st.cart.clear(); st.cat = 'all'; st.filter = '';
    clearTimeout(idleTimer);
    await showPeople();
  }

  // ---------- Bildschirm wach halten ----------
  let wake = null;
  async function keepAwake() {
    try { if ('wakeLock' in navigator && document.visibilityState === 'visible') wake = await navigator.wakeLock.request('screen'); } catch { /* egal */ }
  }
  document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible') { keepAwake(); if (!st.user) showPeople(); } });

  // ---------- 1. Einrichten ----------
  function showSetup(message) {
    const user = h('input', { type: 'text', autocomplete: 'username', autocapitalize: 'none', required: true });
    const pass = h('input', { type: 'password', autocomplete: 'current-password', required: true });
    const name = h('input', { type: 'text', maxlength: '60', value: 'Kiosk-Tablet' });
    const err = h('p', { class: 'error', role: 'alert' }, message || '');
    root.replaceChildren(h('div', { class: 'center' }, h('form', {
      class: 'panel tb-setup', onsubmit: async (e) => {
        e.preventDefault(); err.textContent = '';
        try {
          const r = await fetch('/api/tablet/pair', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Kiosk': '1' },
            body: JSON.stringify({ username: user.value, password: pass.value, name: name.value }), credentials: 'omit' });
          const d = await r.json().catch(() => ({}));
          if (!r.ok) { err.textContent = d.error || 'Einrichten hat nicht geklappt.'; return; }
          st.token = d.token;
          try { localStorage.setItem(TOKEN_KEY, d.token); } catch { /* egal */ }
          toast(`„${d.name}“ ist eingerichtet. 🎉`, 'ok');
          start();
        } catch { err.textContent = 'Keine Verbindung zum Kiosk.'; }
      }
    },
      h('img', { src: 'icon-192.png', alt: '', width: '72', height: '72' }),
      h('h1', {}, 'Kiosk-Tablet einrichten'),
      h('p', { class: 'muted' }, 'Ein Admin meldet dieses Gerät einmalig an. Danach können sich alle mit ihrer PIN selbst bedienen.'),
      h('label', {}, 'Admin-Benutzername', user), h('label', {}, 'Passwort', pass), h('label', {}, 'Name des Geräts', name),
      err, h('button', { class: 'btn primary big', type: 'submit' }, 'Einrichten'))));
  }

  // ---------- 2. Wer bist du? ----------
  async function showPeople() {
    try { st.people = await api('/people'); }
    catch (e) { return e.status === 401 ? forget(e.message) : offline(); }
    const search = h('input', { type: 'search', class: 'tb-search', placeholder: '🔍 Namen suchen …', 'aria-label': 'Namen suchen', value: st.filter });
    const grid = h('div', { class: 'tb-people' });
    const render = () => {
      const q = search.value.trim().toLowerCase(); st.filter = search.value;
      const list = st.people.filter((p) => !q || p.name.toLowerCase().includes(q));
      grid.replaceChildren(...(list.length ? list.map((p) => h('button', { class: 'tb-person', type: 'button', onclick: () => showPin(p) },
        avatar(p, 'lg'), h('span', {}, p.name)))
        : [h('p', { class: 'muted tb-empty' }, st.people.length ? 'Niemand gefunden.'
          : 'Noch niemand hat eine Tablet-PIN. Die PIN legt jede:r selbst im Kiosk unter „Einstellungen“ fest.')]));
    };
    search.addEventListener('input', render);
    render();
    root.replaceChildren(h('div', { class: 'tb-screen' },
      h('header', { class: 'tb-head' }, h('img', { src: 'icon-192.png', alt: '', width: '44', height: '44' }),
        h('div', {}, h('h1', {}, 'Wer bist du?'), h('p', { class: 'muted' }, 'Tippe auf deinen Namen.')),
        st.people.length > 8 ? search : null),
      grid,
      h('footer', { class: 'tb-foot muted small' }, `${st.device} · Keine PIN? Im Kiosk unter Einstellungen → „Tablet-PIN“ festlegen.`)));
  }

  // ---------- 3. PIN ----------
  function showPin(p) {
    let pin = '';
    const dots = h('div', { class: 'tb-dots', 'aria-live': 'polite', 'aria-label': 'PIN' });
    const err = h('p', { class: 'error tb-pinerr', role: 'alert' });
    const paint = () => dots.replaceChildren(...Array.from({ length: 6 }, (_, i) => h('span', { class: 'dot' + (i < pin.length ? ' on' : '') + (i >= 4 ? ' opt' : '') })));
    const submit = async () => {
      if (pin.length < 4) { err.textContent = 'Mindestens 4 Ziffern.'; return; }
      try {
        const r = await api('/login', 'POST', { userId: p.userId, pin });
        st.user = { ...p, name: r.name, open: r.open }; st.session = r.session;
        await showShop();
      } catch (e) {
        pin = ''; paint(); err.textContent = e.message;
        dots.classList.remove('shake'); void dots.offsetWidth; dots.classList.add('shake');
      }
    };
    const key = (k) => {
      err.textContent = '';
      if (k === '⌫') pin = pin.slice(0, -1);
      else if (k === 'OK') return submit();
      else if (pin.length < 6) pin += k;
      paint();
      if (pin.length === 6) submit();
    };
    const onKey = (e) => {
      if (!document.body.contains(dots)) { document.removeEventListener('keydown', onKey); return; }
      if (/^\d$/.test(e.key)) key(e.key); else if (e.key === 'Backspace') key('⌫'); else if (e.key === 'Enter') key('OK'); else if (e.key === 'Escape') reset();
    };
    document.addEventListener('keydown', onKey);
    paint();
    root.replaceChildren(h('div', { class: 'tb-screen tb-pin' },
      h('header', { class: 'tb-head' }, h('button', { class: 'btn ghost big', type: 'button', onclick: reset }, '← Zurück'),
        avatar(p, 'md'), h('h1', {}, `Hallo ${p.name}!`)),
      h('p', { class: 'muted center-text' }, 'Bitte gib deine PIN ein.'),
      dots, err,
      h('div', { class: 'tb-keypad' }, ['1', '2', '3', '4', '5', '6', '7', '8', '9', '⌫', '0', 'OK'].map((k) =>
        h('button', { type: 'button', class: 'tb-key' + (k === 'OK' ? ' ok' : k === '⌫' ? ' del' : ''), 'aria-label': k === '⌫' ? 'Löschen' : k === 'OK' ? 'Bestätigen' : k,
          onclick: () => key(k) }, k)))));
    armIdle();
  }

  // ---------- 4. Einkaufen ----------
  async function showShop() {
    try { st.catalog = await api('/catalog'); } catch (e) { toast(e.message, 'err'); return reset(); }
    renderShop();
    armIdle();
  }

  function cartTotal() {
    let n = 0, sum = 0;
    for (const [id, q] of st.cart) { const a = st.catalog.articles.find((x) => x.id === id); if (a) { n += q; sum += a.price * q; } }
    return { n, sum };
  }

  function renderShop() {
    const c = st.catalog;
    const cats = [['all', 'Alle'], ...c.categories.filter((k) => c.articles.some((a) => a.categoryId === k.id)).map((k) => [k.id, k.name])];
    const list = c.articles.filter((a) => st.cat === 'all' || a.categoryId === st.cat);
    const add = (a, d) => {
      const q = Math.max(0, Math.min(a.stock, (st.cart.get(a.id) || 0) + d));
      if (q === 0) st.cart.delete(a.id); else st.cart.set(a.id, q);
      renderShop();
    };
    const { n, sum } = cartTotal();
    const cartLines = [...st.cart].map(([id, q]) => {
      const a = c.articles.find((x) => x.id === id);
      return a && h('li', {}, h('span', { class: 'tb-cname' }, a.name),
        h('span', { class: 'tb-qty' },
          h('button', { type: 'button', class: 'tb-step', 'aria-label': `${a.name} weniger`, onclick: () => add(a, -1) }, '−'),
          h('strong', {}, String(q)),
          h('button', { type: 'button', class: 'tb-step', 'aria-label': `${a.name} mehr`, disabled: q >= a.stock, onclick: () => add(a, 1) }, '+')),
        h('span', { class: 'tb-cprice' }, eur.format(a.price * q)));
    });
    root.replaceChildren(h('div', { class: 'tb-screen tb-shop' },
      h('header', { class: 'tb-head' }, avatar(st.user, 'md'),
        h('div', {}, h('h1', {}, st.user.name), h('p', { class: 'muted small' }, st.user.open > 0 ? `Offen: ${eur.format(st.user.open)}` : 'Nichts offen 👍')),
        h('button', { class: 'btn ghost big', type: 'button', onclick: reset }, 'Abmelden')),
      h('div', { class: 'tb-main' },
        h('section', {},
          h('div', { class: 'chips tb-cats' }, cats.map(([id, name]) => h('button', {
            type: 'button', class: 'chip' + (st.cat === id ? ' active' : ''), onclick: () => { st.cat = id; renderShop(); } }, name))),
          h('div', { class: 'tb-grid' }, list.length ? list.map((a) => {
            const q = st.cart.get(a.id) || 0;
            return h('button', { type: 'button', class: 'tb-item' + (q ? ' in' : ''), disabled: q >= a.stock, onclick: () => add(a, 1),
              'aria-label': `${a.name}, ${eur.format(a.price)}${q ? `, ${q} im Warenkorb` : ''}` },
              q ? h('span', { class: 'tb-badge' }, String(q)) : null,
              h('span', { class: 'tb-iname' }, a.name),
              h('span', { class: 'tb-iprice' }, a.onSale ? [h('s', { class: 'muted' }, eur.format(a.regular)), ' ', eur.format(a.price)] : eur.format(a.price)),
              a.stock <= 3 ? h('span', { class: 'muted small' }, `noch ${a.stock}`) : null);
          }) : h('p', { class: 'muted' }, 'Hier ist gerade nichts vorrätig.'))),
        h('aside', { class: 'panel tb-cart' },
          h('h2', {}, '🛒 Warenkorb'),
          n ? h('ul', { class: 'tb-lines' }, cartLines) : h('p', { class: 'muted' }, 'Tippe auf Artikel, um sie hinzuzufügen.'),
          h('div', { class: 'tb-total' }, h('span', {}, 'Summe'), h('strong', {}, eur.format(sum))),
          h('button', { class: 'btn primary big tb-buy', type: 'button', disabled: !n, onclick: order }, n ? `Jetzt buchen (${n})` : 'Jetzt buchen'),
          h('p', { class: 'muted small' }, 'Wird auf deine offenen Zahlungen gebucht.')))));
  }

  async function order() {
    const lines = [...st.cart].map(([articleId, quantity]) => ({ articleId, quantity }));
    const btn = document.querySelector('.tb-buy'); if (btn) btn.disabled = true;
    try {
      const r = await api('/order', 'POST', { session: st.session, lines });
      const name = st.user.name;
      st.session = null; st.user = null; st.cart.clear();
      clearTimeout(idleTimer);
      root.replaceChildren(h('div', { class: 'center' }, h('section', { class: 'panel tb-done' },
        h('div', { class: 'tb-check', 'aria-hidden': 'true' }, '✓'),
        h('h1', {}, `Danke, ${name}!`),
        h('p', {}, `${eur.format(r.total)} gebucht.`),
        h('p', { class: 'muted' }, `Offen insgesamt: ${eur.format(r.open)}`),
        h('button', { class: 'btn primary big', type: 'button', onclick: reset }, 'Fertig'))));
      setTimeout(() => { if (!st.user) reset(); }, 5000);
    } catch (e) {
      toast(e.message, 'err');
      if (e.status === 401) return reset();
      if (btn) btn.disabled = false;
      try { st.catalog = await api('/catalog'); renderShop(); } catch { /* egal */ }
    }
  }

  function forget(message) {
    st.token = null;
    try { localStorage.removeItem(TOKEN_KEY); } catch { /* egal */ }
    showSetup(message);
  }

  function offline() {
    root.replaceChildren(h('div', { class: 'center' }, h('section', { class: 'panel tb-done' },
      h('h1', {}, 'Keine Verbindung'), h('p', { class: 'muted' }, 'Der Kiosk ist gerade nicht erreichbar. Es wird gleich erneut versucht.'))));
    setTimeout(start, 10_000);
  }

  async function start() {
    if (!st.token) return showSetup();
    try { st.device = (await api('/device')).name; }
    catch (e) { return e.status === 401 ? forget(e.message) : offline(); }
    keepAwake();
    await showPeople();
  }

  if ('serviceWorker' in navigator) navigator.serviceWorker.register('/sw.js').catch(() => {});
  start();
})();
