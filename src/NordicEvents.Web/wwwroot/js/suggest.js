// Boxes you can type in that also offer choices (Area, Room type, Country…): <input list="x"> + <datalist id="x">.
// The browser's own list only shows choices that match what is already in the box, so after picking one the list
// showed just that one. Here the whole list shows whenever the box holds nothing or one of the choices, and narrows
// as you type something new. Anything can still be typed. Looks like the dropdown menus (js/select-menu.js).
(() => {
  const MAX = 300; // long lists (catalogue items) show the first 300 matches
  let menu = null; // { input, el, items: [{ node, value }], active }
  let uid = 0;
  let picking = false;

  // Take over every suggestion box: the datalist stays as the list of choices, the browser's own popup is switched off
  function upgrade(root) {
    for (const input of root.querySelectorAll('input[list]')) {
      const id = input.getAttribute('list');
      if (!document.getElementById(id)) continue;
      input.dataset.suggest = id;
      input.removeAttribute('list');
      input.setAttribute('role', 'combobox');
      input.setAttribute('aria-autocomplete', 'list');
      input.setAttribute('aria-expanded', 'false');
      input.autocomplete = 'off';
    }
  }

  const choicesOf = (input) => [...(document.getElementById(input.dataset.suggest)?.options ?? [])].map((o) => o.value).filter(Boolean);

  function matches(input) {
    const all = [...new Set(choicesOf(input))];
    const typed = input.value.trim().toLowerCase();
    // Empty, or exactly one of the choices (just picked, or saved before): show everything
    if (!typed || all.some((v) => v.toLowerCase() === typed)) return all.slice(0, MAX);
    const starts = all.filter((v) => v.toLowerCase().startsWith(typed));
    const contains = all.filter((v) => !v.toLowerCase().startsWith(typed) && v.toLowerCase().includes(typed));
    return starts.concat(contains).slice(0, MAX);
  }

  function place() {
    const { input, el } = menu;
    const r = input.getBoundingClientRect();
    const below = window.innerHeight - r.bottom - 8;
    const above = r.top - 8;
    const up = below < 200 && above > below;
    el.style.left = `${Math.max(8, r.left)}px`;
    el.style.minWidth = `${r.width}px`;
    el.style.maxWidth = `${Math.max(r.width, Math.min(420, window.innerWidth - 16))}px`;
    el.style.maxHeight = `${Math.min(320, up ? above : below)}px`;
    el.style.top = up ? '' : `${r.bottom + 4}px`;
    el.style.bottom = up ? `${window.innerHeight - r.top + 4}px` : '';
    el.classList.toggle('is-up', up);
  }

  function setActive(i) {
    if (!menu) return;
    menu.items.forEach((x, k) => x.node.classList.toggle('is-active', k === i));
    menu.active = i;
    const item = menu.items[i];
    if (item) { menu.input.setAttribute('aria-activedescendant', item.node.id); item.node.scrollIntoView({ block: 'nearest' }); }
    else menu.input.removeAttribute('aria-activedescendant');
  }

  function render(input) {
    const values = matches(input);
    if (!values.length) { close(); return; }
    if (!menu || menu.input !== input) {
      close();
      const el = document.createElement('div');
      el.className = 'select-menu suggest-menu';
      el.setAttribute('role', 'listbox');
      el.id = `suggest-${++uid}`;
      el.addEventListener('mousedown', (e) => e.preventDefault()); // keep the cursor in the box
      el.addEventListener('click', (e) => {
        const i = menu?.items.findIndex((x) => x.node === e.target.closest('.select-menu-option')) ?? -1;
        if (i >= 0) choose(i);
      });
      el.addEventListener('mousemove', (e) => {
        const i = menu?.items.findIndex((x) => x.node === e.target.closest('.select-menu-option')) ?? -1;
        if (i >= 0 && i !== menu.active) setActive(i);
      });
      (input.closest('dialog[open]') ?? document.body).append(el);
      menu = { input, el, items: [], active: -1 };
      input.setAttribute('aria-expanded', 'true');
      input.setAttribute('aria-controls', el.id);
    }
    const current = input.value.trim().toLowerCase();
    menu.el.replaceChildren();
    menu.items = values.map((value) => {
      const node = document.createElement('div');
      node.className = 'select-menu-option';
      node.id = `suggest-${++uid}`;
      node.setAttribute('role', 'option');
      node.setAttribute('aria-selected', String(value.toLowerCase() === current));
      node.textContent = value;
      menu.el.append(node);
      return { node, value };
    });
    menu.active = -1;
    place();
    const picked = menu.items.findIndex((x) => x.value.toLowerCase() === current);
    if (picked >= 0) setActive(picked);
  }

  function close() {
    if (!menu) return;
    menu.input.setAttribute('aria-expanded', 'false');
    menu.input.removeAttribute('aria-activedescendant');
    menu.el.remove();
    menu = null;
  }

  function choose(i) {
    const item = menu?.items[i];
    if (!item) return;
    const { input } = menu;
    close();
    if (input.value === item.value) return;
    input.value = item.value;
    picking = true; // the events below tell the page about the new value; they mustn't reopen the list
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
    picking = false;
  }

  const box = (t) => (t instanceof HTMLInputElement && t.dataset.suggest && !t.disabled && !t.readOnly ? t : null);

  document.addEventListener('focusin', (e) => {
    if (e.target instanceof HTMLInputElement && e.target.hasAttribute('list')) upgrade(e.target.parentElement ?? document);
    const input = box(e.target);
    if (input) render(input);
  });
  document.addEventListener('focusout', (e) => { if (menu && e.target === menu.input) close(); });
  document.addEventListener('mousedown', (e) => {
    const input = box(e.target);
    // Clicking a box that is already focused (after picking, or after Escape) opens the list again
    if (input && document.activeElement === input && !menu) render(input);
  });
  document.addEventListener('input', (e) => { const input = box(e.target); if (input && !picking && document.activeElement === input) render(input); });
  document.addEventListener('keydown', (e) => {
    const input = box(e.target);
    if (!input) return;
    if (!menu) {
      if (e.key === 'ArrowDown' || (e.key === 'ArrowUp' && !e.metaKey)) { e.preventDefault(); render(input); }
      return;
    }
    const last = menu.items.length - 1;
    if (e.key === 'ArrowDown') { e.preventDefault(); setActive(menu.active >= last ? 0 : menu.active + 1); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setActive(menu.active <= 0 ? last : menu.active - 1); }
    else if (e.key === 'Enter' && menu.active >= 0) { e.preventDefault(); choose(menu.active); }
    else if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close(); }
    else if (e.key === 'Tab') close();
  });
  window.addEventListener('resize', () => menu && place());
  document.addEventListener('scroll', (e) => { if (menu && e.target !== menu.el) place(); }, true);

  upgrade(document);
  window.nordicSuggest = { upgrade }; // pages that add boxes later call this (the live refresh does)
})();
