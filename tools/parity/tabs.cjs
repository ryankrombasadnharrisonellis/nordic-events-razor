// The event tabs ported after Tasks / Attendees / Budget: Staff, Agenda, Food, Event materials,
// Pricing & orders, Post-event, Files & notes. Adds and edits through the forms and the one-click cells, checks
// the rules (who may change what) and one Activity row per change. Reads the database through the Node repo's Prisma client.
// Run with the Razor app on :5080:  cd tools/parity && node tabs.cjs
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
  page.on('dialog', (d) => d.accept());
  await page.goto(`${R}/login`);
  await page.getByLabel(/username/i).fill(username); await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.getByRole('heading', { name: 'Dashboard', level: 1 }).waitFor();
  return { page, errors };
}
const flash = (page) => page.locator('.flash').innerText();
const problem = (page) => page.locator('.error-box').first().innerText();
const pick = (page, name, value) => page.locator(`label.check-chip:has(input[name="${name}"][value="${value}"])`).click();
async function twice(page, selector) {
  return page.evaluate(async (sel) => {
    const f = document.querySelector(sel);
    const send = () => fetch(f.action, { method: 'POST', body: new FormData(f), redirect: 'manual' }).then((r) => (r.type === 'opaqueredirect' ? 302 : r.status));
    return [await send(), await send()];
  }, selector);
}

