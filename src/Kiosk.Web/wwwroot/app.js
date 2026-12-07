'use strict';

const eur = new Intl.NumberFormat('de-DE', { style: 'currency', currency: 'EUR' });
const dt = new Intl.DateTimeFormat('de-DE', { dateStyle: 'medium', timeStyle: 'short' });
const $ = (id) => document.getElementById(id);
const root = $('app');
const SILENT = new Set(['unauthorized', 'mcp']);
const STATUS = { Neu: ['Neu', 0], InBearbeitung: ['In Bearbeitung', 1], Erledigt: ['Erledigt', 2], Storniert: ['Storniert', 3] };

const state = {
  me: null, view: 'catalog', items: [], categories: [], known: new Map(),
  cart: new Map(), filter: { search: '', category: '', sale: false, fav: false, best: false },
  favs: new Set(), best: []
};

// ---------- Darstellung (Hell / Dunkel / System) ----------
const THEMES = [['light', '☀️', 'Hell'], ['dark', '🌙', 'Dunkel'], ['system', '🖥️', 'System']];
function applyTheme(t) {
  const theme = THEMES.some(([k]) => k === t) ? t : 'system';
  if (theme === 'system') delete document.documentElement.dataset.theme;
  else document.documentElement.dataset.theme = theme;
  try { localStorage.setItem('kiosk.theme', theme); } catch { /* nur Komfort für die Anmeldeseite */ }
  for (const b of document.querySelectorAll('.themesw button')) b.classList.toggle('active', b.dataset.t === theme);
}
try { applyTheme(localStorage.getItem('kiosk.theme') || 'system'); } catch { /* egal */ }

async function setTheme(t) {
  const before = (state.me && state.me.theme) || 'system';
  applyTheme(t);
  try {
    await api('/settings/theme', 'POST', { theme: t });   // pro Nutzer in der Datenbank
    if (state.me) state.me.theme = t;
  } catch (e) { applyTheme(before); report(e); }
}

function themeSwitch(big) {
  const cur = (state.me && state.me.theme) || 'system';
  return h('div', { class: 'themesw' + (big ? ' big' : ''), role: 'group', 'aria-label': 'Darstellung' },
    THEMES.map(([k, icon, label]) => h('button', {
      type: 'button', 'data-t': k, class: k === cur ? 'active' : '', 'aria-label': label, title: label,
      onclick: () => setTheme(k)
    }, icon, h('span', {}, ' ' + label))));
}

// ---------- Profilbild / Initialen ----------
function initials(name) {
  const parts = String(name || '?').trim().split(/[\s._-]+/).filter(Boolean);
  return ((parts[0] || '?')[0] + (parts.length > 1 ? parts[parts.length - 1][0] : '')).toUpperCase();
}
function colorIndex(s) { let x = 0; for (const c of String(s)) x = (x * 31 + c.charCodeAt(0)) >>> 0; return x % 6; }
function initialsAvatar(me, size) {
  return h('span', { class: `avatar ${size} av${colorIndex(me.username)}`, 'aria-hidden': 'true' }, initials(me.displayName || me.username));
}
function avatarEl(me, size) {
  if (!me.hasAvatar) return initialsAvatar(me, size);
  return h('img', {
    class: `avatar ${size}`, alt: '', src: '/api/avatar?v=' + encodeURIComponent(me.avatarVersion || ''),
    onerror: (e) => e.target.replaceWith(initialsAvatar(me, size))
  });
}

// ---------- Hilfsfunktionen ----------
function h(tag, props, ...kids) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(props || {})) {
    if (v == null || v === false) continue;
    if (k === 'class') el.className = v;
    else if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else if (k === 'value') el.value = v;
    else if (v === true) el.setAttribute(k, '');
    else el.setAttribute(k, v);
  }
  for (const kid of kids.flat()) {
    if (kid == null || kid === false) continue;
    el.append(kid.nodeType ? kid : document.createTextNode(String(kid)));   // Text immer als Text, nie als HTML
  }
  return el;
}
const debounce = (fn, ms) => { let t; return (...a) => { clearTimeout(t); t = setTimeout(() => fn(...a), ms); }; };
const cents = (x) => Math.round(x * 100);
const unit = (a) => (a.onSale ? a.salePrice : a.price);

function toast(msg) {
  const t = $('toast'); if (!t) return;
  t.textContent = msg; t.classList.add('show');
  clearTimeout(toast.timer); toast.timer = setTimeout(() => t.classList.remove('show'), 2600);
}
const report = (e) => { if (!SILENT.has(e.message)) toast(e.message); };

async function api(path, method = 'GET', body) {
  const res = await fetch('/api' + path, {
    method, credentials: 'same-origin',
    headers: { 'X-Kiosk': '1', ...(body ? { 'Content-Type': 'application/json' } : {}) },
    body: body ? JSON.stringify(body) : undefined
  });
  let data = null;
  try { data = await res.json(); } catch { /* leere Antwort */ }
  if (res.status === 401 && path !== '/login') {
    state.me = null; renderLogin('Bitte melde dich erneut an.'); throw new Error('unauthorized');
  }
  if (res.status === 403 && data && data.code === 'mustChangePassword') {
    renderChangePassword(true); throw new Error('mcp');
  }
  if (!res.ok) throw new Error((data && data.error) || 'Das hat leider nicht geklappt.');
  return data;
}

// ---------- Anmeldung ----------
function renderLogin(msg) {
  const err = h('p', { class: 'error', role: 'alert' }, msg || '');
  const user = h('input', { type: 'text', autocomplete: 'username', required: true });
  const pass = h('input', { type: 'password', autocomplete: 'current-password', required: true });
  const form = h('form', {
    class: 'panel narrow',
    onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      try {
        state.me = await api('/login', 'POST', { username: user.value, password: pass.value });
        applyTheme(state.me.theme);
        if (state.me.mustChangePassword) renderChangePassword(true); else boot();
      } catch (ex) { err.textContent = ex.message; pass.value = ''; }
    }
  },
    h('h1', {}, '🍬 Digitaler Kiosk'), h('p', { class: 'muted' }, 'Bitte melde dich an.'),
    h('label', {}, 'Benutzername', user), h('label', {}, 'Passwort', pass), err,
    h('button', { class: 'btn primary', type: 'submit' }, 'Anmelden'),
    h('button', { class: 'linkbtn', type: 'button', onclick: () => renderPrivacyPublic() }, 'Datenschutzerklärung'));
  root.replaceChildren(h('div', { class: 'center' }, form));
  user.focus();
}

