'use strict';
// Admin-Bereich der Web-App. Nur sichtbar und nutzbar für Konten mit der Rolle „Admin“
// (der Server prüft das bei jedem Aufruf unter /api/admin zusätzlich).
// Nutzt die Hilfsfunktionen aus app.js (h, $, api, toast, report, eur, dt, debounce, STATUS, SILENT).

const ADMIN_VIEWS = [
  ['a-articles', 'Artikel'], ['a-stock', 'Lager'], ['a-customers', 'Kunden'],
  ['a-orders', 'Bestellungen'], ['a-debts', 'Offene Zahlungen'], ['a-cash', 'Kassenbuch'], ['a-audit', 'Protokoll'], ['catalog', 'Shop'], ['settings', 'Einstellungen']
];

// Buchungsarten: [Name im Server, Zahlenwert, Beschriftung]
const MOVE_TYPES = [
  ['Wareneingang', 0, 'Einbuchen: Wareneingang / Nachkauf'],
  ['Schwund', 3, 'Ausbuchen: Schwund / Bruch'],
  ['Eigenverbrauch', 4, 'Ausbuchen: Eigenverbrauch'],
  ['Verkauf', 2, 'Ausbuchen: Verkauf (ohne Bestellung)'],
  ['Inventurkorrektur', 1, 'Inventurkorrektur (+ / −)']
];
const MOVE_LABEL = {
  Wareneingang: 'Wareneingang', Inventurkorrektur: 'Inventurkorrektur', Verkauf: 'Verkauf',
  Schwund: 'Schwund/Bruch', Eigenverbrauch: 'Eigenverbrauch', Stornierung: 'Storno-Rückbuchung'
};
const ORDER_NEXT = {
  Neu: [['InBearbeitung', 'In Bearbeitung'], ['Erledigt', 'Erledigt'], ['Storniert', 'Stornieren']],
  InBearbeitung: [['Erledigt', 'Erledigt'], ['Storniert', 'Stornieren']]
};

const adm = {
  articles: [], categories: [], articleSearch: '',
  stockArticle: '', orders: [], orderFilter: 'offen',
  audit: { search: '', from: '', to: '' }
};

