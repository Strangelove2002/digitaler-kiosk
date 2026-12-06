'use strict';
// =====================================================================
// Treffpunkt: Neuigkeiten, Geburtstage, Gemeinschaftsziele, Pinnwand, Umfragen,
// Pong-Bestenliste, Profile mit Abzeichen, „Einen ausgeben“ und Nachrichten (Glocke).
// =====================================================================

// Breite per CSSOM setzen (style-Attribute sind durch die CSP gesperrt)
const widthEl = (el, pct) => { el.style.width = `${pct}%`; return el; };
const nameOf = (x) => x.name;
// Ohne Profile (ausgeschaltet) sind Namen und Bilder nicht anklickbar
const personLink = (p) => feat('profiles')
  ? h('button', { class: 'namelink', type: 'button', onclick: () => openProfile(p.userId) }, p.name)
  : h('strong', {}, p.name);
const personAvatar = (p, size) => feat('profiles')
  ? h('button', { class: 'avatarlink', type: 'button', 'aria-label': `Profil von ${p.name}`, onclick: () => openProfile(p.userId) }, raterAvatar(p, size))
  : raterAvatar(p, size);
const ago = (iso) => {
  const s = (Date.now() - new Date(iso).getTime()) / 1000;
  if (s < 60) return 'gerade eben';
  if (s < 3600) return `vor ${Math.floor(s / 60)} Min.`;
  if (s < 86400) return `vor ${Math.floor(s / 3600)} Std.`;
  if (s < 7 * 86400) return `vor ${Math.floor(s / 86400)} ${Math.floor(s / 86400) === 1 ? 'Tag' : 'Tagen'}`;
  return fmtDate(iso);
};

// ---------- Glocke ----------
function bellButton(extra) {
  return h('button', { class: 'bellbtn' + (extra || ''), type: 'button', 'aria-label': 'Nachrichten', title: 'Nachrichten', onclick: openNotifications },
    '🔔', h('span', { class: 'bellcount', hidden: true }));
}
async function refreshBell() {
  try {
    const { unread } = await api('/notifications/count');
    document.querySelectorAll('.bellcount').forEach((b) => { b.textContent = String(unread); b.hidden = unread === 0; });
    document.querySelectorAll('.bellbtn').forEach((b) => b.setAttribute('aria-label', unread ? `Nachrichten, ${unread} neu` : 'Nachrichten'));
  } catch { /* nur Hinweis */ }
}
async function openNotifications() {
  let list;
  try { list = await api('/notifications'); } catch (e) { return report(e); }
  openModal('Nachrichten', list.length
    ? h('ul', { class: 'notelist' }, list.map((n) => h('li', { class: n.read ? '' : 'unread' },
      h('p', {}, n.text), h('span', { class: 'muted small' }, ago(n.createdAt)))))
    : h('p', { class: 'muted' }, 'Keine Nachrichten. Hier erfährst du z. B., wenn dir jemand etwas ausgibt oder dein Wunsch erfüllt ist.'));
  if (list.some((n) => !n.read)) { try { await api('/notifications/read', 'POST'); } catch { /* egal */ } refreshBell(); }
}

