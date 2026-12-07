'use strict';
// =====================================================================
// Bewertungen (Sterne + Kurztext) und Datenschutzerklärung
// =====================================================================

const starText = (n) => '★'.repeat(Math.round(n)) + '☆'.repeat(5 - Math.round(n));
const fmtAvg = (x) => x.toLocaleString('de-DE', { minimumFractionDigits: 1, maximumFractionDigits: 1 });

/** Profilbild eines Bewerters (oder Initialen, wenn keins hochgeladen ist). */
function raterAvatar(r, size) {
  const who = { username: r.name, displayName: r.name };
  if (!r.avatarVersion) return initialsAvatar(who, size);
  return h('img', {
    class: `avatar ${size}`, alt: '', loading: 'lazy',
    src: `/api/users/${encodeURIComponent(r.userId)}/avatar?v=${encodeURIComponent(r.avatarVersion)}`,
    onerror: (e) => e.target.replaceWith(initialsAvatar(who, size))
  });
}

/** Zeile auf der Artikelkarte: Durchschnitt, Anzahl und wer zuletzt bewertet hat. */
function ratingRow(a) {
  if (typeof feat === 'function' && !feat('ratings')) return null;
  const label = a.ratingCount
    ? `${fmtAvg(a.ratingAvg)} von 5 Sternen, ${a.ratingCount} Bewertungen. Zuletzt bewertet von ${a.lastRater ? a.lastRater.name : ''}`
    : 'Noch keine Bewertungen';
  return h('button', { class: 'ratingrow', type: 'button', 'aria-label': label + ' – anzeigen', title: label,
    onclick: () => openRatings(a.id, a.name) },
    a.ratingCount
      ? [h('span', { class: 'stars', 'aria-hidden': 'true' }, starText(a.ratingAvg)),
        h('span', { class: 'small' }, `${fmtAvg(a.ratingAvg)} (${a.ratingCount})`),
        a.lastRater && h('span', { class: 'lastrater' }, raterAvatar(a.lastRater, 'xs'),
          h('span', { class: 'muted small' }, a.lastRater.name))]
      : h('span', { class: 'muted small' }, '☆ Noch keine Bewertung'));
}

// ---------- Dialog ----------
function openModal(title, ...content) {
  closeModal();
  const prev = document.activeElement;
  const close = () => { overlay.remove(); document.removeEventListener('keydown', onKey); if (prev && prev.focus) prev.focus(); };
  const onKey = (e) => { if (e.key === 'Escape') close(); };
  const box = h('div', { class: 'modalbox', role: 'dialog', 'aria-modal': 'true', 'aria-label': title },
    h('div', { class: 'ponghead' }, h('h2', {}, title),
      h('button', { class: 'btn ghost', type: 'button', 'aria-label': 'Schließen', onclick: () => close() }, '✕')),
    ...content);
  const overlay = h('div', { class: 'modal', id: 'modal', onclick: (e) => { if (e.target === overlay) close(); } }, box);
  overlay.close = close;
  document.addEventListener('keydown', onKey);
  document.body.append(overlay);
  const f = box.querySelector('button:not([aria-label="Schließen"]), textarea, input'); (f || box.querySelector('button')).focus();
  return overlay;
}
function closeModal() { const m = $('modal'); if (m) m.close(); }