// ---------- kleine Helfer ----------
function parseMoney(v) {
  let s = String(v ?? '').trim().replace(/\s|€/g, '');
  if (s.includes(',')) s = s.replace(/\./g, '').replace(',', '.');
  const n = Number(s);
  return s !== '' && Number.isFinite(n) ? Math.round(n * 100) / 100 : NaN;
}
const parseWhole = (v) => { const s = String(v ?? '').trim(); const n = Number(s); return s !== '' && Number.isInteger(n) ? n : NaN; };
const moneyInput = (n) => (n == null ? '' : Number(n).toFixed(2).replace('.', ','));
const pad2 = (n) => String(n).padStart(2, '0');
const localDate = (iso) => { if (!iso) return ''; const d = new Date(iso); return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())}`; };
const dayStartIso = (v) => (v ? new Date(v + 'T00:00:00').toISOString() : null);
const dayEndIso = (v) => (v ? new Date(v + 'T23:59:59').toISOString() : null);
const fmtDate = (iso) => (iso ? new Date(iso).toLocaleDateString('de-DE') : '');
const errText = (el, ex) => { if (!SILENT.has(ex.message)) el.textContent = ex.message; };

function field(label, input, hint) {
  return h('label', {}, label, input, hint && h('span', { class: 'hint' }, hint));
}
function selectBox(options, value) {
  const s = h('select', {});
  for (const [v, t] of options) {
    const o = h('option', { value: String(v) }, t);
    if (String(v) === String(value)) o.selected = true;
    s.append(o);
  }
  return s;
}
function table(headers, rows) {
  return h('div', { class: 'tablewrap' }, h('table', { class: 'tbl' },
    h('thead', {}, h('tr', {}, headers.map((x) => h('th', {}, x)))),
    h('tbody', {}, rows.length ? rows : h('tr', {}, h('td', { colspan: String(headers.length), class: 'muted' }, 'Keine Einträge.')))));
}
function secretBox(title, username, password) {
  return h('div', { class: 'panel secretpanel', role: 'status' },
    h('h3', {}, title),
    h('p', {}, 'Benutzername: ', h('span', { class: 'secret' }, username)),
    h('p', {}, 'Startpasswort: ', h('span', { class: 'secret' }, password)),
    h('p', { class: 'muted small' }, 'Nur jetzt sichtbar. Bitte notieren und weitergeben. Beim ersten Login muss ein eigenes Passwort gewählt werden.'));
}

async function adminShow(view) {
  if (view === 'a-articles') return aArticles();
  if (view === 'a-stock') return aStock();
  if (view === 'a-customers') return aCustomers();
  if (view === 'a-orders') return aOrders();
  if (view === 'a-audit') return aAudit();
  if (view === 'a-debts') { adm.debt.detail = null; return aDebts(); }
  if (view === 'a-cash') return aCash();
}

// =====================================================================
// Artikel
// =====================================================================
async function aArticles() {
  try {
    [adm.articles, adm.categories] = await Promise.all([api('/admin/articles'), api('/categories')]);
  } catch (e) { return report(e); }
  state.categories = adm.categories;

  const low = adm.articles.filter((a) => a.isActive && a.lowStock);
  const search = h('input', {
    type: 'search', placeholder: 'Artikel oder Kategorie suchen …', 'aria-label': 'Artikel suchen', value: adm.articleSearch,
    oninput: debounce((e) => { adm.articleSearch = e.target.value; renderArticleTable(); }, 200)
  });

  $('main').replaceChildren(
    h('div', { class: 'headrow' },
      h('h2', {}, 'Artikel'),
      h('button', { class: 'btn primary', type: 'button', onclick: () => articleEditor(null) }, '+ Neuer Artikel'),
      h('button', { class: 'btn', type: 'button', onclick: categoryEditor }, '+ Kategorie')),
    low.length > 0 && h('div', { class: 'alert' },
      h('strong', {}, `⚠ Niedriger Bestand (${low.length}): `),
      low.map((a) => `${a.name} (${a.stock} / min ${a.minStock})`).join(', ')),
    h('div', { id: 'aedit' }),
    h('div', { class: 'toolbar' }, search),
    h('div', { id: 'atable' }));
  renderArticleTable();
}

function renderArticleTable() {
  const box = $('atable'); if (!box) return;
  const term = adm.articleSearch.trim().toLocaleLowerCase('de');
  const list = adm.articles.filter((a) => !term ||
    a.name.toLocaleLowerCase('de').includes(term) || a.categoryName.toLocaleLowerCase('de').includes(term));

  box.replaceChildren(table(['Artikel', 'Kategorie', 'Preis', 'Angebot', 'Bestand', 'Status', ''],
    list.map((a) => h('tr', { class: a.isActive ? '' : 'inactive' },
      h('td', {}, h('strong', {}, a.name)),
      h('td', {}, a.categoryName),
      h('td', { class: 'num' }, eur.format(a.price)),
      h('td', {}, a.onSale
        ? h('span', { class: 'tag sale' }, eur.format(a.salePrice) + (a.saleEnd ? ` bis ${fmtDate(a.saleEnd)}` : ''))
        : a.saleActive ? h('span', { class: 'tag' }, 'außerhalb Zeitraum') : h('span', { class: 'muted' }, '—')),
      h('td', { class: 'num' + (a.lowStock ? ' warn' : '') }, `${a.stock}`, h('span', { class: 'muted small' }, ` / min ${a.minStock}`)),
      h('td', {}, a.isActive ? h('span', { class: 'tag ok' }, 'aktiv') : h('span', { class: 'tag' }, 'inaktiv')),
      h('td', {}, h('div', { class: 'acts' },
        h('button', { class: 'btn small', type: 'button', onclick: () => articleEditor(a) }, 'Bearbeiten'),
        h('button', { class: 'btn small', type: 'button', onclick: () => saleEditor(a) }, 'Angebot'),
        h('button', { class: 'btn small', type: 'button', onclick: () => { adm.stockArticle = String(a.id); show('a-stock'); } }, 'Buchen'),
        h('button', { class: 'btn small', type: 'button', onclick: () => toggleActive(a) }, a.isActive ? 'Deaktivieren' : 'Aktivieren')))))));
}

function showEditor(node, focusEl) {
  const c = $('aedit'); if (!c) return;
  c.replaceChildren(node);
  c.scrollIntoView({ behavior: 'smooth', block: 'start' });
  if (focusEl) focusEl.focus();
}
function closeEditor() { const c = $('aedit'); if (c) c.replaceChildren(); }

function articleEditor(a) {
  const isNew = !a;
  if (!adm.categories.length) { toast('Bitte zuerst eine Kategorie anlegen.'); return categoryEditor(); }
  const name = h('input', { type: 'text', value: a ? a.name : '', maxlength: '128', required: true });
  const cat = selectBox(adm.categories.map((c) => [c.id, c.name]), a ? a.categoryId : adm.categories[0].id);
  const price = h('input', { type: 'text', inputmode: 'decimal', value: a ? moneyInput(a.price) : '', placeholder: 'z. B. 1,50', required: true });
  const min = h('input', { type: 'number', min: '0', step: '1', value: String(a ? a.minStock : 0) });
  const init = isNew ? h('input', { type: 'number', min: '0', step: '1', value: '0' }) : null;
  const err = h('p', { class: 'error', role: 'alert' });

  const form = h('form', {
    class: 'panel editor',
    onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      const p = parseMoney(price.value);
      if (!(p > 0)) { err.textContent = 'Bitte einen gültigen Preis eingeben, z. B. 1,50.'; return; }
      const body = {
        name: name.value.trim(), categoryId: Number(cat.value), price: p,
        minStock: parseWhole(min.value), initialStock: isNew ? parseWhole(init.value) : 0
      };
      if (Number.isNaN(body.minStock) || Number.isNaN(body.initialStock)) { err.textContent = 'Bestände bitte als ganze Zahlen eingeben.'; return; }
      try {
        if (isNew) await api('/admin/articles', 'POST', body);
        else await api(`/admin/articles/${a.id}`, 'PUT', body);
        toast(isNew ? 'Artikel angelegt.' : 'Artikel gespeichert.');
        await aArticles();
      } catch (ex) { errText(err, ex); }
    }
  },
    h('h3', {}, isNew ? 'Neuer Artikel' : `Artikel bearbeiten: ${a.name}`),
    h('div', { class: 'formgrid' },
      field('Name', name), field('Kategorie', cat), field('Preis (€)', price),
      field('Mindestbestand', min, 'Ab diesem Bestand erscheint eine Warnung.'),
      isNew && field('Anfangsbestand', init, 'Wird als Wareneingang gebucht.')),
    !isNew && h('p', { class: 'muted small' }, 'Den Bestand änderst du über „Buchen“ (Lager), damit jede Änderung protokolliert ist.'),
    err,
    h('div', { class: 'actions' },
      h('button', { class: 'btn primary', type: 'submit' }, 'Speichern'),
      h('button', { class: 'btn', type: 'button', onclick: closeEditor }, 'Abbrechen')));
  showEditor(form, name);
}

function categoryEditor() {
  const name = h('input', { type: 'text', maxlength: '64', required: true, placeholder: 'z. B. Eis' });
  const err = h('p', { class: 'error', role: 'alert' });
  const form = h('form', {
    class: 'panel editor',
    onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      try {
        await api('/admin/categories', 'POST', { name: name.value.trim() });
        toast('Kategorie angelegt.');
        await aArticles();
      } catch (ex) { errText(err, ex); }
    }
  },
    h('h3', {}, 'Neue Kategorie'),
    h('p', { class: 'muted small' }, 'Vorhanden: ' + (adm.categories.map((c) => c.name).join(', ') || '—')),
    field('Name', name), err,
    h('div', { class: 'actions' },
      h('button', { class: 'btn primary', type: 'submit' }, 'Anlegen'),
      h('button', { class: 'btn', type: 'button', onclick: closeEditor }, 'Abbrechen')));
  showEditor(form, name);
}

function saleEditor(a) {
  const sp = h('input', { type: 'text', inputmode: 'decimal', value: moneyInput(a.salePrice), placeholder: 'z. B. 0,99' });
  const active = h('input', { type: 'checkbox' });
  active.checked = a.saleActive || a.salePrice == null;
  const from = h('input', { type: 'date', value: localDate(a.saleStart) });
  const to = h('input', { type: 'date', value: localDate(a.saleEnd) });
  const preview = h('span', { class: 'hint' });
  const err = h('p', { class: 'error', role: 'alert' });

  const updatePreview = () => {
    const p = parseMoney(sp.value);
    preview.textContent = p > 0 && p < a.price
      ? `Rabatt: −${Math.round((1 - p / a.price) * 100)} % (statt ${eur.format(a.price)})`
      : `Normalpreis: ${eur.format(a.price)}. Der Angebotspreis muss darunter liegen.`;
  };
  sp.addEventListener('input', updatePreview);
  updatePreview();

  const send = async (body, msg) => {
    err.textContent = '';
    try { await api(`/admin/articles/${a.id}/sale`, 'POST', body); toast(msg); await aArticles(); }
    catch (ex) { errText(err, ex); }
  };

  const form = h('form', {
    class: 'panel editor',
    onsubmit: (e) => {
      e.preventDefault();
      const p = parseMoney(sp.value);
      if (active.checked && !(p > 0 && p < a.price)) {
        err.textContent = `Bitte einen Angebotspreis unter ${eur.format(a.price)} eingeben.`; return;
      }
      if (from.value && to.value && to.value < from.value) { err.textContent = 'Das Ende liegt vor dem Beginn.'; return; }
      send({
        salePrice: Number.isNaN(p) ? null : p, active: active.checked,
        start: dayStartIso(from.value), end: dayEndIso(to.value)
      }, active.checked ? 'Angebot gespeichert.' : 'Angebot gespeichert (inaktiv).');
    }
  },
    h('h3', {}, `Angebot: ${a.name}`),
    h('div', { class: 'formgrid' },
      h('label', {}, 'Angebotspreis (€)', sp, preview),
      field('Gültig ab (optional)', from),
      field('Gültig bis (optional)', to, 'Leer lassen = unbegrenzt.')),
    h('label', { class: 'check' }, active, 'Angebot aktiv'),
    err,
    h('div', { class: 'actions' },
      h('button', { class: 'btn primary', type: 'submit' }, 'Speichern'),
      (a.saleActive || a.onSale) && h('button', {
        class: 'btn', type: 'button',
        onclick: () => send({ salePrice: a.salePrice, active: false, start: null, end: null }, 'Angebot beendet.')
      }, 'Angebot beenden'),
      h('button', { class: 'btn', type: 'button', onclick: closeEditor }, 'Abbrechen')));
  showEditor(form, sp);
}

async function toggleActive(a) {
  try {
    await api(`/admin/articles/${a.id}/active`, 'POST', { active: !a.isActive });
    toast(a.isActive ? `${a.name} deaktiviert (nicht mehr im Shop).` : `${a.name} aktiviert.`);
    await aArticles();
  } catch (e) { report(e); }
}

// =====================================================================
// Lager
// =====================================================================
async function aStock() {
  let moves;
  try {
    adm.articles = await api('/admin/articles');
    moves = await api('/admin/movements' + (adm.stockArticle ? `?articleId=${encodeURIComponent(adm.stockArticle)}` : ''));
  } catch (e) { return report(e); }

  if (!adm.articles.length) {
    $('main').replaceChildren(h('section', { class: 'panel' }, h('h2', {}, 'Lager'),
      h('p', { class: 'muted' }, 'Es gibt noch keine Artikel. Lege zuerst unter „Artikel“ einen an.')));
    return;
  }

  const sorted = [...adm.articles].sort((x, y) => x.name.localeCompare(y.name, 'de'));
  const art = selectBox(sorted.map((a) => [a.id, `${a.name} (Bestand ${a.stock})${a.isActive ? '' : ' – inaktiv'}`]),
    adm.stockArticle || sorted[0].id);
  const type = selectBox(MOVE_TYPES.map(([, v, t]) => [v, t]), 0);
  const qty = h('input', { type: 'number', step: '1', min: '1', value: '1', required: true });
  const note = h('input', { type: 'text', maxlength: '200', placeholder: 'optional, z. B. Lieferschein 4711' });
  const hint = h('span', { class: 'hint' });
  const err = h('p', { class: 'error', role: 'alert' });

  const updateHint = () => {
    const correction = type.value === '1';
    qty.min = correction ? '' : '1';
    hint.textContent = correction
      ? 'Positive Zahl erhöht, negative verringert den Bestand (z. B. -2).'
      : type.value === '0' ? 'Menge wird zum Bestand addiert.' : 'Menge wird vom Bestand abgezogen.';
  };
  type.addEventListener('change', updateHint);
  updateHint();

  const form = h('form', {
    class: 'panel editor',
    onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      const q = parseWhole(qty.value);
      if (Number.isNaN(q) || q === 0) { err.textContent = 'Bitte eine ganze Zahl ungleich 0 eingeben.'; return; }
      try {
        const r = await api('/admin/stock', 'POST', { articleId: Number(art.value), type: Number(type.value), quantity: q, note: note.value });
        adm.stockArticle = art.value;
        toast(`Gebucht. Neuer Bestand: ${r.stock}`);
        await aStock();
      } catch (ex) { errText(err, ex); }
    }
  },
    h('h3', {}, 'Buchung'),
    h('div', { class: 'formgrid' },
      field('Artikel', art), field('Buchungsart', type),
      h('label', {}, 'Menge', qty, hint), field('Notiz', note)),
    err,
    h('div', { class: 'actions' }, h('button', { class: 'btn primary', type: 'submit' }, 'Buchen')));

  const filter = selectBox([['', 'Alle Artikel'], ...sorted.map((a) => [a.id, a.name])], adm.stockArticle);
  filter.addEventListener('change', () => { adm.stockArticle = filter.value; aStock(); });

  $('main').replaceChildren(
    h('div', { class: 'headrow' }, h('h2', {}, 'Lager')),
    form,
    h('div', { class: 'headrow section' }, h('h3', {}, 'Lagerbewegungen'), h('div', { class: 'inline' }, filter)),
    table(['Zeit', 'Artikel', 'Art', 'Menge', 'Bestand danach', 'Notiz', 'Von'],
      moves.map((m) => h('tr', {},
        h('td', { class: 'nowrap' }, dt.format(new Date(m.createdAt))),
        h('td', {}, m.articleName),
        h('td', {}, MOVE_LABEL[m.type] || m.type),
        h('td', { class: 'num ' + (m.quantity > 0 ? 'plus' : 'minus') }, (m.quantity > 0 ? '+' : '') + m.quantity),
        h('td', { class: 'num' }, m.stockAfter),
        h('td', {}, m.note || ''),
        h('td', {}, m.actor)))));
}

// =====================================================================
// Kunden
// =====================================================================
async function aCustomers() {
  let list;
  try { list = await api('/admin/customers'); } catch (e) { return report(e); }

  const user = h('input', { type: 'text', required: true, maxlength: '32', autocomplete: 'off', placeholder: 'z. B. anna.m' });
  const display = h('input', { type: 'text', maxlength: '128', placeholder: 'z. B. Anna Muster' });
  const err = h('p', { class: 'error', role: 'alert' });
  const form = h('form', {
    class: 'panel editor',
    onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      try {
        const r = await api('/admin/customers', 'POST', { username: user.value, displayName: display.value });
        await aCustomers();
        $('cresult').replaceChildren(secretBox('✅ Kunde angelegt', r.username, r.password));
      } catch (ex) { errText(err, ex); }
    }
  },
    h('h3', {}, 'Neuer Kunde'),
    h('div', { class: 'formgrid' },
      field('Benutzername', user, '3–32 Zeichen: Kleinbuchstaben, Ziffern, . _ -'),
      field('Anzeigename', display)),
    err,
    h('div', { class: 'actions' }, h('button', { class: 'btn primary', type: 'submit' }, 'Kunde anlegen')));

  $('main').replaceChildren(
    h('div', { class: 'headrow' }, h('h2', {}, 'Kunden')),
    h('div', { id: 'cresult' }),
    form,
    table(['Benutzer', 'Name', 'Status', 'Angelegt', ''],
      list.map((u) => h('tr', { class: u.isLocked ? 'inactive' : '' },
        h('td', {}, h('strong', {}, u.username)),
        h('td', {}, u.displayName),
        h('td', {}, u.isLocked ? h('span', { class: 'tag sale' }, 'gesperrt') : h('span', { class: 'tag ok' }, 'aktiv'),
          u.mustChangePassword && h('span', { class: 'tag' }, 'Startpasswort')),
        h('td', { class: 'nowrap' }, fmtDate(u.createdAt)),
        h('td', {}, h('div', { class: 'acts' },
          h('button', { class: 'btn small', type: 'button', onclick: () => toggleLock(u) }, u.isLocked ? 'Freigeben' : 'Sperren'),
          h('button', { class: 'btn small', type: 'button', onclick: () => resetPassword(u) }, 'Passwort zurücksetzen'),
          h('button', { class: 'btn small', type: 'button', onclick: () => openDebtsFor(u.id) }, 'Offene Zahlungen')))))));
  user.focus();
}

async function openDebtsFor(userId) {
  await show('a-debts');
  await aDebtDetail(userId);
}

async function toggleLock(u) {
  try {
    await api(`/admin/customers/${u.id}/lock`, 'POST', { locked: !u.isLocked });
    toast(u.isLocked ? `${u.username} freigegeben.` : `${u.username} gesperrt.`);
    await aCustomers();
  } catch (e) { report(e); }
}

async function resetPassword(u) {
  if (!window.confirm(`Neues Startpasswort für „${u.username}“ erzeugen? Das bisherige Passwort gilt dann nicht mehr.`)) return;
  try {
    const r = await api(`/admin/customers/${u.id}/reset-password`, 'POST');
    await aCustomers();
    $('cresult').replaceChildren(secretBox('🔑 Passwort zurückgesetzt', u.username, r.password));
    window.scrollTo(0, 0);
  } catch (e) { report(e); }
}

// =====================================================================
// Bestellungen
// =====================================================================
async function aOrders() {
  try { adm.orders = await api('/admin/orders'); } catch (e) { return report(e); }
  $('main').replaceChildren(
    h('div', { class: 'headrow' }, h('h2', {}, 'Bestellungen'),
      h('button', { class: 'btn', type: 'button', onclick: aOrders }, '↻ Aktualisieren')),
    h('div', { class: 'chips', id: 'ochips' }),
    h('div', { class: 'stack', id: 'olist' }));
  renderOrders();
}

function renderOrders() {
  const open = (o) => o.status === 'Neu' || o.status === 'InBearbeitung';
  const filters = [
    ['offen', `Offen (${adm.orders.filter(open).length})`], ['Neu', 'Neu'], ['InBearbeitung', 'In Bearbeitung'],
    ['Erledigt', 'Erledigt'], ['Storniert', 'Storniert'], ['alle', 'Alle']
  ];
  $('ochips').replaceChildren(...filters.map(([k, label]) =>
    h('button', {
      class: 'chip' + (adm.orderFilter === k ? ' active' : ''), type: 'button',
      onclick: () => { adm.orderFilter = k; renderOrders(); }
    }, label)));

  const f = adm.orderFilter;
  const list = adm.orders.filter((o) => f === 'alle' || (f === 'offen' ? open(o) : o.status === f));
  const box = $('olist');
  if (!list.length) { box.replaceChildren(h('p', { class: 'muted' }, 'Keine Bestellungen in dieser Ansicht.')); return; }

  box.replaceChildren(...list.map((o) => {
    const st = STATUS[o.status] || [o.status, 0];
    return h('article', { class: 'panel' },
      h('div', { class: 'ohead' },
        h('strong', {}, `#${o.id} · ${o.customer || o.username}`),
        h('span', { class: 'ohtags' }, payTag(o), h('span', { class: 'status st' + st[1] }, st[0]))),
      h('div', { class: 'muted small' }, `${dt.format(new Date(o.createdAt))} · ${o.username}`),
      h('ul', { class: 'items' }, o.items.map((i) =>
        h('li', {}, h('span', {}, `${i.quantity} × ${i.name}`), h('span', {}, eur.format(i.lineTotal))))),
      h('div', { class: 'sum' }, h('span', {}, 'Gesamt'), h('span', {}, eur.format(o.total))),
      o.discountTotal > 0 && h('div', { class: 'saved' }, `Rabatt: ${eur.format(o.discountTotal)}`),
      o.status !== 'Storniert' && o.paid < o.total && h('div', { class: 'actions' },
        h('button', { class: 'btn small', type: 'button', onclick: () => markOrderPaid(o) },
          `✓ Als bezahlt markieren (${eur.format(o.total - o.paid)} bar)`)),
      ORDER_NEXT[o.status] && h('div', { class: 'actions' }, ORDER_NEXT[o.status].map(([next, label]) =>
        h('button', {
          class: 'btn' + (next === 'Storniert' ? '' : ' primary'), type: 'button',
          onclick: () => setOrderStatus(o, next)
        }, label))));
  }));
}

