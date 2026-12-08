// New event "Where" step (venue fills city / country, new venue uses the same pair) and the Event offers picker.
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const R = process.env.R || 'http://localhost:5080';
const SHOTS = process.env.SHOTS;
const log = (...a) => console.log('•', ...a);

(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });
  const ctx = await browser.newContext({ viewport: { width: Number(process.env.VW || 1280), height: 900 } });
  const page = await ctx.newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error' && !/status of 40[34]/.test(m.text())) errors.push(m.text()); });
  page.on('pageerror', (e) => errors.push(String(e)));
  await page.goto(`${R}/login`);
  await page.getByLabel(/username/i).fill('demo'); await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.getByRole('heading', { name: 'Dashboard', level: 1 }).waitFor();

  // ── Where ──
  await page.goto(`${R}/events/new`);
  const stamp = Date.now() % 100000;
  await page.locator('[name="Input.Name"]').fill(`Where Test ${stamp}`);
  const next = () => page.getByRole('button', { name: /^Next/ }).click();
  await next(); await next();
  await page.locator('[name="Input.VenueId"]').waitFor();
  const venue = page.locator('[name="Input.VenueId"]');
  const bella = await venue.locator('option', { hasText: 'Bella Center' }).getAttribute('value');
  await venue.selectOption(bella);
  assert.equal(await page.locator('[name="Input.City"]').inputValue(), 'Copenhagen');
  assert.equal(await page.locator('[name="Input.Country"]').inputValue(), 'Denmark');
  assert.equal(await page.locator('[name="Input.Timezone"]').inputValue(), 'Europe/Copenhagen');
  assert.equal(await page.locator('[name="Input.Currency"]').inputValue(), 'DKK');
  assert.equal(await page.locator('[name="Input.NewVenueName"]').isVisible(), false);
  log('venue picked → Copenhagen / Denmark / Europe/Copenhagen / DKK, no new-venue fields');
  const excel = await venue.locator('option', { hasText: 'ExCeL' }).getAttribute('value');
  await venue.selectOption(excel);
  assert.equal(await page.locator('[name="Input.City"]').inputValue(), 'London');
  assert.equal(await page.locator('[name="Input.Timezone"]').inputValue(), 'Europe/London');
  log('other venue → London / Europe/London');
  await venue.selectOption('__new');
  assert.equal(await page.locator('[name="Input.NewVenueName"]').isVisible(), true);
  assert.equal(await page.locator('[name="Input.City"]').inputValue(), '', 'auto-filled city cleared for a new venue');
  const labels = await page.locator('[data-step-title="Where"] .field:visible > .field-label').allInnerTexts();
  assert.equal(labels.filter((l) => /^City/.test(l)).length, 1, 'one City field');
  assert.equal(labels.filter((l) => /^Country/.test(l)).length, 1, 'one Country field');
  log('new venue fields:', labels.join(' | '));
  if (SHOTS) await page.locator('[data-step-title="Where"]').screenshot({ path: `${SHOTS}/where-new-${process.env.VW || 1280}.png` });
  await page.locator('[name="Input.NewVenueName"]').fill(`Test Hall ${stamp}`);
  await page.locator('[name="Input.City"]').fill('Aarhus');
  await page.locator('[name="Input.Country"]').fill('Denmark');
  await page.locator('[name="Input.Country"]').dispatchEvent('change');
  assert.equal(await page.locator('[name="Input.Timezone"]').inputValue(), 'Europe/Copenhagen');
  // Submit straight from the form (the steps script shows Create on the last step)
  await page.evaluate(() => document.querySelector('form.event-form').requestSubmit());
  await page.locator('.flash', { hasText: 'Event created' }).waitFor();
  const id = page.url().split('/events/')[1].split(/[?#]/)[0];
  await page.goto(`${R}/events/${id}/edit`);
  await next(); await next();
  assert.equal(await page.locator('[name="Input.City"]').inputValue(), 'Aarhus');
  const sel = await venue.locator('option:checked').innerText();
  assert.match(sel, new RegExp(`Test Hall ${stamp} · Aarhus`));
  log('new venue saved with the City / Country pair:', sel);

  // Missing new-venue name / city → errors on those fields
  await page.goto(`${R}/events/new`);
  await page.locator('[name="Input.Name"]').fill(`Where Err ${stamp}`);
  await next(); await next();
  await venue.selectOption('__new');
  await page.evaluate(() => document.querySelector('form.event-form').requestSubmit());
  await page.locator('.error-box').waitFor();
  const err = await page.locator('.error-box').innerText();
  assert.match(err, /Give the new venue a name/); assert.match(err, /city/); assert.match(err, /country/);
  assert.equal(await page.locator('[name="Input.NewVenueName"]').isVisible(), true);
  log('missing new-venue fields refused:', err);

  // ── Event offers ──
  await page.goto(`${R}/events/${id}?tab=sales`);
  await page.getByRole('link', { name: '+ Add offers' }).click();
  await page.getByRole('heading', { name: 'Event offers', level: 1 }).waitFor();
  await page.waitForLoadState('load');
  const rows = await page.locator('[data-offer-row]').count();
  // DKK event, EUR products, no rate yet: rows ask for a price until the rate is typed
  const firstPrice = page.locator('input.offer-price').first();
  assert.equal(await firstPrice.getAttribute('placeholder'), 'Type a price');
  await page.locator('[data-offers-rate="EUR"]').fill('7.46');
  const list = Number(await firstPrice.getAttribute('data-list'));
  assert.equal(await firstPrice.getAttribute('placeholder'), (Math.round(list * 7.46 * 85) / 100).toFixed(2));
  log(`rate 7.46 → first row ${list} EUR at 15% off = ${await firstPrice.getAttribute('placeholder')} DKK`);
  await page.locator('[data-offers-discount]').fill('20');
  assert.equal(await firstPrice.getAttribute('placeholder'), (Math.round(list * 7.46 * 80) / 100).toFixed(2));
  await page.locator('[data-offers-code]').fill('aarhus 27');
  await page.locator('[data-offers-search]').fill('omega');
  const visible = await page.locator('[data-offer-row]:visible').count();
  assert.ok(visible > 0 && visible < rows, `search narrows (${visible} of ${rows})`);
  await page.locator('[data-offer-group]:visible [data-offer-all]').first().click();
  const ticked = await page.locator('input[name="Picked"]:checked').count();
  assert.ok(ticked > 0);
  await page.locator('[data-offers-search]').fill('');
  // type a price on another row: ticks it
  const otherId = await page.locator('[data-offer-row]:not(:has(input:checked)) input[name="Picked"]').first().getAttribute('value');
  const other = page.locator(`[data-offer-row]:has(input[value="${otherId}"])`);
  await other.locator('input.offer-price').fill('9.99');
  assert.equal(await other.locator('input[name="Picked"]').isChecked(), true);
  await page.getByRole('button', { name: 'Ticked only' }).click();
  assert.equal(await page.locator('[data-offer-row]:visible').count(), ticked + 1);
  assert.match(await page.locator('[data-offers-count]').innerText(), new RegExp(`${ticked + 1} ticked`));
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/offers-${process.env.VW || 1280}.png`, fullPage: false });
  await page.getByRole('button', { name: 'Save offers' }).click();
  await page.locator('.flash', { hasText: 'Event offers saved' }).waitFor();
  log('saved:', await page.locator('.flash').innerText());
  const tabRows = await page.locator('#o- , [id^="o-"]').count();
  assert.equal(tabRows, ticked + 1);
  assert.ok(await page.locator('.offer-pill', { hasText: 'AARHUS27' }).count() >= ticked);
  assert.equal(await page.locator('td.strong', { hasText: '9.99' }).count(), 1);
  await page.goto(`${R}/events/${id}/settings`);
  assert.equal(await page.locator('[name="fx_EUR"]').inputValue(), '7.46');
  log('rate saved in the event settings');
  await page.goto(`${R}/events/${id}?tab=sales`);
  assert.equal(await page.getByRole('button', { name: 'Offer sheet' }).count(), 0, 'no Offer sheet button');
  if (SHOTS) await page.locator('section.card').filter({ hasText: 'Event offers' }).first().screenshot({ path: `${SHOTS}/tab-${process.env.VW || 1280}.png` });

  // Re-open: rows keep their own price; untick one → taken off
  await page.getByRole('link', { name: 'Add or change offers' }).click();
  await page.waitForLoadState('load');
  assert.equal(await page.locator('[data-offers-discount]').inputValue(), '20');
  assert.equal(await page.locator('[data-offers-code]').inputValue(), 'AARHUS27');
  assert.equal(await page.locator('input.offer-price[value="9.99"]').count(), 1);
  await page.locator('input[name="Picked"]:checked').first().uncheck();
  await page.getByRole('button', { name: 'Save offers' }).click();
  await page.locator('.flash', { hasText: '1 taken off' }).waitFor();
  log('re-opened with the same discount / code, unticked one:', await page.locator('.flash').innerText());

  // Offer sheets: no Event offers / Product offers designs
  await page.goto(`${R}/pricing/offers`);
  const designs = await page.locator('.offer-kind strong').allInnerTexts();
  assert.deepEqual(designs, ['Test package offers', 'Genetic test special offers', 'Supplement special offers']);
  log('offer sheet designs:', designs.join(', '));

  // Sideways scroll on phones?
  const wide = await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1);
  assert.equal(wide, false);
  assert.deepEqual(errors, []);
  log('console clean');
  await browser.close();
})().catch((e) => { console.error(e); process.exit(1); });
