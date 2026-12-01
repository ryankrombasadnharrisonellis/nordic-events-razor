// Event create / edit / status in the Razor app, checked against the Node API on the same database.
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const R = process.env.R || 'http://localhost:5080';
const N = process.env.N || 'http://localhost:3002/api';
const log = (...a) => console.log('•', ...a);

async function nodeLogin(username) {
  const r = await fetch(`${N}/auth/login`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ username, password: 'demo1234' }) });
  const cookie = r.headers.get('set-cookie').split(';')[0];
  const call = (path, method = 'GET', body) => fetch(`${N}${path}`, { method, headers: { cookie, ...(body ? { 'Content-Type': 'application/json' } : {}) }, body: body ? JSON.stringify(body) : undefined }).then((x) => x.json());
  call.cookie = cookie;
  return call;
}
async function razor(browser, username) {
  const ctx = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await ctx.newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error' && !/status of 40[34]/.test(m.text())) errors.push(m.text()); });
  page.on('pageerror', (e) => errors.push(String(e)));
  await page.goto(`${R}/login`);
  await page.getByLabel(/username/i).fill(username); await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.getByRole('heading', { name: 'Dashboard', level: 1 }).waitFor();
  return { page, errors };
}

(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });
  const api = await nodeLogin('demo');
  const stamp = Date.now() % 100000;
  const { page, errors } = await razor(browser, 'demo');

  // Empty form refused with messages, nothing created
  await page.goto(`${R}/events/new`);
  await page.getByRole('button', { name: 'Create event' }).click();
  const box = await page.getByRole('alert').innerText();
  assert.match(box, /Give the event a name/); assert.match(box, /Pick at least one brand/); assert.match(box, /Pick a start and end date/);
  log('empty form refused:', box.split(':')[1].trim().slice(0, 90) + '…');

  // Create: new venue, two brands (dnalife lead), Copenhagen time, the type's checklist
  const name = `Razor Test Workshop ${stamp}`;
  await page.locator('[name="Input.Name"]').fill(name);
  await page.locator('[name="Input.Type"]').selectOption({ label: 'Workshop' });
  await page.locator('.check-chip', { hasText: 'Nordic Laboratories' }).click();
  await page.locator('.check-chip', { hasText: 'dnalife' }).click();
  await page.locator('[name="Input.LeadBrandId"]').selectOption({ label: 'dnalife' });
  await page.locator('[name="Input.VenueId"]').selectOption({ label: '+ Add a new venue' });
  await page.locator('[name="Input.NewVenueName"]').fill(`Test Hall ${stamp}`);
  await page.locator('[name="Input.NewVenueCity"]').fill('Aarhus');
  await page.locator('[name="Input.NewVenueCountry"]').fill('Denmark');
  await page.locator('[name="Input.Country"]').fill('Denmark');
  await page.locator('[name="Input.Country"]').dispatchEvent('change');
  assert.equal(await page.locator('[name="Input.Timezone"]').inputValue(), 'Europe/Copenhagen');
  assert.equal(await page.locator('[name="Input.Currency"]').inputValue(), 'DKK');
  await page.getByLabel('Start date', { exact: true }).fill('2027-03-27'); await page.getByLabel('Start time', { exact: true }).fill('09:00');
  await page.getByLabel('End date', { exact: true }).fill('2027-03-28'); await page.getByLabel('End time', { exact: true }).fill('16:00');
  await page.locator('.swatch-pick').nth(1).click();
  await page.locator('[name="Input.BudgetTotal"]').fill('25000');
  await page.getByRole('button', { name: 'Create event' }).click();
  await page.locator('.flash', { hasText: 'Event created' }).waitFor();
  const flash = await page.locator('.flash').innerText();
  const id = page.url().split('/events/')[1].split(/[?#]/)[0];
  log('created:', flash);

  // The Node app sees the same event: local times, venue, lead brand, event lead on the guest list, starting tasks
  const ev = await api(`/events/${id}`);
  assert.equal(ev.name, name);
  assert.equal(ev.startDate, '2027-03-27T08:00:00.000Z'); // 09:00 in Copenhagen, winter time
  assert.equal(ev.endDate, '2027-03-28T14:00:00.000Z');   // 16:00 in Copenhagen, summer time from 28 Mar
  assert.equal(ev.venue.name, `Test Hall ${stamp}`); assert.equal(ev.city, 'Aarhus'); assert.equal(ev.currency, 'DKK');
  assert.equal(ev.brands.find((b) => b.isLead).brand.name, 'dnalife');
  assert.equal(ev.status, 'PLANNING');
  const lead = ev.staff.find((p) => p.eventRole === 'Event lead');
  assert.ok(lead && lead.userId === ev.ownerId && lead.status === 'CONFIRMED');
  assert.deepEqual(Object.keys(lead.days), ev.plan.days);
  assert.ok(ev.tasks.length > 0 && ev.tasks.every((t) => t.owners.length === 1));
  assert.match(flash, new RegExp(`${ev.tasks.length} starting tasks`));
  log(`Node sees it: 08:00Z start (DST end handled), lead on guest list for ${ev.plan.days.join(', ')}, ${ev.tasks.length} tasks owned by the lead`);

  // "No starting tasks" makes an event with no tasks
  await page.goto(`${R}/events/new`);
  await page.locator('[name="Input.Name"]').fill(`${name} empty`);
  await page.locator('[name="Input.Type"]').selectOption({ label: 'Webinar' });
  await page.locator('.check-chip', { hasText: 'Nordic Health' }).click();
  await page.locator('input[type=checkbox][name="Input.IsVirtual"]').check();
  await page.getByLabel('Start date', { exact: true }).fill('2027-05-05'); await page.getByLabel('End date', { exact: true }).fill('2027-05-05');
  await page.locator('[name="Input.TemplateId"]').selectOption({ label: 'No starting tasks' });
  await page.getByRole('button', { name: 'Create event' }).click();
  await page.locator('.flash', { hasText: 'Event created' }).waitFor();
  const empty = await api(`/events/${page.url().split('/events/')[1].split(/[?#]/)[0]}`);
  assert.equal(empty.tasks.length, 0); assert.equal(empty.isVirtual, true); assert.equal(empty.city, 'Online'); assert.equal(empty.venueId, null);
  log('online event with "No starting tasks": 0 tasks, city Online, no venue');

  // Same event made by the Node app gets the same tasks and due dates
  const brands = ev.brands.map((b) => b.brandId);
  const twin = await api('/events', 'POST', { name: `${name} twin`, type: 'WORKSHOP', brandIds: brands, leadBrandId: ev.brands.find((b) => b.isLead).brandId,
    venueId: ev.venueId, timezone: 'Europe/Copenhagen', startDate: ev.startDate, endDate: ev.endDate, currency: 'DKK' });
  const twinEv = await api(`/events/${twin.id}`);
  const plan = (x) => x.tasks.map((t) => `${t.sortOrder}|${t.title}|${t.dueDate}|${t.description ?? ''}`).sort().join('\n');
  assert.equal(plan(ev), plan(twinEv), 'same starting tasks as Node');
  log('same starting tasks and due dates as an event created in the Node app');

  // Edit: rename, move one day later → open tasks move with it, one activity line each
  await page.goto(`${R}/events/${id}/edit`);
  assert.equal(await page.getByLabel('Start time', { exact: true }).inputValue(), '09:00');
  await page.locator('[name="Input.Name"]').fill(`${name} (edited)`);
  await page.getByLabel('Start date', { exact: true }).fill('2027-03-28'); await page.getByLabel('End date', { exact: true }).fill('2027-03-29');
  await page.getByRole('button', { name: 'Save changes' }).click();
  await page.locator('.flash', { hasText: 'Changes saved' }).waitFor();
  const edited = await api(`/events/${id}`);
  assert.equal(edited.name, `${name} (edited)`);
  assert.equal(edited.startDate, '2027-03-28T07:00:00.000Z'); // 09:00 summer time
  const moved = edited.tasks.filter((t) => t.status !== 'DONE' && t.dueDate).every((t) => {
    const before = ev.tasks.find((x) => x.id === t.id);
    return Math.round((new Date(t.dueDate) - new Date(before.dueDate)) / 86400000) === 1;
  });
  assert.ok(moved, 'open tasks moved by +1 day');
  const acts = (await api('/dashboard')).activity.map((a) => a.summary);
  assert.ok(acts.some((s) => s === 'Updated name, dates'), acts.join(' | '));
  assert.ok(acts.some((s) => /^Moved \d+ open task dates by \+1 days with the event$/.test(s)));
  log('edited: name + dates saved, open tasks moved +1 day, activity:', acts.find((s) => s.startsWith('Updated')));

  // Status
  await page.getByLabel('Status', { exact: true }).selectOption({ label: 'Confirmed' });
  await page.getByRole('button', { name: 'Change status' }).click();
  await page.locator('.flash', { hasText: 'Status: Confirmed' }).waitFor();
  assert.equal((await api(`/events/${id}`)).status, 'CONFIRMED');
  log('status changed to Confirmed (Node agrees)');

  // An event with booked catalogue stock: moving its dates runs the stock check - same outcome as the Node API
  const withKit = (await api('/events/nordic-conference-copenhagen-2027'));
  if (withKit.kit.some((k) => k.catalogueItemId)) {
    const dayOf = (iso) => iso.slice(0, 10);
    const later = new Date(new Date(withKit.startDate).getTime() + 86400000);
    await page.goto(`${R}/events/${withKit.id}/edit`);
    await page.getByLabel('Start date', { exact: true }).fill(dayOf(later.toISOString()));
    await page.getByRole('button', { name: 'Save changes' }).click();
    const movedR = (await api(`/events/${withKit.id}`)).startDate !== withKit.startDate;
    const why = movedR ? 'saved' : await page.getByRole('alert').innerText();
    if (movedR) {
      await page.goto(`${R}/events/${withKit.id}/edit`);
      await page.getByLabel('Start date', { exact: true }).fill(dayOf(withKit.startDate));
      await page.getByRole('button', { name: 'Save changes' }).click();
    } else assert.match(why, /Material booking blocked/);
    const n = await fetch(`${N}/events/${withKit.id}`, { method: 'PATCH', headers: { cookie: api.cookie, 'Content-Type': 'application/json' }, body: JSON.stringify({ startDate: later.toISOString(), shiftTasks: false }) });
    const movedN = n.status === 200;
    if (movedN) await fetch(`${N}/events/${withKit.id}`, { method: 'PATCH', headers: { cookie: api.cookie, 'Content-Type': 'application/json' }, body: JSON.stringify({ startDate: withKit.startDate, shiftTasks: false }) });
    assert.equal(movedR, movedN, 'stock check: same outcome as Node');
    assert.equal((await api(`/events/${withKit.id}`)).startDate, withKit.startDate, 'dates back as they were');
    log(`Copenhagen 2027 (stock booked): moving the start a day → ${movedR ? 'allowed' : 'refused'} by the stock check, same as Node`);
  }

  // Who may: staff can't create; a custom grant without "change details" can't edit; one with it can
  const tom = await razor(browser, 'tom');
  assert.equal((await tom.page.goto(`${R}/events/new`)).status(), 403);
  assert.equal(await tom.page.getByRole('link', { name: '+ New event' }).count(), 0);
  const grace = await razor(browser, 'grace');
  assert.equal((await grace.page.goto(`${R}/events/pracs-2027/edit`)).status(), 403);
  await grace.page.goto(`${R}/events/pracs-2027`);
  assert.equal(await grace.page.getByRole('link', { name: 'Edit event' }).count(), 0);
  const ida = await razor(browser, 'ida');
  await ida.page.goto(`${R}/events/dnalife-masterclass-dublin`);
  assert.equal(await ida.page.getByRole('link', { name: 'Edit event' }).count(), 1);
  assert.equal((await ida.page.goto(`${R}/events/dnalife-masterclass-dublin/edit`)).status(), 200);
  log('tom: no New event (403); grace on PRACS: no Edit (403); ida on Dublin (can change details): Edit works');

  const all = [...errors, ...tom.errors, ...grace.errors, ...ida.errors];
  console.log(all.length ? `console errors: ${all}` : '• no console errors');
  await browser.close();
  console.log('EVENT FORM OK');
})().catch((e) => { console.error('FAILED:', e.message); process.exit(1); });