// ---------- Einen ausgeben ----------
async function openGift(pre = {}) {
  let people, articles;
  try { [people, articles] = await Promise.all([api('/people'), api('/articles')]); } catch (e) { return report(e); }
  articles = articles.filter((a) => a.stock > 0);
  if (!people.length) return toast('Es gibt noch niemanden, dem du etwas ausgeben kannst.');
  const to = selectBox([['', 'Bitte wählen …'], ...people.map((p) => [p.userId, p.name])], pre.toUserId ?? '');
  const art = selectBox(articles.map((a) => [a.id, `${a.name} – ${eur.format(a.onSale ? a.salePrice : a.price)}`]),
    pre.articleId ?? (articles[0] && articles[0].id));
  const qty = h('input', { type: 'number', min: '1', max: '10', step: '1', value: '1' });
  const msg = h('input', { type: 'text', maxlength: '200', placeholder: 'optional, z. B. Danke für die Hilfe!' });
  const pub = h('input', { type: 'checkbox' });
  const sum = h('p', { class: 'packcalc' });
  const err = h('p', { class: 'error', role: 'alert' });
  const calc = () => {
    const a = articles.find((x) => String(x.id) === String(art.value));
    const n = parseWhole(qty.value);
    sum.textContent = a && n > 0 ? `Du zahlst ${eur.format((a.onSale ? a.salePrice : a.price) * n)} (kommt zu deinen offenen Zahlungen).` : '';
  };
  art.addEventListener('change', calc); qty.addEventListener('input', calc); calc();
  const btn = h('button', { class: 'btn primary', type: 'submit' }, '🎁 Ausgeben');
  const form = h('form', {
    class: 'stack', onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      if (!to.value) { err.textContent = 'Wem möchtest du etwas ausgeben?'; return; }
      btn.disabled = true;
      try {
        await api('/gifts', 'POST', { toUserId: Number(to.value), articleId: Number(art.value), quantity: parseWhole(qty.value),
          message: msg.value, showPublic: pub.checked });
        closeModal();
        toast('🎁 Ausgegeben! Die Person bekommt eine Nachricht.');
        refreshDebt();
        if (state.view === 'catalog') { try { await loadCatalog(); renderGrid(); } catch { /* egal */ } }
      } catch (ex) { errText(err, ex); btn.disabled = false; }
    }
  },
    h('div', { class: 'formgrid' }, field('Für', to), field('Was', art), field('Anzahl', qty), field('Nachricht', msg)),
    h('label', { class: 'check' }, pub, ' In den Neuigkeiten zeigen („… hat … ausgegeben“)'),
    sum, err, h('div', { class: 'actions' }, btn));
  openModal('🎁 Einen ausgeben', h('p', { class: 'hint' }, 'Die Person holt es sich am Kiosk ab. Bezahlt wird über dein Konto.'), form);
}

// ---------- Profil ----------
async function openProfile(userId) {
  let p;
  try { p = await api(`/users/${userId}/profile`); } catch (e) { return report(e); }
  const badges = p.badges.length
    ? h('ul', { class: 'badges' }, p.badges.map((b) => h('li', { title: b.description }, h('span', { class: 'bicon', 'aria-hidden': 'true' }, b.icon),
      h('span', {}, h('strong', {}, b.title), h('span', { class: 'muted small' }, b.description)))))
    : h('p', { class: 'muted small' }, p.isPublic || p.isSelf ? 'Noch keine Abzeichen.' : 'Abzeichen sind nicht öffentlich.');
  openModal(p.isSelf ? 'Dein Profil' : `Profil: ${p.name}`,
    h('div', { class: 'profilehead' }, raterAvatar({ userId: p.userId, name: p.name, avatarVersion: p.avatarVersion }, 'lg'),
      h('div', {}, h('h3', {}, p.name),
        p.birthday && h('div', { class: 'muted' }, `🎂 ${p.birthday}`),
        p.favorite && h('div', {}, `❤️ Lieblingsprodukt: ${p.favorite}`))),
    h('h4', {}, 'Abzeichen'), badges,
    p.ratings.length > 0 && [h('h4', {}, 'Letzte Bewertungen'), h('ul', { class: 'plain' }, p.ratings.map((r) =>
      h('li', {}, h('span', { class: 'stars' }, starText(r.stars)), ` ${r.article}`, r.comment && h('span', { class: 'muted' }, ` – „${r.comment}“`))))],
    !p.isSelf && feat('gifts') && h('div', { class: 'actions' }, h('button', { class: 'btn', type: 'button', onclick: () => openGift({ toUserId: p.userId }) }, '🎁 Etwas ausgeben')),
    p.isSelf && h('p', { class: 'hint' }, p.isPublic ? 'Dein Profil ist öffentlich.' : 'Abzeichen und Lieblingsprodukt sind nur für dich sichtbar.',
      ' Ändern unter „Einstellungen“.'));
}