function passwordForm(forced) {
  const err = h('p', { class: 'error', role: 'alert' });
  const oldPw = h('input', { type: 'password', autocomplete: 'current-password', required: true });
  const newPw = h('input', { type: 'password', autocomplete: 'new-password', required: true, minlength: '8' });
  const rep = h('input', { type: 'password', autocomplete: 'new-password', required: true, minlength: '8' });
  return h('form', {
    onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      if (newPw.value !== rep.value) { err.textContent = 'Die beiden neuen Passwörter stimmen nicht überein.'; return; }
      try {
        await api('/change-password', 'POST', { oldPassword: oldPw.value, newPassword: newPw.value });
        state.me.mustChangePassword = false;
        if (forced) boot(); else { e.target.reset(); toast('Passwort geändert.'); }
      } catch (ex) { if (!SILENT.has(ex.message)) err.textContent = ex.message; }
    }
  },
    h('label', {}, forced ? 'Startpasswort' : 'Bisheriges Passwort', oldPw),
    h('label', {}, 'Neues Passwort (mindestens 8 Zeichen)', newPw),
    h('label', {}, 'Neues Passwort wiederholen', rep), err,
    h('button', { class: 'btn primary', type: 'submit' }, 'Passwort speichern'));
}

function renderChangePassword() {
  root.replaceChildren(h('div', { class: 'center' }, h('div', { class: 'panel narrow' },
    h('h1', {}, 'Neues Passwort'),
    h('p', { class: 'muted' }, 'Dein Passwort ist ein Startpasswort. Bitte lege jetzt ein eigenes fest.'),
    passwordForm(true))));
}

async function logout() {
  try { await api('/logout', 'POST'); } catch { /* egal */ }
  state.me = null; state.cart.clear(); state.known = new Map(); state.view = 'catalog'; state.adminLanded = false; state.debt = null;
  renderLogin();
}

// ---------- Rahmen ----------
async function boot() {
  try {
    [state.categories, state.features] = await Promise.all([api('/categories'), api('/features').catch(() => ({}))]);
    await loadCatalog();
  }
  catch (e) { report(e); return; }
  const nav = (id, label) => h('button', { class: 'btn navbtn', id: 'nav-' + id, type: 'button', onclick: () => show(id) }, label);
  const isAdmin = state.me && state.me.role === 'Admin';
  const views = (isAdmin ? ADMIN_VIEWS
    : [['catalog', 'Kiosk'], ['orders', 'Bestellungen'], ['debts', 'Offene Zahlungen'], ['community', 'Social Hub'], ['wishes', 'Wünsche'], ['settings', 'Einstellungen']]).slice();
  // Lieferanten (Kunde oder Admin) bekommen zusätzlich ihren eigenen Bereich – direkt vor „Einstellungen“.
  if (state.me && state.me.isSupplier) {
    const sep = views.findIndex((v) => v[0] === '--' && !v[1]);
    views.splice(sep >= 0 ? sep : views.length - 1, 0, ['supplier', 'Lieferant']);
  }
  // Früher eigene Menüpunkte, jetzt unter „Einstellungen“
  if (isAdmin && ['a-audit', 'a-social', 'a-privacy'].includes(state.view)) { adm.setTab = state.view; state.view = 'settings'; }
  // Ausgeschaltete Social-Funktionen nicht im Menü zeigen
  for (const [id, on] of [['community', communityOn()], ['wishes', feat('wishes')]]) {
    const i = views.findIndex((v) => v[0] === id);
    if (!on && i >= 0) views.splice(i, 1);
  }
  if ((state.view === 'community' && !communityOn()) || (state.view === 'wishes' && !feat('wishes'))) state.view = 'catalog';
  if (state.view === 'profile') state.view = 'settings';
  state.navIds = views.filter((v) => v[0] !== '--').map((v) => v[0]);
  // Admin startet nach dem Anmelden in der Artikelverwaltung; spätere Neuaufbauten behalten die Ansicht.
  if (isAdmin && !state.adminLanded) {
    if (!String(state.view).startsWith('a-')) state.view = 'a-articles';
    state.adminLanded = true;
  }
  if (!isAdmin && String(state.view).startsWith('a-')) state.view = 'catalog';
  if (state.view === 'supplier' && !(state.me && state.me.isSupplier)) state.view = 'catalog';
  const me = state.me;
  const cartBtn = (extra) => h('button', { class: 'btn primary cartbtn' + extra, type: 'button', onclick: () => show('cart') }, '🛒 Warenkorb');
  root.replaceChildren(
    h('div', { class: 'layout' },
      h('aside', { class: 'sidebar', id: 'sidebar', 'aria-label': 'Navigation' },
        h('div', { class: 'brand' }, '🍬 Digitaler Kiosk'),
        h('button', { class: 'userbox', type: 'button', title: 'Einstellungen', onclick: () => show('settings') },
          avatarEl(me, 'md'),
          h('span', { class: 'who' }, h('strong', {}, me.displayName || me.username),
            h('span', { class: 'muted small' }, roleLabel(me)))),
        bellButton(' side'),
        h('div', { class: 'debtslot' }),
        h('nav', { class: 'nav' }, views.map(([id, label]) => id === '--'
          ? (label ? h('div', { class: 'navgroup', role: 'presentation' }, label) : h('div', { class: 'navsep', role: 'presentation' }))
          : nav(id, label))),
        cartBtn(''),
        h('div', { class: 'spacer' }),
        h('div', { class: 'sidelabel' }, 'Darstellung'),
        themeSwitch(false),
        h('button', { class: 'btn ghost', type: 'button', onclick: logout }, 'Abmelden'),
        h('div', { class: 'footlinks' },
          h('button', { class: 'versionbtn', id: 'version', type: 'button', title: 'Programmversion', onclick: versionClick },
            'Version ' + (state.version || '…')),
          h('button', { class: 'versionbtn', type: 'button', onclick: () => { document.body.classList.remove('menu-open'); show('privacy'); } },
            'Datenschutz'),
          h('button', { class: 'versionbtn installlink', type: 'button', hidden: !state.installPrompt, onclick: installApp }, '📲 App installieren'))),
      h('div', { class: 'content' },
        h('header', { class: 'mobilebar' },
          h('button', { class: 'btn ghost', type: 'button', 'aria-label': 'Menü öffnen', onclick: () => document.body.classList.add('menu-open') }, '☰'),
          h('div', { class: 'brand' }, '🍬 Kiosk'),
          h('div', { class: 'debtslot' }),
          bellButton(''),
          cartBtn(' compact'),
          h('button', { class: 'avatarbtn', type: 'button', 'aria-label': 'Einstellungen', onclick: () => show('settings') }, avatarEl(me, 'sm'))),
        h('main', { id: 'main' }))),
    h('div', { class: 'scrim', onclick: () => document.body.classList.remove('menu-open') }),
    h('div', { id: 'toast', class: 'toast', role: 'status' }));
  updateBadge();
  renderDebtBadge(state.debt);
  refreshDebt();
  refreshBell();
  loadVersion();
  if (isAdmin && typeof refreshPendingBadge === 'function') refreshPendingBadge();
  show(state.view);
}

