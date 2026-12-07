// Dropdowns (Ryan, 3 Dec): suggestion boxes (Area on a new task) show the whole list again after picking; the
// Attendance & dinner Yes / No / TBC cells are dropdowns that save without leaving the page; a demo data reload
// (new user ids) doesn't log anyone out. Consoles stay clean.
// Run with the Razor app on :5080 (or R=http://localhost:5081):  cd tools/parity && node dropdowns.cjs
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
const AREAS = 21; // Kinds.TaskCategories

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
  log('signed in → Dashboard');

  const ev = await db.event.findFirst({ where: { staff: { some: {} }, status: { not: 'CANCELLED' } }, orderBy: { startDate: 'asc' } });

  // 1. Area on a new task: whole list, pick, whole list again, typing narrows
  await page.goto(`${R}/events/${ev.id}/records/tasks`);
  const area = page.getByRole('combobox', { name: 'Area' });
  await area.click();
  const options = page.locator('.suggest-menu .select-menu-option');
  assert.equal(await options.count(), AREAS, 'every area shows on first open');
  await options.filter({ hasText: /^Travel$/ }).click();
  assert.equal(await area.inputValue(), 'Travel');
  assert.equal(await page.locator('.suggest-menu').count(), 0, 'list closes after picking');
  await area.click();
  assert.equal(await options.count(), AREAS, 'every area shows again after picking one');
  assert.equal(await page.locator('.suggest-menu [aria-selected="true"]').innerText(), 'Travel', 'the picked one is highlighted');
  if (shots) await page.screenshot({ path: `${shots}/area-after-pick.png` });
  await page.keyboard.press('Escape');
  await area.fill('pos');
  assert.deepEqual(await options.allInnerTexts(), ['Post-event'], 'typing narrows the list');
  await area.fill('Something new');
  assert.equal(await page.locator('.suggest-menu').count(), 0, 'a new area can be typed');
  await area.press('ArrowDown'); await area.fill('');
  assert.equal(await options.count(), AREAS);
  await page.keyboard.press('ArrowDown'); await page.keyboard.press('ArrowDown'); await page.keyboard.press('Enter');
  assert.equal(await area.inputValue(), 'Speakers', 'arrow keys + Enter pick');
  log('Area: full list on every open, narrows when typing, keyboard works');

  // 2. Attendance & dinner: dropdowns that save in place
  await page.goto(`${R}/events/${ev.id}?tab=staff&view=days`);
  const dinner = page.locator('select[data-yn][aria-label="Dinner"]').first();
  await dinner.waitFor();
  const rowId = await dinner.evaluate((s) => s.form.querySelector('[name=rowId]').value);
  const before = (await db.eventStaff.findUnique({ where: { id: rowId } })).dinner;
  const next = before === 'YES' ? 'NO' : 'YES';
  await page.evaluate(() => window.scrollTo(0, 300));
  await page.evaluate(() => { window.__stay = true; });
  await dinner.click();
  await page.locator('.select-menu .select-menu-option', { hasText: next === 'YES' ? /^Yes$/ : /^No$/ }).click();
  await page.waitForFunction(() => !document.documentElement.dataset.saving);
  assert.equal((await db.eventStaff.findUnique({ where: { id: rowId } })).dinner, next, 'dinner saved');
  assert.equal(await page.evaluate(() => window.__stay), true, 'the page did not reload');
  const fresh = page.locator(`form[data-live-key="staff|${rowId}|dinner|"] select`);
  assert.equal(await fresh.inputValue(), next);
  assert.match(await fresh.getAttribute('class'), next === 'YES' ? /green/ : /grey/, 'coloured by its value');
  assert.ok(Math.abs(await page.evaluate(() => window.scrollY) - 300) < 5, 'stayed at the same place');
  const day = page.locator('select[data-yn][aria-label^="Coming on this day"]').first();
  const dayKey = await day.evaluate((s) => s.form.dataset.liveKey);
  const dayWas = await day.inputValue();
  const dayNext = dayWas === 'TBC' ? 'NO' : 'TBC';
  await day.selectOption(dayNext);
  await page.waitForFunction(() => !document.documentElement.dataset.saving);
  assert.equal(await page.locator(`form[data-live-key="${dayKey}"] select`).inputValue(), dayNext, 'day saved and shown');
  assert.equal(await page.evaluate(() => window.__stay), true);
  if (shots) await page.screenshot({ path: `${shots}/attendance.png` });
  await page.reload();
  assert.equal(await page.locator(`form[data-live-key="${dayKey}"] select`).inputValue(), dayNext, 'still saved after a reload');
  await page.locator(`form[data-live-key="${dayKey}"] select`).selectOption(dayWas);
  await page.waitForFunction(() => !document.documentElement.dataset.saving);
  await db.eventStaff.update({ where: { id: rowId }, data: { dinner: before } });
  log('Attendance & dinner: Yes / No / TBC dropdowns save in place');

  // 3. Demo data reload gives the user a new id: a reload keeps them signed in
  const me = await db.user.findUnique({ where: { username: 'demo' } });
  const newId = `${me.id}r`;
  await db.$executeRawUnsafe('UPDATE "User" SET id = $1 WHERE id = $2', newId, me.id);
  try {
    await page.goto(`${R}/events`);
    assert.ok(!page.url().includes('/login'), 'still signed in after the ids changed');
    await page.getByRole('heading', { level: 1 }).waitFor();
    log('new user id after a demo reload: still signed in');
  } finally {
    await db.$executeRawUnsafe('UPDATE "User" SET id = $1 WHERE id = $2', me.id, newId);
  }

  assert.deepEqual(errors, [], 'console clean');
  log('console clean');
  await browser.close();
  await db.$disconnect();
})().catch(async (e) => { console.error(e); await db.$disconnect(); process.exit(1); });