async function markOrderPaid(o) {
  if (!window.confirm(`Bestellung #${o.id}: ${eur.format(o.total - o.paid)} als bar bezahlt verbuchen?`)) return;
  try {
    await api(`/admin/debts/${o.userId}/items/order/${o.id}/paid`, 'POST', { method: 0 });
    toast(`Bestellung #${o.id} ist bezahlt.`);
    await aOrders();
  } catch (e) { report(e); }
}

async function setOrderStatus(o, next) {
  if (next === 'Storniert' &&
      !window.confirm(`Bestellung #${o.id} stornieren? Die Artikel werden wieder in den Bestand gebucht.`)) return;
  try {
    await api(`/admin/orders/${o.id}/status`, 'POST', { status: STATUS[next][1] });
    toast(`Bestellung #${o.id}: ${STATUS[next][0]}`);
    await aOrders();
  } catch (e) { report(e); }
}

// =====================================================================
// Vorgangsprotokoll
// =====================================================================
async function aAudit() {
  const f = adm.audit;
  const q = new URLSearchParams();
  if (f.search.trim()) q.set('search', f.search.trim());
  if (f.from) q.set('from', dayStartIso(f.from));
  if (f.to) q.set('to', dayEndIso(f.to));
  let list;
  try { list = await api('/admin/audit' + (q.toString() ? '?' + q : '')); } catch (e) { return report(e); }

  const search = h('input', { type: 'search', value: f.search, placeholder: 'Nutzer, Aktion, Artikel …' });
  const from = h('input', { type: 'date', value: f.from });
  const to = h('input', { type: 'date', value: f.to });
  const form = h('form', {
    class: 'panel editor',
    onsubmit: (e) => {
      e.preventDefault();
      Object.assign(adm.audit, { search: search.value, from: from.value, to: to.value });
      aAudit();
    }
  },
    h('div', { class: 'formgrid' }, field('Suche', search), field('Von', from), field('Bis', to)),
    h('div', { class: 'actions' },
      h('button', { class: 'btn primary', type: 'submit' }, 'Anzeigen'),
      h('button', {
        class: 'btn', type: 'button',
        onclick: () => { adm.audit = { search: '', from: '', to: '' }; aAudit(); }
      }, 'Zurücksetzen')));

  $('main').replaceChildren(
    h('div', { class: 'headrow' }, h('h2', {}, 'Vorgangsprotokoll'),
      h('span', { class: 'muted small' }, list.length >= 500 ? 'die neuesten 500 Einträge' : `${list.length} Einträge`)),
    form,
    table(['Zeit', 'Nutzer', 'Aktion', 'Artikel', 'Menge', 'Betrag', 'Details'],
      list.map((a) => h('tr', {},
        h('td', { class: 'nowrap' }, dt.format(new Date(a.timestamp))),
        h('td', {}, a.actor),
        h('td', {}, a.action),
        h('td', {}, a.articleName || ''),
        h('td', { class: 'num' }, a.quantity ?? ''),
        h('td', { class: 'num' }, a.amount != null ? eur.format(a.amount) : ''),
        h('td', {}, a.details || '')))));
}