// ---------- Treffpunkt ----------
async function viewCommunity() {
  const tabs = [['news', 'Neuigkeiten', feat('news') || feat('goals') || feat('birthdays')], ['board', 'Pinnwand', feat('board')],
    ['polls', 'Umfragen', feat('polls')], ['pong', '🏓 Pong', feat('pongBoard')]].filter((t) => t[2]);
  if (!tabs.some((t) => t[0] === state.commTab)) state.commTab = tabs.length ? tabs[0][0] : 'news';
  const tab = (k, label) => h('button', { class: 'chip' + (state.commTab === k ? ' active' : ''), type: 'button',
    onclick: () => { state.commTab = k; viewCommunity(); } }, label);
  const body = h('div', { class: 'stack' }, h('p', { class: 'muted' }, 'Lädt …'));
  $('main').replaceChildren(h('div', { class: 'stack' },
    h('div', { class: 'headrow' }, h('h2', {}, '🤝 Treffpunkt'),
      feat('gifts') && h('button', { class: 'btn', type: 'button', onclick: () => openGift() }, '🎁 Jemandem etwas ausgeben')),
    tabs.length > 1 && h('div', { class: 'chips' }, tabs.map(([k, label]) => tab(k, label))),
    body));
  if (!tabs.length) { body.replaceChildren(h('p', { class: 'muted' }, 'Hier gibt es gerade nichts. 🙂')); return; }
  try {
    const t = state.commTab;
    body.replaceChildren(...[].concat(t === 'board' ? await boardView() : t === 'polls' ? await pollsView()
      : t === 'pong' ? await pongView() : await newsView()));
  } catch (e) { report(e); }
}

function birthdayBanner(list) {
  return list.length > 0 && h('section', { class: 'panel bday' }, list.map((b) => h('div', { class: 'bdayrow' },
    personAvatar(b, 'sm'), h('span', {}, '🎂 Heute hat ', personLink(b), ' Geburtstag!'),
    b.userId === state.me.id ? h('span', {}, '🥳 Alles Gute!') : !feat('gifts') ? null
      : h('button', { class: 'btn small', type: 'button', onclick: () => openGift({ toUserId: b.userId }) }, '🎁 Etwas ausgeben')
    )));
}

function goalCard(g) {
  const pct = Math.min(100, Math.round((g.progress / g.target) * 100));
  return h('section', { class: 'panel goal' + (g.reached ? ' reached' : '') },
    h('div', { class: 'ohead' }, h('strong', {}, `🎯 ${g.title}`),
      h('span', { class: 'muted small' }, g.ended ? 'beendet' : `bis ${fmtDate(new Date(new Date(g.end).getTime() - 1).toISOString())}`)),
    h('div', { class: 'progress', role: 'progressbar', 'aria-valuemin': '0', 'aria-valuemax': String(g.target), 'aria-valuenow': String(g.progress),
      'aria-label': `${g.progress} von ${g.target}` }, widthEl(h('div', { class: 'bar' }), pct)),
    h('p', { class: 'small' }, `${g.progress} von ${g.target} Stück${g.category ? ` aus „${g.category}“` : ''} · `,
      g.reached ? h('strong', {}, `🎉 Geschafft: ${g.reward}`) : `Belohnung: ${g.reward}`),
    state.me.role === 'Admin' && h('button', {
      class: 'btn small ghost', type: 'button', onclick: async () => {
        if (!window.confirm(`Ziel „${g.title}“ löschen?`)) return;
        try { await api(`/admin/community/goals/${g.id}/delete`, 'POST'); toast('Ziel gelöscht.'); viewCommunity(); } catch (e) { report(e); }
      }
    }, 'Löschen'));
}

