// Save buttons show when there is something to save. As soon as a field in a form differs from what was on the page
// when it opened, the form's Save button turns amber ("needs-save"); undo the change and it goes back to
// how it was. A form that came back with an error starts amber, as nothing in it was saved.
// Which button: a submit whose label starts with "Save" (not "Save and …"), or one marked data-save (the "Add …" /
// "Create event" button of a form that makes something new). Forms that save by themselves (data-live, data-quiet,
// the catalogue's quick add) have no Save to wait for and are left alone.
(() => {
  const AUTO = 'form[data-live], form[data-quiet], form[data-pick-form]';
  const label = (b) => b.textContent.trim();
  const isSave = (b) => b.type === 'submit' && !b.closest('noscript') &&
    (b.hasAttribute('data-save') || (/^Save\b/i.test(label(b)) && !/^Save and\b/i.test(label(b))));

  const saveButtons = (form) => {
    if (form.method !== 'post' || form.matches(AUTO)) return [];
    const all = [...form.elements].filter(isSave);
    // When a form has a filled Save and a plain one ("Save" + "Save draft"), only the filled one changes colour
    const filled = all.filter((b) => b.classList.contains('btn'));
    return filled.length ? filled : all;
  };

  // What the form holds now, as one string: every named field that is sent with it
  const state = (form) => [...form.elements].map((el) => {
    if (!el.name || el.disabled || el.type === 'submit' || el.type === 'button' || el.name === '__RequestVerificationToken') return '';
    if (el.type === 'checkbox' || el.type === 'radio') return `${el.name}=${el.checked}`;
    if (el.type === 'file') return `${el.name}=${[...el.files].map((f) => `${f.name}:${f.size}`).join(',')}`;
    if (el.multiple && el.options) return `${el.name}=${[...el.selectedOptions].map((o) => o.value).join(',')}`;
    return `${el.name}=${el.value}`;
  }).join('\n');

  const start = new WeakMap(); // form → state when it opened
  const failed = (form) => !!(form.querySelector('.field-error, .error-box') || form.parentElement?.querySelector(':scope > .error-box'));

  function remember(form) {
    if (start.has(form) || !saveButtons(form).length) return;
    start.set(form, state(form));
    if (failed(form)) paint(form, true);
  }

  function paint(form, dirty) {
    for (const b of saveButtons(form)) {
      b.classList.toggle('needs-save', dirty);
      let hint = b.querySelector('.needs-save-hint');
      if (dirty && !hint) {
        hint = document.createElement('span');
        hint.className = 'sr-only needs-save-hint';
        hint.textContent = ' (changes not saved yet)';
        b.append(hint);
      } else if (!dirty) hint?.remove();
      b.title = dirty ? 'You have changes that are not saved yet' : '';
    }
  }

  function check(form) {
    if (!form || !start.has(form)) return;
    paint(form, failed(form) || state(form) !== start.get(form));
  }

  const formOf = (el) => (el instanceof Element ? el.closest('form') || el.form : null);

  // Note the starting values before the first change: once the page has loaded, and for forms that appear later
  // (a tab refreshed in place) on the first touch, before anything in them changes.
  const scan = () => document.querySelectorAll('form').forEach(remember);
  if (document.readyState === 'complete') scan(); else addEventListener('load', scan);
  for (const type of ['focusin', 'pointerdown', 'keydown']) {
    document.addEventListener(type, (e) => { const f = formOf(e.target); if (f) remember(f); }, true);
  }

  // Typing, picking, ticking; rows added or removed by a button are checked just after the click
  for (const type of ['input', 'change']) {
    document.addEventListener(type, (e) => check(e.target instanceof HTMLFormElement ? e.target : formOf(e.target)), true);
  }
  document.addEventListener('click', (e) => {
    const f = formOf(e.target);
    if (f) setTimeout(() => check(f));
  });
})();
