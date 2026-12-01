// Event form helpers (the form works without them): show the new-venue fields only when chosen, hide the venue
// for online events, and let a picked country set the time zone (and the currency for a new event).
(() => {
  const form = document.querySelector('form.event-form');
  if (!form) return;
  const venue = form.querySelector('[data-venue]');
  const venueField = form.querySelector('[data-venue-field]');
  const newVenue = form.querySelector('[data-new-venue]');
  const online = form.querySelector('[data-online]');
  const country = form.querySelector('[data-country]');
  const zone = form.querySelector('[data-zone]');
  const currency = form.querySelector('[data-currency]');
  const map = Object.fromEntries((form.dataset.countries || '').split(';').map((x) => x.split('|')).map(([c, z, cur]) => [c, { z, cur }]));
  const sync = () => {
    venueField.hidden = online.checked;
    newVenue.hidden = online.checked || venue.value !== '__new';
  };
  venue.addEventListener('change', sync);
  online.addEventListener('change', sync);
  country.addEventListener('change', () => {
    const d = map[country.value];
    if (!d) return;
    if ([...zone.options].some((o) => o.value === d.z)) zone.value = d.z;
    if (form.dataset.creating === '1' && [...currency.options].some((o) => o.value === d.cur)) currency.value = d.cur;
  });
  form.querySelectorAll('.check-chip input').forEach((box) => {
    const paint = () => box.parentElement.classList.toggle('on', box.checked);
    box.addEventListener('change', paint);
    paint();
  });
  sync();
})();
