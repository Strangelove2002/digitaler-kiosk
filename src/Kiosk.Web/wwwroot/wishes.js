'use strict';
// =====================================================================
// Wunschliste: Was soll es im Kiosk noch geben? Andere können Wünsche liken.
// =====================================================================

async function viewWishes() {
  let wishes;
  try { wishes = await api('/wishes'); } catch (e) { return report(e); }
  const isAdmin = state.me.role === 'Admin';
  const open = wishes.filter((w) => !w.isDone);
  const done = wishes.filter((w) => w.isDone);

  const err = h('p', { class: 'error', role: 'alert' });
  const name = h('input', { type: 'text', maxlength: '80', required: true, placeholder: 'z. B. Club Mate, Haribo Goldbären …' });
  const note = h('input', { type: 'text', maxlength: '300', placeholder: 'optional, z. B. Sorte oder Größe' });
  const btn = h('button', { class: 'btn primary', type: 'submit' }, 'Wunsch abgeben');
  const form = h('form', {
    class: 'panel wishform', onsubmit: async (e) => {
      e.preventDefault(); err.textContent = '';
      if (name.value.trim().length < 2) { err.textContent = 'Bitte gib an, was du dir wünschst.'; return; }
      btn.disabled = true;
      try { await api('/wishes', 'POST', { name: name.value, note: note.value }); toast('Wunsch eingetragen. 🌟'); viewWishes(); }
      catch (ex) { errText(err, ex); btn.disabled = false; }
    }
  },
    h('h3', {}, 'Was fehlt dir im Kiosk?'),
    h('div', { class: 'formgrid' }, field('Dein Wunsch', name), field('Notiz', note)),
    h('span', { class: 'hint' }, 'Andere sehen deinen Wunsch mit deinem Namen und Profilbild und können ihn liken.'),
    err, h('div', { class: 'actions' }, btn));

  const like = async (w, btnEl) => {
    btnEl.disabled = true;
    try {
      const r = await api(`/wishes/${w.id}/like`, 'POST', { value: !w.likedByMe });
      w.likedByMe = !w.likedByMe; w.likes = r.likes;
      btnEl.replaceWith(likeButton(w));
    } catch (e) { report(e); btnEl.disabled = false; }
  };
  const likeButton = (w) => {
    const b = h('button', {
      class: 'likebtn' + (w.likedByMe ? ' on' : ''), type: 'button', 'aria-pressed': String(!!w.likedByMe),
      disabled: w.isMine || w.isDone,
      title: w.isMine ? 'Dein eigener Wunsch' : w.likedByMe ? 'Like zurücknehmen' : 'Will ich auch!',
      'aria-label': `${w.likes} Likes${w.isMine ? '' : w.likedByMe ? ', Like zurücknehmen' : ', liken'}`,
      onclick: () => like(w, b)
    }, w.likedByMe ? '♥' : '♡', ' ', String(w.likes));
    return b;
  };
  const card = (w) => h('article', { class: 'panel wish' + (w.isDone ? ' done' : '') },
    raterAvatar({ userId: w.userId, name: w.userName, avatarVersion: w.avatarVersion }, 'sm'),
    h('div', { class: 'wishbody' },
      h('div', { class: 'wishhead' }, h('strong', { class: 'wishname' }, w.name),
        w.isDone && h('span', { class: 'tag ok' }, '✓ erfüllt')),
      w.note && h('p', { class: 'rcomment' }, w.note),
      h('div', { class: 'muted small' }, personLink({ userId: w.userId, name: w.userName }), `${w.isMine ? ' (du)' : ''} · ${fmtDate(w.createdAt)}`),
      (w.isMine || isAdmin) && h('div', { class: 'actions' },
        isAdmin && h('button', {
          class: 'btn small', type: 'button', onclick: async () => {
            try { await api(`/admin/wishes/${w.id}/done`, 'POST', { value: !w.isDone }); toast(w.isDone ? 'Wieder offen.' : 'Als erfüllt markiert. 🎉'); viewWishes(); }
            catch (e) { report(e); }
          }
        }, w.isDone ? 'Wieder öffnen' : '✓ Erfüllt'),
        h('button', {
          class: 'btn small ghost', type: 'button', onclick: async () => {
            if (!window.confirm(`Wunsch „${w.name}“ löschen?`)) return;
            try { await api(`/wishes/${w.id}/delete`, 'POST'); toast('Wunsch gelöscht.'); viewWishes(); }
            catch (e) { report(e); }
          }
        }, 'Löschen'))),
    likeButton(w));

  $('main').replaceChildren(h('div', { class: 'stack' },
    h('div', { class: 'headrow' }, h('h2', {}, '🌟 Wünsche')),
    form,
    open.length ? h('div', { class: 'wishlist' }, open.map(card))
      : h('p', { class: 'muted' }, 'Noch keine Wünsche – trag den ersten ein!'),
    done.length > 0 && h('details', { class: 'panel' }, h('summary', {}, `Erfüllte Wünsche (${done.length})`),
      h('div', { class: 'wishlist' }, done.map(card)))));
}