/** Ist eine Social-Funktion eingeschaltet? (Standard: ja) */
function feat(key) { return !state.features || state.features[key] !== false; }
function communityOn() { return ['news', 'board', 'polls', 'pongBoard', 'goals', 'birthdays', 'gifts'].some(feat); }

function roleLabel(me) {
  const base = me.isOwner ? 'Inhaber' : me.role === 'Admin' ? 'Administrator' : 'Kunde';
  return me.isSupplier ? base + ' · Lieferant' : base;
}

// ---------- Version (unten links) – viele schnelle Klicks starten Pong ----------
async function loadVersion() {
  if (!state.version) {
    try { state.version = (await api('/version')).version; } catch { state.version = '?'; }
  }
  const b = $('version'); if (b) b.textContent = 'Version ' + state.version;
}
function versionClick() {
  const now = Date.now();
  const v = versionClick;
  v.hits = (v.hits || []).filter((t) => now - t < 2500);
  v.hits.push(now);
  const n = v.hits.length;
  if (n >= 7) { v.hits = []; document.body.classList.remove('menu-open'); const t = $('toast'); if (t) t.classList.remove('show'); if (typeof openPong === 'function') openPong(); }
  else if (n >= 4) toast(`🏓 noch ${7 - n} …`);
}

async function show(view) {
  if (typeof refreshBell === 'function') refreshBell();
  state.view = view;
  document.body.classList.remove('menu-open');
  // Unterleiste der Admin-Einstellungen nur dort zeigen
  if (view !== 'settings') { const sn = $('subnav'); if (sn) sn.remove(); }
  for (const id of state.navIds || []) {
    const b = $('nav-' + id); if (b) b.classList.toggle('active', id === view);
  }
  if (String(view).startsWith('a-')) await adminShow(view);
  else if (view === 'catalog') { try { await loadCatalog(); } catch (e) { return report(e); } viewCatalog(); }
  else if (view === 'cart') await viewCart();
  else if (view === 'orders') await viewOrders();
  else if (view === 'debts') await viewDebts();
  else if (view === 'supplier') await viewSupplier();
  else if (view === 'privacy') await viewPrivacy();
  else if (view === 'wishes') await viewWishes();
  else if (view === 'community') await viewCommunity();
  else if (state.me && state.me.role === 'Admin') await adminSettings();
  else viewSettings();
  window.scrollTo(0, 0);
}

function updateBadge() {
  let n = 0, c = 0;
  for (const [id, q] of state.cart) { const a = state.known.get(id); if (a) { n += q; c += cents(unit(a)) * q; } }
  for (const b of document.querySelectorAll('.cartbtn'))
    b.textContent = n ? `🛒 ${n} · ${eur.format(c / 100)}` : (b.classList.contains('compact') ? '🛒' : '🛒 Warenkorb');
}

// ---------- Katalog ----------
async function loadCatalog() {
  const [all, favs, best] = await Promise.all([
    api('/articles'), api('/favorites').catch(() => []), api('/articles/bestsellers').catch(() => [])]);
  state.known = new Map(all.map((a) => [a.id, a]));
  state.favs = new Set(favs);
  state.best = best;
  const f = state.filter, term = f.search.trim().toLocaleLowerCase('de');
  const items = all.filter((a) =>
    (!term || a.name.toLocaleLowerCase('de').includes(term)) &&
    (!f.category || String(a.categoryId) === String(f.category)) &&
    (!f.sale || a.onSale) &&
    (!f.fav || state.favs.has(a.id)) &&
    (!f.best || state.best.includes(a.id)));
  if (f.best) items.sort((a, b) => state.best.indexOf(a.id) - state.best.indexOf(b.id));
  else items.sort((a, b) => (b.onSale - a.onSale) || a.name.localeCompare(b.name, 'de'));
  state.items = items;
}

function viewCatalog() {
  const search = h('input', {
    type: 'search', placeholder: 'Artikel suchen …', 'aria-label': 'Artikel suchen', value: state.filter.search,
    oninput: debounce(async (e) => {
      state.filter.search = e.target.value;
      try { await loadCatalog(); } catch (ex) { return report(ex); }
      renderGrid();
    }, 250)
  });
  $('main').replaceChildren(
    h('div', { class: 'toolbar' }, search), h('div', { id: 'commslot' }), h('div', { class: 'chips', id: 'chips' }), h('div', { id: 'grid' }));
  renderChips(); renderGrid();
  // Geburtstage und Gemeinschaftsziele oben im Shop
  communityStrip().then((el) => { const slot = $('commslot'); if (el && slot) slot.replaceChildren(el); });
}

