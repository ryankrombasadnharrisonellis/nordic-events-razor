// Event desk + badges in the Razor app, checked against the database and the Node API (same database):
// check-in by badge code, the same device reference twice, earliest time wins, refusals, session scan → CPD,
// offline queue (saved on the device, sent when back online), walk-in, badges, who may use the desk.
// Run with the Razor app on :5080 and the Node API on :3002.
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const R = process.env.R || 'http://localhost:5080';
const N = process.env.N || 'http://localhost:3002/api';
const log = (...a) => console.log('•', ...a);
process.env.DATABASE_URL = /DATABASE_URL="?([^"\n]+)/.exec(fs.readFileSync(path.join(__dirname, '../../.env'), 'utf8'))[1];
const { PrismaClient } = require(path.join(process.env.HOME, 'Projects/nordic-events/node_modules/@prisma/client'));
const db = new PrismaClient();
const started = new Date();
const activity = (eventId, summary) => db.activity.count({ where: { eventId, summary, createdAt: { gte: started } } });

async function nodeLogin(username) {
  const r = await fetch(`${N}/auth/login`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ username, password: 'demo1234' }) });
  const cookie = r.headers.get('set-cookie').split(';')[0];
  return (p) => fetch(`${N}${p}`, { headers: { cookie } }).then((x) => x.json());
}
async function razor(browser, username) {
  const ctx = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await ctx.newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error' && !/status of 40[034]|Failed to fetch|ERR_INTERNET_DISCONNECTED/.test(m.text())) errors.push(m.text()); });
  page.on('pageerror', (e) => errors.push(String(e)));
  await page.goto(`${R}/login`);
  await page.getByLabel(/username/i).fill(username); await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.getByRole('heading', { name: 'Dashboard', level: 1 }).waitFor();
  return { ctx, page, errors };
}
// Call the desk endpoint from the page (its token and cookie), like the queue does
const post = (page, eventId, body) => page.evaluate(async ([id, b]) => {
  const r = await fetch(`/events/${id}/desk`, { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: document.getElementById('desk-token').value }, body: JSON.stringify(b) });
  return { status: r.status, body: await r.json().catch(() => null) };
}, [eventId, body]);

