'use strict';
// =====================================================================
// Lieferanten-Bereich: eigene Artikel, Meldungen (neu / Preis / Lieferung), Abrechnung.
// Alles wird erst wirksam, wenn der Inhaber bzw. ein Admin es genehmigt.
// =====================================================================
const SUP_TYPE = { NewArticle: 0, PriceChange: 1, Delivery: 2 };

async function viewSupplier() {
  let o;
  try { o = await api('/supplier/overview'); } catch (e) { return report(e); }
  const pending = o.requests.filter((r) => r.status === 'Pending');
  const main = $('main');

  const send = async (body, err, btn, done) => {
    err.textContent = ''; btn.disabled = true;
    try { await api('/supplier/requests', 'POST', body); toast('Gemeldet – wartet auf Genehmigung.'); done && done(); viewSupplier(); }
    catch (ex) { errText(err, ex); btn.disabled = false; }
  };

  // ---- eigene Artikel mit Aktionen ----
  const articleRow = (a) => {
    const slot = h('div', { class: 'supform' });
    const open = (kind) => {
      const err = h('p', { class: 'error', role: 'alert' });
      let form;
      if (kind === 'delivery') {
        const qty = h('input', { type: 'number', min: '1', step: '1', value: '10', 'aria-label': 'Stückzahl' });
        const dcost = h('input', { type: 'text', inputmode: 'decimal', value: moneyInput(a.purchasePrice), 'aria-label': 'Preis je Stück' });
        const note = h('input', { type: 'text', maxlength: '200', placeholder: 'optional' });
        const btn = h('button', { class: 'btn primary', type: 'submit' }, 'Lieferung melden');
        form = h('form', {
          class: 'formgrid', onsubmit: (e) => {
            e.preventDefault();
            const q = parseWhole(qty.value);
            if (!(q > 0)) { err.textContent = 'Bitte eine Stückzahl größer 0 eingeben.'; return; }
            const c = dcost.value.trim() ? parseMoney(dcost.value) : null;
            if (c !== null && !(c > 0)) { err.textContent = 'Bitte einen gültigen Preis je Stück eingeben.'; return; }
            send({ type: SUP_TYPE.Delivery, articleId: a.id, quantity: q, purchasePrice: c, note: note.value }, err, btn);
          }
        }, field('Gelieferte Stückzahl', qty),
          field('Dein Preis je Stück für diese Lieferung (€)', dcost, 'Kann sich von Lieferung zu Lieferung unterscheiden.'),
          field('Notiz', note), err, h('div', { class: 'actions' }, btn));
      } else {
        const cost = h('input', { type: 'text', inputmode: 'decimal', value: moneyInput(a.purchasePrice), 'aria-label': 'Neuer Preis' });
        const note = h('input', { type: 'text', maxlength: '200', placeholder: 'optional, z. B. Grund' });
        const btn = h('button', { class: 'btn primary', type: 'submit' }, 'Preis vorschlagen');
        form = h('form', {
          class: 'formgrid', onsubmit: (e) => {
            e.preventDefault();
            const p = parseMoney(cost.value);
            if (!(p > 0)) { err.textContent = 'Bitte einen gültigen Preis eingeben.'; return; }
            send({ type: SUP_TYPE.PriceChange, articleId: a.id, purchasePrice: p, note: note.value }, err, btn);
          }
        }, field('Dein neuer Preis je Stück (€)', cost), field('Notiz', note), err, h('div', { class: 'actions' }, btn));
      }
      slot.replaceChildren(form);
      const first = form.querySelector('input'); if (first) first.focus();
    };
    return h('div', { class: 'panel suparticle' },
      h('div', { class: 'ohead' },
        h('div', {}, h('strong', {}, a.name), ' ', !a.isActive && h('span', { class: 'tag' }, 'inaktiv'),
          h('div', { class: 'muted small' }, `${a.category} · Bestand ${a.stock} · Verkauf ${eur.format(a.currentPrice)}`)),
        h('div', { class: 'supprice' }, h('span', { class: 'muted small' }, 'Dein Preis'),
          h('strong', {}, a.purchasePrice != null ? eur.format(a.purchasePrice) : '–'))),
      h('div', { class: 'actions' },
        h('button', { class: 'btn small', type: 'button', onclick: () => open('delivery') }, '📦 Lieferung melden'),
        h('button', { class: 'btn small', type: 'button', onclick: () => open('price') }, '💶 Preis ändern')),
      slot);
  };

  // ---- neuen Artikel anbieten ----
  const newErr = h('p', { class: 'error', role: 'alert' });
  const nName = h('input', { type: 'text', maxlength: '80', required: true });
  const nCat = selectBox((state.categories || []).map((c) => [c.id, c.name]), state.categories && state.categories[0] && state.categories[0].id);
  const nCost = h('input', { type: 'text', inputmode: 'decimal', placeholder: 'z. B. 0,80', required: true });
  const nPrice = h('input', { type: 'text', inputmode: 'decimal', placeholder: 'z. B. 1,20' });
  const nQty = h('input', { type: 'number', min: '0', step: '1', value: '0' });
  const nNote = h('input', { type: 'text', maxlength: '200', placeholder: 'optional' });
  const nBtn = h('button', { class: 'btn primary', type: 'submit' }, 'Artikel anbieten');
  const newForm = h('form', {
    class: 'formgrid', onsubmit: (e) => {
      e.preventDefault();
      const cost = parseMoney(nCost.value), price = parseMoney(nPrice.value), qty = parseWhole(nQty.value || '0');
      if (!nName.value.trim()) { newErr.textContent = 'Bitte einen Namen eingeben.'; return; }
      if (!(cost > 0)) { newErr.textContent = 'Bitte deinen Preis je Stück eingeben.'; return; }
      if (!(price > 0)) { newErr.textContent = 'Bitte einen Verkaufspreis vorschlagen.'; return; }
      if (Number.isNaN(qty) || qty < 0) { newErr.textContent = 'Bitte eine gültige Stückzahl eingeben.'; return; }
      send({ type: SUP_TYPE.NewArticle, name: nName.value.trim(), categoryId: Number(nCat.value),
        purchasePrice: cost, suggestedPrice: price, quantity: qty, note: nNote.value }, newErr, nBtn);
    }
  },
    field('Name', nName), field('Kategorie', nCat),
    field('Dein Preis je Stück (€)', nCost, 'Das bekommst du pro Stück.'),
    field('Vorschlag Verkaufspreis (€)', nPrice, 'Der Kiosk entscheidet endgültig.'),
    field('Erste Lieferung (Stück)', nQty), field('Notiz', nNote),
    newErr, h('div', { class: 'actions' }, nBtn));

  // ---- Meldungen ----
  const reqRows = o.requests.map((r) => h('tr', {},
    h('td', { class: 'nowrap' }, fmtDate(r.createdAt)),
    h('td', {}, REQ_TYPE[r.type] || r.type),
    h('td', {}, supplierRequestText(r), r.note && h('div', { class: 'muted small' }, `„${r.note}“`)),
    h('td', {}, reqStatusTag(r.status), r.decisionNote && h('div', { class: 'muted small' }, r.decisionNote)),
    h('td', {}, r.status === 'Pending' && h('button', {
      class: 'btn small', type: 'button', onclick: async () => {
        if (!window.confirm('Meldung zurückziehen?')) return;
        try { await api(`/supplier/requests/${r.id}/withdraw`, 'POST'); toast('Zurückgezogen.'); viewSupplier(); }
        catch (ex) { report(ex); }
      }
    }, 'Zurückziehen'))));

  const payRows = o.payables.map((p) => h('tr', { class: p.isPaid ? 'done' : '' },
    h('td', { class: 'nowrap' }, fmtDate(p.createdAt)),
    h('td', {}, p.description, h('div', { class: 'muted small' }, `${p.quantity} × ${eur.format(p.unitCost)}`)),
    h('td', { class: 'num' }, eur.format(p.amount)),
    h('td', {}, p.isPaid ? h('span', { class: 'tag ok' }, `bezahlt ${fmtDate(p.paidAt)}`) : h('span', { class: 'tag warn' }, 'offen'))));

  main.replaceChildren(h('div', { class: 'stack' },
    h('div', { class: 'headrow' }, h('h2', {}, '🚚 Lieferant')),
    h('p', { class: 'muted small' }, 'Hier meldest du Lieferungen, Preisänderungen und neue Artikel. '
      + 'Alles wird erst nach Genehmigung durch den Kiosk wirksam.'),
    h('div', { class: 'kpis' },
      h('div', { class: 'panel kpi' }, h('span', { class: 'muted small' }, 'Bekommst du noch'), h('strong', {}, eur.format(o.openAmount))),
      h('div', { class: 'panel kpi' }, h('span', { class: 'muted small' }, 'Schon bezahlt'), h('strong', {}, eur.format(o.paidAmount))),
      h('div', { class: 'panel kpi' }, h('span', { class: 'muted small' }, 'Wartet auf Genehmigung'), h('strong', {}, String(pending.length)))),
    h('h3', {}, 'Meine Artikel'),
    o.articles.length ? h('div', { class: 'supgrid' }, o.articles.map(articleRow))
      : h('p', { class: 'muted' }, 'Noch keine Artikel. Biete unten deinen ersten Artikel an.'),
    h('details', { class: 'panel', open: o.articles.length === 0 }, h('summary', {}, '➕ Neuen Artikel anbieten'), newForm),
    h('h3', {}, 'Meine Meldungen'),
    table(['Datum', 'Art', 'Inhalt', 'Status', ''], reqRows),
    h('h3', {}, 'Abrechnung'),
    table(['Datum', 'Lieferung', 'Betrag', 'Status'], payRows)));
}

function supplierRequestText(r) {
  if (r.type === 'NewArticle')
    return `${r.articleName} · ${r.quantity || 0} Stück · dein Preis ${eur.format(r.purchasePrice)} · VK-Vorschlag ${eur.format(r.suggestedPrice)}`;
  if (r.type === 'PriceChange') return `${r.articleName} · neuer Preis ${eur.format(r.purchasePrice)}`;
  return `${r.articleName} · ${r.quantity} Stück${r.purchasePrice != null ? ` à ${eur.format(r.purchasePrice)}` : ''}`;
}