// =====================================================================
// Offene Zahlungen aller Nutzer
// =====================================================================
const PAY_METHODS = [[0, 'Bar'], [1, 'Überweisung'], [2, 'PayPal'], [3, 'Karte'], [4, 'Sonstiges']];
adm.debt = { onlyOpen: true, min: '', search: '', sort: 'balance', dir: -1, detail: null };
adm.cash = null;

const daysAgo = (iso) => Math.floor((Date.now() - new Date(iso).getTime()) / 86400000);

async function aDebts() {
  if (adm.debt.detail) return aDebtDetail(adm.debt.detail);
  let list;
  try { list = await api('/admin/debts'); } catch (e) { return report(e); }
  adm.debtList = list;

  const withDebt = list.filter((x) => x.balance > 0);
  const f = adm.debt;
  const search = h('input', { type: 'search', placeholder: 'Name oder Benutzer …', value: f.search,
    oninput: debounce((e) => { f.search = e.target.value; renderDebtTable(); }, 200) });
  const min = h('input', { type: 'text', inputmode: 'decimal', placeholder: 'z. B. 10', value: f.min,
    oninput: debounce((e) => { f.min = e.target.value; renderDebtTable(); }, 300) });
  const only = h('input', { type: 'checkbox', onchange: (e) => { f.onlyOpen = e.target.checked; renderDebtTable(); } });
  only.checked = f.onlyOpen;

  $('main').replaceChildren(
    h('div', { class: 'headrow' }, h('h2', {}, 'Offene Zahlungen'),
      h('button', { class: 'btn primary', type: 'button', onclick: () => pickUserForEntry(list) }, '+ Offenen Betrag eintragen'),
      h('a', { class: 'btn', href: '/api/admin/export/debts.csv', download: '' }, '⬇ CSV (Excel)')),
    h('div', { id: 'pickuser' }),
    h('div', { class: 'kpis' },
      h('div', { class: 'panel kpi' }, h('span', { class: 'muted small' }, 'Offen gesamt'),
        h('strong', {}, eur.format(withDebt.reduce((s, x) => s + x.balance, 0)))),
      h('div', { class: 'panel kpi' }, h('span', { class: 'muted small' }, 'Nutzer mit offenen Zahlungen'), h('strong', {}, String(withDebt.length))),
      h('div', { class: 'panel kpi' }, h('span', { class: 'muted small' }, `Älter als 30 Tage`),
        h('strong', { class: list.some((x) => x.overdue) ? 'warn' : '' }, String(list.filter((x) => x.overdue).length)))),
    h('div', { class: 'panel editor' }, h('div', { class: 'formgrid' },
      field('Suche', search), field('Mindestbetrag (€)', min),
      h('label', { class: 'check filtercheck' }, only, 'Nur Nutzer mit offenen Zahlungen'))),
    h('div', { id: 'dtable' }));
  renderDebtTable();
}

