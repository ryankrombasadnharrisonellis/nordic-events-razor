// Save buttons (Ryan, 5 Dec): when anything in a form is changed, its Save button turns amber until it is saved;
// undoing the change turns it back. Covers a plain edit form, a dropdown, a step-by-step form, a record form, a
// staff text cell and the guide editor. Nothing is saved. Consoles stay clean.
// Run with the Razor app on :5080 (or R=http://localhost:5081):  cd tools/parity && node unsaved.cjs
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

(async () => {
  const browser = await chromium.launch(process.env.CHANNEL ? { channel: process.env.CHANNEL } : {});
  const ctx = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await ctx.newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error' && !/status of 40[34]/.test(m.text())) errors.push(m.text()); });
  page.on('pageerror', (e) => errors.push(String(e)));
  await page.goto(`${R}/login`);
  await page.getByLabel(/username/i).fill('demo'); await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.getByRole('heading', { name: 'Dashboard', level: 1 }).waitFor();

  const amber = (btn) => btn.evaluate((b) => b.classList.contains('needs-save'));
  const ev = await db.event.findFirst({ where: { staff: { some: {} }, status: { not: 'CANCELLED' } }, orderBy: { startDate: 'asc' } });

  // 1. Edit event (step-by-step, Save on every step): type → amber, undo → teal
  await page.goto(`${R}/events/${ev.id}/edit`);
  await page.waitForLoadState('load');
  const save = page.getByRole('button', { name: /^Save changes/ });
  assert.equal(await amber(save), false, 'Save starts teal');
  const name = page.locator('input[name$="Name"]').first();
  const was = await name.inputValue();
  await name.fill(`${was} x`);
  assert.equal(await amber(save), true, 'typing turns Save amber');
  await page.waitForTimeout(300);
  const colour = await save.evaluate((b) => getComputedStyle(b).backgroundColor);
  assert.equal(colour, 'rgb(166, 88, 0)', 'amber is the --c-amber token');
  if (shots) await save.screenshot({ path: `${shots}/unsaved-save.png` });
  await name.fill(was);
  assert.equal(await amber(save), false, 'undoing the change turns it back');
  log('edit event: amber on change, teal after undo');

  // 2. A branded dropdown on the same form
  const sel = page.locator('.form-step.is-current select').first();
  if (await sel.count()) {
    const before = await sel.inputValue();
    const other = await sel.evaluate((s, v) => [...s.options].find((o) => o.value !== v && o.value)?.value, before);
    if (other) {
      await sel.selectOption(other);
      assert.equal(await amber(save), true, 'picking from a dropdown turns Save amber');
      await sel.selectOption(before);
      assert.equal(await amber(save), false);
      log('dropdown: amber on change, teal after undo');
    }
  }

  // 3. Record form (edit a task)
  const task = await db.task.findFirst({ where: { eventId: ev.id } });
  await page.goto(`${R}/events/${ev.id}/records/tasks/${task.id}`);
  await page.waitForLoadState('load');
  const rsave = page.getByRole('button', { name: /^Save changes/ });
  assert.equal(await amber(rsave), false);
  await page.locator('textarea, input[type=text], input:not([type])').first().type('!');
  assert.equal(await amber(rsave), true, 'record form Save turns amber');
  log('record form: amber on change');

  // 4. New record ("Add …" button marked data-save) on its last step
  await page.goto(`${R}/events/${ev.id}/records/tasks`);
  await page.waitForLoadState('load');
  const add = page.locator('button[data-save]');
  await page.locator('input[name="title"], input[name="Title"]').first().fill('Book the coach');
  if (await add.isVisible()) assert.equal(await amber(add), true, 'Add button turns amber once something is typed');
  log('new record: amber once filled in');

  // 5. Staff tab text cell (small ghost Save)
  await page.goto(`${R}/events/${ev.id}?tab=staff`);
  await page.waitForLoadState('load');
  const cell = page.locator('form.quick-text').first();
  if (await cell.count()) {
    const input = cell.locator('input:not([type=hidden])');
    const btn = cell.getByRole('button', { name: /^Save/ });
    assert.equal(await amber(btn), false);
    await input.fill((await input.getAttribute('type')) === 'date' ? '2027-01-14' : 'Room 214');
    assert.equal(await amber(btn), true, 'staff cell Save turns amber');
    if (shots) await cell.screenshot({ path: `${shots}/unsaved-cell.png` });
    log('staff cell: amber on change');
  }

  // 6. Guide editor (Save filled, "Save and preview" stays plain)
  await page.goto(`${R}/events/${ev.id}/guides/delegate/edit`);
  await page.waitForLoadState('load');
  const gsave = page.locator('.form-bar button[type=submit]', { hasText: /^Save\b(?! and)/ });
  if (await gsave.count()) {
    page.once('dialog', (d) => d.accept());
    await page.locator('textarea:visible, input[type=text]:visible').first().type(' x');
    assert.equal(await amber(gsave), true, 'guide Save turns amber');
    assert.equal(await amber(page.getByRole('button', { name: /^Save and preview/ })), false, 'only one amber button');
    log('guide editor: Save amber, Save and preview plain');
  }

  page.removeAllListeners('dialog');
  page.on('dialog', (d) => d.accept());
  await page.goto(`${R}/dashboard`).catch(() => {});
  assert.deepEqual(errors, [], 'console clean');
  log('console clean');
  await browser.close();
  await db.$disconnect();
})().catch(async (e) => { console.error(e); await db.$disconnect(); process.exit(1); });
