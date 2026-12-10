// Tasks unlock the tab they work on (Ryan, 7 Dec): staff edit their own tasks and can make the changes those
// tasks need. A staff login with usual rights can't add a hotel; once they own an open Hotel task on the event
// they can (and see why), the Tasks page links them to the Staff tab, the event's Team access page shows it, and
// ticking the task done takes the right away again. The test task is removed at the end. Consoles stay clean.
// Run with the Razor app on :5080 (or R=http://localhost:5081):  cd tools/parity && node task-access.cjs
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
const shots = process.env.SHOTS;

async function login(browser, username) {
  const ctx = await browser.newContext({ viewport: { width: 1280, height: 900 } });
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
  // A staff login with usual rights (no custom access) on an event they don't own
  const staff = await db.user.findFirst({ where: { role: 'STAFF', active: true, eventAccess: { none: {} } } });
  assert.ok(staff, 'a staff login with usual rights');
  // ...where they own no open Hotel / Travel / People task yet, so the "before" check means something
  const ev = await db.event.findFirst({
    where: {
      status: { notIn: ['CANCELLED', 'CLOSED'] }, ownerId: { not: staff.id },
      tasks: { none: { status: { not: 'DONE' }, category: { in: ['Hotel', 'Travel', 'People'] }, owners: { some: { userId: staff.id } } } },
    },
    orderBy: { startDate: 'asc' },
  });
  assert.ok(ev, 'an event to try it on');

  const browser = await chromium.launch(process.env.CHANNEL ? { channel: process.env.CHANNEL } : {});
  const s = await login(browser, staff.username);
  const addHotel = `${R}/events/${ev.id}/records/hotels`;
  assert.equal((await s.page.goto(addHotel)).status(), 403, 'before: usual staff rights can\'t add a hotel');
  log(`${staff.username}: adding a hotel on ${ev.name} refused (403)`);

  const task = await db.task.create({ data: { eventId: ev.id, title: 'Book the team hotel (check)', category: 'Hotel', owners: { create: { userId: staff.id } } } });
  try {
    assert.equal((await s.page.goto(addHotel)).status(), 200, 'with an open Hotel task: the hotel form opens');
    log('with an open Hotel task: hotel form opens');

    await s.page.goto(`${R}/events/${ev.id}?tab=staff`);
    await s.page.getByText('Your open tasks here also let you edit Staff until they\'re done.').waitFor();
    log('event page says what the task unlocks');

    await s.page.goto(`${R}/events/${ev.id}?tab=tasks`);
    const row = s.page.locator(`#task-${task.id}`);
    await row.getByRole('link', { name: 'Do it in Hotel nights →' }).click();
    await s.page.waitForURL(/tab=staff/);
    log('event Tasks tab: "Do it in Hotel nights →" opens the Staff tab');

    await s.page.goto(`${R}/tasks?view=mine`);
    const link = s.page.locator(`#t-${task.id}`).getByRole('link', { name: 'Do it in Hotel nights →' });
    await link.waitFor();
    if (shots) await s.page.locator(`#t-${task.id}`).screenshot({ path: `${shots}/task-access-row.png` });
    log('Tasks page: "Do it in Hotel nights →" on their task');

    // The admin sees it on the event's Team access page
    const a = await login(browser, 'demo');
    await a.page.goto(`${R}/events/${ev.id}/access`);
    const usual = a.page.locator('.access-directory li', { hasText: staff.name });
    await usual.getByText('Edits staff').waitFor();
    assert.match(await usual.locator('.access-from-tasks .badge').getAttribute('title'), /Book the team hotel/);
    if (shots) await usual.screenshot({ path: `${shots}/task-access-admin.png` });
    log('Team access page: "From their tasks, until done: Edits staff"');

    // Done → the right goes again
    await s.page.goto(`${R}/tasks?view=mine`);
    await s.page.locator(`#t-${task.id}`).getByRole('button', { name: /Mark done/ }).click();
    await s.page.waitForLoadState('load');
    assert.equal((await db.task.findUnique({ where: { id: task.id } })).status, 'DONE');
    assert.equal((await s.page.goto(addHotel)).status(), 403, 'after done: refused again');
    log('ticked done: hotel form refused again');

    assert.deepEqual(s.errors, [], 'staff console clean');
    assert.deepEqual(a.errors, [], 'admin console clean');
    log('consoles clean');
  } finally {
    await db.task.delete({ where: { id: task.id } }).catch(() => {});
    await browser.close();
    await db.$disconnect();
  }
  console.log('task-access: all good');
})().catch((e) => { console.error(e); process.exit(1); });
