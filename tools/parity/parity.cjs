// Razor Pages version: browser checks + parity with the Node API on the same database
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const R = 'http://localhost:5080';
const N = 'http://localhost:3002/api';
const OUT = process.env.OUT || require('node:os').tmpdir();
const log = (...a) => console.log('•', ...a);

async function nodeLogin(username) {
  const r = await fetch(`${N}/auth/login`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ username, password: 'demo1234' }) });
  const cookie = r.headers.get('set-cookie').split(';')[0];
  return (path) => fetch(`${N}${path}`, { headers: { cookie } }).then((x) => x.json());
}
async function razor(browser, username, viewport = { width: 1280, height: 900 }) {
  const ctx = await browser.newContext({ viewport });
  const page = await ctx.newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error') errors.push(m.text()); });
  page.on('pageerror', (e) => errors.push(String(e)));
  await page.goto(`${R}/`);
  await page.getByLabel(/username/i).fill(username);
  await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.getByRole('heading', { name: 'Dashboard', level: 1 }).waitFor();
  return { ctx, page, errors };
}
const fs = require('node:fs');
const path = require('node:path');
process.env.DATABASE_URL = process.env.PARITY_DB || /DATABASE_URL="?([^"\n]+)/.exec(fs.readFileSync(path.join(__dirname, '../../.env'), 'utf8'))[1];
const { PrismaClient } = require(path.join(process.env.HOME, 'Projects/nordic-events/node_modules/@prisma/client'));
const db = new PrismaClient();
const metric = async (page, label) => Number(await page.locator('.dashboard-metric', { hasText: label }).locator('strong').innerText());