(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });
  const api = await nodeLogin('demo');
  const ev = await db.event.findFirst({ where: { slug: 'nordic-conference-copenhagen-2027' } });
  const pool = await db.attendee.findMany({ where: { eventId: ev.id, status: 'REGISTERED', payment: { in: ['PAID', 'FOC'] } }, take: 4 });
  const [a1, a2, a3] = pool;
  const a = await razor(browser, 'demo');
  const p = a.page;
  await p.goto(`${R}/events/${ev.id}`);
  await p.getByRole('link', { name: 'Event desk' }).click();
  await p.getByRole('heading', { name: 'Event desk', level: 1 }).waitFor();

  // Scan a badge (typed code with a prefix and a dash, like a scanner might send)
  await p.fill('[data-scan-input]', `NE-${a1.badgeCode.slice(0, 6)}-${a1.badgeCode.slice(6)}`);
  await p.keyboard.press('Enter');
  await p.locator('[data-result].green').waitFor();
  assert.match(await p.locator('[data-result]').innerText(), new RegExp(`${a1.firstName} ${a1.lastName} checked in`));
  const node1 = (await api(`/events/${ev.slug}`)).attendees.find((x) => x.id === a1.id);
  assert.equal(node1.status, 'CHECKED_IN');
  log(`scan: ${a1.firstName} ${a1.lastName} checked in by badge code (Node sees CHECKED_IN)`);
  await p.fill('[data-scan-input]', a1.badgeCode); await p.keyboard.press('Enter');
  await p.locator('[data-result].amber').waitFor();
  assert.match(await p.locator('[data-result]').innerText(), /already checked in at \d\d:\d\d by Demo Admin/);
  log('scan again: "already checked in at … by Demo Admin" (nothing sent)');

  // The same device reference twice: done once, the second gets the saved answer; earliest time wins
  const ref = `desk-check-${Date.now().toString(36)}`;
  const at = new Date(Date.now() - 20 * 60000).toISOString();
  const one = await post(p, ev.id, { ref, kind: 'checkin', attendeeId: a2.id, at: new Date(Date.now() - 5 * 60000).toISOString() });
  const two = await post(p, ev.id, { ref, kind: 'checkin', attendeeId: a2.id });
  assert.equal(one.body.outcome, 'checked_in'); assert.equal(two.body.replay, true); assert.equal(two.body.outcome, 'checked_in');
  assert.equal(await activity(ev.id, `Checked in ${a2.firstName} ${a2.lastName}`), 1, 'one activity row');
  const earlier = await post(p, ev.id, { ref: `${ref}-b`, kind: 'checkin', attendeeId: a2.id, at });
  assert.equal(earlier.body.outcome, 'already');
  assert.equal((await db.attendee.findUnique({ where: { id: a2.id } })).checkedInAt.toISOString(), at.replace(/\.\d+Z$/, (m) => m), 'earliest time kept');
  log('same reference twice → done once (replay), one activity row; a later-arriving earlier scan moves the time back');

  // Refusals the desk can act on
  const cancelled = await db.attendee.findFirst({ where: { eventId: ev.id, payment: 'CANCELLED' } });
  if (cancelled) {
    const r = await post(p, ev.id, { ref: `${ref}-c`, kind: 'checkin', attendeeId: cancelled.id });
    assert.equal(r.body.ok, false); assert.equal(r.body.outcome, 'cancelled');
    log(`cancelled ticket refused: "${r.body.message}"`);
  }
  const other = await db.attendee.findFirst({ where: { eventId: { not: ev.id } } });
  const r2 = await post(p, ev.id, { ref: `${ref}-d`, kind: 'checkin', code: other.badgeCode });
  assert.equal(r2.body.outcome, 'other_event');
  const r3 = await post(p, ev.id, { ref: `${ref}-e`, kind: 'checkin', code: 'ZZZZZZZZZZZZ' });
  assert.equal(r3.body.outcome, 'not_found');
  log('badge from another event and an unknown badge refused with the reason');

  // Session attendance → CPD on the Attendees tab
  const s = await db.session.findFirst({ where: { eventId: ev.id, cpdPoints: { gt: 0 } }, orderBy: { startsAt: 'asc' } });
  const dayKey = new Intl.DateTimeFormat('en-CA', { timeZone: ev.timezone }).format(s.startsAt);
  await p.goto(`${R}/events/${ev.id}/desk?day=${dayKey}`);
  await p.getByRole('button', { name: 'Session attendance' }).click();
  await p.selectOption('[data-session-select]', s.id);
  await p.fill('[data-scan-input]', a1.badgeCode); await p.keyboard.press('Enter');
  await p.locator('[data-result]:not([hidden])').waitFor();
  const said = await p.locator('[data-result]').innerText();
  assert.match(said, new RegExp(`${a1.firstName} ${a1.lastName} (is in|was already scanned into) `), said);
  assert.ok(await db.sessionAttendance.findFirst({ where: { sessionId: s.id, attendeeId: a1.id } }));
  await p.goto(`${R}/events/${ev.id}?tab=attendees&q=${encodeURIComponent(a1.lastName)}`);
  const cpd = await p.locator(`#a-${a1.id} td.right.small`).last().innerText();
  assert.ok(Number(cpd) >= s.cpdPoints, `CPD column shows at least ${s.cpdPoints}`);
  log(`session scan into "${s.title}" → CPD ${cpd} on the Attendees tab`);

  // Offline: the scan is saved on the device, shown waiting, and sent when the connection is back
  await p.goto(`${R}/events/${ev.id}/desk`);
  await a.ctx.setOffline(true);
  await p.fill('[data-scan-input]', a3.badgeCode); await p.keyboard.press('Enter');
  await p.locator('[data-result].amber').waitFor();
  assert.match(await p.locator('[data-result]').innerText(), /saved on this device/);
  assert.match(await p.locator('[data-net]').innerText(), /Offline/);
  const stored = await p.evaluate((k) => localStorage.getItem(k), `nge-razor-desk-queue:${ev.id}`);
  assert.ok(stored.includes(a3.id), 'kept in localStorage');
  assert.equal((await db.attendee.findUnique({ where: { id: a3.id } })).status, 'REGISTERED');
  await a.ctx.setOffline(false);
  await p.evaluate(() => window.dispatchEvent(new Event('online')));
  await p.waitForFunction((k) => (localStorage.getItem(k) || '[]') === '[]', `nge-razor-desk-queue:${ev.id}`, { timeout: 30000 });
  assert.equal((await db.attendee.findUnique({ where: { id: a3.id } })).status, 'CHECKED_IN');
  log('offline scan saved on the device ("Waiting to send"), sent when back online - checked in');

  // Walk-in through the dialog
  const stamp = Date.now() % 100000;
  await p.getByRole('button', { name: '+ Walk-in' }).click();
  await p.fill('[data-walkin-form] input[name="firstName"]', 'Desk');
  await p.fill('[data-walkin-form] input[name="lastName"]', `Walkin${stamp}`);
  await p.locator('[data-walkin-form] button[value="save"]').click();
  await p.locator('[data-result].green').waitFor();
  const walk = await db.attendee.findFirst({ where: { eventId: ev.id, lastName: `Walkin${stamp}` } });
  assert.equal(walk.isWalkIn, true); assert.equal(walk.status, 'CHECKED_IN'); assert.ok(walk.badgeCode);
  log('walk-in registered and checked in from the desk (with a badge code)');

  // Badges: QR codes, pick, mark printed (one activity row)
  await p.goto(`${R}/events/${ev.id}/badges?ids=${walk.id}`);
  assert.equal(await p.locator('.name-badge.picked').count(), 1);
  assert.equal(await p.locator('.name-badge .nb-qr svg').count(), 1, 'QR code drawn');
  await p.getByRole('button', { name: 'Mark picked as printed' }).click();
  assert.match(await p.locator('.flash').innerText(), /1 badge marked as printed/);
  assert.equal((await db.attendee.findUnique({ where: { id: walk.id } })).badgePrinted, 'YES');
  log('badge for the walk-in: QR code, marked printed');

  // Who may use the desk
  const v = await razor(browser, 'viewer');
  await v.page.goto(`${R}/events/${ev.id}/desk`);
  assert.equal(await v.page.locator('[data-scan-form]').count(), 0, 'viewer: look-up only');
  const vr = await post(v.page, ev.id, { ref: `${ref}-v`, kind: 'checkin', attendeeId: a1.id });
  assert.equal(vr.status, 403);
  const forged = await v.page.evaluate(async (id) => (await fetch(`/events/${id}/desk`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}' })).status, ev.id);
  assert.equal(forged, 400, 'no anti-forgery token → refused');
  log('viewer: desk is look-up only, check-in refused (403); a request without the page token refused (400)');

  for (const x of [a, v]) assert.deepEqual(x.errors, [], 'browser console clean');
  log('browser consoles clean');
  await browser.close();
  await db.$disconnect();
})().catch(async (e) => { console.error(e); await db.$disconnect(); process.exit(1); });
