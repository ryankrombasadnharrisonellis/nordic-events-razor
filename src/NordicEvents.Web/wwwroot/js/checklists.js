// Checklists page: steps and checklists are added and changed in a side panel that opens over the page, so the list
// never reloads or jumps while you look. After saving, the page comes back where you were, with the step highlighted.
// Without this script the Edit links open the page with the step's panel already showing, and the forms still work.
(() => {
  const panel = document.getElementById('step-panel');
  const form = panel?.querySelector('form');

  const open = (dialog) => {
    if (!dialog || dialog.open) return;
    dialog.showModal();
    dialog.querySelector('input:not([type=hidden]):not([disabled]), select, textarea')?.focus();
  };

  // Fill the one step panel for a new step or for the step in a row
  const fillStep = (row) => {
    if (!form) return;
    const d = row?.dataset ?? {};
    const set = (name, value) => { const el = form.elements.namedItem(name); if (el) el.value = value; };
    set('title', d.title ?? '');
    set('phase', d.phase ?? 'PreEvent');
    set('days', d.days ?? '14');
    set('category', d.category ?? '');
    set('priority', d.priority ?? 'Medium');
    const stepId = form.querySelector('[data-step-id]');
    const formId = form.querySelector('[data-form-id]');
    stepId.value = d.step ?? '';
    stepId.disabled = !row;
    formId.disabled = !!row;
    panel.querySelector('[data-step-heading]').textContent = row ? 'Change this step' : 'Add a step';
    panel.querySelector('[data-step-submit]').textContent = row ? 'Save step' : 'Add step';
    form.dispatchEvent(new Event('change')); // show or hide "How many days" for the step's timing
    open(panel);
  };

  document.addEventListener('click', (e) => {
    const target = e.target;
    const opener = target.closest('[data-open-dialog]');
    if (opener) { open(document.getElementById(opener.dataset.openDialog)); return; }
    if (target.closest('[data-close-dialog]')) { target.closest('dialog')?.close(); return; }
    if (target.closest('[data-step-new]')) { fillStep(null); return; }
    const edit = target.closest('[data-step-edit]');
    if (edit) { e.preventDefault(); fillStep(edit.closest('tr')); return; }
    // A click anywhere else on a step's row opens it too (not on its Delete button)
    const row = target.closest('tr.step-row');
    if (row && !target.closest('a, button, form, input, select, textarea')) fillStep(row);
  });

  // Clicking the dimmed page around a panel closes it
  for (const dialog of document.querySelectorAll('dialog.side-panel')) {
    dialog.addEventListener('click', (e) => { if (e.target === dialog) dialog.close(); });
  }

  // Opened for ?step=<id> (the no-JavaScript link): show it as a proper panel
  if (panel?.dataset.openNow) {
    const row = document.querySelector(`tr[data-step="${CSS.escape(form.querySelector('[data-step-id]').value)}"]`);
    if (row) fillStep(row); else open(panel);
  }

  // Come back to the same place after saving or deleting
  const key = `keep-scroll:${location.pathname}`;
  document.addEventListener('submit', (e) => {
    if (e.target.closest('form[data-keep-scroll]') && !e.defaultPrevented) sessionStorage.setItem(key, String(window.scrollY));
  });
  const y = sessionStorage.getItem(key);
  sessionStorage.removeItem(key);
  const problem = document.querySelector('.page-body > .error-box');
  if (y !== null && !problem) window.scrollTo(0, Number(y));

  // Tidy the address so a reload doesn't re-open a panel or re-highlight a step
  const url = new URL(location.href);
  if (url.searchParams.has('saved') || url.searchParams.has('step')) {
    url.searchParams.delete('saved');
    url.searchParams.delete('step');
    history.replaceState(null, '', url);
  }
})();