async function setFilter(p) {
  Object.assign(state.filter, { category: '', sale: false, fav: false, best: false }, p);
  try { await loadCatalog(); } catch (e) { return report(e); }
  renderChips(); renderGrid();
}

function renderChips() {
  const f = state.filter;
  const chip = (label, active, on) =>
    h('button', { class: 'chip' + (active ? ' active' : ''), type: 'button', onclick: on }, label);
  $('chips').replaceChildren(
    chip('Alle', !f.category && !f.sale && !f.fav && !f.best, () => setFilter({})),
    chip('🔥 Angebote', f.sale, () => setFilter({ sale: true })),
    chip('🏆 Beliebt', f.best, () => setFilter({ best: true })),
    chip('❤️ Favoriten', f.fav, () => setFilter({ fav: true })),
    ...state.categories.map((c) =>
      chip(c.name, String(f.category) === String(c.id), () => setFilter({ category: String(c.id) }))));
}

function renderGrid() {
  const grid = $('grid'); if (!grid) return;
  const f = state.filter;
  if (!state.items.length) {
    grid.replaceChildren(h('p', { class: 'muted' }, f.fav
      ? 'Noch keine Favoriten. Tippe bei einem Artikel auf das ♡.'
      : f.best ? 'Diesen Monat wurde noch nichts verkauft.' : 'Keine Artikel gefunden.'));
    return;
  }
  // Hervorgehobene Bereiche erst ab etwas mehr Auswahl, sonst doppeln sich die Karten nur
  const isHome = !f.search.trim() && !f.category && !f.sale && !f.fav && !f.best && state.items.length > 6;
  if (!isHome) { grid.replaceChildren(h('div', { class: 'grid' }, state.items.map(card))); return; }

  // Startseite: Angebote und Bestseller hervorheben, darunter alle Artikel
  const offers = state.items.filter((a) => a.onSale && a.stock > 0);
  const popular = state.best.map((id) => state.known.get(id)).filter((a) => a && a.stock > 0 && !a.onSale).slice(0, 5);
  const section = (title, items) => items.length > 0 && h('section', { class: 'shopsection' },
    title && h('h2', { class: 'sectiontitle' }, title), h('div', { class: 'grid' }, items.map(card)));
  grid.replaceChildren(...[
    section('🔥 Aktuelle Angebote', offers),
    section('🏆 Beliebt diesen Monat', popular),
    section(offers.length || popular.length ? 'Alle Artikel' : '', state.items)
  ].filter(Boolean));
}

async function toggleFav(a) {
  const on = !state.favs.has(a.id);
  if (on) state.favs.add(a.id); else state.favs.delete(a.id);
  renderGrid();
  try {
    await api(`/favorites/${a.id}`, 'PUT', { favorite: on });
    toast(on ? `${a.name} ist jetzt ein Favorit` : `${a.name} aus den Favoriten entfernt`);
    if (state.filter.fav) { await loadCatalog(); renderGrid(); }
  } catch (e) {
    if (on) state.favs.delete(a.id); else state.favs.add(a.id);
    renderGrid(); report(e);
  }
}

function card(a) {
  const left = a.stock - (state.cart.get(a.id) || 0);
  const pct = a.onSale ? Math.round((1 - a.salePrice / a.price) * 100) : 0;
  const stockCls = a.stock <= 0 ? 'out' : a.stock <= 3 ? 'low' : '';
  const fav = state.favs.has(a.id);
  return h('article', { class: 'card' + (a.onSale ? ' sale' : '') + (a.stock <= 0 ? ' soldout' : '') },
    h('button', {
      class: 'favbtn' + (fav ? ' on' : ''), type: 'button', 'aria-pressed': String(fav),
      'aria-label': fav ? `${a.name} aus den Favoriten entfernen` : `${a.name} zu den Favoriten`,
      title: fav ? 'Favorit entfernen' : 'Als Favorit merken', onclick: () => toggleFav(a)
    }, fav ? '❤️' : '♡'),
    a.onSale && h('span', { class: 'badge' }, `−${pct} %`),
    h('div', { class: 'cat' }, a.categoryName, state.best.includes(a.id) && h('span', { class: 'besttag' }, '🏆 Beliebt')),
    h('h3', {}, a.name),
    ratingRow(a),
    h('div', { class: 'price' },
      a.onSale
        ? [h('span', { class: 'now' }, eur.format(a.salePrice)), h('s', { class: 'old' }, eur.format(a.price))]
        : h('span', { class: 'now' }, eur.format(a.price))),
    h('div', { class: 'stock ' + stockCls }, a.stock <= 0 ? 'Ausverkauft' : a.stock <= 3 ? `Nur noch ${a.stock} verfügbar` : `Verfügbar: ${a.stock}`),
    a.onSale && a.saleEnd && h('div', { class: 'until' }, `Angebot bis ${new Date(a.saleEnd).toLocaleDateString('de-DE')}`),
    h('button', { class: 'btn primary', type: 'button', disabled: left <= 0, onclick: () => addToCart(a) },
      a.stock <= 0 ? 'Ausverkauft' : left <= 0 ? 'Maximal im Warenkorb' : 'In den Warenkorb'),
    a.stock > 0 && feat('gifts') && h('button', { class: 'giftlink', type: 'button', onclick: () => openGift({ articleId: a.id }),
      'aria-label': `${a.name} jemandem ausgeben` }, '🎁 Jemandem ausgeben'));
}

function addToCart(a) {
  const cur = state.cart.get(a.id) || 0;
  if (cur >= a.stock) return;
  state.cart.set(a.id, cur + 1);
  updateBadge(); renderGrid(); toast(`${a.name} im Warenkorb`);
}