function goalForm() {
  const err = h('p', { class: 'error', role: 'alert' });
  const today = new Date(); const iso = (d) => d.toISOString().slice(0, 10);
  const end = new Date(today.getFullYear(), today.getMonth() + 1, 0);
  const title = h('input', { type: 'text', maxlength: '100', placeholder: 'z. B. 200 Getränke im Dezember' });
  const reward = h('input', { type: 'text', maxlength: '200', placeholder: 'z. B. Freitag Eis für alle' });
  const target = h('input', { type: 'number', min: '1', step: '1', value: '100' });
  const cat = selectBox([['', 'Alle Artikel'], ...(state.categories || []).map((c) => [c.id, c.name])], '');
  const from = h('input', { type: 'date', value: iso(today) });
  const to = h('input', { type: 'date', value: iso(end) });
  return h('details', { class: 'panel' }, h('summary', {}, '➕ Neues Gemeinschaftsziel'),
    h('form', {
      class: 'stack', onsubmit: async (e) => {
        e.preventDefault(); err.textContent = '';
        try {
          await api('/admin/community/goals', 'POST', { title: title.value, reward: reward.value, target: parseWhole(target.value),
            categoryId: cat.value ? Number(cat.value) : null, start: from.value, end: to.value });
          toast('Ziel angelegt. 🎯'); viewCommunity();
        } catch (ex) { errText(err, ex); }
      }
    }, h('div', { class: 'formgrid' }, field('Titel', title), field('Belohnung', reward), field('Ziel (verkaufte Stück)', target),
      field('Zählt nur', cat), field('Von', from), field('Bis einschließlich', to)), err,
    h('div', { class: 'actions' }, h('button', { class: 'btn primary', type: 'submit' }, 'Ziel anlegen'))));
}

async function newsView() {
  const d = await api('/community');
  const acts = d.activities.length
    ? h('ul', { class: 'feed' }, d.activities.map((a) => h('li', {}, h('span', {}, a.text), h('span', { class: 'muted small' }, ago(a.createdAt)))))
    : h('p', { class: 'muted' }, 'Noch nichts passiert. Bewerte etwas, wünsch dir was oder gib jemandem einen aus!');
  return [birthdayBanner(d.birthdays), ...d.goals.map(goalCard), state.me.role === 'Admin' && feat('goals') && goalForm(),
    feat('news') && h('h3', {}, 'Neuigkeiten'), feat('news') && acts].filter(Boolean);
}

async function boardView() {
  const posts = await api('/posts');
  const err = h('p', { class: 'error', role: 'alert' });
  const text = h('textarea', { maxlength: '280', rows: '2', placeholder: 'z. B. Kuchen im Pausenraum 🍰' });
  const count = h('span', { class: 'muted small' }, '0/280');
  text.addEventListener('input', () => { count.textContent = `${text.value.length}/280`; });
  const form = h('form', {
    class: 'panel ratingform', onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      try { await api('/posts', 'POST', { text: text.value }); viewCommunity(); } catch (ex) { errText(err, ex); }
    }
  }, h('label', {}, 'Neuer Beitrag', text), h('div', { class: 'ohead' }, count,
    h('button', { class: 'btn primary', type: 'submit' }, 'Posten')), err);
  const react = async (p, r) => {
    try { await api(`/posts/${p.id}/react`, 'POST', { emoji: r.emoji, value: !r.mine }); viewCommunity(); } catch (e) { report(e); }
  };
  const list = posts.length ? h('div', { class: 'wishlist' }, posts.map((p) => h('article', { class: 'panel post' },
    personAvatar(p, 'sm'),
    h('div', { class: 'wishbody' },
      h('div', { class: 'wishhead' }, personLink(p), h('span', { class: 'muted small' }, ago(p.createdAt))),
      h('p', { class: 'rcomment' }, p.text),
      h('div', { class: 'reactions' }, p.reactions.map((r) => h('button', {
        class: 'reactbtn' + (r.mine ? ' on' : ''), type: 'button', 'aria-pressed': String(r.mine),
        'aria-label': `${r.emoji} ${r.count}`, onclick: () => react(p, r)
      }, r.emoji, r.count > 0 ? ` ${r.count}` : '')),
        (p.isMine || state.me.role === 'Admin') && h('button', {
          class: 'btn small ghost', type: 'button', onclick: async () => {
            if (!window.confirm('Beitrag löschen?')) return;
            try { await api(`/posts/${p.id}/delete`, 'POST'); viewCommunity(); } catch (e) { report(e); }
          }
        }, 'Löschen'))))))
    : h('p', { class: 'muted' }, 'Die Pinnwand ist noch leer.');
  return [form, list];
}