function pickUserForEntry(list) {
  const users = [...list].sort((x, y) => x.displayName.localeCompare(y.displayName, 'de'));
  const sel = selectBox(users.map((u) => [u.userId, `${u.displayName} (${u.username})`]), users[0] && users[0].userId);
  $('pickuser').replaceChildren(h('form', {
    class: 'panel editor inlineform',
    onsubmit: (e) => { e.preventDefault(); aDebtDetail(Number(sel.value), true); }
  }, h('label', {}, 'Für welchen Nutzer?', sel),
    h('button', { class: 'btn primary', type: 'submit' }, 'Weiter'),
    h('button', { class: 'btn', type: 'button', onclick: () => $('pickuser').replaceChildren() }, 'Abbrechen')));
  sel.focus();
}

function renderDebtTable() {
  const f = adm.debt;
  const minVal = parseMoney(f.min);
  const term = f.search.trim().toLocaleLowerCase('de');
  let list = adm.debtList.filter((x) =>
    (!f.onlyOpen || x.balance > 0) &&
    (Number.isNaN(minVal) || x.balance >= minVal) &&
    (!term || x.username.toLocaleLowerCase('de').includes(term) || x.displayName.toLocaleLowerCase('de').includes(term)));
  const key = {
    name: (x) => x.displayName.toLocaleLowerCase('de'), balance: (x) => x.balance,
    oldest: (x) => (x.oldestOpen ? new Date(x.oldestOpen).getTime() : Infinity),
    last: (x) => (x.lastPayment ? new Date(x.lastPayment).getTime() : -Infinity)
  }[f.sort];
  list = [...list].sort((a, b) => { const x = key(a), y = key(b); return (x < y ? -1 : x > y ? 1 : 0) * f.dir; });

  const head = (label, k) => h('button', {
    class: 'sorthead' + (f.sort === k ? ' active' : ''), type: 'button',
    onclick: () => { if (f.sort === k) f.dir = -f.dir; else { f.sort = k; f.dir = k === 'name' ? 1 : -1; } renderDebtTable(); }
  }, label, f.sort === k ? (f.dir > 0 ? ' ▲' : ' ▼') : '');

  $('dtable').replaceChildren(table(
    [head('Nutzer', 'name'), head('Offen', 'balance'), head('Ältester offener Posten', 'oldest'), head('Letzte Zahlung', 'last'), 'Limit', ''],
    list.map((x) => h('tr', { class: 'clickrow' + (x.isLocked ? ' inactive' : ''), onclick: () => aDebtDetail(x.userId) },
      h('td', {}, h('strong', {}, x.displayName), h('div', { class: 'muted small' }, x.username),
        x.isLocked && h('span', { class: 'tag' }, 'gesperrt')),
      h('td', { class: 'num' + (x.balance > 0 ? ' warn' : '') },
        x.balance > 0 ? eur.format(x.balance) : x.balance < 0 ? h('span', { class: 'ok' }, `Guthaben ${eur.format(-x.balance)}`) : '—'),
      h('td', { class: 'nowrap' }, x.oldestOpen ? `${fmtDate(x.oldestOpen)} (${daysAgo(x.oldestOpen)} T.)` : '—',
        x.overdue && h('span', { class: 'tag sale' }, 'überfällig')),
      h('td', { class: 'nowrap' }, x.lastPayment ? fmtDate(x.lastPayment) : '—'),
      h('td', { class: 'num' }, x.creditLimit != null ? eur.format(x.creditLimit) : '—',
        x.creditLimit != null && x.balance >= x.creditLimit && h('span', { class: 'tag sale' }, 'gesperrt')),
      h('td', {}, h('button', { class: 'btn small', type: 'button' }, 'Details'))))));
}