// ---------- Warenkorb ----------
async function refreshKnown() {
  const all = await api('/articles');
  state.known = new Map(all.map((a) => [a.id, a]));
  for (const [id, q] of [...state.cart]) {      // Artikel entfernen/kürzen, die nicht mehr verfügbar sind
    const a = state.known.get(id);
    if (!a || a.stock <= 0) state.cart.delete(id);
    else if (q > a.stock) state.cart.set(id, a.stock);
  }
  updateBadge();
}

async function viewCart() {
  try { await refreshKnown(); } catch (e) { return report(e); }
  renderCart();
}

function changeQty(id, d) {
  const a = state.known.get(id); if (!a) return;
  const n = (state.cart.get(id) || 0) + d;
  if (n <= 0) state.cart.delete(id);
  else if (n <= a.stock) state.cart.set(id, n);
  updateBadge(); renderCart();
}

function renderCart(msg) {
  const main = $('main');
  const lines = [...state.cart].map(([id, q]) => ({ a: state.known.get(id), q })).filter((l) => l.a);
  if (!lines.length) {
    main.replaceChildren(h('section', { class: 'panel' }, h('h2', {}, 'Warenkorb'),
      h('p', { class: 'muted' }, 'Dein Warenkorb ist leer.'),
      h('button', { class: 'btn', type: 'button', onclick: () => show('catalog') }, 'Zum Kiosk')));
    return;
  }
  const total = lines.reduce((s, l) => s + cents(unit(l.a)) * l.q, 0);
  const saved = lines.reduce((s, l) => s + (cents(l.a.price) - cents(unit(l.a))) * l.q, 0);
  const submit = h('button', { class: 'btn primary', type: 'button', onclick: () => submitOrder(submit) }, 'Bestellung absenden');
  main.replaceChildren(h('section', { class: 'panel' },
    h('h2', {}, 'Warenkorb'),
    lines.map(({ a, q }) => h('div', { class: 'row' },
      h('div', { class: 'grow' }, h('strong', {}, a.name),
        h('div', { class: 'muted small' },
          a.onSale ? [h('s', {}, eur.format(a.price)), ' ', h('span', { class: 'now sale' }, eur.format(a.salePrice))] : eur.format(a.price))),
      h('div', { class: 'qty' },
        h('button', { class: 'btn small', type: 'button', 'aria-label': 'Weniger', onclick: () => changeQty(a.id, -1) }, '−'),
        h('span', {}, q),
        h('button', { class: 'btn small', type: 'button', 'aria-label': 'Mehr', disabled: q >= a.stock, onclick: () => changeQty(a.id, 1) }, '+')),
      h('div', { class: 'line' }, eur.format(cents(unit(a)) * q / 100)),
      h('button', { class: 'btn small ghost', type: 'button', 'aria-label': 'Entfernen',
        onclick: () => { state.cart.delete(a.id); updateBadge(); renderCart(); } }, '✕'))),
    h('div', { class: 'sum' }, h('span', {}, 'Gesamt'), h('span', {}, eur.format(total / 100))),
    saved > 0 && h('div', { class: 'saved' }, `Du sparst ${eur.format(saved / 100)}`),
    msg && h('p', { class: 'error', role: 'alert' }, msg),
    h('div', { class: 'actions' }, submit,
      h('button', { class: 'btn', type: 'button', onclick: () => show('catalog') }, 'Weiter einkaufen'))));
}

async function submitOrder(btn) {
  btn.disabled = true;
  try {
    const order = await api('/orders', 'POST',
      { lines: [...state.cart].map(([articleId, quantity]) => ({ articleId, quantity })) });
    state.cart.clear(); updateBadge(); renderThanks(order);
    refreshDebt();
  } catch (e) {
    if (SILENT.has(e.message)) return;
    try { await refreshKnown(); } catch { /* egal */ }
    renderCart(e.message);
  }
}

function renderThanks(o) {
  $('main').replaceChildren(h('section', { class: 'panel' },
    h('h2', {}, '✅ Danke für deine Bestellung!'),
    h('p', {}, `Bestellung #${o.id} · ${eur.format(o.total)}` + (o.discountTotal > 0 ? ` · gespart: ${eur.format(o.discountTotal)}` : '')),
    h('p', { class: 'muted' }, 'Den Status siehst du unter „Bestellungen“.'),
    h('div', { class: 'actions' },
      h('button', { class: 'btn primary', type: 'button', onclick: () => show('orders') }, 'Meine Bestellungen'),
      h('button', { class: 'btn', type: 'button', onclick: () => show('catalog') }, 'Zurück zum Kiosk'))));
}

// ---------- Bestellungen & Profil ----------
async function viewOrders() {
  let orders;
  try {
    const [o, mine] = await Promise.all([api('/orders'), api('/ratings/mine').catch(() => ({ ratable: [], own: {} }))]);
    orders = o; state.myRatings = mine.own || {};
  } catch (e) { return report(e); }
  $('main').replaceChildren(h('section', { class: 'stack' },
    h('h2', {}, 'Meine Bestellungen'),
    orders.length ? orders.map(orderCard) : h('p', { class: 'muted' }, 'Noch keine Bestellungen.')));
}

