// Team access + editing records on the event tabs (tasks, delegates, cost lines) in the Razor app.
// Reads the database (nordic_events_razor, from ../../.env) to check one Activity row per change.
// Run with the app on :5080:  cd tools/parity && node records.cjs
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
const started = new Date();
const activity = (eventId, summary) => db.activity.count({ where: { eventId, summary, createdAt: { gte: started } } });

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
  return { page, errors, close: () => ctx.close() };
}
// Send the form on the page twice, exactly as filled in (a double click / resend)
async function submitTwice(page, selector = 'form[data-record-form]') {
  const status = await page.evaluate(async (sel) => {
    const f = document.querySelector(sel);
    const send = () => fetch(f.action, { method: 'POST', body: new FormData(f), redirect: 'manual' }).then((r) => (r.type === 'opaqueredirect' ? 302 : r.status));
    return [await send(), await send()];
  }, selector);
  return status;
}
const pick = (page, name, value) => page.locator(`label.check-chip:has(input[name="${name}"][value="${value}"])`).click();
const flash = (page) => page.locator('.flash').innerText();

(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });
  const stamp = Date.now() % 100000;
  const ev = await db.event.findFirst({ where: { slug: 'fm-expo-amsterdam-2027' }, select: { id: true, name: true, ownerId: true } });
  const grace = await db.user.findFirst({ where: { username: 'grace' } });
  const tom = await db.user.findFirst({ where: { username: 'tom' } });
  await db.eventAccess.deleteMany({ where: { eventId: ev.id, userId: grace.id } });
  const admin = await razor(browser, 'demo');
  const { page } = admin;

  // ── Team access ──
  await page.goto(`${R}/events/${ev.id}`);
  await page.getByRole('link', { name: 'Team access' }).click();
  await page.getByRole('heading', { name: 'Team access', level: 1 }).waitFor();
  await page.selectOption('select[name="userId"]', grace.id);
  await page.check('input[name="preset"][value="tasks"]');
  await page.getByRole('button', { name: 'Add to event', exact: true }).click();
  assert.match(await flash(page), /Grace Okafor added as tasks only/);
  const row = page.locator(`#p-${grace.id}`);
  assert.match(await row.innerText(), /Can only look · staff & travel, agenda & speakers, food, event materials, budget & revenue, attendees, pricing & orders, post-event hidden/);
  assert.equal(await activity(ev.id, 'Gave access to Grace Okafor'), 1);
  log('access: Grace added as "Tasks only", summary and one activity row');

  // Grace now sees only Overview and Tasks, with the notice
  const g = await razor(browser, 'grace');
  await g.page.goto(`${R}/events/${ev.id}`);
  const tabs = await g.page.locator('nav.tabs a.tab').allInnerTexts();
  assert.deepEqual(tabs, ['Overview', 'Tasks', 'Files & notes']);
  assert.match(await g.page.locator('.access-note').innerText(), /some tabs are hidden for you, and budget and revenue figures are hidden/);
  assert.equal((await g.page.goto(`${R}/events/${ev.id}/records/attendees`)).status(), 403, 'hidden area: no form');
  assert.equal((await g.page.goto(`${R}/events/${ev.id}/access`)).status(), 403, 'not an access manager');
  log('access: Grace sees Overview, Tasks and Files & notes only; attendees form and Team access refused (403)');

  // Fine-tune: attendees can edit, abilities; the same form sent twice logs once
  await page.goto(`${R}/events/${ev.id}/access?open=${grace.id}`);
  await row.locator('label.lvl-edit:has(input[name="area_attendees"])').click();
  await row.locator('input[name="canChangeStatus"]').check();
  const twice = await submitTwice(page, `#p-${grace.id} details form`);
  assert.deepEqual(twice, [302, 302]);
  assert.equal(await activity(ev.id, 'Changed access for Grace Okafor'), 1, 'one row for two identical sends');
  const saved = await db.eventAccess.findFirst({ where: { eventId: ev.id, userId: grace.id } });
  assert.equal(saved.areas.attendees, 'edit'); assert.equal(saved.canChangeStatus, true); assert.equal(saved.areas.budget, 'hidden');
  log('access: fine-tune saved (attendees: edit, change status); sent twice → one activity row');
  await g.page.goto(`${R}/events/${ev.id}`);
  assert.deepEqual(await g.page.locator('nav.tabs a.tab').allInnerTexts(), ['Overview', 'Tasks', 'Attendees', 'Files & notes']);
  assert.equal(await g.page.locator('#status-pick').count(), 1, 'can change status');
  log('access: Grace now sees Attendees and the status picker');

  // ── Tasks ──
  const title = `Razor check task ${stamp}`;
  await page.goto(`${R}/events/${ev.id}?tab=tasks`);
  await page.getByRole('link', { name: '+ Add task' }).click();
  await page.fill('#f-title', title);
  await pick(page, 'ownerIds', tom.id);
  await page.fill('#f-dueDate', '2026-12-20');
  await page.selectOption('#f-priority', 'HIGH');
  const sent = await submitTwice(page);
  assert.deepEqual(sent, [302, 302]);
  const made = await db.task.findMany({ where: { eventId: ev.id, title }, include: { owners: true } });
  assert.equal(made.length, 1, 'the same add form sent twice adds one task');
  assert.deepEqual(made[0].owners.map((o) => o.userId), [tom.id]);
  assert.equal(made[0].priority, 'HIGH'); assert.equal(made[0].dueDate.toISOString(), '2026-12-20T12:00:00.000Z');
  assert.equal(await activity(ev.id, `Added task "${title}"`), 1);
  log('tasks: added with owner Tom, due 20 Dec (midday UTC), sent twice → one task, one activity row');

  // Tom (staff) edits his own task; owners field is shown but not his to change; others' tasks have no edit link
  const t = await razor(browser, 'tom');
  await t.page.goto(`${R}/events/${ev.id}?tab=tasks&view=all&q=${encodeURIComponent(title)}`);
  await t.page.getByRole('link', { name: title }).click();
  assert.equal(await t.page.locator('input[name="ownerIds"]').first().isDisabled(), true);
  await t.page.selectOption('#f-status', 'IN_PROGRESS');
  await t.page.getByRole('button', { name: 'Save changes' }).click();
  assert.match(await flash(t.page), /Saved/);
  assert.equal(await activity(ev.id, `Task "${title}" moved to in progress`), 1);
  const other = await db.task.findFirst({ where: { eventId: ev.id, owners: { none: { userId: tom.id } } } });
  assert.equal((await t.page.goto(`${R}/events/${ev.id}/records/tasks/${other.id}`)).status(), 403, 'not his task');
  log('tasks: Tom moves his own task to In progress; someone else\'s task refused (403)');
  // Tom adds a task: he owns it
  await t.page.goto(`${R}/events/${ev.id}/records/tasks`);
  await t.page.fill('#f-title', `${title} (Tom)`);
  await t.page.getByRole('button', { name: 'Add task' }).click();
  const tomTask = await db.task.findFirst({ where: { eventId: ev.id, title: `${title} (Tom)` }, include: { owners: true } });
  assert.deepEqual(tomTask.owners.map((o) => o.userId), [tom.id]);
  log('tasks: a task Tom adds is his');

  // Admin changes owners → one "Owners of" line; deletes Tom's task
  await page.goto(`${R}/events/${ev.id}/records/tasks/${made[0].id}`);
  await pick(page, 'ownerIds', grace.id);
  await page.getByRole('button', { name: 'Save changes' }).click();
  assert.equal(await activity(ev.id, `Owners of "${title}": Grace Okafor, Tom Whitfield`), 1);
  await page.goto(`${R}/events/${ev.id}/records/tasks/${tomTask.id}`);
  page.once('dialog', (d) => d.accept());
  await page.getByRole('button', { name: 'Delete task' }).click();
  assert.match(await flash(page), /Task removed/);
  assert.equal(await db.task.count({ where: { id: tomTask.id } }), 0);
  log('tasks: owners changed (one activity line), Tom\'s task deleted after the confirm');

  // Checklist: adding the same one twice adds it once
  const have = new Set((await db.task.findMany({ where: { eventId: ev.id }, select: { title: true } })).map((x) => x.title.trim().toLowerCase()));
  const tpl = (await db.checklistTemplate.findMany({ include: { items: true } }))
    .sort((a, b) => b.items.filter((i) => !have.has(i.title.trim().toLowerCase())).length - a.items.filter((i) => !have.has(i.title.trim().toLowerCase())).length)[0];
  const fresh = tpl.items.filter((i) => !have.has(i.title.trim().toLowerCase())).length;
  await page.goto(`${R}/events/${ev.id}?tab=tasks`);
  await page.locator('details.tab-extra summary').click();
  await page.selectOption('select[name="templateId"]', tpl.id);
  const before = await db.task.count({ where: { eventId: ev.id } });
  await submitTwice(page, 'details.tab-extra form');
  const after = await db.task.count({ where: { eventId: ev.id } });
  const titles = new Set((await db.task.findMany({ where: { eventId: ev.id }, select: { title: true } })).map((x) => x.title.trim().toLowerCase()));
  assert.ok(tpl.items.every((i) => titles.has(i.title.trim().toLowerCase())), 'every step is on the event');
  assert.equal(after - before, fresh, 'each missing step added once, even though the form was sent twice');
  assert.equal(await activity(ev.id, `Added ${fresh} tasks from "${tpl.name}"`) + (fresh === 0 ? 1 : 0), 1);
  log(`checklist "${tpl.name}": ${after - before} new steps (rest already there), sent twice → added once`);

  // ── Delegates ──
  const email = `razor.check.${stamp}@example.com`;
  await page.goto(`${R}/events/${ev.id}?tab=attendees`);
  await page.getByRole('link', { name: '+ Add delegate' }).click();
  await page.fill('#f-firstName', 'Razor'); await page.fill('#f-lastName', `Check${stamp}`); await page.fill('#f-email', email.toUpperCase());
  await page.getByRole('button', { name: 'Add delegate' }).click();
  assert.match(await flash(page), /Delegate added/);
  const a = await db.attendee.findFirst({ where: { eventId: ev.id, email } });
  assert.ok(a, 'saved with the email in lower case'); assert.equal(a.vmsMatchStatus, 'NOT_SYNCED');
  await page.goto(`${R}/events/${ev.id}/records/attendees`);
  await page.fill('#f-firstName', 'Second'); await page.fill('#f-lastName', 'Person'); await page.fill('#f-email', email);
  await page.getByRole('button', { name: 'Add delegate' }).click();
  assert.match(await page.getByRole('alert').innerText(), new RegExp(`Razor Check${stamp} is already registered with that email`));
  log('delegates: added (email lower-cased, NOT_SYNCED); same email again refused');

  // Laura (finance) may only change payment fields
  const l = await razor(browser, 'laura');
  await l.page.goto(`${R}/events/${ev.id}/records/attendees/${a.id}`);
  assert.equal(await l.page.locator('#f-firstName').isDisabled(), true);
  await l.page.selectOption('#f-payment', 'PAID');
  await l.page.fill('#f-paymentNote', 'Paid by card');
  await l.page.getByRole('button', { name: 'Save changes' }).click();
  const paid = await db.attendee.findUnique({ where: { id: a.id } });
  assert.equal(paid.payment, 'PAID'); assert.equal(paid.paymentNote, 'Paid by card'); assert.equal(paid.firstName, 'Razor');
  assert.equal(await l.page.locator('text=+ Add delegate').count(), 0);
  log('delegates: Laura (finance) can change payment only');

  // Tom adds a walk-in: checked in at once (the "+ Walk-in" button is hidden for now; the form still works)
  await t.page.goto(`${R}/events/${ev.id}?tab=attendees`);
  assert.equal(await t.page.getByRole('link', { name: '+ Walk-in' }).count(), 0, 'Walk-in button hidden');
  await t.page.goto(`${R}/events/${ev.id}/records/walk-in`);
  await t.page.fill('#f-firstName', 'Walk'); await t.page.fill('#f-lastName', `In${stamp}`);
  await t.page.getByRole('button', { name: 'Check in' }).click();
  const w = await db.attendee.findFirst({ where: { eventId: ev.id, lastName: `In${stamp}` } });
  assert.equal(w.isWalkIn, true); assert.equal(w.status, 'CHECKED_IN'); assert.ok(w.checkedInAt); assert.equal(w.ticketType, 'Walk-in');
  assert.equal(await activity(ev.id, `Added delegate: Walk In${stamp} (walk-in)`), 1);
  assert.equal((await t.page.goto(`${R}/events/${ev.id}/records/attendees`)).status(), 403, 'staff add only walk-ins');
  log('delegates: Tom adds a walk-in (checked in); a normal delegate form refused for him');

  // ── Cost lines ──
  await page.goto(`${R}/events/${ev.id}?tab=budget`);
  await page.getByRole('link', { name: '+ Add a cost line' }).click();
  await page.selectOption('#f-category', 'PRINT_AND_DESIGN');
  await page.fill('#f-description', `Razor check banners ${stamp}`);
  await page.fill('#f-qty', '2'); await page.fill('#f-unitPrice', '125.50'); await page.fill('#f-vatRate', '20');
  assert.equal(await page.locator('#f-paidAt').isVisible(), false, 'Paid on shows only for Paid');
  await page.getByRole('button', { name: 'Add line' }).click();
  const line = await db.budgetLine.findFirst({ where: { eventId: ev.id, description: `Razor check banners ${stamp}` } });
  assert.equal(String(line.planned), '251'); assert.equal(String(line.vatRate), '0.2');
  assert.equal(await page.locator(`#b-${line.id}`).count(), 1, 'shown on the budget tab');
  log('cost lines: 2 × 125.50 → 251 total, VAT 20% saved as 0.2, shown on the Budget tab');
  // An event manager can't mark it paid; finance can
  const s = await razor(browser, 'sofie');
  await s.page.goto(`${R}/events/${ev.id}/records/budget-lines/${line.id}`);
  assert.equal(await s.page.locator('#f-status option[value="PAID"]').isDisabled(), true);
  await l.page.goto(`${R}/events/${ev.id}/records/budget-lines/${line.id}`);
  await l.page.selectOption('#f-status', 'PAID');
  assert.equal(await l.page.locator('#f-paidAt').isVisible(), true);
  await l.page.getByRole('button', { name: 'Save changes' }).click();
  const paidLine = await db.budgetLine.findUnique({ where: { id: line.id } });
  assert.equal(paidLine.status, 'PAID'); assert.ok(paidLine.paidAt);
  assert.equal(await activity(ev.id, `Budget line "Razor check banners ${stamp}" marked paid`), 1);
  assert.equal((await t.page.goto(`${R}/events/${ev.id}/records/budget-lines/${line.id}`)).status(), 403, 'staff: no cost lines');
  log('cost lines: Paid is Finance only (disabled for Sofie); Laura marks it paid (date set); Tom refused');

  // Viewer: no forms
  const v = await razor(browser, 'viewer');
  assert.equal((await v.page.goto(`${R}/events/${ev.id}/records/tasks`)).status(), 403);
  log('viewer: refused (403)');

  // Remove Grace's access again
  await page.goto(`${R}/events/${ev.id}/access`);
  page.once('dialog', (d) => d.accept());
  await row.getByRole('button', { name: 'Remove' }).click();
  assert.match(await flash(page), /Grace Okafor removed/);
  assert.equal(await activity(ev.id, "Removed Grace Okafor's access"), 1);
  log('access: removed (one activity row)');

  for (const x of [admin, g, t, l, s, v]) assert.deepEqual(x.errors, [], 'browser console clean');
  log('browser consoles clean');
  await browser.close();
  await db.$disconnect();
})().catch(async (e) => { console.error(e); await db.$disconnect(); process.exit(1); });
