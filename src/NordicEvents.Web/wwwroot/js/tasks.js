// Tasks page: "tick all" and the count of ticked tasks in the delegate bar. Without it, ticking one by one still works.
// "Take off as owner": the person list offers only people who own an open task here, and once a person is picked
// the list shows only their open tasks (the ones they can be taken off).
(() => {
  const all = document.querySelector('[data-pick-all]');
  const boxes = [...document.querySelectorAll('[data-pick]')];
  const count = document.querySelector('[data-picked-count]');
  const mode = document.querySelector('[data-bulk-mode]');
  const person = document.querySelector('[data-bulk-person]');
  const none = document.querySelector('[data-bulk-none]');
  const rowOf = (b) => b.closest('tr');
  const owners = (row) => (row.dataset.owners || '').split(' ').filter(Boolean);
  const isOpen = (row) => row.dataset.open === 'true';
  const removing = () => mode?.value === 'remove';
  const usable = () => boxes.filter((b) => !rowOf(b).hidden);
  // People who own at least one open task that can be delegated from this list
  const owning = new Set(boxes.map(rowOf).filter(isOpen).flatMap(owners));

  const show = () => {
    const shown = usable();
    const n = shown.filter((b) => b.checked).length;
    const who = removing() && person?.value ? person.selectedOptions[0]?.textContent : null;
    if (count) count.textContent = who
      ? `${who}'s open tasks: ${n ? `${n} of ${shown.length} selected` : `select the ones to take them off`}`
      : n ? `${n} selected` : 'Select tasks below to give them an owner';
    if (all) { all.checked = n > 0 && n === shown.length; all.indeterminate = n > 0 && n < shown.length; }
  };

  // In "Take off as owner", only people with open tasks here can be picked (and not "Nobody")
  const people = () => {
    if (!person) return;
    for (const o of person.options) {
      if (!o.value) continue;
      const off = removing() && (o.value === 'none' || !owning.has(o.value));
      o.hidden = off;
      o.disabled = off;
    }
    if (person.selectedOptions[0]?.disabled) person.value = '';
  };

  // With a person picked to take off, the list narrows to their open tasks; anything else ticked is unticked
  const narrow = () => {
    const id = removing() ? person?.value : '';
    let shown = 0;
    for (const row of document.querySelectorAll('tr[data-owners]')) {
      const keep = !id || (isOpen(row) && owners(row).includes(id) && row.querySelector('[data-pick]'));
      row.hidden = !keep;
      if (!keep) { const b = row.querySelector('[data-pick]'); if (b) b.checked = false; }
      if (keep) shown++;
    }
    if (none) {
      none.hidden = !id || shown > 0;
      none.textContent = id ? `${person.selectedOptions[0]?.textContent} has no open tasks in this list.` : '';
    }
  };

  const update = () => { people(); narrow(); show(); };
  all?.addEventListener('change', () => { usable().forEach((b) => { b.checked = all.checked; }); show(); });
  boxes.forEach((b) => b.addEventListener('change', show));
  mode?.addEventListener('change', update);
  person?.addEventListener('change', update);
  update();
})();