/** Bewertungen eines Artikels anzeigen; wer ihn gekauft hat, kann hier (neu) bewerten. */
async function openRatings(articleId, name) {
  let d;
  try { d = await api(`/articles/${articleId}/ratings`); } catch (e) { return report(e); }
  const list = d.ratings.length
    ? h('ul', { class: 'ratinglist' }, d.ratings.map((r) => h('li', {},
      raterAvatar(r, 'sm'),
      h('div', {},
        h('div', {}, typeof personLink === 'function' ? personLink(r) : h('strong', {}, r.name), r.isOwn && h('span', { class: 'tag' }, 'du'),
          h('span', { class: 'stars', 'aria-label': `${r.stars} von 5 Sternen` }, starText(r.stars))),
        r.comment && h('p', { class: 'rcomment' }, r.comment),
        h('div', { class: 'muted small' }, fmtDate(r.date)),
        state.me.role === 'Admin' && !r.isOwn && h('button', {
          class: 'btn small ghost', type: 'button', onclick: async () => {
            if (!window.confirm(`Bewertung von ${r.name} löschen?`)) return;
            try { await api(`/admin/ratings/${r.id}/delete`, 'POST'); toast('Bewertung gelöscht.'); refreshAfterRating(articleId, name); }
            catch (e) { report(e); }
          }
        }, 'Löschen')))))
    : h('p', { class: 'muted' }, 'Noch keine Bewertungen.');

  const head = d.count
    ? h('p', { class: 'ratingavg' }, h('span', { class: 'stars big', 'aria-hidden': 'true' }, starText(d.average)),
      ` ${fmtAvg(d.average)} von 5 · ${d.count} ${d.count === 1 ? 'Bewertung' : 'Bewertungen'}`)
    : null;

  openModal(`Bewertungen: ${name}`, head,
    d.canRate ? ratingForm(articleId, name, d.own)
      : h('p', { class: 'hint' }, 'Bewerten kannst du, sobald du den Artikel gekauft hast.'),
    list);
}

function ratingForm(articleId, name, own) {
  let stars = own ? own.stars : 0;
  const err = h('p', { class: 'error', role: 'alert' });
  const comment = h('textarea', { maxlength: '300', rows: '2', placeholder: 'Optional: Was hat dir gefallen?' });
  comment.value = own && own.comment ? own.comment : '';
  const btns = [1, 2, 3, 4, 5].map((n) => h('button', {
    type: 'button', class: 'starbtn', role: 'radio', 'aria-label': `${n} ${n === 1 ? 'Stern' : 'Sterne'}`,
    onclick: () => { stars = n; paint(); }
  }, '★'));
  const paint = () => btns.forEach((b, i) => { b.classList.toggle('on', i < stars); b.setAttribute('aria-checked', String(i + 1 === stars)); });
  paint();
  return h('form', {
    class: 'ratingform', onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      if (!stars) { err.textContent = 'Bitte wähle 1 bis 5 Sterne.'; return; }
      try {
        await api(`/articles/${articleId}/rating`, 'POST', { stars, comment: comment.value });
        toast('Danke für deine Bewertung! ⭐');
        refreshAfterRating(articleId, name);
      } catch (ex) { errText(err, ex); }
    }
  },
    h('strong', {}, own ? 'Deine Bewertung' : 'Wie fandest du es?'),
    h('div', { class: 'starpick', role: 'radiogroup', 'aria-label': 'Sterne' }, btns),
    h('label', {}, 'Kommentar', comment),
    h('span', { class: 'hint' }, 'Andere sehen deine Bewertung mit deinem Namen und Profilbild.'),
    err,
    h('div', { class: 'actions' },
      h('button', { class: 'btn primary', type: 'submit' }, own ? 'Ändern' : 'Bewerten'),
      own && h('button', {
        class: 'btn', type: 'button', onclick: async () => {
          if (!window.confirm('Deine Bewertung löschen?')) return;
          try { await api(`/articles/${articleId}/rating/remove`, 'POST'); toast('Bewertung gelöscht.'); refreshAfterRating(articleId, name); }
          catch (ex) { errText(err, ex); }
        }
      }, 'Löschen')));
}

async function refreshAfterRating(articleId, name) {
  await openRatings(articleId, name);
  if (state.view === 'catalog' && typeof loadCatalog === 'function') { try { await loadCatalog(); renderGrid(); } catch { /* egal */ } }
  if (state.view === 'orders') viewOrders();
}

