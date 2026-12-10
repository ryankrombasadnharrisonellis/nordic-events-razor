// Event materials in four parts (Ryan, 10 Dec, laid out like the Design & Marketing Hub's kit list):
// Stands, banners & print · Product stock · Day boxes · Boxes. Checks each view, that tests / supplements are only
// under Product stock, that a quantity and a status save from the row, that old links still open the right view,
// a viewer sees badges and no editing, and nothing scrolls sideways at 390 px. Consoles stay clean.
// Run with the Razor app on :5080 (or R=http://localhost:5081):  cd tools/parity && node materials-layout.cjs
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

async function login(browser, user, width = 1280) {
  const ctx = await browser.newContext({ viewport: { width, height: 900 } });
  const page = await ctx.newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error' && !/status of 40[34]/.test(m.text())) errors.push(m.text()); });
  page.on('pageerror', (e) => errors.push(String(e)));
  await page.goto(`${R}/login`);
  await page.getByLabel(/username/i).fill(user); await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.waitForLoadState('networkidle');
  return { page, errors, ctx };
}

(async () => {
  const browser = await chromium.launch(process.env.CHANNEL ? { channel: process.env.CHANNEL } : {});
  const ev = await db.event.findFirst({ where: { stockLines: { some: {} } }, include: { kit: { include: { catalogueItem: true } }, stockLines: true } });
  const { page, errors } = await login(browser, 'demo');

  // 1. Stands, banners & print: drops, sections, rows; no test kits or supplements for sale
  await page.goto(`${R}/events/${ev.id}?tab=kit`);
  assert.equal(await page.locator('nav.sub-views a').count(), 4);
  assert.match(await page.locator('nav.sub-views a.active').innerText(), /Stands, banners & print/);
  assert.ok(await page.locator('.drops .drop-stat').count() >= 4, 'drop stats');
  const products = ev.kit.filter((k) => k.catalogueItem?.category === 'TEST_KIT' || ['test kits', 'supplements for sale'].includes((k.group || '').trim().toLowerCase()));
  assert.equal(await page.locator('.kit-row').count(), ev.kit.length - products.length, 'every non-product line once');
  for (const k of products) assert.equal(await page.locator(`#k-${k.id}`).count(), 0, 'product line not under materials');
  log(`stands, banners & print: ${ev.kit.length - products.length} rows, ${products.length} product lines moved out`);

  // 2. A quantity and a status save from the row (then put back)
  const row = ev.kit.find((k) => !products.includes(k) && k.status === 'REQUESTED') || ev.kit.find((k) => !products.includes(k));
  const qty = page.locator(`#k-${row.id} .kit-q input[type=number]`);
  const saved = async (test) => { for (let i = 0; i < 30; i++) { if (test(await db.eventKitItem.findUnique({ where: { id: row.id } }))) return true; await page.waitForTimeout(250); } return false; };
  await qty.fill(String(row.quantity + 1)); await qty.press('Enter');
  assert.ok(await saved((k) => k.quantity === row.quantity + 1), 'quantity saved');
  await page.waitForLoadState('networkidle');
  await page.locator(`#k-${row.id} .kit-st select`).selectOption('PACKED');
  assert.ok(await saved((k) => k.status === 'PACKED'), 'status saved');
  await db.eventKitItem.update({ where: { id: row.id }, data: { quantity: row.quantity, status: row.status } });
  log('quantity and status save from the row');

  // 3. Filters and search
  await page.locator('nav.chips a', { hasText: 'To print / order' }).click();
  await page.waitForURL(/show=order/);
  await page.locator('.kit-search input[type=search]').fill('zzz-nothing'); await page.locator('.kit-search input[type=search]').press('Enter');
  await page.waitForURL(/q=zzz-nothing/);
  assert.match(await page.locator('.kit-empty').innerText(), /Nothing matches/);
  log('filters and search');

  // 4. Product stock: every stock line, tests / supplements grouped, pick list opens
  await page.goto(`${R}/events/${ev.id}?tab=kit&view=stock`);
  assert.equal(await page.locator('.kit-row.prod').count(), ev.stockLines.length);
  assert.ok(await page.locator('.kit-sec', { hasText: /Supplements|Tests/ }).count() >= 1);
  await page.getByRole('link', { name: 'Print pick list' }).first().click();
  await page.getByRole('heading', { name: /Pick list/ }).waitFor();
  log(`product stock: ${ev.stockLines.length} lines, pick list`);

  // 5. Old links: clashes → Stands, banners & print with the clash filter; boxes → Day boxes; assets → Boxes
  await page.goto(`${R}/events/${ev.id}?tab=kit&view=clashes`);
  assert.match(await page.locator('nav.sub-views a.active').innerText(), /Stands/);
  assert.match(await page.locator('nav.chips a.on').innerText(), /Booked by another event/);
  await page.goto(`${R}/events/${ev.id}?tab=kit&view=boxes`);
  await page.getByRole('heading', { name: 'Materials by day box' }).waitFor();
  const boxEvent = await db.asset.findFirst({ where: { eventId: { not: null } } });
  await page.goto(`${R}/events/${boxEvent.eventId}?tab=kit&view=assets`);
  assert.ok(await page.locator(`#box-${boxEvent.id}`).count() === 1, 'box on its event');
  log('old links open the right view; boxes listed');

  // 6. Viewer: badges, no inputs, no add buttons
  const v = await login(browser, 'viewer');
  await v.page.goto(`${R}/events/${ev.id}?tab=kit`);
  assert.equal(await v.page.locator('.kit-row input[type=number], .kit-row select').count(), 0);
  assert.ok(await v.page.locator('.kit-row .badge').count() > 0);
  assert.equal(await v.page.getByRole('link', { name: /\+ Add from catalogue/ }).count(), 0);
  log('viewer: read only');

  // 7. Phone width: no sideways scroll on any view
  const p = await login(browser, 'demo', 390);
  for (const view of ['list', 'stock', 'boxes', 'assets']) {
    await p.page.goto(`${R}/events/${view === 'assets' ? boxEvent.eventId : ev.id}?tab=kit&view=${view}`);
    const over = await p.page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
    assert.ok(over <= 1, `${view} fits at 390 px (${over}px over)`);
  }
  log('390 px: every view fits');

  assert.deepEqual([...errors, ...v.errors, ...p.errors], []);
  log('consoles clean');
  await browser.close(); await db.$disconnect();
  console.log('materials-layout: all good');
})().catch(async (e) => { console.error(e); await db.$disconnect(); process.exit(1); });
