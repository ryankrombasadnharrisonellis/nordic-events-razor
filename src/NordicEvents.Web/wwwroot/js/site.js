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
