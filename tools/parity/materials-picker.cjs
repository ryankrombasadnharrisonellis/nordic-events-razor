// Event materials (Ryan, 5 Dec): filters keep your place; Add from catalogue only offers what we can send, capped at
// what's free; events whose materials were sent don't offer it; Guides "Back" returns to the Agenda tab; Event settings
// steps explain themselves. Adds one item to a planning event. Consoles stay clean.
// Run with the Razor app on :5080 (or R=http://localhost:5081):  cd tools/parity && node materials-picker.cjs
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
const SENT = ['SHIPPED', 'AT_VENUE', 'RETURNING', 'RETURNED', 'CONSUMED'];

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

  const events = await db.event.findMany({ where: { status: { notIn: ['CANCELLED', 'CLOSED'] } }, include: { kit: true }, orderBy: { startDate: 'asc' } });
  const planning = events.find((e) => e.kit.length > 5 && !e.kit.some((k) => SENT.includes(k.status)));
  const sent = events.find((e) => e.kit.some((k) => SENT.includes(k.status)));

  // 1. Filters on Event materials keep the scroll position
  await page.goto(`${R}/events/${planning.id}?tab=kit`);
  const chip = page.locator('nav.chips a').nth(1);
  await chip.scrollIntoViewIfNeeded();
  await page.evaluate(() => window.scrollBy(0, 120));
  const before = await page.evaluate(() => [window.scrollY, document.querySelector('main')?.scrollTop ?? 0]);
  assert.ok(before[0] + before[1] > 0, 'scrolled down');
  await chip.click();
  await page.waitForURL(/show=order/);
  await page.waitForTimeout(400);
  // A shorter list can end sooner than where we were, so the page may scroll up a little - never back to the top,
  // and the filters stay on screen
  const after = await page.evaluate(() => {
    const at = window.scrollY + (document.querySelector('main')?.scrollTop ?? 0);
    const r = document.querySelector('nav.chips').getBoundingClientRect();
    return { at, chipsOnScreen: r.top >= 0 && r.bottom <= window.innerHeight, short: document.documentElement.scrollHeight - window.innerHeight };
  });
  assert.ok(after.at > 0, 'not back at the top');
  assert.ok(after.chipsOnScreen, 'the filters stay on screen');
  assert.ok(after.at === before[0] + before[1] || after.at >= after.short - 1, 'same place, unless the page is now shorter');
  assert.match(await page.locator('nav.chips a.on').innerText(), /To print/);
  await page.goBack(); await page.waitForTimeout(500);
  assert.doesNotMatch(page.url(), /show=order/);
  log('materials filters: stay in place, Back works');

  // 2. Add from catalogue: stock shows what's free, quantity capped, none-free hidden by default
  await page.goto(`${R}/events/${planning.id}/catalogue?kind=STOCK`);
  const rows = page.locator('li.event-catalogue-pick');
  const n = await rows.count();
  assert.ok(n > 0, 'stock with something free is listed');
  for (let i = 0; i < Math.min(n, 15); i++) {
    const text = await rows.nth(i).innerText();
    assert.match(text, /\d+ free to send/, 'each stock row says how many we can send');
    const qty = rows.nth(i).locator('input[name=quantity]');
    const max = Number(await qty.getAttribute('max'));
    const free = Number(/(\d+) free to send/.exec(text)[1]);
    assert.equal(max, free, 'quantity is capped at what is free');
    assert.ok(Number(await qty.inputValue()) <= free);
  }
  assert.equal(await page.getByRole('button', { name: 'Add to order' }).count(), 0, 'no Add to order');
  const hiddenNote = page.locator('p', { hasText: 'Only what we can send is shown' });
  if (await hiddenNote.count()) {
    await hiddenNote.getByRole('link', { name: 'Show them' }).click();
    await page.waitForLoadState('load');
    const none = page.locator('li.event-catalogue-pick', { hasText: /None in stock|None free|No more free/ }).first();
    assert.equal(await none.locator('button', { hasText: /^Add/ }).count(), 0, 'nothing to add when none are free');
    log('none-free stock: hidden by default, shown on request without Add');
  }
  await page.goto(`${R}/events/${planning.id}/catalogue?kind=STOCK`);
  const first = rows.first();
  const name = (await first.locator('.strong').innerText()).trim();
  const count = await db.eventKitItem.count({ where: { eventId: planning.id } });
  await first.getByRole('button', { name: /Add to materials|Add more/ }).click();
  await page.waitForLoadState('load');
  await page.getByText(new RegExp(`Added \\d+× ${name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}`)).first().waitFor();
  assert.ok(await db.eventKitItem.count({ where: { eventId: planning.id } }) >= count);
  if (shots) await page.screenshot({ path: `${shots}/picker.png` });
  log('add from catalogue: added', name);

  // 3. An event whose materials were sent: no Add from catalogue, a note instead
  if (sent) {
    await page.goto(`${R}/events/${sent.id}?tab=kit`);
    assert.equal(await page.getByRole('link', { name: '+ Add from catalogue' }).count(), 0, 'no dead Add from catalogue');
    await page.goto(`${R}/events/${sent.id}/catalogue`);
    assert.match(await page.locator('.error-box').innerText(), /have been sent/);
    assert.equal(await page.getByRole('button', { name: /^Add/ }).count(), 0);
    log('sent event: nothing offered that would fail');
  }

  // 4. Guides from the Agenda tab: Back returns to the Agenda tab, even after a preview
  await page.goto(`${R}/events/${planning.id}?tab=agenda`);
  assert.equal(await page.getByRole('link', { name: 'Team run sheet' }).count(), 1);
  await page.getByRole('link', { name: 'Guides', exact: true }).click();
  await page.waitForLoadState('load');
  await page.goto(`${R}/events/${planning.id}/guides/delegate/preview`);
  await page.goto(`${R}/events/${planning.id}/guides`);
  const back = page.getByRole('link', { name: '← Agenda & speakers' });
  await back.click();
  await page.waitForURL(/tab=agenda/);
  log('guides: Back returns to Agenda & speakers');

  // 5. Event settings: each step says what it's for
  await page.goto(`${R}/events/${planning.id}/settings`);
  assert.match(await page.locator('.form-step.is-current .form-intro').innerText(), /venue/i);
  if (shots) await page.screenshot({ path: `${shots}/settings.png` });
  log('event settings: steps explained');

  assert.deepEqual(errors, [], 'console clean');
  log('console clean');
  await browser.close();
  await db.$disconnect();
})().catch(async (e) => { console.error(e); await db.$disconnect(); process.exit(1); });