async function aDebtDetail(userId, focusEntry) {
  adm.debt.detail = userId;
  let a, articles;
  try {
    [a, articles] = await Promise.all([api(`/admin/debts/${userId}`), api('/admin/articles')]);
  } catch (e) { adm.debt.detail = null; return report(e); }
  const back = () => { adm.debt.detail = null; aDebts(); };
  const reload = () => aDebtDetail(userId);

  // Zahlung erfassen
  const payAmount = h('input', { type: 'text', inputmode: 'decimal', value: a.balance > 0 ? moneyInput(a.balance) : '', required: true });
  const payMethod = selectBox(PAY_METHODS, 0);
  const payNote = h('input', { type: 'text', maxlength: '500', placeholder: 'optional' });
  const payErr = h('p', { class: 'error', role: 'alert' });
  const payForm = h('form', {
    class: 'panel',
    onsubmit: async (e) => {
      e.preventDefault(); payErr.textContent = '';
      const amt = parseMoney(payAmount.value);
      if (!(amt > 0)) { payErr.textContent = 'Bitte einen Betrag größer als 0 eingeben.'; return; }
      try {
        await api(`/admin/debts/${userId}/payments`, 'POST', { amount: amt, method: Number(payMethod.value), note: payNote.value });
        toast(`Zahlung ${eur.format(amt)} verbucht.`); reload();
      } catch (ex) { errText(payErr, ex); }
    }
  },
    h('h3', {}, 'Zahlung erfassen'),
    field('Betrag (€)', payAmount, 'Voll oder teilweise. Wird auf die ältesten offenen Posten verrechnet.'),
    field('Zahlungsart', payMethod), field('Notiz', payNote), payErr,
    h('button', { class: 'btn primary', type: 'submit' }, 'Zahlung verbuchen'));

  // Gutschrift / Erlass
  const corrAmount = h('input', { type: 'text', inputmode: 'decimal', required: true });
  const corrReason = h('input', { type: 'text', maxlength: '500', required: true, placeholder: 'Pflicht, z. B. Pfand, Fehlbuchung …' });
  const corrErr = h('p', { class: 'error', role: 'alert' });
  const corrForm = h('form', {
    class: 'panel',
    onsubmit: async (e) => {
      e.preventDefault(); corrErr.textContent = '';
      const amt = parseMoney(corrAmount.value);
      if (!(amt > 0)) { corrErr.textContent = 'Bitte einen Betrag größer als 0 eingeben.'; return; }
      if (corrReason.value.trim().length < 3) { corrErr.textContent = 'Bitte eine Begründung angeben.'; return; }
      try {
        await api(`/admin/debts/${userId}/payments`, 'POST', { amount: amt, method: 5, note: corrReason.value });
        toast('Gutschrift gespeichert.'); reload();
      } catch (ex) { errText(corrErr, ex); }
    }
  },
    h('h3', {}, 'Gutschrift / Erlass'),
    h('p', { class: 'hint' }, 'Senkt den offenen Betrag ohne Geldeingang, z. B. bei Fehlbuchung oder Kulanz.'),
    field('Betrag (€)', corrAmount), field('Begründung', corrReason), corrErr,
    h('button', { class: 'btn', type: 'submit' }, 'Gutschrift speichern'));

  const entry = debtEntryPanel(a, articles, reload);

  // Limit für offene Zahlungen
  const limit = h('input', { type: 'text', inputmode: 'decimal', value: moneyInput(a.creditLimit), placeholder: 'leer = kein Limit' });
  const limitErr = h('p', { class: 'error', role: 'alert' });
  const limitForm = h('form', {
    class: 'inlineform',
    onsubmit: async (e) => {
      e.preventDefault(); limitErr.textContent = '';
      const v = limit.value.trim() === '' ? null : parseMoney(limit.value);
      if (v !== null && !(v >= 0)) { limitErr.textContent = 'Bitte einen Betrag eingeben oder leer lassen.'; return; }
      try { await api(`/admin/debts/${userId}/limit`, 'POST', { limit: v }); toast('Limit gespeichert.'); reload(); }
      catch (ex) { errText(limitErr, ex); }
    }
  }, h('label', {}, 'Limit für offene Zahlungen (€)', limit), h('button', { class: 'btn', type: 'submit' }, 'Speichern'));

  const markPaid = (i) => h('button', {
    class: 'btn small', type: 'button',
    onclick: async () => {
      const m = PAY_METHODS.find(([v]) => String(v) === payMethod.value);
      if (!window.confirm(`${eur.format(i.rest)} als „${m[1]}“ verbuchen und den Posten als bezahlt markieren?`)) return;
      try { await api(`/admin/debts/${userId}/items/${i.kind}/${i.id}/paid`, 'POST', { method: m[0] }); toast('Posten bezahlt.'); reload(); }
      catch (ex) { report(ex); }
    }
  }, 'Als bezahlt markieren');

  const payAll = a.balance > 0 && h('button', {
    class: 'btn primary', type: 'button',
    onclick: async () => {
      const m = PAY_METHODS.find(([v]) => String(v) === payMethod.value);
      if (!window.confirm(`Den gesamten offenen Betrag von ${eur.format(a.balance)} als „${m[1]}“ verbuchen? Danach ist alles bezahlt.`)) return;
      try { await api(`/admin/debts/${userId}/pay-all`, 'POST', { amount: 0, method: m[0], note: '' }); toast('Alles als bezahlt markiert.'); reload(); }
      catch (ex) { report(ex); }
    }
  }, '✓ Alles als bezahlt markieren');

  const reverse = (p) => h('button', {
    class: 'btn small', type: 'button',
    onclick: async () => {
      const reason = window.prompt(`Zahlung über ${eur.format(p.amount)} stornieren. Begründung (Pflicht):`);
      if (reason === null) return;
      try { await api(`/admin/payments/${p.id}/reverse`, 'POST', { reason }); toast('Zahlung storniert.'); reload(); }
      catch (ex) { report(ex); }
    }
  }, 'Stornieren');

  const open = a.items.filter((i) => i.rest > 0);
  $('main').replaceChildren(h('div', { class: 'stack' },
    h('div', { class: 'headrow' },
      h('button', { class: 'btn', type: 'button', onclick: back }, '← Übersicht'),
      h('h2', {}, `${a.displayName} `, h('span', { class: 'muted small' }, a.username)),
      h('a', { class: 'btn', href: `/api/admin/export/debts/${userId}`, download: '' }, '⬇ CSV (Excel)')),
    debtHints(a, true),
    h('div', { class: 'cols2' },
      h('div', {}, debtSummary(a), payAll && h('div', { class: 'actions' }, payAll)),
      h('section', { class: 'panel' }, limitForm, limitErr)),
    entry,
    h('div', { class: 'cols2' }, payForm, corrForm),
    h('section', {}, h('h3', {}, `Offene Posten (${open.length})`),
      open.length ? itemsTable(open, markPaid) : h('p', { class: 'muted' }, 'Keine offenen Posten.')),
    h('section', {}, h('h3', {}, 'Zahlungen und Gutschriften'),
      a.payments.length ? paymentsTable(a.payments, reverse) : h('p', { class: 'muted' }, 'Noch keine Zahlungen.')),
    a.items.length > open.length && h('details', { class: 'panel' },
      h('summary', {}, `Alle Posten anzeigen (${a.items.length})`), itemsTable(a.items))));
  if (focusEntry) entry.scrollIntoView({ block: 'start' }); else window.scrollTo(0, 0);
}