function orderCard(o) {
  return h('article', { class: 'panel' },
    h('div', { class: 'ohead' },
      h('strong', {}, `Bestellung #${o.id}`),
      h('span', { class: 'ohtags' }, payTag(o),
        h('span', { class: 'status st' + (STATUS[o.status] || [o.status, 0])[1] }, (STATUS[o.status] || [o.status])[0]))),
    h('div', { class: 'muted small' }, dt.format(new Date(o.createdAt))),
    o.giftTo && h('p', { class: 'giftinfo' }, `🎁 Ausgegeben an ${o.giftTo}`, o.giftMessage ? ` – „${o.giftMessage}“` : ''),
    h('ul', { class: 'items' }, o.items.map((i) => {
      const mine = (state.myRatings || {})[i.articleId];
      return h('li', {}, h('span', {}, `${i.quantity} × ${i.name}`),
        h('span', { class: 'itemright' },
          o.status !== 'Storniert' && feat('ratings') && h('button', {
            class: 'ratebtn' + (mine ? ' rated' : ''), type: 'button',
            title: mine ? `Deine Bewertung: ${mine} Sterne – ändern` : `${i.name} bewerten`,
            'aria-label': mine ? `${i.name}: deine Bewertung ${mine} Sterne, ändern` : `${i.name} bewerten`,
            onclick: () => openRatings(i.articleId, i.name)
          }, mine ? '★'.repeat(mine) : '☆ Bewerten'),
          eur.format(i.lineTotal)));
    })),
    h('div', { class: 'sum' }, h('span', {}, 'Gesamt'), h('span', {}, eur.format(o.total))),
    o.discountTotal > 0 && h('div', { class: 'saved' }, `Gespart: ${eur.format(o.discountTotal)}`),
    o.items.length > 0 && h('div', { class: 'actions' },
      h('button', { class: 'btn', type: 'button', onclick: () => reorder(o) }, '🔁 Nochmal bestellen')));
}

// Legt die Artikel einer früheren Bestellung erneut in den Warenkorb (soweit verfügbar)
async function reorder(o) {
  try { await refreshKnown(); } catch (e) { return report(e); }
  let added = 0;
  const missing = [];
  for (const i of o.items) {
    const a = state.known.get(i.articleId);
    const free = a ? a.stock - (state.cart.get(a.id) || 0) : 0;
    const qty = Math.min(i.quantity, Math.max(free, 0));
    if (qty > 0) { state.cart.set(a.id, (state.cart.get(a.id) || 0) + qty); added += qty; }
    if (qty < i.quantity) missing.push(i.name);
  }
  updateBadge();
  if (!added) { toast('Diese Artikel sind gerade nicht verfügbar.'); return; }
  toast(missing.length ? `Im Warenkorb. Nicht (vollständig) verfügbar: ${missing.join(', ')}` : 'Alles wieder im Warenkorb.');
  show('cart');
}

// ---------- Offene Zahlungen (nur das eigene Konto) ----------
function payTag(o) {
  if (o.status === 'Storniert' || !(o.total > 0)) return null;
  if (o.paid >= o.total) return h('span', { class: 'tag ok' }, 'bezahlt');
  if (o.paid > 0) return h('span', { class: 'tag warn' }, `teilweise bezahlt (${eur.format(o.paid)})`);
  return h('span', { class: 'tag' }, 'offen');
}

function renderDebtBadge(d) {
  for (const slot of document.querySelectorAll('.debtslot')) {
    if (!d || !(d.balance > 0)) { slot.replaceChildren(); continue; }
    slot.replaceChildren(h('button', {
      class: 'debtbadge' + (d.overdue || d.highDebt ? ' alarm' : ''), type: 'button', title: 'Offene Zahlungen',
      onclick: () => show(state.me && state.me.role === 'Admin' ? 'a-debts' : 'debts')
    }, `Offen: ${eur.format(d.balance)}`));
  }
}

async function refreshDebt() {
  try { state.debt = await api('/debts/me'); } catch { return; }
  renderDebtBadge(state.debt);
}

function debtSummary(d) {
  const open = Math.max(d.balance, 0);
  return h('section', { class: 'panel debtsum' },
    d.balance > 0
      ? [h('div', { class: 'muted small' }, 'Offener Betrag'), h('div', { class: 'bigamount' + (d.overdue ? ' alarm' : '') }, eur.format(d.balance))]
      : d.credit > 0
        ? [h('div', { class: 'muted small' }, 'Guthaben'), h('div', { class: 'bigamount ok' }, eur.format(d.credit))]
        : [h('div', { class: 'muted small' }, 'Stand'), h('div', { class: 'bigamount ok' }, 'Alles bezahlt ✓')],
    d.creditLimit != null && h('p', { class: 'muted small' },
      `Limit für offene Zahlungen: ${eur.format(d.creditLimit)} · noch ${eur.format(Math.max(d.creditLimit - open, 0))} verfügbar`),
    d.lastPayment && h('p', { class: 'muted small' }, `Letzte Zahlung: ${fmtDate(d.lastPayment)}`));
}

function debtHints(d, forAdmin) {
  const who = forAdmin ? 'Der älteste offene Posten' : 'Dein ältester offener Posten';
  return [
    d.overdue && h('div', { class: 'alert' }, h('strong', {}, '⏰ Zahlungserinnerung: '),
      `${who} ist älter als ${d.reminderDays} Tage` + (forAdmin ? '.' : '. Bitte begleiche ihn beim Kiosk-Team.')),
    !d.overdue && d.highDebt && h('div', { class: 'alert' }, h('strong', {}, '💡 Hinweis: '),
      forAdmin ? 'Hoher offener Betrag.' : 'Dein offener Betrag ist recht hoch. Denk ans Begleichen.'),
    d.creditLimit != null && d.balance >= d.creditLimit && h('div', { class: 'alert' }, h('strong', {}, '⛔ Limit erreicht: '),
      forAdmin ? 'Neue Bestellungen sind gesperrt.' : 'Neue Bestellungen sind erst nach einer Zahlung wieder möglich.')
  ];
}

function itemsTable(items, action) {
  return table(['Datum', 'Posten', 'Betrag', 'Bezahlt', 'Rest', action ? '' : null].filter((x) => x !== null),
    items.map((i) => h('tr', { class: i.rest > 0 ? '' : 'done' },
      h('td', { class: 'nowrap' }, fmtDate(i.date)),
      h('td', {}, i.kind === 'order' ? h('span', { class: 'muted small' }, `Bestellung #${i.id} · `) : null, i.description),
      h('td', { class: 'num' }, eur.format(i.amount)),
      h('td', { class: 'num' }, eur.format(i.paid)),
      h('td', { class: 'num' + (i.rest > 0 ? ' warn' : '') }, i.rest > 0 ? eur.format(i.rest) : '✓'),
      action && h('td', {}, i.rest > 0 ? action(i) : ''))));
}

