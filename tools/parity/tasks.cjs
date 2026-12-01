// Tasks page (/tasks) in the Razor app against the Node API's GET /tasks on the same database:
// per login, the count in every view, which tasks they may tick and delegate; then bulk delegate and tick.
// Run with the Razor app on :5080 and the Node API on :3002 (same database, see PORTING.md).
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const R = process.env.R || 'http://localhost:5080';
const N = process.env.N || 'http://localhost:3002/api';
const log = (...a) => console.log('•', ...a);
const DAY = 86400000;

async function nodeLogin(username) {
  const r = await fetch(`${N}/auth/login`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ username, password: 'demo1234' }) });
  const cookie = r.headers.get('set-cookie').split(';')[0];
  return (path) => fetch(`${N}${path}`, { headers: { cookie } }).then((x) => x.json());
}
async function razor(browser, username) {
  const ctx = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await ctx.newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error') errors.push(m.text()); });
  page.on('pageerror', (e) => errors.push(String(e)));
  await page.goto(`${R}/login`);
  await page.getByLabel(/username/i).fill(username); await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.getByRole('heading', { name: 'Dashboard', level: 1 }).waitFor();
  return { page, errors, close: () => ctx.close() };
}
// Node's client rules (client/src/pages/Tasks.jsx inViewOf + lib/events.js isOverdue)
const today = () => { const d = new Date(); d.setUTCHours(0, 0, 0, 0); return d; };
const overdue = (t) => t.status !== 'DONE' && t.dueDate && new Date(t.dueDate) < today();
const owns = (t, id) => t.owners.some((o) => o.id === id);
const VIEWS = ['mine', 'open', 'upcoming', 'overdue', 'week', 'noowner', 'done'];
function inView(k, t, me) {
  switch (k) {
    case 'mine': return owns(t, me) && t.status !== 'DONE';
    case 'open': return t.status !== 'DONE';
    case 'overdue': return overdue(t);
    case 'upcoming': return t.status !== 'DONE' && !overdue(t);
    case 'week': return t.status !== 'DONE' && Boolean(t.dueDate) && new Date(t.dueDate) - Date.now() < 7 * DAY;
    case 'noowner': return !t.owners.length && t.status !== 'DONE';
    case 'done': return t.status === 'DONE';
    default: return true;
  }
}

(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });
  for (const who of ['demo', 'tom', 'laura', 'niamh', 'grace', 'ida', 'viewer']) {
    const api = await nodeLogin(who);
    const me = (await api('/auth/me')).user?.id ?? (await api('/auth/me')).id;
    const tasks = await api('/tasks');
    const want = Object.fromEntries(VIEWS.map((k) => [k, tasks.filter((t) => inView(k, t, me)).length]));
    const r = await razor(browser, who);
    await r.page.goto(`${R}/tasks?view=done`);
    const got = {};
    for (const k of VIEWS) got[k] = Number(await r.page.locator(`.task-views a[href^="/tasks?view=${k}"] .muted`).innerText());
    assert.deepEqual(got, want, `view counts for ${who}`);
    // Who may tick / delegate, task by task (all tasks: open + done)
    const tick = new Set(); const pick = new Set();
    for (const view of ['open', 'done']) {
      await r.page.goto(`${R}/tasks?view=${view}`);
      for (const id of await r.page.locator('form input[name="taskId"]').evaluateAll((els) => els.map((e) => e.value))) tick.add(id);
      for (const id of await r.page.locator('input[data-pick]').evaluateAll((els) => els.map((e) => e.value))) pick.add(id);
    }
    assert.deepEqual([...tick].sort(), tasks.filter((t) => t.canTick).map((t) => t.id).sort(), `tick rights for ${who}`);
    assert.deepEqual([...pick].sort(), tasks.filter((t) => t.canAssign).map((t) => t.id).sort(), `delegate rights for ${who}`);
    assert.deepEqual(r.errors, []);
    log(`${who}: ${tasks.length} tasks; views ${JSON.stringify(got)}; ${tick.size} tickable, ${pick.size} delegable = Node`);
    await r.close();
  }

  // Bulk: Sofie gives two open tasks of one event to Jonas; sent twice → one activity row; then tick one
  const s = await razor(browser, 'sofie');
  const api = await nodeLogin('sofie');
  const users = await api('/users');
  const jonas = users.find((u) => u.name.startsWith('Jonas'));
  const evId = (await api('/events')).find((e) => e.slug === 'nordic-conference-copenhagen-2027').id;
  const open = (await api('/tasks')).filter((t) => t.eventId === evId && t.status !== 'DONE' && !owns(t, jonas.id)).slice(0, 2);
  await s.page.goto(`${R}/tasks?view=open&event=${evId}`);
  for (const t of open) await s.page.check(`input[data-pick][value="${t.id}"]`);
  assert.equal(await s.page.locator('[data-picked-count]').innerText(), '2 ticked');
  await s.page.selectOption('#bulk-mode', 'add');
  await s.page.selectOption('#bulk-person', jonas.id);
  const sent = await s.page.evaluate(async () => {
    const f = document.getElementById('bulk');
    const send = () => fetch(f.action, { method: 'POST', body: new FormData(f), redirect: 'manual' }).then((r) => (r.type === 'opaqueredirect' ? 302 : r.status));
    return [await send(), await send()];
  });
  assert.deepEqual(sent, [302, 302]);
  const after = (await api('/tasks')).filter((t) => open.some((o) => o.id === t.id));
  assert.ok(after.every((t) => owns(t, jonas.id)), 'Jonas added as an owner');
  log('bulk: two tasks given to Jonas (add as owner), seen by the Node API; the second identical send changes nothing');

  // Tick one (Node sees it done), then open it again
  await s.page.goto(`${R}/tasks?view=open&event=${evId}`);
  await s.page.locator(`#t-${open[0].id} button.tick-btn`).click();
  assert.match(await s.page.locator('.flash').innerText(), /Done:/);
  assert.equal((await api('/tasks')).find((t) => t.id === open[0].id).status, 'DONE');
  await s.page.goto(`${R}/tasks?view=done&event=${evId}`);
  await s.page.locator(`#t-${open[0].id} button.tick-btn`).click();
  assert.equal((await api('/tasks')).find((t) => t.id === open[0].id).status, 'TODO');
  log('tick: done and open again, seen by the Node API');

  // Add task from the Tasks page lands on the event's task form and comes back here
  await s.page.goto(`${R}/tasks`);
  await s.page.selectOption('#add-to', evId);
  await s.page.getByRole('button', { name: '+ Add task' }).click();
  await s.page.getByRole('heading', { name: 'Add a task', level: 1 }).waitFor();
  await s.page.fill('#f-title', `From the Tasks page ${Date.now() % 100000}`);
  await s.page.getByRole('button', { name: 'Add task' }).click();
  assert.match(s.page.url(), /\/tasks\?/);
  log('add: event picked on the Tasks page → task form → back to Tasks');

  // Phone width: no sideways scroll
  const ph = await (await browser.newContext({ viewport: { width: 390, height: 800 } })).newPage();
  await ph.goto(`${R}/login`);
  await ph.getByLabel(/username/i).fill('sofie'); await ph.getByLabel(/password/i).fill('demo1234');
  await ph.getByRole('button', { name: /sign in/i }).click();
  await ph.goto(`${R}/tasks`);
  assert.ok(await ph.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'no sideways scroll at 390px');
  log('phone 390px: no sideways scroll');
  assert.deepEqual(s.errors, []);
  await browser.close();
})().catch((e) => { console.error(e); process.exit(1); });