// Offenen Betrag eintragen: Artikel auf den Nutzer buchen oder freier Betrag
function debtEntryPanel(a, articles, reload) {
  const userId = a.userId;
  const sellable = articles.filter((x) => x.isActive).sort((x, y) => x.name.localeCompare(y.name, 'de'));
  const unitPrice = (x) => (x.onSale ? x.salePrice : x.price);
  const lines = new Map();   // articleId -> Menge
  let mode = sellable.length ? 'articles' : 'amount';
  const body = h('div', {});
  const err = h('p', { class: 'error', role: 'alert' });

  const modeChip = (k, label) => h('button', {
    class: 'chip' + (mode === k ? ' active' : ''), type: 'button', 'data-mode': k,
    onclick: () => { mode = k; err.textContent = ''; render(); }
  }, label);
  const chips = h('div', { class: 'chips' });

  function render() {
    chips.replaceChildren(modeChip('articles', '🛒 Artikel'), modeChip('amount', '✏️ Freier Betrag'));
    body.replaceChildren(mode === 'articles' ? articleForm() : amountForm());
  }

  function articleForm() {
    if (!sellable.length) return h('p', { class: 'muted' }, 'Es gibt keine aktiven Artikel.');
    const art = selectBox(sellable.map((x) => [x.id, `${x.name} – ${eur.format(unitPrice(x))} (Bestand ${x.stock})`]), sellable[0].id);
    const qty = h('input', { type: 'number', min: '1', step: '1', value: '1' });
    const add = () => {
      const q = parseWhole(qty.value);
      if (!(q > 0)) { err.textContent = 'Bitte eine Menge ab 1 eingeben.'; return; }
      err.textContent = '';
      const id = Number(art.value);
      lines.set(id, (lines.get(id) || 0) + q);
      render();
    };
    const rows = [...lines].map(([id, q]) => ({ x: sellable.find((s) => s.id === id), q })).filter((r) => r.x);
    const sum = rows.reduce((t, r) => t + Math.round(unitPrice(r.x) * 100) * r.q, 0) / 100;
    const book = h('button', {
      class: 'btn primary', type: 'button', disabled: !rows.length,
      onclick: async () => {
        book.disabled = true; err.textContent = '';
        try {
          await api(`/admin/debts/${userId}/orders`, 'POST', { lines: rows.map((r) => ({ articleId: r.x.id, quantity: r.q })) });
          toast(`${eur.format(sum)} bei ${a.displayName} eingetragen.`); reload();
        } catch (ex) { errText(err, ex); book.disabled = false; }
      }
    }, rows.length ? `${eur.format(sum)} bei ${a.displayName} eintragen` : 'Artikel hinzufügen');
    return h('div', {},
      h('div', { class: 'entryrow' },
        h('label', { class: 'grow' }, 'Artikel', art),
        h('label', { class: 'qtyfield' }, 'Menge', qty),
        h('button', { class: 'btn', type: 'button', onclick: add }, '+ Hinzufügen')),
      rows.length > 0 && h('ul', { class: 'items entrylist' }, rows.map((r) =>
        h('li', {}, h('span', {}, `${r.q} × ${r.x.name}`),
          h('span', {}, eur.format(unitPrice(r.x) * r.q), ' ',
            h('button', { class: 'btn small ghost', type: 'button', 'aria-label': 'Entfernen',
              onclick: () => { lines.delete(r.x.id); render(); } }, '✕'))))),
      h('p', { class: 'hint' }, 'Bestand wird abgebucht, der Betrag steht offen beim Nutzer. Das Limit gilt hier nicht.'),
      err, h('div', { class: 'actions' }, book));
  }

  function amountForm() {
    const amount = h('input', { type: 'text', inputmode: 'decimal', placeholder: 'z. B. 12,50' });
    const reason = h('input', { type: 'text', maxlength: '500', placeholder: 'Pflicht, z. B. Übertrag alte Strichliste' });
    return h('form', {
      onsubmit: async (e) => {
        e.preventDefault(); err.textContent = '';
        const amt = parseMoney(amount.value);
        if (!(amt > 0)) { err.textContent = 'Bitte einen Betrag größer als 0 eingeben.'; return; }
        if (reason.value.trim().length < 3) { err.textContent = 'Bitte eine Begründung angeben.'; return; }
        try {
          await api(`/admin/debts/${userId}/charges`, 'POST', { amount: amt, reason: reason.value });
          toast(`${eur.format(amt)} bei ${a.displayName} eingetragen.`); reload();
        } catch (ex) { errText(err, ex); }
      }
    },
      h('div', { class: 'formgrid' }, field('Betrag (€)', amount), field('Begründung', reason)),
      h('p', { class: 'hint' }, 'Für offene Beträge ohne Artikelbezug, z. B. beim einmaligen Übertragen alter Strichlisten.'),
      err, h('button', { class: 'btn primary', type: 'submit' }, 'Offenen Betrag eintragen'));
  }

  render();
  return h('section', { class: 'panel entrypanel', id: 'entry' }, h('h3', {}, '➕ Offenen Betrag eintragen'), chips, body);
}

