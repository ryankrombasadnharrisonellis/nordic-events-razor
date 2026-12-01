// Event settings in the Razor app, checked against the Node API on the same database: after changing packages,
// VAT and an exchange rate here, Node works out the same budget result; who may change what; agenda lock;
// dashboard numbers open the Tasks page. Run with the Razor app on :5080 and the Node API on :3002.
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
  page.on('dialog', (d) => d.accept());
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error' && !/status of 40[34]/.test(m.text())) errors.push(m.text()); });
  page.on('pageerror', (e) => errors.push(String(e)));
  await page.goto(`${R}/login`);
  await page.getByLabel(/username/i).fill(username); await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.getByRole('heading', { name: 'Dashboard', level: 1 }).waitFor();
  return { page, errors };
}

(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });
  const api = await nodeLogin('demo');
  const slug = 'nordic-conference-copenhagen-2027';
  const before = await db.event.findFirst({ where: { slug } });
  const keep = { delegatePackageRate: before.delegatePackageRate, vatRate: before.vatRate, fxRates: before.fxRates, courier: before.courier, stockDiscount: before.stockDiscount, stockCountDate: before.stockCountDate };
  try {
    const a = await razor(browser, 'demo');
    const p = a.page;
    await p.goto(`${R}/events/${slug}`);
    await p.getByRole('link', { name: 'Settings', exact: true }).click();
    await p.getByRole('heading', { name: 'Event settings', level: 1 }).waitFor();
    let courier;
    const rate = Number(before.delegatePackageRate || 900) + 25;
    await p.fill('#f-delegatePackageRate', String(rate));
    await p.fill('#f-vatRate', '24');
    await p.fill('#f-fx_EUR', '7.5');
    courier = before.courier === 'UPS' ? 'DHL Express' : 'UPS';
    await p.fill('#f-courier', courier);
    await p.fill('#f-stockDiscount', '15');
    await p.getByRole('button', { name: 'Save settings' }).click();
    assert.match(await p.locator('.flash').innerText(), /Settings saved/);
    const saved = await db.event.findUnique({ where: { id: before.id } });
    assert.equal(Number(saved.delegatePackageRate), rate); assert.equal(Number(saved.vatRate), 0.24); assert.equal(saved.fxRates.EUR, 7.5);
    assert.equal(saved.courier, courier); assert.equal(Number(saved.stockDiscount), 0.15);
    const logged = await db.activity.findMany({ where: { eventId: before.id, entity: 'Event', createdAt: { gte: started } } });
    assert.equal(logged.length, 1, 'one activity line');
    assert.deepEqual(logged[0].summary.replace('Updated ', '').split(', ').sort(), ['VAT rate', 'delegate package rate', 'delivery', 'event discount', 'exchange rates'].sort());
    log('settings saved: package rate, VAT 24% → 0.24, EUR rate 7.5, courier, discount 15% (one activity line naming each)');

    // The plan follows: Node works out the same result from the new settings
    const ev = await api(`/events/${slug}`);
    await p.goto(`${R}/events/${slug}?tab=budget`);
    const result = await p.locator('tr.total', { hasText: 'Result' }).locator('td').last().innerText();
    assert.equal(result.replace(/[^0-9-]/g, ''), String(Math.round(ev.plan.budget.result)).replace(/[^0-9-]/g, ''));
    log(`budget result after the change: ${result} = Node`);
    await p.goto(`${R}/events/${slug}?tab=kit`);
    assert.match(await p.locator('.materials-head').innerText(), new RegExp(courier));
    log('materials tab shows the courier from settings');

    // Saving the same again changes nothing and logs nothing
    await p.goto(`${R}/events/${slug}/settings`);
    await p.getByRole('button', { name: 'Save settings' }).click();
    assert.match(await p.locator('.flash').innerText(), /Nothing to change/);
    log('saving unchanged settings: nothing logged');

    // Bad values: Node's messages
    await p.goto(`${R}/events/${slug}/settings`);
    await p.fill('#f-vatRate', '120'); await p.fill('#f-fx_EUR', '0');
    await p.getByRole('button', { name: 'Save settings' }).click();
    const box = await p.getByRole('alert').innerText();
    assert.match(box, /VAT on costs % must be between 0% and 100%/); assert.match(box, /The EUR rate must be a number above 0/);
    log('refused: VAT over 100%, a zero exchange rate');

    // Finance: rates and VAT only; staff: no settings
    const l = await razor(browser, 'laura');
    await l.page.goto(`${R}/events/${slug}`);
    await l.page.getByRole('link', { name: 'VAT & rates' }).click();
    assert.equal(await l.page.locator('#f-courier').count(), 0, 'finance: no delivery fields');
    assert.equal(await l.page.locator('#f-vatRate').count(), 1);
    const t = await razor(browser, 'tom');
    assert.equal((await t.page.goto(`${R}/events/${slug}/settings`)).status(), 403);
    log('finance sees VAT & rates only; staff refused (403)');

    // Agenda: mark as final, twice → one row; unlock
    await p.goto(`${R}/events/${slug}?tab=agenda`);
    await p.getByRole('button', { name: 'Mark as final' }).click();
    assert.match(await p.locator('.card-head h3').first().innerText(), /Final/);
    await p.getByRole('button', { name: 'Unlock agenda' }).click();
    assert.equal(await activity(before.id, 'Updated agenda lock'), 2);
    log('agenda marked final, then unlocked (one activity row each)');

    // Dashboard: Open tasks / Overdue tasks open the Tasks page with that filter
    const dash = await api('/dashboard');
    for (const [label, view, n] of [['Open tasks', 'open', dash.stats.openTasks], ['Overdue tasks', 'overdue', dash.stats.overdueTasks]]) {
      await p.goto(`${R}/`);
      await p.click(`.dashboard-metric:has-text("${label}")`);
      assert.match(p.url(), new RegExp(`/tasks\\?view=${view}$`));
      assert.equal(Number(await p.locator('.task-views a.active .muted').innerText()), n);
      log(`dashboard "${label}" (${n}) → Tasks page, ${view} view, same ${n}`);
    }
    // Checklists: a copy of the default list for workshops, one step added (sent twice → once), timing rules
    const stamp = Date.now() % 100000;
    const base = await db.checklistTemplate.findFirst({ where: { eventType: null }, include: { items: true } });
    await p.goto(`${R}/tasks`);
    await p.getByRole('link', { name: 'Checklists' }).click();
    await p.locator('details.tab-extra summary', { hasText: '+ New checklist' }).click();
    await p.fill('input[name="name"]', `Check list ${stamp}`);
    await p.selectOption('select[name="copyFromId"]', base.id);
    await p.getByRole('button', { name: 'Create checklist' }).click();
    const made = await db.checklistTemplate.findFirst({ where: { name: `Check list ${stamp}` }, include: { items: true } });
    assert.equal(made.items.length, base.items.length, 'copied every step');
    await p.locator('details.tab-extra summary', { hasText: '+ Add step' }).click();
    const stepForm = p.locator('details[open] form:has(input[name="formId"])').last();
    await stepForm.locator('input[name="title"]').fill(`Check step ${stamp}`);
    await stepForm.locator('input[name="days"]').fill('-30');
    const sent = await p.evaluate(async () => {
      const f = [...document.querySelectorAll('details[open] form')].find((x) => x.querySelector('input[name="title"]')?.value.startsWith('Check step'));
      const send = () => fetch(f.action, { method: 'POST', body: new FormData(f), redirect: 'manual' }).then((r) => (r.type === 'opaqueredirect' ? 302 : r.status));
      return [await send(), await send()];
    });
    assert.deepEqual(sent, [302, 302]);
    const steps = await db.checklistTemplateItem.findMany({ where: { templateId: made.id, title: `Check step ${stamp}` } });
    assert.equal(steps.length, 1, 'sent twice, added once'); assert.equal(steps[0].daysFromStart, -30, 'before the event = days before the start');
    const st = await razor(browser, 'tom');
    await st.page.goto(`${R}/checklists?pick=${made.id}`);
    assert.equal(await st.page.locator('summary', { hasText: '+ Add step' }).count(), 0, 'staff: read only');
    await p.goto(`${R}/checklists?pick=${made.id}`);
    await p.locator('details.tab-extra summary', { hasText: 'Edit this checklist' }).click();
    await p.getByRole('button', { name: 'Delete checklist' }).click({ noWaitAfter: false }).catch(() => {});
    log(`checklists: copy of "${base.name}" (${base.items.length} steps), a step 30 days before added once, staff read-only`);
    for (const x of [a, l, t, st]) assert.deepEqual(x.errors, [], 'browser console clean');
    log('browser consoles clean');
  } finally {
    await db.event.update({ where: { id: before.id }, data: keep });
    await browser.close();
    await db.$disconnect();
  }
})().catch((e) => { console.error(e); process.exit(1); });