function paymentsTable(payments, action) {
  return table(['Datum', 'Art', 'Betrag', 'Notiz', action ? 'Erfasst von' : null, action ? '' : null].filter((x) => x !== null),
    payments.map((p) => h('tr', { class: p.isReversed ? 'reversed' : '' },
      h('td', { class: 'nowrap' }, dt.format(new Date(p.date))),
      h('td', {}, p.methodText, p.isReversed && h('span', { class: 'tag sale' }, 'storniert')),
      h('td', { class: 'num' }, eur.format(p.amount)),
      h('td', {}, p.note || '', p.isReversed && p.reversalReason ? h('div', { class: 'muted small' }, `Storno: ${p.reversalReason}`) : null),
      action && h('td', {}, p.recordedBy),
      action && h('td', {}, p.isReversed ? '' : action(p)))));
}

async function viewDebts() {
  let d;
  try { d = await api('/debts/me'); } catch (e) { return report(e); }
  state.debt = d; renderDebtBadge(d);
  const open = d.items.filter((i) => i.rest > 0);
  $('main').replaceChildren(h('div', { class: 'stack' },
    h('h2', {}, 'Meine offenen Zahlungen'),
    debtHints(d, false),
    debtSummary(d),
    h('section', {}, h('h3', {}, `Offene Posten (${open.length})`),
      open.length ? itemsTable(open) : h('p', { class: 'muted' }, 'Keine offenen Posten.')),
    h('section', {}, h('h3', {}, 'Zahlungen'),
      d.payments.length ? paymentsTable(d.payments) : h('p', { class: 'muted' }, 'Noch keine Zahlungen.')),
    d.items.length > open.length && h('details', { class: 'panel' },
      h('summary', {}, `Alle Posten anzeigen (${d.items.length})`), itemsTable(d.items))));
}

// ---------- Einstellungen ----------
function viewSettings() {
  const m = state.me;
  const err = h('p', { class: 'error', role: 'alert', id: 'averr' });
  const file = h('input', {
    type: 'file', accept: 'image/jpeg,image/png,image/webp', class: 'visually-hidden', tabindex: '-1',
    onchange: (e) => uploadAvatar(e, err)
  });
  $('main').replaceChildren(h('div', { class: 'settings' },
    h('h2', {}, m.role === 'Admin' ? 'Mein Konto' : 'Einstellungen'),
    h('section', { class: 'panel' },
      h('h3', {}, 'Profil'),
      h('div', { class: 'avatarrow' },
        avatarEl(m, 'lg'),
        h('div', {},
          h('strong', {}, m.displayName || m.username), h('br'),
          h('span', { class: 'muted small' }, `Benutzername: ${m.username} · ${roleLabel(m)}`),
          h('div', { class: 'actions' },
            h('button', { class: 'btn primary', type: 'button', onclick: () => file.click() },
              m.hasAvatar ? 'Bild ersetzen' : 'Bild hochladen'),
            m.hasAvatar && h('button', { class: 'btn', type: 'button', onclick: () => removeAvatar(err) }, 'Bild entfernen')),
          h('span', { class: 'hint' }, 'JPG, PNG oder WebP, höchstens 2 MB. Wird quadratisch auf 256×256 Pixel zugeschnitten.'))),
      file, err),
    h('section', { class: 'panel' },
      h('h3', {}, 'Darstellung'),
      themeSwitch(true),
      h('p', { class: 'hint' }, '„System“ folgt der Einstellung deines Geräts. Die Auswahl wird in deinem Konto gespeichert und gilt auf allen Geräten.')),
    displayNameForm(m),
    pinForm(m),
    installPanel(),
    h('section', { class: 'panel' },
      h('h3', {}, 'Passwort ändern'),
      passwordForm(false)),
    h('div', { id: 'profileslot' })));
  profileSettings().then((box) => { const slot = $('profileslot'); if (slot && box) slot.replaceWith(box); });
}

async function uploadAvatar(e, err) {
  const f = e.target.files && e.target.files[0];
  e.target.value = '';
  err.textContent = '';
  if (!f) return;
  if (!['image/jpeg', 'image/png', 'image/webp'].includes(f.type)) { err.textContent = 'Bitte ein JPG-, PNG- oder WebP-Bild wählen.'; return; }
  if (f.size > 2 * 1024 * 1024) { err.textContent = 'Das Bild ist größer als 2 MB.'; return; }
  const fd = new FormData();
  fd.append('file', f);
  try {
    const res = await fetch('/api/avatar', { method: 'POST', credentials: 'same-origin', headers: { 'X-Kiosk': '1' }, body: fd });
    let data = null;
    try { data = await res.json(); } catch { /* leer */ }
    if (res.status === 401) { state.me = null; renderLogin('Bitte melde dich erneut an.'); return; }
    if (!res.ok) { err.textContent = (data && data.error) || 'Das Hochladen hat nicht geklappt.'; return; }
    state.me = data;
    await boot();
    toast('Profilbild gespeichert.');
  } catch { err.textContent = 'Das Hochladen hat nicht geklappt.'; }
}

async function removeAvatar(err) {
  try {
    state.me = await api('/avatar', 'DELETE');
    await boot();
    toast('Profilbild entfernt.');
  } catch (ex) { if (!SILENT.has(ex.message)) err.textContent = ex.message; }
}

// ---------- Als App: Service Worker und Installation ----------
state.installPrompt = null;
window.addEventListener('beforeinstallprompt', (e) => {
  e.preventDefault();
  state.installPrompt = e;
  document.querySelectorAll('.installslot').forEach((s) => s.replaceWith(installPanel()));
  document.querySelectorAll('.installlink').forEach((b) => { b.hidden = false; });
});
window.addEventListener('appinstalled', () => { state.installPrompt = null; toast('Kiosk als App installiert. 🎉'); });
if ('serviceWorker' in navigator) window.addEventListener('load', () => navigator.serviceWorker.register('/sw.js').catch(() => {}));