// =====================================================================
// Kassenbuch / Tagesabschluss
// =====================================================================
function cashRange(kind) {
  const d = new Date(), today = localDate(d.toISOString());
  if (kind === 'week') { const m = new Date(d); m.setDate(d.getDate() - ((d.getDay() + 6) % 7)); return { from: localDate(m.toISOString()), to: today }; }
  if (kind === 'month') return { from: `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-01`, to: today };
  return { from: today, to: today };
}

async function aCash() {
  adm.cash = adm.cash || { ...cashRange('day'), preset: 'day' };
  const f = adm.cash;
  const q = new URLSearchParams();
  if (f.from) q.set('from', dayStartIso(f.from));
  if (f.to) q.set('to', dayEndIso(f.to));
  let book;
  try { book = await api('/admin/cashbook?' + q); } catch (e) { return report(e); }

  const from = h('input', { type: 'date', value: f.from });
  const to = h('input', { type: 'date', value: f.to });
  const preset = (k, label) => h('button', {
    class: 'chip' + (f.preset === k ? ' active' : ''), type: 'button',
    onclick: () => { adm.cash = { ...cashRange(k), preset: k }; aCash(); }
  }, label);
  const title = f.from === f.to ? `Tagesabschluss ${fmtDate(f.from + 'T12:00:00')}` : `Kassenbuch ${fmtDate(f.from + 'T12:00:00')} – ${fmtDate(f.to + 'T12:00:00')}`;

  $('main').replaceChildren(h('div', { class: 'stack' },
    h('div', { class: 'headrow' }, h('h2', {}, title),
      h('a', { class: 'btn noprint', href: '/api/admin/export/payments.csv?' + q, download: '' }, '⬇ CSV (Excel)'),
      h('button', { class: 'btn noprint', type: 'button', onclick: () => window.print() }, '🖨 Drucken')),
    h('div', { class: 'chips noprint' }, preset('day', 'Heute'), preset('week', 'Diese Woche'), preset('month', 'Dieser Monat')),
    h('form', {
      class: 'panel noprint',
      onsubmit: (e) => { e.preventDefault(); adm.cash = { from: from.value, to: to.value, preset: '' }; aCash(); }
    }, h('div', { class: 'formgrid' }, field('Von', from), field('Bis', to)),
      h('button', { class: 'btn primary', type: 'submit' }, 'Anzeigen')),
    h('div', { class: 'kpis' },
      h('div', { class: 'panel kpi' }, h('span', { class: 'muted small' }, 'Einnahmen'), h('strong', {}, eur.format(book.income))),
      ...Object.entries(book.byMethod).map(([m, sum]) =>
        h('div', { class: 'panel kpi' }, h('span', { class: 'muted small' }, m), h('strong', {}, eur.format(sum))))),
    book.credits > 0 && h('p', { class: 'muted small' }, `Gutschriften (keine Einnahme): ${eur.format(book.credits)}`),
    table(['Zeit', 'Nutzer', 'Art', 'Betrag', 'Notiz', 'Erfasst von'],
      book.entries.map((e) => h('tr', { class: e.isReversed ? 'reversed' : '' },
        h('td', { class: 'nowrap' }, dt.format(new Date(e.date))),
        h('td', {}, e.displayName, h('div', { class: 'muted small' }, e.username)),
        h('td', {}, e.methodText, e.isReversed && h('span', { class: 'tag sale' }, 'storniert')),
        h('td', { class: 'num' }, eur.format(e.amount)),
        h('td', {}, e.note || '', e.isReversed && e.reversalReason ? h('div', { class: 'muted small' }, `Storno: ${e.reversalReason}`) : null),
        h('td', {}, e.recordedBy))))));
}
