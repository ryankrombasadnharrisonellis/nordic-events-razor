// The only script the shell needs: open / close the account menu and the phone menu. Everything else is plain forms and links.
(() => {
  const menu = document.querySelector('[data-menu]');
  const menuBtn = document.querySelector('[data-menu-toggle]');
  const panel = document.querySelector('[data-menu-panel]');
  const nav = document.querySelector('[data-nav]');
  const navBtn = document.querySelector('[data-nav-toggle]');
  const setMenu = (open) => { if (!panel) return; panel.hidden = !open; menuBtn.setAttribute('aria-expanded', String(open)); };
  const setNav = (open) => { if (!nav) return; nav.classList.toggle('open', open); navBtn.setAttribute('aria-expanded', String(open)); };
  menuBtn?.addEventListener('click', () => setMenu(panel.hidden));
  navBtn?.addEventListener('click', () => setNav(!nav.classList.contains('open')));
  document.addEventListener('mousedown', (e) => { if (menu && !menu.contains(e.target)) setMenu(false); });
  document.addEventListener('keydown', (e) => { if (e.key === 'Escape') { setMenu(false); setNav(false); } });
})();

// Buttons that remove something ask first: <button data-confirm="Remove this?">
document.addEventListener('click', (e) => {
  const btn = e.target.closest('[data-confirm]');
  if (btn && !window.confirm(btn.getAttribute('data-confirm'))) e.preventDefault();
});

// Fields that save as soon as they change (a status on a list): <select data-autosubmit>
document.addEventListener('change', (e) => {
  const el = e.target.closest('[data-autosubmit]');
  if (el && el.form) el.form.requestSubmit();
});

// Dropdowns on a tab that save straight away (Yes / No / TBC cells, a status, a quantity): <form data-live>.
// The change is saved in the background, then the page's content is refreshed in place - totals and warnings update,
// the page stays where it was (scroll, wide tables) and the same dropdown keeps the focus. Several quick changes are
// saved one after another. If the server refuses, the reason is shown and the page reloads to show what was saved.
(() => {
  let chain = Promise.resolve();
  let waiting = 0;
  let changes = 0; // a refresh that started before a newer change is thrown away: that change brings its own
  const busy = (on) => { if (on) document.documentElement.dataset.saving = '1'; else delete document.documentElement.dataset.saving; };
  const keyOf = (el) => el?.closest?.('form[data-live]')?.dataset.liveKey;

  async function refresh() {
    const body = document.querySelector('.page-body');
    if (!body) { window.location.reload(); return; }
    const asked = changes;
    const r = await fetch(window.location.href, { headers: { 'X-Refresh': '1' } });
    if (!r.ok || r.redirected) { window.location.reload(); return; }
    const html = await r.text();
    if (asked !== changes) return;
    const fresh = new DOMParser().parseFromString(html, 'text/html').querySelector('.page-body');
    if (!fresh) { window.location.reload(); return; }
    const main = document.querySelector('main');
    const at = { x: window.scrollX, y: window.scrollY, main: main?.scrollTop ?? 0 };
    const wraps = [...body.querySelectorAll('.table-wrap')].map((w) => [w.scrollLeft, w.scrollTop]);
    const focusKey = keyOf(document.activeElement);
    body.replaceChildren(...fresh.childNodes);
    body.querySelectorAll('.table-wrap').forEach((w, i) => { if (wraps[i]) [w.scrollLeft, w.scrollTop] = wraps[i]; });
    if (main) main.scrollTop = at.main;
    window.scrollTo(at.x, at.y);
    window.nordicSuggest?.upgrade(body);
    if (focusKey) body.querySelector(`form[data-live][data-live-key="${CSS.escape(focusKey)}"] select, form[data-live][data-live-key="${CSS.escape(focusKey)}"] input:not([type=hidden])`)?.focus({ preventScroll: true });
  }

  async function save(form, data) {
    const r = await fetch(form.action, { method: 'POST', body: data, headers: { 'X-Quiet': '1' } });
    if (r.redirected) { window.location.reload(); throw new Error(''); } // signed out: the reload shows the login page
    if (!r.ok) {
      const plain = (r.headers.get('content-type') || '').startsWith('text/plain');
      throw new Error(plain ? await r.text() : r.status === 403 ? 'You can’t change this.' : 'That change could not be saved. The page will reload.');
    }
  }

  document.addEventListener('submit', (e) => {
    const form = e.target.closest('form[data-live]');
    if (!form || !window.fetch) return;
    e.preventDefault();
    const data = new FormData(form);
    form.setAttribute('aria-busy', 'true');
    waiting++;
    changes++;
    busy(true);
    chain = chain
      .then(() => save(form, data))
      .then(async () => {
        form.removeAttribute('aria-busy');
        if (--waiting > 0) return;
        await refresh();
        if (waiting === 0) busy(false);
      })
      .catch((err) => { waiting = 0; busy(false); if (err.message) window.alert(err.message); window.location.reload(); });
  });

  // Yes / No / TBC dropdowns take the colour of their choice at once
  document.addEventListener('change', (e) => {
    const s = e.target.closest?.('select[data-yn]');
    if (!s) return;
    s.classList.remove('green', 'grey', 'amber');
    s.classList.add(s.selectedOptions[0]?.dataset.tone || 'amber');
  });
})();