async function pollsView() {
  const polls = await api('/polls');
  const isAdmin = state.me.role === 'Admin';
  const vote = async (p, o) => {
    try { await api(`/polls/${p.id}/vote`, 'POST', { optionId: o.id }); viewCommunity(); } catch (e) { report(e); }
  };
  const pollCard = (p) => {
    const showResults = p.myOptionId != null || p.closed;
    return h('section', { class: 'panel poll' + (p.closed ? ' done' : '') },
      h('div', { class: 'ohead' }, h('strong', {}, `🗳️ ${p.question}`),
        h('span', { class: 'muted small' }, p.closed ? `beendet · ${p.total} Stimmen` : `${p.total} ${p.total === 1 ? 'Stimme' : 'Stimmen'}`)),
      h('div', { class: 'pollopts', role: 'group', 'aria-label': p.question }, p.options.map((o) => {
        const pct = p.total ? Math.round((o.votes / p.total) * 100) : 0;
        return h('button', {
          class: 'pollopt' + (p.myOptionId === o.id ? ' mine' : ''), type: 'button', disabled: p.closed,
          'aria-pressed': String(p.myOptionId === o.id), onclick: () => vote(p, o)
        },
          showResults && widthEl(h('span', { class: 'pollbar' }), pct),
          h('span', { class: 'polltext' }, p.myOptionId === o.id ? `✓ ${o.text}` : o.text),
          showResults && h('span', { class: 'pollpct' }, `${pct} %`));
      })),
      h('p', { class: 'muted small' }, p.closed ? '' : p.myOptionId != null ? 'Du kannst deine Stimme noch ändern. Abstimmungen sind geheim.' : 'Tippe auf eine Antwort. Wer wie abstimmt, sieht niemand.'),
      isAdmin && h('div', { class: 'actions' },
        h('button', { class: 'btn small', type: 'button', onclick: async () => {
          try { await api(`/admin/community/polls/${p.id}/close`, 'POST', { value: !p.closed }); viewCommunity(); } catch (e) { report(e); }
        } }, p.closed ? 'Wieder öffnen' : 'Beenden'),
        h('button', { class: 'btn small ghost', type: 'button', onclick: async () => {
          if (!window.confirm('Umfrage löschen?')) return;
          try { await api(`/admin/community/polls/${p.id}/delete`, 'POST'); viewCommunity(); } catch (e) { report(e); }
        } }, 'Löschen')));
  };
  let form = null;
  if (isAdmin) {
    const err = h('p', { class: 'error', role: 'alert' });
    const q = h('input', { type: 'text', maxlength: '200', placeholder: 'z. B. Welche Chipssorte als Nächstes?' });
    const opts = h('textarea', { rows: '4', placeholder: 'Eine Antwort pro Zeile\nPaprika\nSalz\nSour Cream' });
    form = h('details', { class: 'panel' }, h('summary', {}, '➕ Neue Umfrage'), h('form', {
      class: 'stack ratingform', onsubmit: async (e) => {
        e.preventDefault(); err.textContent = '';
        try { await api('/admin/community/polls', 'POST', { question: q.value, options: opts.value.split('\n') }); toast('Umfrage gestartet.'); viewCommunity(); }
        catch (ex) { errText(err, ex); }
      }
    }, h('label', {}, 'Frage', q), h('label', {}, 'Antworten (2–8, eine pro Zeile)', opts), err,
      h('div', { class: 'actions' }, h('button', { class: 'btn primary', type: 'submit' }, 'Umfrage starten'))));
  }
  return [form, polls.length ? polls.map(pollCard) : h('p', { class: 'muted' }, 'Gerade gibt es keine Umfragen.')].flat().filter(Boolean);
}

