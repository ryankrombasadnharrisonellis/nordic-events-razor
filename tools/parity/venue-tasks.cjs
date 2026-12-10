// Tasks open where they are done, the Venue tab, Add / Save at the top, calm scrollbars (Ryan, 10 Dec).
// - A task's title opens the place where its work happens (Venue tab, Hotel nights, badges…) with the task at the top:
//   Mark done there keeps you there; Back to tasks returns.
// - Venue tab: change the venue, add a new one, edit the booking (venue part of Event settings); a staff login can do
//   it only while they own an open Venue task, and never reaches the rest of Event settings.
// - Step-by-step forms: the Add button is in the hero from step 1 and adds the record; amber once something changes.
// - Phone width: the Venue tab doesn't scroll sideways. Consoles clean. Everything made here is removed again.
// Run with the Razor app on :5080:  cd tools/parity && CHANNEL=chrome node venue-tasks.cjs
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const R = process.env.R || 'http://localhost:5080';
const log = (...a) => console.log('•', ...a);

const env = fs.readFileSync(path.join(__dirname, '../../.env'), 'utf8');
process.env.DATABASE_URL = process.env.PARITY_DB || /DATABASE_URL="?([^"\n]+)/.exec(env)[1];
const { PrismaClient } = require(path.join(process.env.HOME, 'Projects/nordic-events/node_modules/@prisma/client'));
const db = new PrismaClient();

async function login(browser, username, width = 1280) {
  const ctx = await browser.newContext({ viewport: { width, height: 900 } });
  const page = await ctx.newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error' && !/status of 40[34]/.test(m.text())) errors.push(m.text()); });
  page.on('pageerror', (e) => errors.push(String(e)));
  await page.goto(`${R}/login`);
  await page.getByLabel(/username/i).fill(username); await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.getByRole('heading', { name: 'Dashboard', level: 1 }).waitFor();
  return { ctx, page, errors };
}