// Print buttons: <button data-print>
document.addEventListener('click', (e) => { if (e.target.closest('[data-print]')) window.print(); });

// Catalogue pictures come from the design team's site: if one can't load, show the soft placeholder instead
document.addEventListener('error', (e) => {
  const img = e.target;
  if (!(img instanceof HTMLImageElement) || !img.classList.contains('thumb')) return;
  const span = document.createElement('span');
  span.className = `${img.className} empty`;
  span.setAttribute('aria-hidden', 'true');
  img.replaceWith(span);
}, true);

// Forms that save in the background (ticking off a list): <form data-quiet>. The page stays where it is; if the
// server refuses, the reason is shown and the page reloads to show what was saved.
document.addEventListener('submit', async (e) => {
  const form = e.target.closest('form[data-quiet]');
  if (!form) return;
  e.preventDefault();
  try {
    const r = await fetch(form.action, { method: 'POST', body: new FormData(form), headers: { 'X-Quiet': '1' } });
    if (!r.ok) throw new Error((await r.text()) || 'That change could not be saved');
    const box = form.querySelector('input[type=checkbox]');
    if (box) box.closest('tr')?.classList.toggle('ticked', box.checked);
    const list = form.closest('[data-tick-list]');
    const count = document.querySelector('[data-tick-count]');
    if (list && count) {
      const boxes = [...list.querySelectorAll('input[type=checkbox][name]')];
      const done = boxes.filter((b) => b.checked).length;
      count.textContent = `${done} of ${boxes.length} ticked off`;
      count.classList.toggle('text-green', boxes.length > 0 && done === boxes.length);
      count.classList.toggle('strong', boxes.length > 0 && done === boxes.length);
      count.classList.toggle('muted', !(boxes.length > 0 && done === boxes.length));
    }
  } catch (err) {
    window.alert(err.message);
    window.location.reload();
  }
});

// Keep catalogue cards in place while adding. The same forms work with a normal redirect without JavaScript.
let cataloguePickPending = false;
document.addEventListener('submit', async (event) => {
  const form = event.target;
  const card = form.closest('.cat-card');
  if (!form.matches('[data-pick-form]') || !card || !window.fetch) return;
  event.preventDefault();
  if (cataloguePickPending) return;

  const fields = new FormData(form, event.submitter);
  const buttons = [...document.querySelectorAll('[data-pick-form] button:not(:disabled)')];
  cataloguePickPending = true;
  form.setAttribute('aria-busy', 'true');
  buttons.forEach(button => { button.disabled = true; });
  try {
    const response = await fetch(form.action, { method: 'POST', body: fields });
    if (!response.ok) throw new Error();
    const snapshot = new DOMParser().parseFromString(await response.text(), 'text/html');
    const next = snapshot.getElementById(card.id);
    if (!next) throw new Error();
    const quantity = form.querySelector('input[type=number]');
    const nextQuantity = next.querySelector('input[type=number]');
    if (quantity && nextQuantity) nextQuantity.value = quantity.value;
    const hadFocus = form.contains(document.activeElement) || document.activeElement === document.body;
    card.replaceWith(next);
    const summary = document.querySelector('[data-pick-summary]');
    const updatedSummary = snapshot.querySelector('[data-pick-summary]');
    if (summary && updatedSummary) summary.textContent = updatedSummary.textContent;
    if (hadFocus) {
      const firstAction = next.querySelector('[data-pick-form] button:not(:disabled), [data-pick-form] input[type=number]');
      firstAction?.focus({ preventScroll: true });
    }
  } catch {
    // The server might already have accepted the write. Reloading checks the result without sending it again.
    form.querySelector('.pick-problem')?.remove();
    const message = document.createElement('p');
    message.className = 'pick-message pick-problem';
    message.role = 'alert';
    message.textContent = 'Could not confirm the change. Reload the page to check the list before trying again.';
    form.append(message);
  } finally {
    cataloguePickPending = false;
    form.removeAttribute('aria-busy');
    buttons.forEach(button => { button.disabled = false; });
  }
});

// Copy buttons: <button data-copy="text to copy">
document.addEventListener('click', async (e) => {
  const btn = e.target.closest('button[data-copy]');
  if (!btn) return;
  try {
    await navigator.clipboard.writeText(btn.getAttribute('data-copy'));
    const label = btn.textContent;
    btn.textContent = 'Copied';
    setTimeout(() => { btn.textContent = label; }, 1500);
  } catch { /* the link is selectable too */ }
});

