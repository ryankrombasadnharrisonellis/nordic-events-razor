// Event offers picker (/events/{id}/offers):
// - search narrows the list; "Ticked only" shows just what is on offer (neither changes anything)
// - "Tick all" / "Untick all" per company (only the rows in view)
// - typing a price or code on a row ticks it
// - the grey price on each row follows the discount and exchange rate, so an empty box shows the price that will be saved
// - the grey code on each row follows the general promo code
(() => {
  const form = document.querySelector('form[data-offers]');
  const picker = form?.querySelector('.offer-picker');
  if (!picker) return;
  const count = form.querySelector('[data-offers-count]');
  const discount = form.querySelector('[data-offers-discount]');
  const code = form.querySelector('[data-offers-code]');
  const search = form.querySelector('[data-offers-search]');
  const none = picker.querySelector('[data-offers-none]');
  const showButtons = [...form.querySelectorAll('[data-offers-show]')];
  let tickedOnly = false;
  const boxes = () => [...picker.querySelectorAll('input[name="Picked"]')];

  function filter() {
    const words = search.value.toLowerCase().split(/\s+/).filter(Boolean);
    let anyAtAll = false;
    for (const group of picker.querySelectorAll('[data-offer-group]')) {
      let any = false;
      for (const row of group.querySelectorAll('[data-offer-row]')) {
        const hit = words.every((w) => row.dataset.search.includes(w)) && (!tickedOnly || row.querySelector('input[name="Picked"]').checked);
        row.hidden = !hit;
        any ||= hit;
      }
      group.hidden = !any;
      anyAtAll ||= any;
    }
    if (none) none.hidden = anyAtAll;
    recount();
  }

  function recount() {
    count.textContent = `${boxes().filter((b) => b.checked).length} ticked`;
    for (const group of picker.querySelectorAll('[data-offer-group]')) {
      const visible = [...group.querySelectorAll('[data-offer-row]:not([hidden]) input[name="Picked"]')];
      const button = group.querySelector('[data-offer-all]');
      if (button) button.textContent = visible.length > 0 && visible.every((b) => b.checked) ? 'Untick all' : 'Tick all';
    }
  }

  // 1 product currency = ? event currency: the event's own currency is 1, else the rate typed here or already saved
  const saved = JSON.parse(form.dataset.rates || '{}');
  const rateOf = (cur) => {
    if (cur === form.dataset.currency) return 1;
    const typed = form.querySelector(`[data-offers-rate="${cur}"]`);
    const r = typed ? Number(typed.value.replace(',', '.')) : Number(saved[cur]);
    return r > 0 ? r : null;
  };

  function hints() {
    const pct = Math.min(90, Math.max(0, Number(discount.value) || 0));
    for (const input of picker.querySelectorAll('input.offer-price')) {
      const rate = rateOf(input.dataset.cur);
      input.placeholder = rate === null ? 'Type a price' : (Math.round(Number(input.dataset.list) * rate * (100 - pct)) / 100).toFixed(2);
    }
  }

  search.addEventListener('input', filter);
  for (const b of showButtons) {
    b.addEventListener('click', () => {
      tickedOnly = b.dataset.offersShow === 'ticked';
      for (const x of showButtons) { x.classList.toggle('active', x === b); x.setAttribute('aria-pressed', String(x === b)); }
      filter();
    });
  }
  picker.addEventListener('click', (event) => {
    const button = event.target.closest('[data-offer-all]');
    if (!button) return;
    const visible = [...button.closest('[data-offer-group]').querySelectorAll('[data-offer-row]:not([hidden]) input[name="Picked"]')];
    const tick = !visible.every((b) => b.checked);
    for (const b of visible) b.checked = tick;
    recount();
    form.dispatchEvent(new Event('input', { bubbles: true })); // the Save button notices
  });
  picker.addEventListener('input', (event) => {
    if (!event.target.matches('input.offer-price, input.offer-code') || event.target.value === '') return;
    const box = event.target.closest('tr').querySelector('input[name="Picked"]');
    if (box && !box.checked) { box.checked = true; recount(); }
  });
  picker.addEventListener('change', (event) => { if (event.target.name === 'Picked') recount(); });
  discount.addEventListener('input', hints);
  for (const r of form.querySelectorAll('[data-offers-rate]')) r.addEventListener('input', hints);
  code.addEventListener('input', () => {
    const general = code.value.toUpperCase().replace(/\s+/g, '');
    for (const input of picker.querySelectorAll('input.offer-code')) input.placeholder = general;
  });

  hints();
  recount();
})();