(async () => {
  const ev = await db.event.findFirst({ where: { slug: { startsWith: 'where-test' }, venueId: { not: null }, isVirtual: false } });
  assert.ok(ev, 'a test event with a venue');
  const before = { venueId: ev.venueId, city: ev.city, country: ev.country, venueRooms: ev.venueRooms };
  const pracs = await db.event.findFirst({ where: { slug: 'pracs-2027' } });
  const finalNumbers = await db.task.findFirst({ where: { eventId: pracs.id, title: { startsWith: 'Send final numbers' } } });
  const made = { venues: [], tasks: [], staff: [] };
  const browser = await chromium.launch(process.env.CHANNEL ? { channel: process.env.CHANNEL } : {});
  const a = await login(browser, 'demo');
  const p = a.page;
  try {
    // ── A task opens where it is done ──
    await p.goto(`${R}/events/${pracs.id}?tab=tasks&view=all`);
    await p.locator(`#task-${finalNumbers.id}`).getByRole('link', { name: finalNumbers.title }).click();
    await p.waitForURL(/tab=venue.*task=/);
    const bar = p.locator('.task-focus');
    await bar.getByText(finalNumbers.title).waitFor();
    await p.locator('#venue-numbers').getByText('Dietary needs').waitFor();
    log('task title → Venue tab, final numbers, with the task at the top');
    const wasDone = finalNumbers.status === 'DONE';
    await bar.getByRole('button', { name: wasDone ? 'Open it again' : 'Mark done' }).click();
    await p.waitForURL(/tab=venue.*task=/);
    await bar.getByText(wasDone ? 'Your task' : 'Task done').waitFor();
    await bar.getByRole('button', { name: wasDone ? 'Mark done' : 'Open it again' }).click();
    await p.waitForURL(/tab=venue/);
    assert.equal((await db.task.findUnique({ where: { id: finalNumbers.id } })).status, finalNumbers.status, 'ticked and put back');
    log('Mark done on the task bar stays on the Venue tab (and back again)');
    await bar.getByRole('link', { name: '← Back to tasks' }).click();
    await p.waitForURL(/tab=tasks/);
    log('Back to tasks');

    // Other places: hotel → Hotel nights, badges → badge sheet, Comms → its own form
    const t = (title) => db.task.findFirst({ where: { eventId: pracs.id, title: { startsWith: title } } });
    for (const [title, url] of [['Book hotel rooms', /tab=staff&view=nights/], ['Print badges', /\/badges/], ['Open registration', /records\/tasks/], ['Book shipping for the boxes', /tab=kit&view=assets/]]) {
      const task = await t(title);
      await p.goto(`${R}/events/${pracs.id}?tab=tasks&view=all`);
      await p.locator(`#task-${task.id}`).getByRole('link', { name: task.title }).click();
      await p.waitForURL(url);
    }
    await p.goto(`${R}/tasks?view=all&event=${pracs.id}`);
    await p.locator(`#t-${finalNumbers.id}`).getByRole('link', { name: finalNumbers.title }).click();
    await p.waitForURL(/tab=venue.*from=tasks/);
    assert.equal(await p.locator('.task-focus').getByRole('link', { name: '← Back to tasks' }).getAttribute('href'), '/tasks');
    log('hotel → Hotel nights, badges → badge sheet, shipping → Boxes, Comms → task form; Tasks page links the same way');

    // ── Venue tab: add a new venue, then put the old one back ──
    await p.goto(`${R}/events/${ev.id}?tab=venue`);
    await p.locator('.venue-pick summary').click();
    await p.locator('select[name="venueId"]').selectOption('__new');
    const name = `Test Hall ${Date.now() % 100000}`;
    await p.locator('input[name="newName"]').fill(name);
    await p.locator('input[name="newCity"]').fill('Aarhus');
    await p.locator('input[name="newCountry"]').fill('Denmark');
    await p.getByRole('button', { name: 'Save venue' }).click();
    await p.locator('#venue-details h3', { hasText: name }).waitFor();
    const nv = await db.venue.findFirst({ where: { name } });
    made.venues.push(nv.id);
    const saved = await db.event.findUnique({ where: { id: ev.id } });
    assert.equal(saved.venueId, nv.id); assert.equal(saved.city, 'Aarhus');
    assert.ok(await db.activity.findFirst({ where: { eventId: ev.id, summary: `Venue: ${name}, Aarhus` } }), 'logged');
    log('new venue added and chosen, city follows, logged');
    await p.locator('.venue-pick summary').click();
    await p.locator('select[name="venueId"]').selectOption(before.venueId);
    await p.getByRole('button', { name: 'Save venue' }).click();
    await p.waitForLoadState('load');
    assert.equal((await db.event.findUnique({ where: { id: ev.id } })).venueId, before.venueId);
    log('changed back to the old venue');

    // ── Booking: the venue part of Event settings, Save at the top ──
    await p.getByRole('link', { name: 'Edit booking' }).click();
    await p.getByRole('heading', { name: 'Venue booking', level: 1 }).waitFor();
    assert.equal(await p.locator('input[name="vatRate"]').count(), 0, 'only the venue fields');
    const save = p.locator('.hero-actions').getByRole('button', { name: 'Save booking' });
    await p.waitForLoadState('load');
    await p.locator('input[name="venueRooms"]').fill('Hall B (test)');
    await p.waitForFunction(() => document.querySelector('.hero-actions button.needs-save'));
    await save.click();
    await p.locator('#venue-booking').getByText('Hall B (test)').waitFor();
    log('Edit booking: venue fields only, Save at the top turns amber, back on the Venue tab');

    // ── Add someone: the Add button is at the top from step 1 ──
    await p.goto(`${R}/events/${ev.id}/records/staff`);
    const add = p.locator('.hero-actions').getByRole('button', { name: 'Add to the event' });
    assert.ok(await add.isVisible(), 'Add to the event shows on step 1');
    assert.equal(await p.locator('.form-bar button[type="submit"]').count(), 0, 'no second Add at the bottom');
    const user = await db.user.findFirst({ where: { role: 'STAFF', active: true, eventStaff: { none: { eventId: ev.id } } } });
    await p.locator('select[name="userId"]').selectOption(user.id);
    await add.click();
    await p.waitForURL(new RegExp(`/events/${ev.id}`));
    const person = await db.eventStaff.findFirst({ where: { eventId: ev.id, userId: user.id } });
    assert.ok(person, 'added from step 1'); made.staff.push(person.id);
    log('Add someone: "Add to the event" in the hero on step 1 adds them');
    for (const url of ['/speakers/new', '/catalogue/new', '/suppliers/new', '/venues/new', '/staff/new', `/events/${ev.id}/edit`, '/events/new']) {
      await p.goto(R + url);
      assert.equal(await p.locator('.hero-actions button[type="submit"]').count(), 1, `${url}: one submit at the top`);
      assert.equal(await p.locator('.form-bar button[type="submit"]').count(), 0, `${url}: none at the bottom`);
    }
    log('speaker, catalogue item, edit event, new event: Add / Save at the top only');

    // ── Staff: only with an open Venue task ──
    const staff = await db.user.findFirst({ where: { role: 'STAFF', active: true, eventAccess: { none: {} } } });
    const s = await login(browser, staff.username);
    const booking = `${R}/events/${ev.id}/settings?section=venue`;
    assert.equal((await s.page.goto(booking)).status(), 403, 'usual staff: no venue booking');
    await s.page.goto(`${R}/events/${ev.id}?tab=venue`);
    assert.equal(await s.page.locator('.venue-pick').count(), 0, 'no venue picker');
    const vt = await db.task.create({ data: { eventId: ev.id, title: 'Confirm the room layout (check)', category: 'Venue', owners: { create: { userId: staff.id } } } });
    made.tasks.push(vt.id);
    assert.equal((await s.page.goto(booking)).status(), 200, 'with a Venue task: booking opens');
    assert.equal((await s.page.goto(`${R}/events/${ev.id}/settings`)).status(), 403, 'but not the rest of Event settings');
    await s.page.goto(`${R}/events/${ev.id}?tab=venue`);
    await s.page.locator('.venue-pick').waitFor();
    log(`${staff.username}: venue booking only while they own an open Venue task, never the rest of the settings`);

    // ── Phone: no sideways scroll ──
    const m = await login(browser, 'demo', 390);
    await m.page.goto(`${R}/events/${pracs.id}?tab=venue&task=${finalNumbers.id}`);
    assert.ok(await m.page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), 'no sideways scroll at 390 px');
    log('390 px: Venue tab with the task bar fits');

    assert.deepEqual(a.errors, [], 'admin console clean');
    assert.deepEqual(s.errors, [], 'staff console clean');
    assert.deepEqual(m.errors, [], 'phone console clean');
    log('consoles clean');
  } finally {
    for (const id of made.tasks) await db.task.delete({ where: { id } }).catch(() => {});
    for (const id of made.staff) await db.eventStaff.delete({ where: { id } }).catch(() => {});
    await db.event.update({ where: { id: ev.id }, data: before });
    for (const id of made.venues) await db.venue.delete({ where: { id } }).catch(() => {});
    await browser.close();
    await db.$disconnect();
  }
  console.log('venue-tasks: all good');
})().catch((e) => { console.error(e); process.exit(1); });