// Photo uploads (<input type="file" data-photo>): a big photo from a phone or camera is made smaller in the browser
// before it's sent (longest side 800px, JPEG), so it fits the 512 KB the server keeps per photo. If the browser
// can't, the photo is sent as it is and the form comes back with a message.
const PHOTO_MAX = 480 * 1024;
for (const input of document.querySelectorAll('input[type="file"][data-photo]')) {
  const note = document.createElement('small');
  note.className = 'muted';
  note.setAttribute('aria-live', 'polite');
  input.closest('.field')?.append(note);
  input.addEventListener('change', async () => {
    note.textContent = '';
    const file = input.files?.[0];
    if (!file || file.size <= PHOTO_MAX || !/^image\/(jpeg|png|webp)$/.test(file.type)) return;
    const form = input.form;
    const submits = form ? [...form.querySelectorAll('button[type="submit"], button:not([type])')] : [];
    note.textContent = 'Making the photo smaller…';
    submits.forEach((b) => { b.disabled = true; });
    try {
      const image = await createImageBitmap(file, { imageOrientation: 'from-image' });
      const scale = Math.min(1, 800 / Math.max(image.width, image.height));
      const canvas = document.createElement('canvas');
      canvas.width = Math.round(image.width * scale);
      canvas.height = Math.round(image.height * scale);
      const ctx = canvas.getContext('2d');
      ctx.fillStyle = '#fff'; // a see-through PNG gets a white background as a JPEG
      ctx.fillRect(0, 0, canvas.width, canvas.height);
      ctx.drawImage(image, 0, 0, canvas.width, canvas.height);
      let blob = null;
      for (const quality of [0.85, 0.7, 0.55]) {
        blob = await new Promise((resolve) => canvas.toBlob(resolve, 'image/jpeg', quality));
        if (blob && blob.size <= PHOTO_MAX) break;
      }
      if (!blob || blob.size > PHOTO_MAX) throw new Error('still too big');
      const files = new DataTransfer();
      files.items.add(new File([blob], `${file.name.replace(/\.[^.]+$/, '') || 'photo'}.jpg`, { type: 'image/jpeg' }));
      input.files = files.files;
      note.textContent = `Photo made smaller to fit (${Math.max(1, Math.round(blob.size / 1024))} KB).`;
    } catch {
      note.textContent = 'This photo is too big to send. Choose one under 512 KB, or paste a photo link instead.';
    } finally {
      submits.forEach((b) => { b.disabled = false; });
    }
  });
}

// Filters that keep your place: links and search forms inside [data-stay] load the new list without leaving the
// page, so it doesn't jump back to the top. The address changes as normal (Back works, links can be shared).
// Without JavaScript, or if the load fails, they are ordinary links and forms.
(() => {
  if (!window.fetch || !window.DOMParser || !history.pushState) return;
  let moved = false;

  async function load(url, push, focusHref) {
    const body = document.querySelector('.page-body');
    if (!body) { window.location.href = url; return; }
    document.documentElement.dataset.saving = '1';
    try {
      const r = await fetch(url, { headers: { 'X-Refresh': '1' } });
      if (!r.ok || r.redirected) throw new Error();
      const doc = new DOMParser().parseFromString(await r.text(), 'text/html');
      const fresh = doc.querySelector('.page-body');
      if (!fresh) throw new Error();
      const main = document.querySelector('main');
      const at = { x: window.scrollX, y: window.scrollY, main: main?.scrollTop ?? 0 };
      body.replaceChildren(...fresh.childNodes);
      if (main) main.scrollTop = at.main;
      window.scrollTo(at.x, at.y);
      document.title = doc.title;
      if (push) { history.pushState({ stay: true }, '', url); moved = true; }
      window.nordicSuggest?.upgrade(body);
      if (focusHref) body.querySelector(`[data-stay] a[href="${CSS.escape(focusHref)}"]`)?.focus({ preventScroll: true });
    } catch {
      window.location.href = url;
    } finally {
      delete document.documentElement.dataset.saving;
    }
  }

  document.addEventListener('click', (e) => {
    const a = e.target.closest('[data-stay] a[href]');
    if (!a || e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey || a.target) return;
    const url = new URL(a.href, window.location.href);
    if (url.origin !== window.location.origin || url.pathname !== window.location.pathname) return;
    e.preventDefault();
    load(url.href, true, a.getAttribute('href'));
  });

  document.addEventListener('submit', (e) => {
    const form = e.target.closest('form[data-stay]');
    if (!form || e.defaultPrevented || form.method !== 'get') return;
    e.preventDefault();
    const url = new URL(form.action || window.location.href, window.location.href);
    url.search = new URLSearchParams(new FormData(form)).toString();
    load(url.href, true);
  });

  window.addEventListener('popstate', () => { if (moved) load(window.location.href, false); });
})();
