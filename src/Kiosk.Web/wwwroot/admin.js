'use strict';
// Admin-Bereich der Web-App. Nur sichtbar und nutzbar für Konten mit der Rolle „Admin“
// (der Server prüft das bei jedem Aufruf unter /api/admin zusätzlich).
// Nutzt die Hilfsfunktionen aus app.js (h, $, api, toast, report, eur, dt, debounce, STATUS, SILENT).

// Seitenleiste für Admins, in Gruppen. Einträge mit '--' sind Zwischenüberschriften.
// Selten genutztes (Social-Funktionen, Datenschutz, Protokoll, eigenes Konto) liegt gesammelt unter „Einstellungen“.
const ADMIN_VIEWS = [
  ['--', 'Sortiment'], ['a-articles', 'Artikel'], ['a-stock', 'Lager'], ['a-suppliers', 'Lieferanten'],
  ['--', 'Verkauf & Geld'], ['a-orders', 'Bestellungen'], ['a-debts', 'Offene Zahlungen'], ['a-cash', 'Kassenbuch'], ['a-report', 'Auswertung'],
  ['--', 'Menschen'], ['a-customers', 'Benutzer'], ['catalog', 'Shop'], ['community', 'Social Hub'], ['wishes', 'Wünsche'],
  ['--', ''], ['settings', 'Einstellungen']
];
const SETTINGS_TABS = [['account', '👤 Mein Konto'], ['a-social', '🧩 Social-Funktionen'], ['a-privacy', '🔒 Datenschutz'], ['a-tablets', '📱 Tablets'], ['a-audit', '📜 Protokoll']];

/** Admin-Einstellungen: eigener Bereich mit Unterpunkten statt vieler Einträge in der Seitenleiste. */
async function adminSettings() {
  if (!SETTINGS_TABS.some((t) => t[0] === adm.setTab)) adm.setTab = 'account';
  const sub = h('nav', { class: 'subnav', id: 'subnav', 'aria-label': 'Einstellungen' },
    h('span', { class: 'subnavtitle' }, '⚙️ Einstellungen'),
    h('div', { class: 'chips' }, SETTINGS_TABS.map(([k, label]) => h('button', {
      class: 'chip' + (adm.setTab === k ? ' active' : ''), type: 'button', 'aria-current': adm.setTab === k ? 'page' : null,
      onclick: () => { adm.setTab = k; adminSettings(); }
    }, label))));
  const old = $('subnav');
  if (old) old.replaceWith(sub); else $('main').before(sub);
  if (adm.setTab === 'account') viewSettings(); else await adminShow(adm.setTab);
  window.scrollTo(0, 0);
}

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

// Aktueller Verkaufspreis (inkl. Angebot) und Marge gegenüber dem Einkaufspreis
const sellPrice = (a) => (a.onSale ? a.salePrice : a.price);
function marginInfo(price, cost) {
  if (cost == null || !(price > 0)) return null;
  const m = Math.round((price - cost) * 100) / 100;
  return { margin: m, pct: Math.round((m / price) * 1000) / 10, negative: m < 0 };
}
const pctFmt = (v) => (v == null ? '—' : `${String(v).replace('.', ',')} %`);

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
  if (view === 'a-report') return aReport();
  if (view === 'a-suppliers') return aSuppliers();
  if (view === 'a-social') return aSocial();
  if (view === 'a-privacy') return aPrivacy();
  if (view === 'a-tablets') return aTablets();
}

