// Event form helpers (the form works without them):
// - picking a venue fills in its city and country (and so the time zone and, for a new event, the currency)
// - "+ Add a new venue" shows the venue name and address; its city and country are the City / Country fields
// - online events hide the venue
// - a picked country sets the time zone (and the currency for a new event)
// - Team access (new event) shows what each picked access means
(() => {
  const form = document.querySelector('form.event-form');
  if (!form) return;
  const venue = form.querySelector('[data-venue]');
  const venueField = form.querySelector('[data-venue-field]');
  const venueHint = form.querySelector('[data-venue-hint]');
  const newVenue = [...form.querySelectorAll('[data-new-venue]')];
  const online = form.querySelector('[data-online]');
  const city = form.querySelector('[data-city]');
  const country = form.querySelector('[data-country]');
  const zone = form.querySelector('[data-zone]');
  const currency = form.querySelector('[data-currency]');
  const map = Object.fromEntries((form.dataset.countries || '').split(';').map((x) => x.split('|')).map(([c, z, cur]) => [c, { z, cur }]));

  const sync = () => {
    const adding = !online.checked && venue.value === '__new';
    venueField.hidden = online.checked;
    for (const el of newVenue) el.hidden = !adding;
    if (venueHint) venueHint.hidden = adding;
  };
  const fromCountry = () => {
    const d = map[country.value.trim()];
    if (!d) return;
    if ([...zone.options].some((o) => o.value === d.z)) { zone.value = d.z; zone.dispatchEvent(new Event('change', { bubbles: true })); }
    if (form.dataset.creating === '1' && [...currency.options].some((o) => o.value === d.cur)) { currency.value = d.cur; currency.dispatchEvent(new Event('change', { bubbles: true })); }
  };

  // What the last picked venue filled in: switching to a new venue clears only that, never something typed
  let filled = null;
  const start = venue.selectedOptions[0];
  if (start?.dataset.venueCity !== undefined && city.value === start.dataset.venueCity && country.value === start.dataset.venueCountry) filled = { city: city.value, country: country.value };
  venue.addEventListener('change', () => {
    const picked = venue.selectedOptions[0];
    if (picked?.dataset.venueCity !== undefined) {
      city.value = picked.dataset.venueCity || '';
      country.value = picked.dataset.venueCountry || '';
      filled = { city: city.value, country: country.value };
      fromCountry();
    } else if (venue.value === '__new') {
      if (filled && city.value === filled.city && country.value === filled.country) { city.value = ''; country.value = ''; }
      filled = null;
      sync();
      form.querySelector('[name="Input.NewVenueName"]')?.focus();
    }
    sync();
  });
  online.addEventListener('change', sync);
  country.addEventListener('change', fromCountry);
  form.querySelectorAll('.check-chip input').forEach((box) => {
    const paint = () => box.parentElement.classList.toggle('on', box.checked);
    box.addEventListener('change', paint);
    paint();
  });
  // Team access (new event): the line under each choice says what it means
  form.querySelectorAll('[data-access-pick]').forEach((pick) => {
    const note = pick.closest('li')?.querySelector('[data-access-note]');
    const paint = () => {
      if (note) note.textContent = pick.selectedOptions[0]?.dataset.note || '';
      pick.toggleAttribute('data-usual', pick.value === '');
    };
    pick.addEventListener('change', paint);
    paint();
  });
  sync();
})();
