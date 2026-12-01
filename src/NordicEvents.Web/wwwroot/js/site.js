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
