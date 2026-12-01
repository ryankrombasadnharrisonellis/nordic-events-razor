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
