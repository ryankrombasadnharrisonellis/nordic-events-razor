// Product offers editor (/pricing/offers/{id}/edit), the Products step:
// - search narrows the list (company, product, size or code); it changes nothing on the sheet
// - "Tick all" / "Untick all" per company
// - typing an event price ticks that product
// - the "Event price" hints follow the discount, so an empty box shows what will print
// The live preview (guide-editor.js) re-draws on every change.
(() => {
  const form = document.querySelector('form[data-guide-form]');
  const picker = form?.querySelector('.offer-picker');
  if (!picker) return;
  const count = form.querySelector('[data-offer-count]');
  const discount = form.querySelector('[data-offer-discount]');
  const boxes = () => [...picker.querySelectorAll('input[name="Picked"]')];

  function recount() {
    if (count) count.textContent = `${boxes().filter((b) => b.checked).length} ticked`;
    for (const group of picker.querySelectorAll('[data-offer-group]')) {
      const visible = [...group.querySelectorAll('[data-offer-row]:not([hidden]) input[name="Picked"]')];
      const button = group.querySelector('[data-offer-all]');
      if (button) button.textContent = visible.length > 0 && visible.every((b) => b.checked) ? 'Untick all' : 'Tick all';
    }
  }

  function hints() {
    const pct = Math.min(90, Math.max(0, Number(discount?.value) || 0));
    for (const input of picker.querySelectorAll('input.offer-price')) {
      const standard = Number(input.dataset.standard);
      input.placeholder = Number.isFinite(standard) ? (Math.round(standard * (100 - pct)) / 100).toFixed(2) : '';
    }
  }

  form.querySelector('[data-offer-search]')?.addEventListener('input', (event) => {
    const words = event.target.value.toLowerCase().split(/\s+/).filter(Boolean);
    for (const group of picker.querySelectorAll('[data-offer-group]')) {
      let any = false;
      for (const row of group.querySelectorAll('[data-offer-row]')) {
        const hit = words.every((w) => row.dataset.search.includes(w));
        row.hidden = !hit;
        any ||= hit;
      }
      group.hidden = !any;
    }
    recount();
  });

  picker.addEventListener('click', (event) => {
    const button = event.target.closest('[data-offer-all]');
    if (!button) return;
    const group = button.closest('[data-offer-group]');
    const visible = [...group.querySelectorAll('[data-offer-row]:not([hidden]) input[name="Picked"]')];
    const tick = !visible.every((b) => b.checked);
    for (const b of visible) b.checked = tick;
    recount();
    form.dispatchEvent(new Event('change')); // one re-draw of the preview for the lot
  });

  picker.addEventListener('input', (event) => {
    if (!event.target.matches('input.offer-price') || event.target.value === '') return;
    const box = event.target.closest('tr').querySelector('input[name="Picked"]');
    if (box && !box.checked) { box.checked = true; recount(); }
  });
  picker.addEventListener('change', (event) => { if (event.target.name === 'Picked') recount(); });
  discount?.addEventListener('input', hints);

  recount();
})();
