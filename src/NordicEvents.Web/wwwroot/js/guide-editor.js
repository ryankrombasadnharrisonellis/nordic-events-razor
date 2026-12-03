// Guide editor: arriving from "Edit on the page" (?focus=<field name>), open with that box ready to type in and
// lit up for a moment. steps.js has already opened the step named in the address. On save, remember which step was
// open so Save comes back to it and "Save and preview" shows the matching tab of the guide.
(() => {
  const form = document.querySelector('form[data-steps]');
  if (!form) return;
  const at = form.querySelector('[data-current-step]');
  form.addEventListener('submit', () => {
    const step = form.querySelector('.form-step.is-current');
    if (at && step) at.value = step.id;
  });

  const params = new URLSearchParams(location.search);
  let name = params.get('focus');
  if (!name) return;
  // A programme day is named by its date ("day:2027-05-14:Eyebrow"), since the row number is only known here
  const day = /^day:([\d-]+):(.+)$/.exec(name);
  if (day) {
    const date = [...form.querySelectorAll('input[type="hidden"][name$="].Date"]')].find((i) => i.value === day[1]);
    const n = date && /^Input\.Days\[(\d+)\]/.exec(date.name);
    name = n ? `Input.Days[${n[1]}].${day[2]}` : '';
  }
  const field = name && [...form.elements].find((el) => el.name === name && el.type !== 'hidden');
  // Take the field out of the address so a reload doesn't jump again; keep where to go back to
  params.delete('focus');
  try { history.replaceState(null, '', location.pathname + (params.size ? `?${params}` : '') + location.hash); } catch { /* ignore */ }
  if (!field) return;
  requestAnimationFrame(() => {
    field.scrollIntoView({ block: 'center' });
    field.focus({ preventScroll: true });
    const box = field.closest('.guide-row, .field') || field;
    box.classList.add('just-picked');
    setTimeout(() => box.classList.remove('just-picked'), 2500);
  });
})();
