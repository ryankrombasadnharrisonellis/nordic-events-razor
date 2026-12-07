// Box contents follow the box: add a box, pack catalogue items, send it (items show in transit on the catalogue),
// mark it arrived (items show at the new place). Also: owned-stock limit, viewer sees no packing or sending.
// Run with the Razor app on :5080 (or R=http://localhost:5081):  cd tools/parity && node boxes.cjs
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
  return { page, errors };
}
const flash = (page) => page.locator('.flash').innerText();
const problem = (page) => page.locator('.error-box').first().innerText();
const choose = (page, sel, value) => page.locator(sel).selectOption(value, { force: true });

(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });
  const { page, errors } = await login(browser, 'demo');
  const ipad = await db.catalogueItem.findFirst({ where: { sku: 'DSP-IPAD' } });
  const poster = await db.catalogueItem.findFirst({ where: { sku: 'PO-002' } });
  const ev = await db.event.findFirst({ where: { name: 'Nordic Clinic Practitioner Day' }, include: { venue: true } });

  // Leftovers from an earlier failed run
  const old = (await db.asset.findMany({ where: { OR: [{ locationName: 'Test store (boxes.cjs)' }, { movements: { some: { fromLocation: 'Test store (boxes.cjs)' } } }] } })).map((a) => a.id);
  if (old.length) {
    await db.$executeRawUnsafe(`delete from box_contents."BoxItem" where "assetId" = any($1)`, old);
    await db.assetMovement.deleteMany({ where: { assetId: { in: old } } });
    await db.asset.deleteMany({ where: { id: { in: old } } });
  }

  // 1. Add a box at a store
  await page.goto(`${R}/boxes`);
  await page.getByRole('link', { name: '+ Add a box' }).click();
  await page.waitForURL(/add=true/); await page.locator('#add-box').waitFor();
  await choose(page, 'select[name="typeId"]', { label: 'Medium shipping box (60×40×40 cm)' });
  await choose(page, 'select[name="store"]', 'new');
  await page.locator('input[name="newName"]').waitFor({ state: 'visible', timeout: 3000 });
  await page.fill('input[name="newName"]', 'Test store (boxes.cjs)');
  await page.fill('input[name="city"]', 'Aarhus'); await page.fill('input[name="country"]', 'Denmark');
  await page.getByRole('button', { name: 'Add box' }).click();
  assert.match(await flash(page), /Added NG-BOX-\d+/);
  const boxId = new URL(page.url()).searchParams.get('boxId');
  const box = await db.asset.findUnique({ where: { id: boxId } });
  assert.equal(box.status, 'IN_STORAGE'); assert.equal(box.locationName, 'Test store (boxes.cjs)');
  log('added', box.assetTag, 'at', box.locationName);

  // 2. Pack: 2 iPad stands + 50 posters; packing more stands than owned is refused
  const pack = async (value, qty) => {
    await page.fill('#pack-item', value); await page.fill('#pack-qty', String(qty));
    await page.getByRole('button', { name: 'Pack in this box' }).click();
  };
  await pack(`${ipad.sku} · ${ipad.name}`, 2);
  assert.match(await flash(page), /Packed 2× iPad floor stand/);
  await pack(`${poster.sku} · ${poster.name}`, 50);
  await pack(ipad.sku, ipad.stockOnHand); // 2 + owned > owned
  assert.match(await problem(page), /owned/);
  const rows = await db.$queryRawUnsafe(`select "catalogueItemId", quantity from box_contents."BoxItem" where "assetId" = $1`, boxId);
  assert.equal(rows.length, 2); assert.equal(rows.find((r) => r.catalogueItemId === ipad.id).quantity, 2);
  log('packed', rows.length, 'items; over-packing refused');
  if (shots) await page.screenshot({ path: `${shots}/box-packed.png`, fullPage: true });

  // 3. Send it to the event: box + contents in transit
  await choose(page, 'select[name="to"]', `event:${ev.id}`);
  await page.fill('input[name="carrier"]', 'DHL');
  await page.getByRole('button', { name: 'Send this box' }).click();
  assert.match(await flash(page), /on its way to .*52 items inside now show as in transit/);
  assert.equal((await db.asset.findUnique({ where: { id: boxId } })).status, 'IN_TRANSIT');
  assert.equal(await page.locator('#pack-item').count(), 0, 'no packing while moving');
  await page.goto(`${R}/catalogue/${ipad.id}`);
  const where = page.locator('#whereabouts');
  assert.match(await where.innerText(), new RegExp(`In transit\\s+→ ${ev.venue.name}\\s+in ${box.assetTag}`));
  assert.match(await where.innerText(), /2 in transit/);
  log('catalogue item shows in transit');
  if (shots) await page.screenshot({ path: `${shots}/item-in-transit.png`, fullPage: true });

  // 4. Mark arrived: contents at the venue
  await page.goto(`${R}/boxes?boxId=${boxId}#box-details`);
  await page.getByRole('button', { name: 'Mark arrived' }).click();
  assert.match(await flash(page), /Everything inside is now at the new place/);
  const arrived = await db.asset.findUnique({ where: { id: boxId } });
  assert.equal(arrived.status, 'AT_EVENT'); assert.equal(arrived.eventId, ev.id);
  await page.goto(`${R}/catalogue/${poster.id}`);
  const text = await page.locator('#whereabouts').innerText();
  assert.ok(!/In transit/.test(text), 'no longer in transit');
  assert.ok(text.includes(arrived.locationName), `at ${arrived.locationName}`);
  log('arrived; catalogue item shows at', arrived.locationName);

  // 5. Viewer: sees contents, no packing / sending
  const viewer = await login(browser, 'viewer', 390);
  await viewer.page.goto(`${R}/boxes?boxId=${boxId}#box-details`);
  assert.match(await viewer.page.locator('#box-contents').innerText(), /iPad floor stand/);
  assert.equal(await viewer.page.locator('#pack-item').count(), 0);
  assert.equal(await viewer.page.locator('#box-send').count(), 0);
  assert.equal(await viewer.page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), true, 'no sideways scroll on phones');
  log('viewer read-only, phone width fine');

  // Tidy up the test box
  await db.$executeRawUnsafe(`delete from box_contents."BoxItem" where "assetId" = $1`, boxId);
  await db.assetMovement.deleteMany({ where: { assetId: boxId } });
  await db.asset.delete({ where: { id: boxId } });
  assert.deepEqual([...errors, ...viewer.errors], [], 'browser consoles clean');
  log('all box checks passed');
  await browser.close(); await db.$disconnect();
})().catch(async (e) => { console.error(e); process.exit(1); });
