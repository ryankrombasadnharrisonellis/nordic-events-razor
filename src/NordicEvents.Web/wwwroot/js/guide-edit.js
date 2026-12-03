// "Edit on the page" in the team's preview of a delegate guide / staff handbook (editors only; never on the public link).
// Every written part of the guide carries data-edit="step field": in edit mode it gets a dashed outline and an "Edit"
// tag, and clicking it opens the guide editor at that step with that box ready to type in. Parts filled in from the
// event carry data-from="link|tab name" and say where to change them instead. The choice (on / off) is remembered.
(() => {
  const body = document.body;
  const editUrl = body.dataset.editUrl;
  const bar = document.querySelector('.preview-bar');
  if (!editUrl || !bar) return;

  const KEY = 'guide-edit-on';
  const viewOf = (el) => el.closest('.view')?.dataset.view || 'overview';
  const tabName = (view) => document.querySelector(`nav.tabs a[data-tab="${view}"]`)?.textContent.trim() || '';
  const editLink = (step, field, view) => {
    const q = new URLSearchParams({ back: view });
    if (field) q.set('focus', field);
    return `${editUrl}?${q}#${step}`;
  };
  const tag = (cls, text, href) => {
    const a = document.createElement('a');
    a.className = cls;
    a.href = href;
    a.textContent = text;
    return a;
  };

  // Written parts: outline + "Edit" tag (+ a short note where part of the box comes from the event)
  for (const el of document.querySelectorAll('[data-edit]')) {
    const [step, field] = el.dataset.edit.split(' ');
    if (!step) continue;
    const href = editLink(step, field, viewOf(el));
    el.dataset.editHref = href;
    el.classList.add('editable');
    const pill = tag('edit-pill', '✎ Edit', href);
    pill.setAttribute('aria-label', `Edit this in the guide editor (${tabName(viewOf(el)) || step})`);
    el.append(pill);
    if (el.dataset.editNote) {
      const note = document.createElement('span');
      note.className = 'edit-note';
      note.textContent = el.dataset.editNote;
      el.append(note);
    }
  }

  // Parts from the event: where to change them
  for (const el of document.querySelectorAll('[data-from]')) {
    const [href, label] = el.dataset.from.split('|');
    if (!href) continue;
    el.classList.add('from-event');
    el.append(tag('from-pill', `From the event · change on ${label} →`, href));
  }

  // Top of each tab: which editor step holds its text
  for (const view of document.querySelectorAll('.view[data-step], .view[data-step-from]')) {
    const strip = document.createElement('div');
    strip.className = 'edit-strip';
    const text = document.createElement('span');
    if (view.dataset.step) {
      text.textContent = `The text on "${tabName(view.dataset.view)}" is written in the guide editor. Click a box with ✎ to change it, or`;
      strip.append(text, tag('', 'open the whole step', editLink(view.dataset.step, null, view.dataset.view)));
    } else {
      const [href, label] = view.dataset.stepFrom.split('|');
      text.textContent = 'Everything on this tab comes from the event.';
      strip.append(text, tag('', `Change it on ${label} →`, href));
    }
    view.prepend(strip);
  }

  // The switch in the preview bar, and a one-line how-to under it
  const toggle = document.createElement('button');
  toggle.type = 'button';
  toggle.className = 'edit-toggle';
  const help = document.createElement('div');
  help.className = 'edit-help';
  help.setAttribute('role', 'note');
  help.innerHTML = '<span><b>✎ Edit</b> boxes are text you write: click one to change it.</span><span><b class="from-key">From the event</b> parts change on the event\'s own tabs.</span>';
  bar.querySelector('.edit-all')?.remove(); // the switch replaces the plain "Edit the text" link
  bar.append(toggle);
  bar.after(help);

  function set(on) {
    body.classList.toggle('editing', on);
    toggle.setAttribute('aria-pressed', String(on));
    toggle.textContent = on ? 'Done editing' : '✎ Edit on the page';
    help.hidden = !on;
    try { localStorage.setItem(KEY, on ? '1' : '0'); } catch { /* private mode */ }
  }
  toggle.addEventListener('click', () => set(!body.classList.contains('editing')));
  let start = true;
  try { start = localStorage.getItem(KEY) !== '0'; } catch { /* private mode */ }
  set(start);

  // In edit mode a click anywhere on a written box opens it in the editor (links inside it wait until you're done)
  document.addEventListener('click', (event) => {
    if (!body.classList.contains('editing')) return;
    if (event.target.closest('.edit-pill, .from-pill, .edit-strip a')) return;
    const box = event.target.closest('[data-edit-href]');
    if (!box) return;
    event.preventDefault();
    event.stopPropagation();
    location.href = box.dataset.editHref;
  }, true);
})();