// ---------- Datenschutz ----------
/** Einfache, sichere Darstellung: „# “/„## “ Überschriften, „- “ Aufzählung, Leerzeile = Absatz, Links klickbar. */
function privacyContent(text) {
  const out = [];
  let list = null, para = [];
  const linkify = (line) => line.split(/(https:\/\/[^\s)]+)/g).map((part, i) =>
    i % 2 ? h('a', { href: part, target: '_blank', rel: 'noopener noreferrer' }, part) : part);
  const flush = () => {
    if (para.length) { out.push(h('p', {}, para.flatMap((l, i) => i ? [h('br'), ...linkify(l)] : linkify(l)))); para = []; }
    list = null;
  };
  for (const raw of String(text).split('\n')) {
    const line = raw.trimEnd();
    if (!line.trim()) { flush(); continue; }
    if (line.startsWith('## ')) { flush(); out.push(h('h3', {}, line.slice(3))); continue; }
    if (line.startsWith('# ')) { flush(); out.push(h('h2', {}, line.slice(2))); continue; }
    if (/^\s*- /.test(line)) {
      if (para.length) { const l = list; flush(); list = l; }
      if (!list) { list = h('ul', {}); out.push(list); }
      list.append(h('li', {}, linkify(line.replace(/^\s*- /, ''))));
      continue;
    }
    if (list) list = null;
    para.push(line);
  }
  flush();
  return h('article', { class: 'privacy' }, out);
}

async function viewPrivacy() {
  let d;
  try { d = await api('/privacy'); } catch (e) { return report(e); }
  $('main').replaceChildren(h('div', { class: 'stack narrowtext' },
    d.isTemplate && state.me && state.me.isOwner && h('p', { class: 'tag warn' },
      'Das ist noch die Vorlage. Bitte unter „Einstellungen“ → „Datenschutzerklärung“ deine Angaben eintragen.'),
    h('section', { class: 'panel' }, privacyContent(d.text))));
}

/** Öffentliche Ansicht (vor der Anmeldung). */
async function renderPrivacyPublic() {
  let d;
  try { d = await api('/privacy'); } catch (e) { d = { text: 'Die Datenschutzerklärung konnte nicht geladen werden.' }; }
  root.replaceChildren(h('div', { class: 'center' }, h('section', { class: 'panel narrowtext' },
    privacyContent(d.text),
    h('div', { class: 'actions' }, h('button', { class: 'btn primary', type: 'button', onclick: () => renderLogin() }, '← Zur Anmeldung')))));
}

/** Einstellungen: Editor für den Inhaber. */
async function privacyEditor() {
  const box = h('section', { class: 'panel' }, h('h3', {}, 'Datenschutzerklärung'));
  let d;
  try { d = await api('/privacy'); } catch { return box; }
  const area = h('textarea', { rows: '16', class: 'privacyedit', spellcheck: 'true', 'aria-label': 'Text der Datenschutzerklärung' });
  area.value = d.text;
  const err = h('p', { class: 'error', role: 'alert' });
  box.append(
    h('p', { class: 'hint' }, d.isTemplate
      ? '⚠ Noch die Vorlage: Ersetze alle Angaben in [eckigen Klammern] und prüfe den Text. Die Vorlage ist keine Rechtsberatung.'
      : `Zuletzt gespeichert: ${d.updatedAt ? fmtDate(d.updatedAt) : '–'}`),
    h('p', { class: 'hint' }, 'Formatierung: „# “ große Überschrift, „## “ Abschnitt, „- “ Aufzählung, Leerzeile = neuer Absatz.'),
    area, err,
    h('div', { class: 'actions' },
      h('button', {
        class: 'btn primary', type: 'button', onclick: async () => {
          err.textContent = '';
          try { await api('/admin/privacy', 'POST', { text: area.value }); toast('Datenschutzerklärung gespeichert.'); viewSettings(); }
          catch (ex) { errText(err, ex); }
        }
      }, 'Speichern'),
      h('button', { class: 'btn', type: 'button', onclick: () => show('privacy') }, 'Ansehen'),
      !d.isTemplate && h('button', {
        class: 'btn ghost', type: 'button', onclick: async () => {
          if (!window.confirm('Eigene Fassung löschen und wieder die Vorlage anzeigen?')) return;
          try { await api('/admin/privacy/reset', 'POST'); toast('Vorlage wiederhergestellt.'); viewSettings(); }
          catch (ex) { errText(err, ex); }
        }
      }, 'Vorlage wiederherstellen')));
  return box;
}
