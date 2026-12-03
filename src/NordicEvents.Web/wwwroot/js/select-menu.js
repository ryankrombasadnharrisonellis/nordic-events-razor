// Dropdowns: the box stays a normal <select>, so forms, labels, required checks and page scripts work as before.
// On a computer its list opens as a Nordic-styled menu instead of the system one (which on a Mac draws a grey list
// with a ✓ beside the current value and offers the "Choose…" prompt as if it were a choice). The current choice is
// highlighted in soft teal; a prompt with no value is left out when the field is required. Phones and tablets keep
// their own picker. Opt out with <select data-native>.
(() => {
  if (!window.matchMedia('(hover: hover) and (pointer: fine)').matches) return;

  let menu = null; // { select, el, entries: [{ node, option }], active }
  let typed = '';
  let typedAt = 0;
  let uid = 0;

  const usable = (s) => s instanceof HTMLSelectElement && !s.multiple && s.size <= 1 && !s.disabled && !s.hasAttribute('data-native');
  const isPrompt = (select, o) => o.value === '' && (select.required || o.disabled);

  function build(select) {
    const el = document.createElement('div');
    el.className = 'select-menu';
    el.setAttribute('role', 'listbox');
    el.tabIndex = -1;
    const name = select.getAttribute('aria-label') || select.labels?.[0]?.textContent.replace(/\s+/g, ' ').trim();
    if (name) el.setAttribute('aria-label', name);
    const entries = [];
    const add = (o, parent) => {
      if (o.hidden || isPrompt(select, o)) return;
      const node = document.createElement('div');
      node.className = 'select-menu-option';
      node.id = `select-menu-${++uid}`;
      node.setAttribute('role', 'option');
      node.setAttribute('aria-selected', String(o.selected));
      node.textContent = o.label;
      if (o.disabled) node.setAttribute('aria-disabled', 'true');
      if (/^\+\s/.test(o.label)) node.classList.add('is-action');
      parent.append(node);
      entries.push({ node, option: o });
    };
    for (const child of select.children) {
      if (child instanceof HTMLOptGroupElement) {
        if (child.hidden) continue;
        const group = document.createElement('div');
        group.setAttribute('role', 'group');
        const head = document.createElement('div');
        head.className = 'select-menu-group';
        head.id = `select-menu-${++uid}`;
        head.textContent = child.label;
        group.setAttribute('aria-labelledby', head.id);
        group.append(head);
        for (const o of child.children) if (o instanceof HTMLOptionElement) add(o, group);
        if (group.children.length > 1) el.append(group);
      } else if (child instanceof HTMLOptionElement) add(child, el);
    }
    if (!entries.length) {
      const none = document.createElement('div');
      none.className = 'select-menu-empty';
      none.textContent = 'Nothing to choose here yet';
      el.append(none);
    }
    return { el, entries };
  }

  function place() {
    const { select, el } = menu;
    const r = select.getBoundingClientRect();
    const gap = 6;
    const edge = 8;
    el.style.minWidth = `${Math.round(r.width)}px`;
    el.style.maxWidth = `${Math.max(Math.round(r.width), Math.min(440, window.innerWidth - edge * 2))}px`;
    const below = window.innerHeight - r.bottom - gap - edge;
    const above = r.top - gap - edge;
    const up = below < Math.min(el.scrollHeight, 240) && above > below;
    el.style.maxHeight = `${Math.max(120, Math.min(340, up ? above : below))}px`;
    el.classList.toggle('is-up', up);
    el.style.left = `${Math.max(edge, Math.min(r.left, window.innerWidth - el.offsetWidth - edge))}px`;
    el.style.top = `${up ? r.top - gap - el.offsetHeight : r.bottom + gap}px`;
  }

  function setActive(i) {
    if (!menu) return;
    menu.entries[menu.active]?.node.classList.remove('is-active');
    menu.active = i;
    const entry = menu.entries[i];
    if (!entry) { menu.el.removeAttribute('aria-activedescendant'); return; }
    entry.node.classList.add('is-active');
    menu.el.setAttribute('aria-activedescendant', entry.node.id);
    entry.node.scrollIntoView({ block: 'nearest' });
  }

  // The next choosable entry from index `from` in direction `dir`, or `from` if there is none
  function step(from, dir) {
    for (let i = from + dir; i >= 0 && i < menu.entries.length; i += dir) if (!menu.entries[i].option.disabled) return i;
    return from;
  }

  function open(select) {
    close(false);
    const { el, entries } = build(select);
    (select.closest('dialog[open]') ?? document.body).append(el); // inside an open panel, or the page can't reach it
    menu = { select, el, entries, active: -1 };
    select.setAttribute('aria-expanded', 'true');
    place();
    const current = entries.findIndex((e) => e.option.selected && !e.option.disabled);
    setActive(current >= 0 ? current : step(-1, 1));
    el.addEventListener('mousedown', (e) => e.preventDefault()); // keep focus in the menu
    el.addEventListener('click', (e) => {
      const i = entries.findIndex((x) => x.node === e.target.closest('.select-menu-option'));
      if (i >= 0) choose(i);
    });
    el.addEventListener('mousemove', (e) => {
      const i = entries.findIndex((x) => x.node === e.target.closest('.select-menu-option'));
      if (i >= 0 && i !== menu?.active && !entries[i].option.disabled) setActive(i);
    });
    el.addEventListener('keydown', onMenuKey);
    el.addEventListener('focusout', (e) => { if (menu?.el === el && !el.contains(e.relatedTarget)) close(false); });
    el.focus({ preventScroll: true });
  }

  function close(refocus) {
    if (!menu) return;
    const { select, el } = menu;
    menu = null;
    select.removeAttribute('aria-expanded');
    el.remove();
    if (refocus) select.focus({ preventScroll: true });
  }

  function choose(i) {
    const entry = menu?.entries[i];
    if (!entry || entry.option.disabled) return;
    const { select } = menu;
    const changed = !entry.option.selected || select.value !== entry.option.value;
    close(true);
    if (!changed) return;
    entry.option.selected = true;
    select.dispatchEvent(new Event('input', { bubbles: true }));
    select.dispatchEvent(new Event('change', { bubbles: true }));
  }

  function onMenuKey(e) {
    if (!menu) return;
    const last = menu.entries.length - 1;
    const keys = {
      ArrowDown: () => setActive(step(menu.active, 1)),
      ArrowUp: () => setActive(step(menu.active, -1)),
      Home: () => setActive(step(-1, 1)),
      End: () => setActive(step(last + 1, -1)),
      PageDown: () => setActive(step(Math.min(menu.active + 7, last + 1), -1)),
      PageUp: () => setActive(step(Math.max(menu.active - 7, -1), 1)),
      Enter: () => choose(menu.active),
      ' ': () => (typed ? typeAhead(' ') : choose(menu.active)),
      Escape: () => close(true),
    };
    if (e.key === 'Tab') { close(true); return; }
    if (keys[e.key]) { e.preventDefault(); e.stopPropagation(); keys[e.key](); return; }
    if (e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey) { e.preventDefault(); typeAhead(e.key); }
  }

  // Typing jumps to the first choice that starts with what was typed
  function typeAhead(ch) {
    const now = Date.now();
    typed = (now - typedAt > 700 ? '' : typed) + ch.toLowerCase();
    typedAt = now;
    const n = menu.entries.length;
    const start = typed.length === 1 ? menu.active + 1 : menu.active;
    for (let k = 0; k < n; k++) {
      const i = (Math.max(start, 0) + k) % n;
      const { node, option } = menu.entries[i];
      if (!option.disabled && node.textContent.toLowerCase().startsWith(typed)) { setActive(i); return; }
    }
  }

  document.addEventListener('mousedown', (e) => {
    const select = e.target.closest?.('select');
    if (e.button === 0 && usable(select)) {
      e.preventDefault(); // stops the system list from opening
      if (menu?.select === select) close(true); else open(select);
      return;
    }
    if (menu && !menu.el.contains(e.target)) close(false);
  }, true);

  document.addEventListener('keydown', (e) => {
    const select = e.target;
    if (menu || !usable(select)) return;
    const opens = e.key === ' ' || e.key === 'F4' || ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && !e.ctrlKey && !e.metaKey);
    if (opens) { e.preventDefault(); open(select); }
  }, true);

  window.addEventListener('resize', () => close(false));
  document.addEventListener('scroll', (e) => { if (menu && e.target !== menu.el) close(false); }, true);
})();