// =====================================================================
// Artikel
// =====================================================================
async function aArticles() {
  try {
    [adm.articles, adm.categories, adm.suppliers] = await Promise.all([
      api('/admin/articles'), api('/categories'), api('/admin/suppliers').catch(() => [])]);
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

  box.replaceChildren(table(['Artikel', 'Kategorie', 'Preis', 'Angebot', 'EK', 'Marge', 'Bestand', 'Status', ''],
    list.map((a) => h('tr', { class: a.isActive ? '' : 'inactive' },
      h('td', {}, h('strong', {}, a.name),
        a.supplierId != null && h('div', { class: 'muted small' }, '🚚 ' + supplierName(a.supplierId))),
      h('td', {}, a.categoryName),
      h('td', { class: 'num' }, eur.format(a.price)),
      h('td', {}, a.onSale
        ? h('span', { class: 'tag sale' }, eur.format(a.salePrice) + (a.saleEnd ? ` bis ${fmtDate(a.saleEnd)}` : ''))
        : a.saleActive ? h('span', { class: 'tag' }, 'außerhalb Zeitraum') : h('span', { class: 'muted' }, '—')),
      h('td', { class: 'num' }, a.purchasePrice != null ? eur.format(a.purchasePrice) : h('span', { class: 'muted' }, '—')),
      (() => {
        const mi = marginInfo(sellPrice(a), a.purchasePrice);
        if (!mi) return h('td', { class: 'num muted' }, '—');
        return h('td', { class: 'num' + (mi.negative ? ' minus' : '') }, eur.format(mi.margin),
          h('div', { class: 'small' + (mi.negative ? '' : ' muted') }, mi.negative ? '⚠ unter EK' : pctFmt(mi.pct)));
      })(),
      h('td', { class: 'num' + (a.lowStock ? ' warn' : '') }, `${a.stock}`, h('span', { class: 'muted small' }, ` / min ${a.minStock}`)),
      h('td', {}, a.isActive ? h('span', { class: 'tag ok' }, 'aktiv') : h('span', { class: 'tag' }, 'inaktiv')),
      h('td', {}, h('div', { class: 'acts' },
        h('button', { class: 'btn small', type: 'button', onclick: () => articleEditor(a) }, 'Bearbeiten'),
        h('button', { class: 'btn small', type: 'button', onclick: () => saleEditor(a) }, 'Angebot'),
        h('button', { class: 'btn small', type: 'button', onclick: () => { adm.stockArticle = String(a.id); show('a-stock'); } }, 'Buchen'),
        h('button', { class: 'btn small', type: 'button', onclick: () => toggleActive(a) }, a.isActive ? 'Deaktivieren' : 'Aktivieren')))))));
}

function supplierName(id) {
  const s = (adm.suppliers || []).find((x) => x.userId === id);
  return s ? s.displayName : 'Lieferant';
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
  const cost = h('input', { type: 'text', inputmode: 'decimal', value: a ? moneyInput(a.purchasePrice) : '', placeholder: 'optional, z. B. 0,80' });
  const costHint = h('span', { class: 'hint' });
  const updateCostHint = () => {
    const p = parseMoney(price.value), c = cost.value.trim() === '' ? null : parseMoney(cost.value);
    const mi = c == null || Number.isNaN(c) ? null : marginInfo(p, c);
    costHint.textContent = c == null ? 'Für die Gewinnauswertung. Änderungen werden mit Datum gespeichert.'
      : !mi ? '' : `Marge zum Normalpreis: ${eur.format(mi.margin)} (${pctFmt(mi.pct)})` + (mi.negative ? ' ⚠ Verkauf unter Einkaufspreis' : '');
    costHint.classList.toggle('minus', !!(mi && mi.negative));
  };
  cost.addEventListener('input', updateCostHint);
  price.addEventListener('input', updateCostHint);
  updateCostHint();
  const supplier = selectBox([['', '– kein Lieferant –'], ...(adm.suppliers || []).map((x) => [x.userId, x.displayName])],
    a && a.supplierId != null ? a.supplierId : '');
  const history = h('div', {});
  if (a) {
    api(`/admin/articles/${a.id}/purchase-history`).then((list) => {
      if (!list.length) return;
      history.replaceChildren(h('details', { class: 'history' },
        h('summary', {}, `Einkaufspreis-Historie (${list.length})`),
        h('ul', { class: 'items' }, list.map((x) => h('li', {},
          h('span', {}, `ab ${dt.format(new Date(x.validFrom))} · ${x.actor}`),
          h('span', {}, x.price == null ? 'entfernt' : eur.format(x.price)))))));
    }).catch(() => { /* Historie ist optional */ });
  }
  const init = isNew ? h('input', { type: 'number', min: '0', step: '1', value: '0' }) : null;
  const err = h('p', { class: 'error', role: 'alert' });

  const form = h('form', {
    class: 'panel editor',
    onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      const p = parseMoney(price.value);
      if (!(p > 0)) { err.textContent = 'Bitte einen gültigen Preis eingeben, z. B. 1,50.'; return; }
      const c = cost.value.trim() === '' ? null : parseMoney(cost.value);
      if (c !== null && !(c >= 0)) { err.textContent = 'Bitte einen gültigen Einkaufspreis eingeben oder leer lassen.'; return; }
      const body = {
        name: name.value.trim(), categoryId: Number(cat.value), price: p,
        minStock: parseWhole(min.value), initialStock: isNew ? parseWhole(init.value) : 0, purchasePrice: c,
        supplierId: supplier.value === '' ? null : Number(supplier.value)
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
      field('Name', name), field('Kategorie', cat), field('Verkaufspreis (€)', price),
      h('label', {}, isNew ? 'Einkaufspreis (€)' : 'Einkaufspreis für neue Lieferungen (€)', cost, costHint,
        !isNew && h('span', { class: 'hint' }, 'Bereits eingebuchte Chargen behalten ihren Preis (siehe Lager → Chargen).')),
      field('Lieferant', supplier, 'Lieferanten können für ihre Artikel Preise und Lieferungen melden.'),
      field('Mindestbestand', min, 'Ab diesem Bestand erscheint eine Warnung.'),
      isNew && field('Anfangsbestand', init, 'Wird als Wareneingang gebucht.')),
    history,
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
    const below = a.purchasePrice != null && p > 0 && p < a.purchasePrice;
    preview.textContent = (p > 0 && p < a.price
      ? `Rabatt: −${Math.round((1 - p / a.price) * 100)} % (statt ${eur.format(a.price)})`
      : `Normalpreis: ${eur.format(a.price)}. Der Angebotspreis muss darunter liegen.`)
      + (below ? ` ⚠ Liegt ${eur.format(a.purchasePrice - p)} unter dem Einkaufspreis (${eur.format(a.purchasePrice)}): Verlust je Stück.` : '');
    preview.classList.toggle('minus', below);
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
  const current = () => adm.articles.find((a) => String(a.id) === String(art.value));

  // Wareneingang: Einkaufspreis dieser Charge – einzeln oder als Gebinde (Kasten, Packung)
  adm.stockMode = adm.stockMode || 'single';
  const cost = h('input', { type: 'text', inputmode: 'decimal', placeholder: 'z. B. 0,80' });
  const packs = h('input', { type: 'number', min: '1', step: '1', value: '1' });
  const perPack = h('input', { type: 'number', min: '1', step: '1', placeholder: 'z. B. 20' });
  const packName = h('input', { type: 'text', maxlength: '30', value: 'Kasten', list: 'packnames' });
  const packTotal = h('input', { type: 'text', inputmode: 'decimal', placeholder: 'z. B. 15,99' });
  const packCalc = h('p', { class: 'packcalc', 'aria-live': 'polite' });
  const modeBtn = (k, label) => h('button', {
    type: 'button', class: 'chip' + (adm.stockMode === k ? ' active' : ''),
    onclick: () => { adm.stockMode = k; render(); }
  }, label);
  const modeRow = h('div', { class: 'chips' });
  const receiveBox = h('div', { class: 'formgrid' });
  const qtyLabel = h('label', {}, 'Menge', qty, hint);

  const fillCost = () => {
    const a = current();
    cost.value = a && a.purchasePrice != null ? moneyInput(a.purchasePrice) : '';
  };
  const calcPack = () => {
    const n = parseWhole(packs.value), per = parseWhole(perPack.value), total = parseMoney(packTotal.value);
    if (n > 0 && per > 0 && total >= 0) {
      const unit = Math.round((total / (n * per)) * 100) / 100;
      packCalc.textContent = `= ${n * per} Stück · ${eur.format(unit)} je Stück`;
      const a = current();
      const mi = a ? marginInfo(a.price, unit) : null;
      if (mi) packCalc.textContent += ` · Marge ${eur.format(mi.margin)} (${pctFmt(mi.pct)})${mi.negative ? ' ⚠ unter Einkaufspreis' : ''}`;
      packCalc.classList.toggle('minus', !!(mi && mi.negative));
    } else packCalc.textContent = 'Anzahl, Stück je Packung und Gesamtpreis eingeben – der Stückpreis wird ausgerechnet.';
  };
  [packs, perPack, packTotal].forEach((x) => x.addEventListener('input', calcPack));

  const render = () => {
    const t = type.value;
    const receive = t === '0';
    const correction = t === '1';
    qty.min = correction ? '' : '1';
    hint.textContent = correction
      ? 'Positive Zahl erhöht, negative verringert den Bestand (z. B. -2).'
      : receive ? 'Menge wird zum Bestand addiert.'
      : t === '2' ? 'Wird abgezogen und zählt in der Auswertung zum Umsatz (aktueller Verkaufspreis).'
      : 'Wird vom Bestand abgezogen – älteste Charge zuerst.';
    modeRow.replaceChildren(...(receive ? [modeBtn('single', 'Einzeln'), modeBtn('pack', '📦 Kasten / Packung')] : []));
    const pack = receive && adm.stockMode === 'pack';
    qtyLabel.style.display = pack ? 'none' : '';
    qty.required = !pack;
    receiveBox.replaceChildren(...(!receive ? [] : pack
      ? [field('Anzahl', packs), field('Bezeichnung', packName), field('Stück je Packung', perPack),
        field('Gesamtpreis (€)', packTotal, 'Was du für alle Packungen zusammen bezahlt hast.'), packCalc]
      : [field('Einkaufspreis je Stück (€)', cost, 'Gilt für diese Lieferung (Charge). Vorbelegt mit dem letzten Preis.')]));
    if (pack) calcPack();
  };
  type.addEventListener('change', render);
  art.addEventListener('change', () => { fillCost(); render(); });
  fillCost();

  const form = h('form', {
    class: 'panel editor',
    onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      const body = { articleId: Number(art.value), type: Number(type.value), quantity: 0, note: note.value };
      if (type.value === '0' && adm.stockMode === 'pack') {
        body.packs = parseWhole(packs.value); body.perPack = parseWhole(perPack.value);
        body.packTotal = parseMoney(packTotal.value); body.packName = packName.value;
        if (!(body.packs > 0) || !(body.perPack > 0)) { err.textContent = 'Bitte Anzahl und Stück je Packung eingeben.'; return; }
        if (!(body.packTotal >= 0)) { err.textContent = 'Bitte den Gesamtpreis eingeben.'; return; }
      } else {
        const q = parseWhole(qty.value);
        if (Number.isNaN(q) || q === 0) { err.textContent = 'Bitte eine ganze Zahl ungleich 0 eingeben.'; return; }
        body.quantity = q;
        if (type.value === '0' && cost.value.trim()) {
          body.unitCost = parseMoney(cost.value);
          if (!(body.unitCost >= 0)) { err.textContent = 'Bitte einen gültigen Einkaufspreis eingeben.'; return; }
        }
      }
      try {
        const r = await api('/admin/stock', 'POST', body);
        adm.stockArticle = art.value;
        toast(`Gebucht${r.unitCost != null && type.value === '0' ? ` (${r.quantity} × ${eur.format(r.unitCost)})` : ''}. Neuer Bestand: ${r.stock}`);
        await aStock();
      } catch (ex) { errText(err, ex); }
    }
  },
    h('h3', {}, 'Buchung'),
    h('datalist', { id: 'packnames' }, ['Kasten', 'Packung', 'Karton', 'Tray', 'Palette'].map((n) => h('option', { value: n }))),
    h('div', { class: 'formgrid' },
      field('Artikel', art), field('Buchungsart', type), qtyLabel, field('Notiz', note)),
    modeRow, receiveBox,
    err,
    h('div', { class: 'actions' }, h('button', { class: 'btn primary', type: 'submit' }, 'Buchen')));
  render();

  // Chargen des gewählten Artikels (FIFO: oben die zuletzt eingebuchte, verkauft wird von unten)
  const batchPanel = h('div', {});
  const batchArticle = adm.stockArticle || art.value;
  if (batchArticle) {
    try {
      const batches = await api(`/admin/articles/${encodeURIComponent(batchArticle)}/batches`);
      const a = adm.articles.find((x) => String(x.id) === String(batchArticle));
      const value = batches.reduce((t, b) => t + (b.unitCost ?? (a && a.purchasePrice) ?? 0) * b.remaining, 0);
      batchPanel.append(h('div', { class: 'headrow section' }, h('h3', {}, `Chargen: ${a ? a.name : ''}`),
        h('span', { class: 'muted small' }, `Warenwert ${eur.format(value)} · verkauft wird die älteste zuerst`)),
        batches.length ? table(['Eingang', 'Noch da', 'Von', 'EK je Stück', 'Info', ''],
          batches.map((b, i) => h('tr', { class: i === batches.length - 1 ? 'next' : '' },
            h('td', { class: 'nowrap' }, dt.format(new Date(b.receivedAt))),
            h('td', { class: 'num' }, h('strong', {}, b.remaining), i === batches.length - 1 ? h('span', { class: 'tag ok' }, 'als Nächstes') : ''),
            h('td', { class: 'num' }, b.quantity),
            h('td', { class: 'num' }, b.unitCost != null ? eur.format(b.unitCost) : h('span', { class: 'muted' }, '–')),
            h('td', {}, b.note || ''),
            h('td', {}, h('button', {
              class: 'btn small', type: 'button', title: 'Einkaufspreis dieser Charge korrigieren',
              onclick: () => correctBatch(b, a)
            }, 'Preis korrigieren')))))
          : h('p', { class: 'muted' }, 'Kein Bestand vorhanden.'));
    } catch { /* Chargen sind nur eine Zusatzinfo */ }
  }

  const filter = selectBox([['', 'Alle Artikel'], ...sorted.map((a) => [a.id, a.name])], adm.stockArticle);
  filter.addEventListener('change', () => { adm.stockArticle = filter.value; aStock(); });

  $('main').replaceChildren(
    h('div', { class: 'headrow' }, h('h2', {}, 'Lager')),
    form,
    batchPanel,
    h('div', { class: 'headrow section' }, h('h3', {}, 'Lagerbewegungen'), h('div', { class: 'inline' }, filter)),
    table(['Zeit', 'Artikel', 'Art', 'Menge', 'EK je Stück', 'Bestand danach', 'Notiz', 'Von'],
      moves.map((m) => h('tr', {},
        h('td', { class: 'nowrap' }, dt.format(new Date(m.createdAt))),
        h('td', {}, m.articleName),
        h('td', {}, MOVE_LABEL[m.type] || m.type),
        h('td', { class: 'num ' + (m.quantity > 0 ? 'plus' : 'minus') }, (m.quantity > 0 ? '+' : '') + m.quantity),
        h('td', { class: 'num' }, m.unitCost != null ? eur.format(m.unitCost) : ''),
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
    h('div', { class: 'headrow' }, h('h2', {}, 'Benutzer')),
    h('div', { id: 'cresult' }),
    form,
    h('p', { class: 'muted small' }, state.me.isOwner
      ? 'Als Inhaber kannst du Admin-Rechte geben und entziehen. Dein Konto kann niemand sperren oder herabstufen.'
      : 'Admin-Rechte geben darf jeder Admin, entziehen kann sie nur der Inhaber. Andere Admins verwaltet nur der Inhaber.'),
    table(['Benutzer', 'Name', 'Rollen', 'Status', 'Angelegt', ''],
      list.map((u) => {
        const me = state.me, self = u.id === me.id, isAdmin = u.role === 'Admin';
        // Die gleichen Regeln prüft der Server noch einmal
        const canManage = self || (!u.isOwner && (!isAdmin || me.isOwner));
        const btn = (label, fn, cls) => h('button', { class: 'btn small' + (cls ? ' ' + cls : ''), type: 'button', onclick: fn }, label);
        return h('tr', { class: u.isLocked ? 'inactive' : '' },
          h('td', {}, h('strong', {}, u.username), self && h('span', { class: 'muted small' }, ' (du)')),
          h('td', {}, u.displayName),
          h('td', {}, u.isOwner && h('span', { class: 'tag owner' }, '👑 Inhaber'),
            isAdmin && !u.isOwner && h('span', { class: 'tag admin' }, 'Admin'),
            u.isSupplier && h('span', { class: 'tag supplier' }, '🚚 Lieferant'),
            !isAdmin && h('span', { class: 'tag' }, 'Kunde')),
          h('td', {}, u.isLocked ? h('span', { class: 'tag sale' }, 'gesperrt') : h('span', { class: 'tag ok' }, 'aktiv'),
            u.mustChangePassword && h('span', { class: 'tag' }, 'Startpasswort')),
          h('td', { class: 'nowrap' }, fmtDate(u.createdAt)),
          h('td', {}, h('div', { class: 'acts' },
            !isAdmin && !u.isLocked && btn('Admin-Rechte geben', () => setAdmin(u, true)),
            isAdmin && !u.isOwner && me.isOwner && btn('Admin-Rechte entziehen', () => setAdmin(u, false)),
            btn(u.isSupplier ? 'Kein Lieferant mehr' : 'Als Lieferant freischalten', () => setSupplier(u, !u.isSupplier)),
            canManage && !self && !u.isOwner && btn(u.isLocked ? 'Freigeben' : 'Sperren', () => toggleLock(u)),
            canManage && btn('Passwort zurücksetzen', () => resetPassword(u)),
            u.hasPin && canManage && btn('Tablet-PIN löschen', async () => {
              if (!window.confirm(`Tablet-PIN von ${u.displayName || u.username} löschen?`)) return;
              try { await api(`/admin/customers/${u.id}/pin/remove`, 'POST'); toast('PIN gelöscht.'); aCustomers(); } catch (e) { report(e); }
            }),
            btn('Offene Zahlungen', () => openDebtsFor(u.id)))));
      })));
  user.focus();
}

async function setAdmin(u, on) {
  const q = on
    ? `„${u.username}“ Admin-Rechte geben? Admins können Artikel, Lager, Benutzer und Zahlungen verwalten.`
    : `„${u.username}“ die Admin-Rechte entziehen? Das Konto wird danach ein normales Kundenkonto.`;
  if (!window.confirm(q)) return;
  try {
    await api(`/admin/customers/${u.id}/admin`, 'POST', { value: on });
    toast(on ? `${u.username} ist jetzt Admin (nach erneutem Anmelden).` : `${u.username} ist kein Admin mehr.`);
    await aCustomers();
  } catch (e) { report(e); }
}

async function setSupplier(u, on) {
  try {
    await api(`/admin/customers/${u.id}/supplier`, 'POST', { value: on });
    toast(on ? `${u.username} ist jetzt Lieferant.` : `${u.username} ist kein Lieferant mehr.`);
    await aCustomers();
  } catch (e) { report(e); }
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
        h('strong', {}, `#${o.id} · ${o.username}`),
        h('span', { class: 'ohtags' }, payTag(o), h('span', { class: 'status st' + st[1] }, st[0]))),
      h('div', { class: 'muted small' }, dt.format(new Date(o.createdAt)),
        o.customer && o.customer !== o.username ? ` · Anzeigename: ${o.customer}` : ''),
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

// =====================================================================
// Auswertung: Gewinn und Verlust
// =====================================================================
const SVGNS = 'http://www.w3.org/2000/svg';
function sv(tag, attrs, ...kids) {
  const el = document.createElementNS(SVGNS, tag);
  for (const [k, v] of Object.entries(attrs || {})) if (v != null) el.setAttribute(k, String(v));
  for (const c of kids.flat()) {
    if (c == null || c === false) continue;
    el.append(c.nodeType ? c : document.createTextNode(String(c)));
  }
  return el;
}
const eurShort = new Intl.NumberFormat('de-DE', { style: 'currency', currency: 'EUR', notation: 'compact', maximumFractionDigits: 1 });

// Ein gemeinsamer Tooltip für alle Diagramme
function chartTip() {
  let t = $('ctip');
  if (!t) { t = h('div', { id: 'ctip', role: 'status' }); document.body.append(t); }
  return t;
}
function showTip(e, text) { const t = chartTip(); t.textContent = text; t.style.display = 'block'; moveTip(e); }
function moveTip(e) {
  const t = chartTip();
  const x = Math.min(e.clientX + 14, window.innerWidth - t.offsetWidth - 8);
  t.style.left = `${Math.max(8, x)}px`;
  t.style.top = `${e.clientY + 14}px`;
}
function hideTip() { const t = $('ctip'); if (t) t.style.display = 'none'; }

function niceMax(v) {
  if (!(v > 0)) return 1;
  const p = Math.pow(10, Math.floor(Math.log10(v)));
  const n = v / p;
  return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * p;
}

// Verlauf: Umsatz und Rohgewinn je Tag/Woche/Monat (gleiche Einheit, eine Achse)
function timelineChart(buckets) {
  const W = 760, H = 260, L = 64, R = 12, T = 14, B = 34;
  // Achse in glatten Schritten (z. B. 10 €), Null immer auf einer Linie
  const maxV = Math.max(0, ...buckets.map((b) => Math.max(b.revenue, b.grossProfit)));
  const minV = Math.min(0, ...buckets.map((b) => b.grossProfit));
  const step = niceMax((maxV - minV) / 4 || 1);
  const top = Math.max(step, Math.ceil(maxV / step) * step);
  const bottom = Math.floor(minV / step) * step;
  const y = (v) => T + ((top - v) / (top - bottom)) * (H - T - B);
  const n = Math.max(buckets.length, 1), slot = (W - L - R) / n;
  const bw = Math.max(2, Math.min(18, (slot - 6) / 2));
  const svg = sv('svg', { viewBox: `0 0 ${W} ${H}`, class: 'chart', role: 'img', 'aria-label': 'Umsatz und Rohgewinn im Verlauf' });
  for (let v = bottom; v <= top + step / 2; v += step) {
    const yy = y(v);
    svg.append(sv('line', { x1: L, x2: W - R, y1: yy, y2: yy, class: 'grid' }),
      sv('text', { x: L - 8, y: yy + 4, class: 'tick', 'text-anchor': 'end' }, eurShort.format(v)));
  }
  svg.append(sv('line', { x1: L, x2: W - R, y1: y(0), y2: y(0), class: 'axis' }));
  const every = Math.ceil(n / 12);
  const bar = (v, x, cls) => {
    const y0 = y(0), y1 = y(v);
    return sv('rect', { x, y: Math.min(y0, y1), width: bw, height: v === 0 ? 0 : Math.max(1, Math.abs(y1 - y0)), rx: 2, class: cls });
  };
  buckets.forEach((b, i) => {
    const x0 = L + i * slot + (slot - (2 * bw + 2)) / 2;
    svg.append(bar(b.revenue, x0, 's1'), bar(b.grossProfit, x0 + bw + 2, b.grossProfit < 0 ? 's2 negbar' : 's2'));
    if (i % every === 0) svg.append(sv('text', { x: L + i * slot + slot / 2, y: H - B + 18, class: 'tick', 'text-anchor': 'middle' }, b.label));
    const hit = sv('rect', { x: L + i * slot, y: T, width: slot, height: H - T - B, class: 'hit' });
    const text = `${b.label}\nUmsatz: ${eur.format(b.revenue)}\nRohgewinn: ${eur.format(b.grossProfit)}\nBestellungen: ${b.orders}`;
    hit.addEventListener('mouseenter', (e) => showTip(e, text));
    hit.addEventListener('mousemove', moveTip);
    hit.addEventListener('mouseleave', hideTip);
    svg.append(hit);
  });
  return h('div', { class: 'chartwrap' },
    h('div', { class: 'legend' }, h('span', {}, h('i', { class: 'sw s1' }), 'Umsatz'), h('span', {}, h('i', { class: 'sw s2' }), 'Rohgewinn')),
    svg);
}

// Top/Flop: Rohgewinn je Artikel als liegende Balken, Wert direkt daneben
function hbarChart(rows, label) {
  if (!rows.length) return h('p', { class: 'muted' }, 'Keine Verkäufe im Zeitraum.');
  const W = 420, rowH = 30, L = 132, R = 76, H = rows.length * rowH + 6;
  const maxAbs = Math.max(0.01, ...rows.map((r) => Math.abs(r.grossProfit)));
  const hasNeg = rows.some((r) => r.grossProfit < 0), hasPos = rows.some((r) => r.grossProfit > 0);
  const span = W - L - R;
  const zero = hasNeg && hasPos ? L + span / 2 : hasNeg ? L + span : L;
  const scale = (hasNeg && hasPos ? span / 2 : span) / maxAbs;
  const svg = sv('svg', { viewBox: `0 0 ${W} ${H}`, class: 'chart', role: 'img', 'aria-label': label });
  svg.append(sv('line', { x1: zero, x2: zero, y1: 0, y2: H, class: 'axis' }));
  rows.forEach((r, i) => {
    const yy = 4 + i * rowH, v = r.grossProfit, w = Math.max(v === 0 ? 0 : 2, Math.abs(v) * scale);
    const x = v < 0 ? zero - w : zero;
    const name = r.name.length > 18 ? r.name.slice(0, 17) + '…' : r.name;
    svg.append(
      sv('text', { x: L - 8, y: yy + 17, class: 'tick name', 'text-anchor': 'end' }, name),
      sv('rect', { x, y: yy + 5, width: w, height: 16, rx: 3, class: v < 0 ? 'negbar' : 's2' }),
      sv('text', { x: v < 0 ? x - 6 : x + w + 6, y: yy + 17, class: 'tick val', 'text-anchor': v < 0 ? 'end' : 'start' }, eur.format(v)));
    const hit = sv('rect', { x: 0, y: yy, width: W, height: rowH, class: 'hit' });
    const text = `${r.name}\nRohgewinn: ${eur.format(v)}\nUmsatz: ${eur.format(r.revenue)} · ${r.quantity} Stück\nMarge: ${pctFmt(r.marginPercent)}`;
    hit.addEventListener('mouseenter', (e) => showTip(e, text));
    hit.addEventListener('mousemove', moveTip);
    hit.addEventListener('mouseleave', hideTip);
    svg.append(hit);
  });
  return h('div', { class: 'chartwrap' }, svg);
}

function reportRange(kind) {
  const d = new Date(), today = localDate(d.toISOString());
  if (kind === 'today') return { from: today, to: today };
  if (kind === 'week') { const m = new Date(d); m.setDate(d.getDate() - ((d.getDay() + 6) % 7)); return { from: localDate(m.toISOString()), to: today }; }
  if (kind === '30d') { const m = new Date(d); m.setDate(d.getDate() - 29); return { from: localDate(m.toISOString()), to: today }; }
  if (kind === 'year') return { from: `${d.getFullYear()}-01-01`, to: today };
  return { from: `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-01`, to: today };
}

async function aReport() {
  adm.report = adm.report || { ...reportRange('month'), preset: 'month', gran: 'auto' };
  const f = adm.report;
  const q = new URLSearchParams({ from: dayStartIso(f.from), to: dayEndIso(f.to), granularity: f.gran });
  let r;
  try { r = await api('/admin/reports/profit?' + q); } catch (e) { return report(e); }

  const from = h('input', { type: 'date', value: f.from });
  const to = h('input', { type: 'date', value: f.to });
  const gran = selectBox([['auto', 'Automatisch'], ['day', 'Tage'], ['week', 'Wochen'], ['month', 'Monate']], f.gran);
  const preset = (k, label) => h('button', {
    class: 'chip' + (f.preset === k ? ' active' : ''), type: 'button',
    onclick: () => { adm.report = { ...reportRange(k), preset: k, gran: f.gran }; aReport(); }
  }, label);
  const kpi = (label, value, cls, sub) => h('div', { class: 'panel kpi' }, h('span', { class: 'muted small' }, label),
    h('strong', { class: cls || '' }, value), sub && h('span', { class: 'muted small' }, sub));
  const signCls = (v) => (v < 0 ? 'minus' : '');

  const sold = r.articles.filter((a) => a.quantity > 0);
  const top = [...sold].sort((a, b) => b.grossProfit - a.grossProfit).slice(0, 5);
  const flop = [...sold].sort((a, b) => a.grossProfit - b.grossProfit).slice(0, 5);

  $('main').replaceChildren(h('div', { class: 'stack' },
    h('div', { class: 'headrow' }, h('h2', {}, 'Auswertung'),
      h('a', { class: 'btn noprint', href: '/api/admin/export/profit.csv?' + q, download: '' }, '⬇ CSV (Excel)'),
      h('button', { class: 'btn noprint', type: 'button', onclick: () => window.print() }, '🖨 Drucken')),
    h('div', { class: 'chips noprint' }, preset('today', 'Heute'), preset('week', 'Diese Woche'), preset('month', 'Dieser Monat'),
      preset('30d', 'Letzte 30 Tage'), preset('year', 'Dieses Jahr')),
    h('form', {
      class: 'panel noprint',
      onsubmit: (e) => { e.preventDefault(); adm.report = { from: from.value, to: to.value, gran: gran.value, preset: '' }; aReport(); }
    }, h('div', { class: 'formgrid' }, field('Von', from), field('Bis', to), field('Verlauf in', gran)),
      h('button', { class: 'btn primary', type: 'submit' }, 'Anzeigen')),
    r.notes.map((n) => h('div', { class: 'alert' }, h('strong', {}, '⚠ '), n)),
    h('div', { class: 'kpis' },
      kpi('Umsatz', eur.format(r.revenue), '', `${r.orders} Bestellungen · ${r.itemsSold} Stück${r.manualSales ? ` (davon ${r.manualSales} im Lager verkauft)` : ''}`),
      kpi('Wareneinsatz', eur.format(r.cost)),
      kpi('Rohgewinn', eur.format(r.grossProfit), signCls(r.grossProfit), `Marge ${pctFmt(r.marginPercent)}`),
      kpi('Rabatte durch Angebote', eur.format(r.discountGiven)),
      kpi('Verlust unter Einkaufspreis', eur.format(r.lossBelowCost), r.lossBelowCost > 0 ? 'minus' : ''),
      kpi('Abschreibungen', eur.format(r.writeOff), r.writeOff > 0 ? 'minus' : '', 'Schwund, Eigenverbrauch, Inventur'),
      kpi('Ergebnis', eur.format(r.netResult), signCls(r.netResult), 'Rohgewinn − Abschreibungen')),
    h('section', { class: 'panel' }, h('h3', {}, 'Verlauf'),
      r.buckets.length ? timelineChart(r.buckets) : h('p', { class: 'muted' }, 'Keine Daten.'),
      h('details', {}, h('summary', {}, 'Als Tabelle'),
        table(['Zeitraum', 'Umsatz', 'Wareneinsatz', 'Rohgewinn', 'Bestellungen'],
          r.buckets.map((b) => h('tr', {}, h('td', {}, b.label), h('td', { class: 'num' }, eur.format(b.revenue)),
            h('td', { class: 'num' }, eur.format(b.cost)), h('td', { class: 'num ' + signCls(b.grossProfit) }, eur.format(b.grossProfit)),
            h('td', { class: 'num' }, b.orders)))))),
    h('div', { class: 'cols2' },
      h('section', { class: 'panel' }, h('h3', {}, '🏆 Top 5 nach Rohgewinn'), hbarChart(top, 'Top 5 Artikel nach Rohgewinn')),
      h('section', { class: 'panel' }, h('h3', {}, '📉 Flop 5 nach Rohgewinn'), hbarChart(flop, 'Flop 5 Artikel nach Rohgewinn'))),
    h('section', {}, h('h3', {}, 'Verkäufe je Artikel'),
      table(['Artikel', 'Stück', 'Umsatz', 'Wareneinsatz', 'Rohgewinn', 'Marge', 'Rabatte', 'Unter EK', 'Abschreibung'],
        r.articles.map((a) => h('tr', {},
          h('td', {}, h('strong', {}, a.name), h('div', { class: 'muted small' }, a.category),
            a.quantityWithoutCost > 0 && h('span', { class: 'tag warn' }, `${a.quantityWithoutCost} ohne EK`)),
          h('td', { class: 'num' }, a.quantity),
          h('td', { class: 'num' }, eur.format(a.revenue)),
          h('td', { class: 'num' }, eur.format(a.cost)),
          h('td', { class: 'num ' + signCls(a.grossProfit) }, eur.format(a.grossProfit)),
          h('td', { class: 'num' }, pctFmt(a.marginPercent)),
          h('td', { class: 'num' }, eur.format(a.discountGiven)),
          h('td', { class: 'num' + (a.lossBelowCost > 0 ? ' minus' : '') }, eur.format(a.lossBelowCost)),
          h('td', { class: 'num' + (a.writeOff > 0 ? ' minus' : '') }, a.writeOffQuantity ? `${eur.format(a.writeOff)} (${a.writeOffQuantity} St.)` : '—'))))),
    h('section', {}, h('h3', {}, 'Kalkulation (aktuelle Preise)'),
      table(['Artikel', 'Verkaufspreis', 'Einkaufspreis', 'Marge', 'Marge %'],
        r.calculation.map((c) => h('tr', { class: c.negativeMargin ? 'negrow' : '' },
          h('td', {}, h('strong', {}, c.name), c.onSale && h('span', { class: 'tag sale' }, 'Angebot'),
            c.negativeMargin && h('span', { class: 'tag sale' }, '⚠ unter EK')),
          h('td', { class: 'num' }, eur.format(c.currentPrice)),
          h('td', { class: 'num' }, c.purchasePrice != null ? eur.format(c.purchasePrice) : h('span', { class: 'muted' }, 'fehlt')),
          h('td', { class: 'num ' + (c.margin < 0 ? 'minus' : '') }, c.margin != null ? eur.format(c.margin) : '—'),
          h('td', { class: 'num' }, pctFmt(c.marginPercent))))))));
}

// =====================================================================
// Lieferanten: Meldungen genehmigen, Abrechnung
// =====================================================================
const REQ_TYPE = { NewArticle: '🆕 Neuer Artikel', PriceChange: '💶 Preisänderung', Delivery: '📦 Lieferung' };
const REQ_STATUS = {
  Pending: ['offen', 'warn'], Approved: ['genehmigt', 'ok'], Rejected: ['abgelehnt', 'sale'], Withdrawn: ['zurückgezogen', '']
};
const reqStatusTag = (s) => { const [t, c] = REQ_STATUS[s] || [s, '']; return h('span', { class: 'tag ' + c }, t); };
adm.supTab = 'requests';

async function refreshPendingBadge() {
  if (!state.me || state.me.role !== 'Admin') return;
  try {
    const { count } = await api('/admin/suppliers/pending-count');
    const b = $('nav-a-suppliers');
    if (b) b.replaceChildren('Lieferanten', count > 0 ? h('span', { class: 'navcount', title: `${count} offene Meldungen` }, String(count)) : '');
  } catch { /* nur Hinweis */ }
}

async function aSuppliers() {
  let requests, payables, suppliers;
  try {
    [requests, payables, suppliers, adm.categories, adm.articles] = await Promise.all([
      api('/admin/suppliers/requests'), api('/admin/suppliers/payables'), api('/admin/suppliers'),
      api('/categories'), api('/admin/articles')]);
  } catch (e) { return report(e); }
  adm.suppliers = suppliers;
  refreshPendingBadge();

  const pending = requests.filter((r) => r.status === 'Pending');
  const done = requests.filter((r) => r.status !== 'Pending');
  const openSum = payables.filter((p) => !p.isPaid).reduce((t, p) => t + p.amount, 0);
  const tab = (k, label) => h('button', {
    class: 'chip' + (adm.supTab === k ? ' active' : ''), type: 'button', onclick: () => { adm.supTab = k; aSuppliers(); }
  }, label);

  let body;
  if (adm.supTab === 'payables') body = supplierPayables(payables, suppliers);
  else if (adm.supTab === 'list') body = supplierList(suppliers);
  else body = h('div', { class: 'stack' },
    pending.length ? pending.map(requestCard) : h('p', { class: 'muted' }, 'Keine offenen Meldungen. 🎉'),
    done.length > 0 && h('details', { class: 'panel' }, h('summary', {}, `Erledigte Meldungen (${done.length})`),
      table(['Datum', 'Lieferant', 'Meldung', 'Status', 'Entscheidung'],
        done.map((r) => h('tr', {},
          h('td', { class: 'nowrap' }, fmtDate(r.createdAt)),
          h('td', {}, r.supplierName),
          h('td', {}, REQ_TYPE[r.type] || r.type, ' · ', requestSummary(r)),
          h('td', {}, reqStatusTag(r.status)),
          h('td', {}, r.decisionNote || '', r.decidedBy && h('div', { class: 'muted small' }, `${r.decidedBy}, ${fmtDate(r.decidedAt)}`)))))));

  $('main').replaceChildren(h('div', { class: 'stack' },
    h('div', { class: 'headrow' }, h('h2', {}, 'Lieferanten')),
    h('div', { class: 'chips' },
      tab('requests', `Meldungen${pending.length ? ` (${pending.length})` : ''}`),
      tab('payables', `Abrechnung${openSum > 0 ? ` · offen ${eur.format(openSum)}` : ''}`),
      tab('list', `Lieferanten (${suppliers.length})`)),
    h('div', { id: 'supmsg' }),
    body));
}

function requestSummary(r) {
  if (r.type === 'NewArticle')
    return `${r.articleName}: ${r.quantity || 0} Stück, EK ${eur.format(r.purchasePrice)}, VK-Vorschlag ${eur.format(r.suggestedPrice)}`;
  if (r.type === 'PriceChange')
    return `${r.articleName}: EK ${r.currentPurchasePrice != null ? eur.format(r.currentPurchasePrice) : '–'} → ${eur.format(r.purchasePrice)}`;
  return `${r.articleName}: ${r.quantity} Stück${r.purchasePrice != null ? ` à ${eur.format(r.purchasePrice)}` : ''}`;
}

function requestCard(r) {
  const err = h('p', { class: 'error', role: 'alert' });
  const fields = [];
  const body = { price: null, purchasePrice: null, categoryId: null, minStock: null, note: null };
  let read = () => true;

  if (r.type === 'NewArticle') {
    const cat = selectBox(adm.categories.map((c) => [c.id, c.name]), r.categoryId ?? (adm.categories[0] && adm.categories[0].id));
    const price = h('input', { type: 'text', inputmode: 'decimal', value: moneyInput(r.suggestedPrice) });
    const cost = h('input', { type: 'text', inputmode: 'decimal', value: moneyInput(r.purchasePrice) });
    const min = h('input', { type: 'number', min: '0', step: '1', value: '2' });
    const hint = h('span', { class: 'hint' });
    const upd = () => {
      const mi = marginInfo(parseMoney(price.value), parseMoney(cost.value));
      hint.textContent = mi ? `Marge: ${eur.format(mi.margin)} (${pctFmt(mi.pct)})${mi.negative ? ' ⚠ unter Einkaufspreis' : ''}` : '';
      hint.classList.toggle('minus', !!(mi && mi.negative));
    };
    price.addEventListener('input', upd); cost.addEventListener('input', upd); upd();
    fields.push(field('Kategorie', cat), h('label', {}, 'Verkaufspreis im Shop (€)', price, hint),
      field('Einkaufspreis (€)', cost, 'Vom Lieferanten gewünscht, änderbar.'), field('Mindestbestand', min));
    read = () => {
      body.categoryId = Number(cat.value); body.price = parseMoney(price.value);
      body.purchasePrice = parseMoney(cost.value); body.minStock = parseWhole(min.value);
      if (!(body.price > 0)) { err.textContent = 'Bitte einen Verkaufspreis eingeben.'; return false; }
      if (!(body.purchasePrice >= 0)) { err.textContent = 'Bitte einen gültigen Einkaufspreis eingeben.'; return false; }
      if (Number.isNaN(body.minStock)) body.minStock = 0;
      return true;
    };
  } else if (r.type === 'Delivery' && r.currentPurchasePrice == null && r.purchasePrice == null) {
    const cost = h('input', { type: 'text', inputmode: 'decimal', placeholder: 'z. B. 0,80' });
    fields.push(field('Einkaufspreis je Stück (€)', cost, 'Für diesen Artikel ist noch kein Einkaufspreis hinterlegt.'));
    read = () => {
      body.purchasePrice = parseMoney(cost.value);
      if (!(body.purchasePrice >= 0)) { err.textContent = 'Bitte den Einkaufspreis angeben, damit die Abrechnung stimmt.'; return false; }
      return true;
    };
  }

  const info = [];
  if (r.type === 'PriceChange') {
    const mi = marginInfo(r.currentPrice, r.purchasePrice);
    info.push(h('p', {}, `Einkaufspreis ${r.currentPurchasePrice != null ? eur.format(r.currentPurchasePrice) : '–'} → `,
      h('strong', {}, eur.format(r.purchasePrice))),
      mi && h('p', { class: 'small' + (mi.negative ? ' minus' : ' muted') },
        `Bei aktuellem Verkaufspreis ${eur.format(r.currentPrice)}: Marge ${eur.format(mi.margin)} (${pctFmt(mi.pct)})`
        + (mi.negative ? ' ⚠ Du würdest unter Einkaufspreis verkaufen.' : '')));
  }
  if (r.type === 'Delivery') {
    const unit = r.purchasePrice ?? r.currentPurchasePrice;
    info.push(h('p', {}, h('strong', {}, `${r.quantity} Stück`), ` ${r.articleName} · Bestand jetzt ${r.currentStock ?? '–'}`),
      r.purchasePrice != null && r.currentPurchasePrice != null && r.purchasePrice !== r.currentPurchasePrice
        && h('p', { class: 'small' }, `Preis dieser Lieferung: ${eur.format(r.purchasePrice)} (bisher ${eur.format(r.currentPurchasePrice)})`),
      unit != null && h('p', { class: 'muted small' }, `Abrechnung an den Lieferanten: ${r.quantity} × ${eur.format(unit)} = ${eur.format(unit * r.quantity)}`));
  }
  if (r.type === 'NewArticle')
    info.push(h('p', {}, h('strong', {}, r.articleName), ` · Anfangslieferung ${r.quantity || 0} Stück`));

  const approve = h('button', {
    class: 'btn primary', type: 'button',
    onclick: async () => {
      err.textContent = '';
      if (!read()) return;
      approve.disabled = true;
      try {
        await api(`/admin/suppliers/requests/${r.id}/approve`, 'POST', body);
        toast('Genehmigt.'); aSuppliers();
      } catch (ex) { errText(err, ex); approve.disabled = false; }
    }
  }, '✓ Genehmigen');
  const reject = h('button', {
    class: 'btn', type: 'button',
    onclick: async () => {
      const reason = window.prompt('Warum lehnst du ab? Der Lieferant sieht den Grund.');
      if (reason === null) return;
      try { await api(`/admin/suppliers/requests/${r.id}/reject`, 'POST', { reason }); toast('Abgelehnt.'); aSuppliers(); }
      catch (ex) { errText(err, ex); }
    }
  }, 'Ablehnen');

  return h('article', { class: 'panel reqcard' },
    h('div', { class: 'ohead' }, h('strong', {}, REQ_TYPE[r.type] || r.type),
      h('span', { class: 'muted small' }, `${r.supplierName} · ${dt.format(new Date(r.createdAt))}`)),
    info,
    r.note && h('p', { class: 'note' }, `„${r.note}“`),
    fields.length > 0 && h('div', { class: 'formgrid' }, fields),
    err,
    h('div', { class: 'actions' }, approve, reject));
}

function supplierPayables(payables, suppliers) {
  const markOne = async (p) => {
    if (!window.confirm(`${eur.format(p.amount)} an ${p.supplierName} als bezahlt markieren?`)) return;
    try { await api(`/admin/suppliers/payables/${p.id}/paid`, 'POST', { note: '' }); toast('Als bezahlt markiert.'); aSuppliers(); }
    catch (e) { report(e); }
  };
  const markAll = async (s) => {
    if (!window.confirm(`Alle offenen Beträge an ${s.displayName} (${eur.format(s.openAmount)}) als bezahlt markieren?`)) return;
    try { await api(`/admin/suppliers/${s.userId}/paid-all`, 'POST', { note: '' }); toast('Alles bezahlt.'); aSuppliers(); }
    catch (e) { report(e); }
  };
  const withOpen = suppliers.filter((s) => s.openAmount > 0);
  return h('div', { class: 'stack' },
    h('div', { class: 'kpis' }, withOpen.length
      ? withOpen.map((s) => h('div', { class: 'panel kpi' }, h('span', { class: 'muted small' }, `Offen an ${s.displayName}`),
        h('strong', {}, eur.format(s.openAmount)),
        h('button', { class: 'btn small', type: 'button', onclick: () => markAll(s) }, '✓ Alles bezahlt')))
      : h('div', { class: 'panel kpi' }, h('span', { class: 'muted small' }, 'Offen an Lieferanten'), h('strong', { class: 'ok' }, 'Alles bezahlt ✓'))),
    table(['Datum', 'Lieferant', 'Lieferung', 'Betrag', 'Status', ''],
      payables.map((p) => h('tr', { class: p.isPaid ? 'done' : '' },
        h('td', { class: 'nowrap' }, fmtDate(p.createdAt)),
        h('td', {}, p.supplierName),
        h('td', {}, p.description, h('div', { class: 'muted small' }, `${p.quantity} × ${eur.format(p.unitCost)}`)),
        h('td', { class: 'num' }, eur.format(p.amount)),
        h('td', {}, p.isPaid ? h('span', { class: 'tag ok' }, `bezahlt ${fmtDate(p.paidAt)}`) : h('span', { class: 'tag warn' }, 'offen')),
        h('td', {}, !p.isPaid && h('button', { class: 'btn small', type: 'button', onclick: () => markOne(p) }, 'Bezahlt'))))));
}

function supplierList(suppliers) {
  return h('div', { class: 'stack' },
    h('p', { class: 'muted small' }, 'Lieferant wird man unter „Benutzer“ → „Als Lieferant freischalten“. Lieferanten melden '
      + 'neue Artikel, Preise und Lieferungen; wirksam wird alles erst nach deiner Genehmigung.'),
    table(['Lieferant', 'Artikel', 'Offene Meldungen', 'Offen', 'Bezahlt'],
      suppliers.map((s) => h('tr', {},
        h('td', {}, h('strong', {}, s.displayName), h('div', { class: 'muted small' }, s.username)),
        h('td', { class: 'num' }, s.articles),
        h('td', { class: 'num' }, s.pendingRequests),
        h('td', { class: 'num' + (s.openAmount > 0 ? ' warn' : '') }, eur.format(s.openAmount)),
        h('td', { class: 'num' }, eur.format(s.paidAmount))))));
}


/** Einkaufspreis einer Charge korrigieren (z. B. Tippfehler beim Einbuchen). */
async function correctBatch(b, a) {
  const sold = b.quantity - b.remaining;
  const input = window.prompt(
    `Neuer Einkaufspreis je Stück für die Charge vom ${dt.format(new Date(b.receivedAt))}`
    + (sold > 0 ? `\n\nHinweis: ${sold} Stück daraus sind schon verkauft und behalten in der Auswertung den alten Preis.` : ''),
    b.unitCost != null ? moneyInput(b.unitCost) : (a && a.purchasePrice != null ? moneyInput(a.purchasePrice) : ''));
  if (input === null) return;
  const v = parseMoney(input);
  if (!(v >= 0)) { toast('Bitte einen gültigen Preis eingeben.'); return; }
  try {
    await api(`/admin/batches/${b.id}/cost`, 'POST', { unitCost: v });
    toast(`Charge korrigiert: ${eur.format(v)} je Stück.`);
    if (a) adm.stockArticle = String(a.id);
    aStock();
  } catch (e) { report(e); }
}


// =====================================================================
// Social-Funktionen ein-/ausschalten
// =====================================================================
async function aSocial() {
  let d;
  try { d = await api('/admin/features'); } catch (e) { return report(e); }
  const values = { ...d.values };
  const msg = h('p', { class: 'muted small', 'aria-live': 'polite' });
  const save = async (key, input) => {
    values[key] = input.checked;
    input.disabled = true;
    try {
      state.features = await api('/admin/features', 'POST', values);
      msg.textContent = `${d.catalog.find((c) => c.key === key).title} ist jetzt ${input.checked ? 'eingeschaltet' : 'ausgeschaltet'}.`;
      toast(msg.textContent);
      boot();   // Menü (Social Hub, Wünsche) sofort anpassen
    } catch (e) { input.checked = !input.checked; values[key] = input.checked; report(e); }
    finally { input.disabled = false; }
  };
  $('main').replaceChildren(h('div', { class: 'stack narrowtext' },
    h('div', { class: 'headrow' }, h('h2', {}, 'Social-Funktionen')),
    h('p', { class: 'muted' }, 'Hier legst du fest, welche gemeinsamen Funktionen die Nutzer sehen. Ausgeschaltet heißt: unsichtbar und gesperrt. '
      + 'Bereits vorhandene Beiträge, Wünsche usw. bleiben gespeichert und sind nach dem Einschalten wieder da.'),
    h('section', { class: 'panel' }, h('ul', { class: 'switchlist' }, d.catalog.map((c) => {
      const input = h('input', { type: 'checkbox', role: 'switch', id: 'feat-' + c.key });
      input.checked = values[c.key] !== false;
      input.addEventListener('change', () => save(c.key, input));
      return h('li', {}, h('label', { class: 'switch', for: 'feat-' + c.key },
        h('span', { class: 'switchtext' }, h('strong', {}, c.title), h('span', { class: 'muted small' }, c.description)),
        input, h('span', { class: 'slider', 'aria-hidden': 'true' })));
    }))),
    msg,
    h('p', { class: 'hint' }, 'Sind Neuigkeiten, Pinnwand, Umfragen, Pong-Bestenliste, Ziele, Geburtstage und „Einen ausgeben“ alle aus, verschwindet der Menüpunkt „Social Hub“.')));
}

// =====================================================================
// Datenschutzerklärung (bearbeiten darf nur der Inhaber)
// =====================================================================
async function aPrivacy() {
  if (state.me.isOwner) {
    const box = await privacyEditor();
    $('main').replaceChildren(h('div', { class: 'stack narrowtext' }, h('div', { class: 'headrow' }, h('h2', {}, 'Datenschutzerklärung')), box));
    return;
  }
  let d;
  try { d = await api('/privacy'); } catch (e) { return report(e); }
  $('main').replaceChildren(h('div', { class: 'stack narrowtext' },
    h('div', { class: 'headrow' }, h('h2', {}, 'Datenschutzerklärung')),
    h('p', { class: 'hint' }, 'Ändern kann die Datenschutzerklärung nur der Inhaber.'),
    h('section', { class: 'panel' }, privacyContent(d.text))));
}


// =====================================================================
// Kiosk-Tablets: eingerichtete Geräte verwalten
// =====================================================================
async function aTablets() {
  let list;
  try { list = await api('/admin/tablets'); } catch (e) { return report(e); }
  const url = `${location.origin}/tablet`;
  const active = list.filter((d) => !d.revoked);
  $('main').replaceChildren(h('div', { class: 'stack' },
    h('div', { class: 'headrow' }, h('h2', {}, 'Kiosk-Tablets'),
      h('a', { class: 'btn', href: '/tablet', target: '_blank', rel: 'noopener' }, 'Tablet-Ansicht öffnen ↗')),
    h('section', { class: 'panel' }, h('h3', {}, 'So richtest du ein Tablet ein'),
      h('ol', { class: 'steps' },
        h('li', {}, 'Auf dem Tablet im Browser öffnen: ', h('strong', {}, url)),
        h('li', {}, 'Mit deinem Admin-Benutzernamen und Passwort einmalig einrichten.'),
        h('li', {}, 'Am besten als App auf den Startbildschirm legen (Browsermenü → „Zum Startbildschirm“). Dann läuft es im Vollbild.'),
        h('li', {}, 'Kund:innen legen ihre PIN selbst fest: Einstellungen → „Tablet-PIN“. Nur wer eine PIN hat, erscheint am Tablet.')),
      h('p', { class: 'hint' }, 'Am Tablet wird nach jeder Bestellung und nach 60 Sekunden ohne Eingabe automatisch abgemeldet.')),
    h('h3', {}, `Eingerichtete Geräte (${active.length})`),
    list.length ? table(['Name', 'Eingerichtet', 'Zuletzt aktiv', 'Status', ''], list.map((d) => h('tr', { class: d.revoked ? 'done' : '' },
      h('td', {}, h('strong', {}, d.name)),
      h('td', { class: 'nowrap' }, fmtDate(d.createdAt), h('div', { class: 'muted small' }, `von ${d.createdBy}`)),
      h('td', { class: 'nowrap' }, d.lastSeenAt ? dt.format(new Date(d.lastSeenAt)) : '–'),
      h('td', {}, d.revoked ? h('span', { class: 'tag' }, 'entfernt') : h('span', { class: 'tag ok' }, 'aktiv')),
      h('td', {}, !d.revoked && h('button', { class: 'btn small', type: 'button', onclick: async () => {
        if (!window.confirm(`„${d.name}“ entfernen? Das Gerät muss danach neu eingerichtet werden.`)) return;
        try { await api(`/admin/tablets/${d.id}/revoke`, 'POST'); toast('Tablet entfernt.'); aTablets(); } catch (e) { report(e); }
      } }, 'Entfernen')))))
      : h('p', { class: 'muted' }, 'Noch kein Tablet eingerichtet.')));
}