(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });

  // Wrong password
  {
    const page = await (await browser.newContext()).newPage();
    await page.goto(`${R}/login`);
    await page.getByLabel(/username/i).fill('demo'); await page.getByLabel(/password/i).fill('nope');
    await page.getByRole('button', { name: /sign in/i }).click();
    assert.match(await page.getByRole('alert').innerText(), /Wrong username or password/);
    log('wrong password refused');
  }

  // Dashboard numbers match the Node API on the same data, per person
  for (const who of ['demo', 'tom', 'niamh', 'viewer']) {
    const api = await nodeLogin(who);
    const d = await api('/dashboard');
    const { page, errors } = await razor(browser, who);
    const got = { upcoming: await metric(page, 'Upcoming events'), open: await metric(page, 'Open tasks'), overdue: await metric(page, 'Overdue tasks'), boxes: await metric(page, 'Boxes on the move') };
    const want = { upcoming: d.stats.upcomingEvents, open: d.stats.openTasks, overdue: d.stats.overdueTasks, boxes: d.stats.boxesInTransit };
    assert.deepEqual(got, want, `dashboard ${who}`);
    // Every number opens exactly that many rows
    await page.click('.dashboard-metric:has-text("Upcoming events")');
    assert.equal(await page.locator('tbody tr').count(), want.upcoming, 'upcoming link');
    // Open tasks / Overdue tasks open the Tasks page with that filter on, showing the same number
    for (const [label, view] of [['Open tasks', 'open'], ['Overdue tasks', 'overdue']]) {
      await page.goto(`${R}/`);
      await page.click(`.dashboard-metric:has-text("${label}")`);
      assert.match(page.url(), new RegExp(`/tasks\\?view=${view}$`), `${label} opens the Tasks page`);
      assert.equal(Number(await page.locator('.task-views a.active .muted').innerText()), label === 'Open tasks' ? want.open : want.overdue, `${label}: same number on the Tasks page`);
    }
    await page.goto(`${R}/?queue=overdue`);
    const shownOverdue = await page.locator('.dashboard-task-list li').count();
    assert.equal(shownOverdue, Math.min(8, want.overdue));
    log(`dashboard ${who}:`, JSON.stringify(got), '= Node; links open the same rows', errors.length ? errors : '');
    await page.context().close();
  }

  // Events list: filter counts match the Node list
  {
    const api = await nodeLogin('demo');
    const events = await api('/events');
    const { page } = await razor(browser, 'demo');
    await page.goto(`${R}/events?view=all`);
    assert.equal(await page.locator('tbody tr').count(), events.length);
    await page.goto(`${R}/events?view=all&q=copenhagen`);
    const cph = events.filter((e) => `${e.name} ${e.city}`.toLowerCase().includes('copenhagen')).length;
    assert.equal(await page.locator('tbody tr').count(), cph);
    log(`events: ${events.length} all, ${cph} match "copenhagen" (same as Node)`);

    // Event page, local times, tabs
    await page.goto(`${R}/events/nordic-conference-copenhagen-2027`);
    const when = await page.locator('dd').first().innerText();
    assert.match(when, /08:00/, 'start shown in Copenhagen time');
    assert.match(when, /Copenhagen time/);
    await page.screenshot({ path: `${OUT}/razor-event.png`, fullPage: true });
    log('event overview in Copenhagen time:', when.replace(/\s+/g, ' '));

    // Tick a task, then send the same form again: one change, one activity row
    await page.goto(`${R}/events/pracs-2027?tab=tasks&view=open`);
    const first = page.locator('.task-list li').first();
    const title = (await first.locator('.strong').innerText()).trim();
    const before = (await api('/events/pracs-2027')).tasks.find((t) => t.title === title);
    // Counted in the database (the dashboard only lists the latest few)
    const pracsId = (await api('/events/pracs-2027')).id;
    const countActs = (summary) => db.activity.count({ where: { eventId: pracsId, summary } });
    const actsBefore = await countActs(`Completed "${title}"`);
    const form = first.locator('form');
    const token = await form.locator('input[name="__RequestVerificationToken"]').inputValue();
    const action = await form.getAttribute('action');
    await first.getByRole('button').click();
    await page.locator('.flash', { hasText: 'done' }).waitFor();
    const replay = await page.request.post(`${R}${action}`, { form: { taskId: before.id, done: 'true', view: 'open', q: '', __RequestVerificationToken: token }, maxRedirects: 0 });
    assert.equal(replay.status(), 302);
    const after = (await api('/events/pracs-2027')).tasks.find((t) => t.id === before.id);
    assert.equal(after.status, 'DONE');
    assert.equal(await countActs(`Completed "${title}"`), actsBefore + 1, 'one new activity row');
    log(`task ticked ("${title}"), replayed: still DONE, 1 activity row; Node sees it`);
    // Untick to leave the data as it was
    await page.goto(`${R}/events/pracs-2027?tab=tasks&view=done#task-${before.id}`);
    await page.locator(`#task-${before.id}`).getByRole('button').click();
    await page.locator('.flash', { hasText: 'opened again' }).waitFor();

    // Check in, then the same again
    await page.goto(`${R}/events/nc-practitioner-day-cph?tab=attendees&view=expected`);
    const row = page.locator('tbody tr').first();
    const name = (await row.locator('.strong').innerText()).trim();
    const checksBefore = (await api('/dashboard')).activity.filter((a) => a.summary === `Checked in ${name}`).length;
    await row.getByRole('button', { name: /Check in/ }).click();
    await page.locator('.flash', { hasText: 'checked in' }).waitFor();
    const nodeEv = await api('/events/nc-practitioner-day-cph');
    const att = nodeEv.attendees.find((a) => `${a.firstName} ${a.lastName}` === name && a.status === 'CHECKED_IN');
    assert.ok(att, 'Node sees the check-in');
    const ckForm = await page.locator('form[action*="CheckIn"]').first();
    const ckToken = await ckForm.locator('input[name="__RequestVerificationToken"]').inputValue();
    const again = await page.request.post(`${R}${await ckForm.getAttribute('action')}`, { form: { attendeeId: att.id, view: 'expected', q: '', __RequestVerificationToken: ckToken }, maxRedirects: 0 });
    assert.equal(again.status(), 302);
    const checks = (await api('/dashboard')).activity.filter((a) => a.summary === `Checked in ${name}`);
    assert.equal(checks.length, checksBefore + 1, 'one new check-in activity');
    log(`checked in ${name}; second post changed nothing (1 activity row)`);
    await page.context().close();
  }

  // Budget tab: the result and the Needs attention list match the Node API on the same data
  {
    const api = await nodeLogin('demo');
    const { page } = await razor(browser, 'demo');
    for (const slug of ['nordic-conference-copenhagen-2027', 'pracs-2027', 'manchester-roadshow-nov-2026']) {
      const ev = await api(`/events/${slug}`);
      const digits = (s) => s.replace(/[^0-9-]/g, '');
      await page.goto(`${R}/events/${slug}?tab=budget`);
      const result = await page.locator('tr.total', { hasText: 'Result' }).locator('td').last().innerText();
      assert.equal(digits(result), String(Math.round(ev.plan.budget.result)).replace(/[^0-9-]/g, ''), `${slug} result`);
      const lines = await page.locator('tbody tr:not(.group-row):not(.sum-row)').count();
      assert.ok(lines >= ev.plan.budget.lines.length, `${slug} cost lines`);
      await page.goto(`${R}/events/${slug}`);
      const shown = (await page.locator('.card', { hasText: 'Needs attention' }).locator('li').allInnerTexts()).map((t) => t.replace(/ →$/, '').trim());
      // Same warnings (sessions starting at the same minute may be listed in either order by both apps)
      const pair = (t) => t.replace(/^Agenda clash: (.+) and (.+) overlap/, (_m, a, b) => `Agenda clash: ${[a, b].sort().join(' and ')} overlap`);
      assert.deepEqual(shown.map(pair).sort(), ev.plan.warnings.map((w) => pair(w.text)).sort(), `${slug} needs attention (material shortages included)`);
      log(`${slug}: result ${result.trim()}, ${ev.plan.budget.lines.length} cost lines, ${shown} warnings = Node`);
    }
    await page.context().close();
  }

  // Custom access: niamh on PRACS has attendees and budget hidden
  {
    const { page } = await razor(browser, 'niamh');
    await page.goto(`${R}/events/pracs-2027?tab=attendees`);
    const tabs = await page.locator('nav.tabs .tab').allInnerTexts();
    assert.ok(!tabs.some((t) => /Attendees/.test(t)), 'no attendees tab');
    assert.equal(await page.locator('table').count(), 0, 'attendee data not on the page');
    assert.ok(!(await page.content()).includes('Budget</dt>'));
    assert.ok(!tabs.some((t) => /Budget/.test(t)), 'no budget tab');
    assert.equal(await page.locator('.hero-tile', { hasText: 'result' }).count(), 0, 'no result tile');
    log('niamh: attendees tab hidden and not sent, no budget; tabs =', tabs.filter((t) => !/coming/.test(t)).join(', '));
    await page.goto(`${R}/events?view=all`);
    const pracsBudget = await page.locator('tr', { hasText: 'PRACS' }).locator('td').last().innerText();
    assert.equal(pracsBudget.trim(), '-');
    log('niamh: PRACS budget blank on the events list');
    await page.context().close();
  }

  // Viewer: no tick or check-in controls; a forged post is refused
  {
    const { page, errors } = await razor(browser, 'viewer');
    await page.goto(`${R}/events/nc-practitioner-day-cph?tab=attendees`);
    assert.equal(await page.getByRole('button', { name: /^Check in/ }).count(), 0);
    await page.goto(`${R}/events/nc-practitioner-day-cph?tab=tasks`);
    assert.equal(await page.locator('.task-list form').count(), 0);
    const token = await page.locator('form[action="/logout"] input[name="__RequestVerificationToken"]').inputValue();
    const ev = await (await nodeLogin('viewer'))('/events/nc-practitioner-day-cph');
    const forged = await page.request.post(`${R}/events/${ev.id}?handler=CheckIn`, { form: { attendeeId: ev.attendees[0].id, __RequestVerificationToken: token }, maxRedirects: 0 });
    assert.equal(forged.status(), 403);
    log('viewer: no controls; forged check-in → 403');

    // Phone width, unknown page, logout
    await page.setViewportSize({ width: 390, height: 844 });
    for (const path of ['/', '/events', '/events/nordic-conference-copenhagen-2027?tab=attendees']) {
      await page.goto(`${R}${path}`);
      const over = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
      assert.ok(over <= 0, `${path} overflows ${over}px`);
    }
    await page.screenshot({ path: `${OUT}/razor-phone.png`, fullPage: false });
    log('phone 390px: dashboard, events, attendees fit');
    const nf = await page.goto(`${R}/no-such-page`);
    assert.equal(nf.status(), 404);
    await page.getByRole('button', { name: 'Menu' }).click();
    await page.getByRole('button', { name: 'Account' }).click();
    await page.getByRole('button', { name: 'Log out' }).click();
    await page.getByLabel(/password/i).waitFor();
    log('404 page; menu; log out → login page');
    log(errors.length ? `console errors: ${errors}` : 'no console errors (viewer)');
  }
  await browser.close();
  await db.$disconnect();
  console.log('RAZOR UI OK');
})().catch((e) => { console.error('FAILED:', e.message); process.exit(1); });
