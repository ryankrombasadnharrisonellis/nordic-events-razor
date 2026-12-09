// Delegate guide auto-fill and Delete event (9 Dec), in the Razor app on the dev database.
// Guides: travel words fill from the venue's Getting there, the Filled in for you list shows what's missing.
// Delete: wrong name refused, right name deletes the event and its records, sent materials block it, staff can't.
// Run with the Razor app on :5231 (R=...). Leaves the dev data as it found it (the test event is its own).
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const R = process.env.R || 'http://localhost:5231';
const SHOTS = process.env.SHOTS || '/tmp';
const log = (...a) => console.log('•', ...a);
process.env.DATABASE_URL = process.env.PARITY_DB || /DATABASE_URL="?([^"\n]+)/.exec(fs.readFileSync(path.join(__dirname, '../../.env'), 'utf8'))[1];
const { PrismaClient } = require(path.join(process.env.HOME, 'Projects/nordic-events/node_modules/@prisma/client'));
const db = new PrismaClient();

async function login(browser, username, width = 1280) {
  const ctx = await browser.newContext({ viewport: { width, height: 900 } });
  const page = await ctx.newPage();
  page.on('dialog', (d) => d.accept());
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
  const { page, errors } = await login(browser, 'demo');

  // ── Guides fill themselves in from the venue ──
  const ev = await db.event.findFirst({ where: { venueId: { not: null }, status: { notIn: ['CANCELLED', 'CLOSED'] } }, include: { venue: true }, orderBy: { startDate: 'asc' } });
  const [saved] = await db.$queryRawUnsafe(`select content::text as c from event_guides."VenueGuide" where "venueId" = $1`, ev.venueId);
  log('event', ev.name, '· venue', ev.venue.name, saved ? '(has Getting there)' : '(no Getting there yet)');
  await db.$executeRawUnsafe(`delete from event_guides."VenueGuide" where "venueId" = $1`, ev.venueId);
  try {
    await page.goto(`${R}/events/${ev.id}/guides`);
    const panel = page.locator('#filled-in');
    await panel.getByText('Not added yet').first().waitFor();
    const before = await panel.locator('.badge').first().innerText();
    log('before:', before);
    await page.screenshot({ path: `${SHOTS}/guides-before.png`, fullPage: true });
    await panel.getByRole('link', { name: new RegExp(`Getting there, on`) }).first().click();
    await page.getByRole('heading', { name: /Getting there/, level: 1 }).waitFor();
    await page.getByLabel('Airport', { exact: true }).fill('Test Airport');
    await page.getByLabel('Terminal').fill('Terminal 3');
    await page.getByLabel('Station nearest the venue').fill('Test Central');
    await page.getByLabel(/Train from the airport/).fill('14');
    await page.getByLabel('How often it runs').fill('every 10 minutes');
    await page.getByLabel('Fare').fill('about 4 EUR');
    await page.getByLabel('Local transport app').fill('the Test Transit app');
    await page.getByLabel(/Walk from the station/).fill('8');
    await page.getByLabel('Where the stands are').fill('Ground floor foyer');
    await page.getByLabel(/Luggage/).fill('Free cloakroom by the entrance.');
    await page.getByLabel('Paying').fill('Cards are taken everywhere.');
    await page.screenshot({ path: `${SHOTS}/getting-there.png`, fullPage: true });
    await page.locator('form[data-record-form] [data-save]').click();
    await page.waitForURL(`**/events/${ev.id}/guides`);
    const after = await panel.locator('.badge').first().innerText();
    log('after:', after);
    assert.match(await panel.innerText(), /Terminal 3/);
    assert.match(await panel.innerText(), /About 22 minutes from the airport to the venue/);
    await page.screenshot({ path: `${SHOTS}/guides-after.png`, fullPage: true });
    // The delegate guide preview shows the venue's details
    await page.goto(`${R}/events/${ev.id}/guides/delegate/preview`);
    const body = await page.locator('body').textContent();
    assert.match(body, /Terminal 3/); assert.match(body, /Test Central/); assert.match(body, /8 minutes' walk from Test Central/);
    assert.doesNotMatch(body, /\{terminal\}|\{station\}/);
    log('delegate guide shows the venue details');
    await page.goto(`${R}/venues/${ev.venueId}`);
    assert.match(await page.locator('#getting-there').innerText(), /14 min to Test Central/);
    const act = await db.activity.count({ where: { entity: 'Venue', entityId: ev.venueId, summary: { contains: 'how to get to' } } });
    assert.ok(act > 0, 'activity logged');
  } finally {
    await db.$executeRawUnsafe(`delete from event_guides."VenueGuide" where "venueId" = $1`, ev.venueId);
    if (saved) await db.$executeRawUnsafe(`insert into event_guides."VenueGuide" ("venueId", content) values ($1, $2::jsonb)`, ev.venueId, saved.c);
  }

  // ── Delete event ──
  const t = await db.event.create({ data: { name: 'Delete Me Test Event', slug: `delete-me-${Date.now()}`, startDate: new Date('2027-05-01T08:00:00Z'), endDate: new Date('2027-05-01T16:00:00Z'),
    tasks: { create: [{ title: 'A task that goes with it', phase: 'PRE_EVENT' }] } } });
  await page.goto(`${R}/events/${t.id}`);
  await page.getByRole('link', { name: 'Delete event' }).click();
  await page.getByRole('heading', { name: 'Delete this event for good?' }).waitFor();
  assert.match(await page.locator('main').innerText(), /1 task/);
  await page.getByLabel(/Type the event's name/).fill('Wrong name');
  await page.getByRole('button', { name: 'Delete event' }).click();
  await page.getByRole('alert').waitFor();
  assert.ok(await db.event.findUnique({ where: { id: t.id } }), 'wrong name keeps it');
  await page.screenshot({ path: `${SHOTS}/delete-confirm.png`, fullPage: true });
  await page.getByLabel(/Type the event's name/).fill('delete me test event');
  await page.getByRole('button', { name: 'Delete event' }).click();
  await page.waitForURL(`${R}/events`);
  assert.match(await page.locator('body').innerText(), /Delete Me Test Event was deleted/);
  assert.equal(await db.event.count({ where: { id: t.id } }), 0);
  assert.equal(await db.task.count({ where: { eventId: t.id } }), 0);
  assert.equal(await db.activity.count({ where: { entityId: t.id, action: 'deleted' } }), 1);
  log('deleted with its task, activity kept');

  // Sent materials: can't be deleted, Cancel instead is offered
  const sent = await db.eventKitItem.findFirst({ where: { status: { in: ['SHIPPED', 'AT_VENUE', 'RETURNING', 'RETURNED', 'CONSUMED'] } } });
  if (sent) {
    await page.goto(`${R}/events/${sent.eventId}/delete`);
    await page.getByRole('heading', { name: "This event can't be deleted" }).waitFor();
    const cancel = await page.getByRole('button', { name: 'Cancel event instead' }).count();
    log('sent materials block delete', cancel ? '(Cancel event instead offered)' : '(already cancelled)');
    await page.screenshot({ path: `${SHOTS}/delete-blocked.png`, fullPage: true });
  } else log('no event with sent materials on this database: skipped');

  // Staff can't
  const staff = await login(browser, 'tom');
  const r = await staff.page.goto(`${R}/events/${ev.id}/delete`);
  assert.equal(r.status(), 403);
  await staff.page.goto(`${R}/events/${ev.id}`);
  assert.equal(await staff.page.getByRole('link', { name: 'Delete event' }).count(), 0);
  log('staff: no button, 403');

  // Phone width: the event header still tidy
  const phone = await login(browser, 'demo', 390);
  await phone.page.goto(`${R}/events/${ev.id}`);
  await phone.page.screenshot({ path: `${SHOTS}/event-phone.png` });
  await page.goto(`${R}/events/${ev.id}`);
  await page.screenshot({ path: `${SHOTS}/event-desktop.png` });

  assert.deepEqual([...errors, ...staff.errors, ...phone.errors], []);
  log('console clean');
  await browser.close();
  await db.$disconnect();
})().catch(async (e) => { console.error(e); await db.$disconnect(); process.exit(1); });