(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });
  const stamp = Date.now() % 100000;
  const ev = await db.event.findFirst({ where: { slug: 'nordic-conference-copenhagen-2027' } });
  const tom = await db.user.findFirst({ where: { username: 'tom' } });
  const a = await razor(browser, 'demo');
  const p = a.page;

  // ── Staff ──
  await p.goto(`${R}/events/${ev.id}?tab=staff`);
  await p.getByRole('link', { name: '+ Add person' }).click();
  await p.selectOption('#f-personType', 'name');
  await p.waitForTimeout(300);
  assert.equal(await p.locator('#f-userId').isVisible(), false, 'team member picker hides for "someone else"');
  await p.fill('#f-name', `Guest Check ${stamp}`);
  await p.selectOption('#f-group', 'VIP');
  await p.selectOption('#f-stay', 'HOTEL');
  assert.equal(await p.locator('#f-roomType').isVisible(), true, 'hotel fields show for a hotel stay');
  await p.getByRole('button', { name: 'Add to the event' }).click();
  assert.match(await flash(p), /Person added/);
  const guest = await db.eventStaff.findFirst({ where: { eventId: ev.id, name: `Guest Check ${stamp}` } });
  assert.equal(guest.group, 'VIP'); assert.equal(guest.stay, 'HOTEL');
  log('staff: someone else added as a VIP staying at a hotel; the form shows only the fields that apply');

  // One click on a day cell: TBC → YES, one activity row
  const day = Object.keys(guest.days)[0];
  await p.goto(`${R}/events/${ev.id}?tab=staff&view=days&q=${encodeURIComponent(`Guest Check ${stamp}`)}`);
  await p.locator(`#p-${guest.id} form:has(input[name="day"][value="${day}"]) button`).click();
  const after = await db.eventStaff.findUnique({ where: { id: guest.id } });
  assert.equal(after.days[day], 'YES');
  assert.equal(await activity(ev.id, `Updated person: Guest Check ${stamp}`), 1);
  log(`staff: one click marks ${day} Yes (one activity row)`);

  // Tom (staff) may change his own row only
  const t = await razor(browser, 'tom');
  const tomRow = await db.eventStaff.findFirst({ where: { eventId: ev.id, userId: tom.id } });
  if (tomRow) {
    assert.equal((await t.page.goto(`${R}/events/${ev.id}/records/staff/${tomRow.id}`)).status(), 200);
    log('staff: Tom can open his own row');
  }
  assert.equal((await t.page.goto(`${R}/events/${ev.id}/records/staff/${guest.id}`)).status(), 403, 'not his row');
  assert.equal((await t.page.goto(`${R}/events/${ev.id}/records/hotels`)).status(), 403, 'staff: no hotels');
  log('staff: Tom refused on someone else\'s row and on hotels (403)');

  // Hotel + travel booking
  await p.goto(`${R}/events/${ev.id}/records/hotels`);
  await p.fill('#f-name', `Check Hotel ${stamp}`); await p.fill('#f-packagePrice', '1000');
  await p.getByRole('button', { name: 'Add hotel' }).click();
  assert.match(await problem(p), /How many room nights does the package price cover/);
  await p.fill('#f-packageNights', '5');
  await p.getByRole('button', { name: 'Add hotel' }).click();
  const hotel = await db.hotel.findFirst({ where: { eventId: ev.id, name: `Check Hotel ${stamp}` } });
  assert.ok(hotel);
  await p.goto(`${R}/events/${ev.id}/records/travel-legs?d.personId=${guest.id}`);
  await p.fill('#f-fromLocation', 'London'); await p.fill('#f-toLocation', 'Copenhagen');
  await p.selectOption('#f-status', 'BOOKED');
  await p.getByRole('button', { name: 'Add booking' }).click();
  assert.match(await problem(p), /Enter a departure time for a booked journey/);
  await p.fill('#f-departAt', '2027-01-14T08:00'); await p.fill('#f-arriveAt', '2027-01-14T07:00');
  await p.getByRole('button', { name: 'Add booking' }).click();
  assert.match(await problem(p), /Arrival must be after departure/);
  await p.fill('#f-arriveAt', '2027-01-14T11:00');
  await p.getByRole('button', { name: 'Add booking' }).click();
  assert.equal(await db.travelLeg.count({ where: { personId: guest.id } }), 1);
  log('staff: hotel needs its nights; travel booking checks departure / arrival (Node messages)');

  // ── Agenda ──
  await p.goto(`${R}/events/${ev.id}?tab=agenda`);
  await p.getByRole('link', { name: '+ Add session' }).click();
  await p.fill('#f-title', `Check session ${stamp}`);
  await p.fill('#f-startsAt', '2027-01-15T14:00'); await p.fill('#f-endsAt', '2027-01-15T13:00');
  await p.getByRole('button', { name: 'Add to agenda' }).click();
  assert.match(await problem(p), /The session must end after it starts/);
  await p.fill('#f-endsAt', '2027-01-15T14:45');
  const sp = await db.eventStaff.findFirst({ where: { eventId: ev.id, speakerId: { not: null }, status: { not: 'DECLINED' } } });
  await pick(p, 'speakerIds', sp.speakerId);
  await p.getByRole('button', { name: 'Add to agenda' }).click();
  const s = await db.session.findFirst({ where: { eventId: ev.id, title: `Check session ${stamp}` }, include: { speakers: true } });
  assert.equal(s.startsAt.toISOString(), '2027-01-15T13:00:00.000Z', '14:00 Copenhagen time = 13:00 UTC');
  assert.deepEqual(s.speakers.map((x) => x.speakerId), [sp.speakerId]);
  await p.goto(`${R}/events/${ev.id}?tab=agenda`);
  await p.locator(`#s-${s.id} form:has(input[name="field"][value="slidesReceived"]) button`).click();
  assert.equal((await db.session.findUnique({ where: { id: s.id } })).slidesReceived, true);
  log('agenda: session at 14:00 Copenhagen time saved as 13:00 UTC with its speaker; slides ticked with one click');

  // ── Food ──
  await p.goto(`${R}/events/${ev.id}/records/catering`);
  await p.fill('#f-date', '2027-01-15'); await p.selectOption('#f-mealType', 'LUNCH');
  await p.fill('#f-headcount', '120'); await p.fill('#f-costPerHead', '150');
  await p.getByRole('button', { name: 'Add order' }).click();
  const cat = await db.cateringOrder.findFirst({ where: { eventId: ev.id, headcount: 120 }, orderBy: { id: 'desc' } });
  assert.equal(String(cat.totalCost), '18000', 'total = headcount × price per head');
  log('food: lunch for 120 at 150 → total 18,000 worked out');

  // ── Pricing & orders ──
  await p.goto(`${R}/events/${ev.id}?tab=sales`);
  await p.getByRole('link', { name: '+ Add stand' }).click();
  await p.fill('#f-company', `Check Co ${stamp}`); await p.fill('#f-feeExclVat', '2500');
  await p.getByRole('button', { name: 'Add stand' }).click();
  const stand = await db.exhibitor.findFirst({ where: { eventId: ev.id, company: `Check Co ${stamp}` } });
  const l = await razor(browser, 'laura');
  await l.page.goto(`${R}/events/${ev.id}/records/exhibitors/${stand.id}`);
  assert.equal(await l.page.locator('#f-company').isDisabled(), true, 'finance: company read-only');
  await l.page.selectOption('#f-invoiced', 'YES');
  await l.page.getByRole('button', { name: 'Save changes' }).click();
  assert.equal((await db.exhibitor.findUnique({ where: { id: stand.id } })).invoiced, 'YES');
  log(`sales: stand ${stand.standNumber} added; Laura (finance) may only change invoiced / paid / fee`);
  const product = await db.product.findFirst({ where: { offers: { none: { eventId: ev.id } }, active: true } });
  await p.goto(`${R}/events/${ev.id}/records/offers`);
  await p.selectOption('#f-productId', product.id); await p.fill('#f-eventPrice', '99'); await p.fill('#f-promoCode', ' cph 27 ');
  await p.getByRole('button', { name: 'Add offer' }).click();
  assert.equal((await db.eventOffer.findFirst({ where: { eventId: ev.id, productId: product.id } })).promoCode, 'CPH27');
  log('sales: offer added, promo code tidied to CPH27');

  // ── Post-event ──
  await p.goto(`${R}/events/${ev.id}/records/leads`);
  await p.fill('#f-name', `Lead Check ${stamp}`); await p.selectOption('#f-rating', '5');
  await p.getByRole('button', { name: 'Add lead' }).click();
  const lead = await db.lead.findFirst({ where: { eventId: ev.id, name: `Lead Check ${stamp}` } });
  await p.goto(`${R}/events/${ev.id}?tab=post`);
  await Promise.all([p.waitForNavigation(), p.locator(`#l-${lead.id} select[name="value"]`).selectOption('CONTACTED')]);
  assert.equal((await db.lead.findUnique({ where: { id: lead.id } })).status, 'CONTACTED');
  assert.equal(await activity(ev.id, `Lead Lead Check ${stamp} → contacted`), 1);
  await p.goto(`${R}/events/${ev.id}?tab=post`);
  await p.fill('textarea[name="whatWentWell"]', `Check went well ${stamp}`);
  await p.getByRole('button', { name: 'Save lessons learned' }).click();
  assert.equal((await db.eventReport.findUnique({ where: { eventId: ev.id } })).whatWentWell, `Check went well ${stamp}`);
  const venueForm = p.locator('#reviews li').first().locator('form').first();
  const was = await db.review.findFirst({ where: { eventId: ev.id, venueId: ev.venueId } });
  const stars = was ? (was.rating % 5) + 1 : 4;
  await venueForm.locator(`label:has(input[value="${stars}"])`).click();
  await venueForm.getByRole('button').last().click();
  assert.match(await flash(p), new RegExp(`Rated .* ${stars}/5`));
  log('post: lead added and moved to Contacted from the list; lessons saved; venue rated');

  // ── Files & notes: the same note sent twice is posted once ──
  await p.goto(`${R}/events/${ev.id}?tab=files`);
  await p.fill('#note-body', `Check note ${stamp}`);
  assert.deepEqual(await twice(p, 'form:has(#note-body)'), [302, 302]);
  assert.equal(await db.comment.count({ where: { eventId: ev.id, body: `Check note ${stamp}` } }), 1);
  const v = await razor(browser, 'viewer');
  await v.page.goto(`${R}/events/${ev.id}?tab=files`);
  assert.equal(await v.page.locator('#note-body').count(), 0, 'viewer: no note box');
  log('files: a note sent twice is posted once; viewers can read but not post');

  // ── Event materials ──
  await p.goto(`${R}/events/${ev.id}?tab=kit`);
  await p.getByRole('link', { name: '+ Something to print or buy' }).click();
  await p.fill('#f-itemName', `Gaffer tape ${stamp}`); await p.fill('#f-quantity', '3');
  await p.getByRole('button', { name: 'Add to the list' }).click();
  const tape = await db.eventKitItem.findFirst({ where: { eventId: ev.id, itemName: `Gaffer tape ${stamp}` } });
  await p.goto(`${R}/events/${ev.id}?tab=kit&q=${encodeURIComponent(`Gaffer tape ${stamp}`)}`);
  await p.locator(`#k-${tape.id} input[name="value"][type="number"]`).first().fill('5');
  await Promise.all([p.waitForNavigation(), p.locator(`#k-${tape.id} input[name="value"][type="number"]`).first().dispatchEvent('change')]);
  assert.equal((await db.eventKitItem.findUnique({ where: { id: tape.id } })).quantity, 5);
  log('kit: free-text item added; quantity changed straight in the list');

  // Catalogue: an item that's booked elsewhere and short is refused (only Susy can approve)
  const counted = await db.catalogueItem.findFirst({ where: { active: true, kind: 'STOCK', stockOnHand: { gt: 0 } }, orderBy: { stockOnHand: 'desc' } });
  await p.goto(`${R}/events/${ev.id}/catalogue?q=${encodeURIComponent(counted.sku)}`);
  const row = p.locator('.pick-list li').first();
  await row.locator('input[name="quantity"]').fill(String(counted.stockOnHand + 500));
  await row.getByRole('button', { name: '+ Add' }).click();
  assert.match(await problem(p), /Material booking blocked\. .*needed, \d+ in stock .*Only Susy can approve an exception\./);
  assert.equal(await db.eventKitItem.count({ where: { eventId: ev.id, catalogueItemId: counted.id, quantity: counted.stockOnHand + 500 } }), 0);
  log(`kit: ${counted.stockOnHand + 500}× ${counted.name} refused - more than the ${counted.stockOnHand} in stock (nothing saved)`);
  await row.locator('input[name="quantity"]').fill('1');
  await row.getByRole('button', { name: '+ Add' }).click();
  assert.match(await flash(p), /Added 1× /);
  log('kit: 1× added from the catalogue');

  // Dispatch and check in, on a test event: everything planned goes out, one box comes back damaged
  const test = await db.event.findFirst({ where: { slug: { startsWith: 'razor-test-workshop' }, status: { notIn: ['CANCELLED', 'CLOSED'] }, kit: { none: {} } } });
  if (test) {
    await p.goto(`${R}/events/${test.id}/catalogue?q=${encodeURIComponent(counted.sku)}`);
    await p.locator('.pick-list li').first().locator('input[name="quantity"]').fill('2');
    await p.locator('.pick-list li').first().getByRole('button', { name: '+ Add' }).click();
    const stockBefore = (await db.catalogueItem.findUnique({ where: { id: counted.id } })).stockOnHand;
    await p.goto(`${R}/events/${test.id}?tab=kit&view=boxes`);
    await p.getByRole('button', { name: 'Dispatch everything planned' }).click();
    assert.match(await flash(p), /Dispatched 1 lines/);
    assert.equal(await db.stockMovement.count({ where: { eventId: test.id, type: 'DISPATCH' } }), 1);
    await p.getByRole('link', { name: 'Check in after the event' }).click();
    const kitRow = await db.eventKitItem.findFirst({ where: { eventId: test.id } });
    await p.fill(`input[name="returned_${kitRow.id}"]`, '1');
    await p.getByRole('button', { name: 'Check in', exact: true }).click();
    assert.match(await problem(p), /2 went out - count each one as returned, damaged or missing/);
    await p.goto(`${R}/events/${test.id}?tab=kit&view=boxes&checkin=1`);
    await p.fill(`input[name="returned_${kitRow.id}"]`, '1'); await p.fill(`input[name="damaged_${kitRow.id}"]`, '1');
    await p.getByRole('button', { name: 'Check in', exact: true }).click();
    assert.match(await flash(p), /1 damaged or missing/);
    const back = await db.eventKitItem.findUnique({ where: { id: kitRow.id } });
    assert.equal(back.status, 'RETURNED'); assert.equal(back.quantityReturned, 1); assert.equal(back.quantityDamaged, 1);
    assert.equal((await db.catalogueItem.findUnique({ where: { id: counted.id } })).stockOnHand, stockBefore - 1, 'the damaged one leaves the stock');
    log(`kit: dispatch → check in on ${test.name}: counts must add up; 1 damaged takes 1 off the stock (${stockBefore} → ${stockBefore - 1})`);
  }

  for (const x of [a, t, l, v]) assert.deepEqual(x.errors, [], 'browser console clean');
  log('browser consoles clean');
  await browser.close();
  await db.$disconnect();
})().catch(async (e) => { console.error(e); await db.$disconnect(); process.exit(1); });
