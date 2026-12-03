// Catalogue "Plan for an event" panel: step 2 waits for step 1, then offers only what fits that event -
// adding to the event's materials needs an event, and the checklists shown are that event's own (or the general
// ones for "Not for one event"). Without this script both steps still work and the server sorts it out.
(() => {
  const form = document.querySelector('form[data-planner]');
  if (!form) return;
  const event = form.elements.for;
  const use = form.elements.use;
  const go = form.querySelector('.planner-go');
  const group = use.querySelector('optgroup');
  const lists = group ? [...group.querySelectorAll('option')] : [];
  const materials = use.querySelector('[data-needs-event]');

  function refresh(fromEvent) {
    const chosen = event.value;
    use.disabled = !chosen;
    form.classList.toggle('has-event', !!chosen);
    if (materials) {
      materials.disabled = chosen === 'none';
      materials.hidden = chosen === 'none';
    }
    if (group) {
      // Rebuild rather than hide: Safari ignores hidden on <option>
      group.replaceChildren(...lists.filter((o) => o.dataset.event === chosen));
      if (group.children.length) use.append(group); else group.remove();
    }
    const still = [...use.options].some((o) => o.value === use.value && !o.disabled);
    if (!still) use.value = '';
    go.disabled = !(chosen && use.value);
    if (fromEvent && chosen) use.focus();
  }

  event.addEventListener('change', () => refresh(true));
  use.addEventListener('change', () => refresh(false));
  refresh(false);
})();