async function pongView() {
  const lb = await api('/pong/leaderboard');
  return [
    h('section', { class: 'panel' }, h('p', {}, 'Wer schlägt den Computer? Nach jedem Spiel kannst du dein Ergebnis eintragen.'),
      h('button', { class: 'btn primary', type: 'button', onclick: () => openPong() }, '🏓 Jetzt spielen')),
    lb.length ? table(['#', 'Name', 'Siege', 'Spiele', 'Bester Sieg'], lb.map((e, i) => h('tr', {},
      h('td', { class: 'num' }, i < 3 ? ['🥇', '🥈', '🥉'][i] : String(i + 1)),
      h('td', {}, h('span', { class: 'lastrater' }, personAvatar(e, 'xs'), personLink(e))),
      h('td', { class: 'num' }, e.wins), h('td', { class: 'num' }, e.games),
      h('td', { class: 'num' }, e.bestMargin > 0 ? `7:${7 - e.bestMargin}` : '–'))))
      : h('p', { class: 'muted' }, 'Noch keine Ergebnisse – sei die oder der Erste!')];
}

/** Ergebnis aus dem Pong-Spiel freiwillig eintragen. */
async function savePongResult(points, cpuPoints) {
  try { await api('/pong/results', 'POST', { points, cpuPoints }); toast('Ergebnis eingetragen! 🏓'); return true; }
  catch (e) { report(e); return false; }
}

// ---------- Shop-Startseite: Geburtstage und Ziele kompakt ----------
async function communityStrip() {
  try {
    const d = await api('/community');
    const goals = d.goals.filter((g) => !g.ended);
    if (!d.birthdays.length && !goals.length) return null;
    return h('div', { class: 'stack commstrip' }, birthdayBanner(d.birthdays), ...goals.map(goalCard).map((el) => {
      el.querySelectorAll('button.ghost').forEach((b) => b.remove()); return el;
    }));
  } catch { return null; }
}

// ---------- Einstellungen: Profil ----------
async function profileSettings() {
  if (!feat('birthdays') && !feat('profiles')) return null;
  let p;
  try { p = await api(`/users/${state.me.id}/profile`); } catch { return h('div'); }
  const s = p.settings || {};
  const days = [['', '–'], ...Array.from({ length: 31 }, (_, i) => [i + 1, String(i + 1)])];
  const months = [['', '–'], ...['Januar', 'Februar', 'März', 'April', 'Mai', 'Juni', 'Juli', 'August', 'September', 'Oktober', 'November', 'Dezember']
    .map((m, i) => [i + 1, m])];
  const day = selectBox(days, s.birthDay ?? ''), month = selectBox(months, s.birthMonth ?? '');
  const arts = state.known ? [...state.known.values()] : [];
  const fav = selectBox([['', '– keins –'], ...arts.sort((a, b) => a.name.localeCompare(b.name, 'de')).map((a) => [a.id, a.name])], s.favoriteArticleId ?? '');
  const pub = h('input', { type: 'checkbox' }); pub.checked = !!p.isPublic;
  const err = h('p', { class: 'error', role: 'alert' });
  return h('section', { class: 'panel' }, h('h3', {}, 'Profil & Geburtstag'),
    h('div', { class: 'formgrid' }, feat('birthdays') && [field('Geburtstag: Tag', day), field('Monat', month)],
      feat('profiles') && field('Lieblingsprodukt', fav)),
    feat('birthdays') && h('span', { class: 'hint' }, 'Freiwillig. Dein Geburtstag (ohne Jahr) wird am Tag im Treffpunkt angezeigt, damit andere gratulieren können.'),
    feat('profiles') && h('label', { class: 'check' }, pub, ' Abzeichen und Lieblingsprodukt in meinem Profil für andere zeigen'),
    err,
    h('div', { class: 'actions' },
      h('button', { class: 'btn primary', type: 'button', onclick: async () => {
        err.textContent = '';
        try {
          await api('/settings/profile', 'POST', { birthDay: day.value ? Number(day.value) : null, birthMonth: month.value ? Number(month.value) : null,
            publicProfile: pub.checked, favoriteArticleId: fav.value ? Number(fav.value) : null });
          toast('Profil gespeichert.');
        } catch (ex) { errText(err, ex); }
      } }, 'Speichern'),
      feat('profiles') && h('button', { class: 'btn', type: 'button', onclick: () => openProfile(state.me.id) }, 'Mein Profil ansehen')));
}