const isStandalone = () => window.matchMedia('(display-mode: standalone)').matches || window.navigator.standalone === true;
async function installApp() {
  if (!state.installPrompt) { show('settings'); return; }
  state.installPrompt.prompt();
  try { await state.installPrompt.userChoice; } catch { /* egal */ }
  state.installPrompt = null;
  document.querySelectorAll('.installlink').forEach((b) => { b.hidden = true; });
}

/** Einstellungen: Kiosk als App auf Handy/PC installieren. */
function installPanel() {
  if (isStandalone()) return h('section', { class: 'panel installslot' }, h('h3', {}, '📲 App'), h('p', { class: 'muted' }, 'Du nutzt den Kiosk schon als App. 👍'));
  const ios = /iphone|ipad|ipod/i.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
  return h('section', { class: 'panel installslot' }, h('h3', {}, '📲 Als App installieren'),
    h('p', { class: 'muted' }, 'Leg den Kiosk wie eine App auf deinen Startbildschirm – mit eigenem Symbol und ohne Browserleiste.'),
    state.installPrompt
      ? h('div', { class: 'actions' }, h('button', { class: 'btn primary', type: 'button', onclick: installApp }, 'App installieren'))
      : ios
        ? h('p', {}, 'iPhone/iPad: In Safari unten auf ', h('strong', {}, 'Teilen ⬆️'), ' tippen und ', h('strong', {}, '„Zum Home-Bildschirm“'), ' wählen.')
        : h('p', {}, 'Android/Chrome: Im Browsermenü ⋮ auf ', h('strong', {}, '„App installieren“'), ' bzw. ', h('strong', {}, '„Zum Startbildschirm hinzufügen“'),
          ' tippen. Am PC (Chrome/Edge) erscheint dafür ein Symbol rechts in der Adressleiste.'));
}

/** Einstellungen: PIN für das Kiosk-Tablet. */
function pinForm(m) {
  const pin = h('input', { type: 'password', inputmode: 'numeric', pattern: '[0-9]*', maxlength: '6', autocomplete: 'off', placeholder: '4–6 Ziffern' });
  const pin2 = h('input', { type: 'password', inputmode: 'numeric', pattern: '[0-9]*', maxlength: '6', autocomplete: 'off' });
  const pw = h('input', { type: 'password', autocomplete: 'current-password' });
  const err = h('p', { class: 'error', role: 'alert' });
  return h('section', { class: 'panel' }, h('h3', {}, '📱 Tablet-PIN'),
    h('p', { class: 'muted' }, m.hasPin
      ? 'Du kannst dich am Kiosk-Tablet mit deinem Namen und deiner PIN anmelden.'
      : 'Mit einer PIN kannst du direkt am Kiosk-Tablet einkaufen: Namen antippen, PIN eingeben, fertig. Ohne PIN erscheinst du dort nicht.'),
    h('form', {
      class: 'stack', onsubmit: async (e) => {
        e.preventDefault(); err.textContent = '';
        if (pin.value !== pin2.value) { err.textContent = 'Die beiden PINs stimmen nicht überein.'; return; }
        try {
          await api('/settings/pin', 'POST', { pin: pin.value, password: pw.value });
          state.me = await api('/me');
          toast(m.hasPin ? 'PIN geändert.' : 'PIN gespeichert – du erscheinst jetzt am Tablet.');
          viewSettings();
        } catch (ex) { errText(err, ex); }
      }
    },
      h('div', { class: 'formgrid' }, field(m.hasPin ? 'Neue PIN' : 'PIN', pin), field('PIN wiederholen', pin2), field('Dein Passwort (zur Bestätigung)', pw)),
      h('span', { class: 'hint' }, 'Keine einfachen PINs wie 1111 oder 1234. Nach 5 falschen Versuchen ist die PIN 5 Minuten gesperrt.'),
      err,
      h('div', { class: 'actions' },
        h('button', { class: 'btn primary', type: 'submit' }, m.hasPin ? 'PIN ändern' : 'PIN festlegen'),
        m.hasPin && h('button', { class: 'btn', type: 'button', onclick: async () => {
          if (!window.confirm('PIN löschen? Du erscheinst dann nicht mehr am Tablet.')) return;
          try { await api('/settings/pin/remove', 'POST'); state.me = await api('/me'); toast('PIN gelöscht.'); viewSettings(); }
          catch (ex) { errText(err, ex); }
        } }, 'PIN löschen'))));
}

// ---------- Start ----------
(async function init() {
  try {
    const r = await fetch('/api/me', { credentials: 'same-origin' });
    if (!r.ok) { renderLogin(); return; }
    state.me = await r.json();
    applyTheme(state.me.theme);
    if (state.me.mustChangePassword) renderChangePassword(true); else boot();
  } catch { renderLogin(); }
})();


/** Anzeigename selbst ändern. Der Benutzername (Anmeldung, Bestellungen beim Admin) bleibt gleich. */
function displayNameForm(m) {
  const input = h('input', { type: 'text', maxlength: '40', autocomplete: 'nickname', value: m.displayName || m.username });
  const err = h('p', { class: 'error', role: 'alert' });
  return h('section', { class: 'panel' }, h('h3', {}, 'Anzeigename'),
    h('form', {
      class: 'stack', onsubmit: async (e) => {
        e.preventDefault(); err.textContent = '';
        try {
          await api('/settings/display-name', 'POST', { displayName: input.value });
          state.me = await api('/me');
          toast('Anzeigename geändert.');
          boot();
        } catch (ex) { errText(err, ex); }
      }
    },
      h('label', {}, 'So sehen dich andere (Bewertungen, Wünsche, Social Hub)', input),
      h('span', { class: 'hint' }, `Dein Benutzername „${m.username}“ zum Anmelden bleibt gleich. In den Bestellungen sieht der Kiosk weiterhin den Benutzernamen.`),
      err, h('div', { class: 'actions' }, h('button', { class: 'btn primary', type: 'submit' }, 'Speichern'))));
}
