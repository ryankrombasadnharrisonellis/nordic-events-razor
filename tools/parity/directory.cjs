// Staff directory and Speakers (Razor) against the Node API on the same database, plus speaker add / edit / remove.
// Run with the Razor app on :5080 and the Node API on :3002.
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const R = process.env.R || 'http://localhost:5080';
const N = process.env.N || 'http://localhost:3002/api';
const log = (...a) => console.log('•', ...a);
async function nodeLogin(username) {
  const r = await fetch(`${N}/auth/login`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ username, password: 'demo1234' }) });
  const cookie = r.headers.get('set-cookie').split(';')[0];
  return (p) => fetch(`${N}${p}`, { headers: { cookie } }).then((x) => x.json());
}
async function razor(browser, username) {
  const page = await (await browser.newContext()).newPage();
  const errors = [];
  page.on('pageerror', (e) => errors.push(String(e)));
  page.on('console', (m) => { if (m.type() === 'error' && !/status of 40[34]/.test(m.text())) errors.push(m.text()); });
  page.on('dialog', (d) => d.accept());
  await page.goto(`${R}/login`);
  await page.getByLabel(/username/i).fill(username); await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.getByRole('heading', { name: 'Dashboard', level: 1 }).waitFor();
  return { page, errors };
}
(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });
  const api = await nodeLogin('demo');
  const { page: p, errors } = await razor(browser, 'demo');

  // Staff: same people, and the same number with an upcoming event (Node page's rule)
  const staff = await api('/staff');
  const today = new Date().toISOString().slice(0, 10);
  const withUpcoming = staff.filter((u) => u.eventStaff.some((s) => s.status !== 'DECLINED' && s.event.status !== 'CANCELLED' && s.event.endDate.slice(0, 10) >= today));
  await p.goto(`${R}/staff`);
  assert.equal(await p.locator('tbody tr').count(), staff.length, 'everyone');
  await p.goto(`${R}/staff?upcoming=true`);
  const rows = await p.locator('tbody tr').count();
  log(`staff: ${staff.length} people; ${rows} with an upcoming event (Node page rule: ${withUpcoming.length})`);
  assert.equal(rows, withUpcoming.length);

  // Speakers: same directory; add, edit, can't remove one on an event, remove a new one
  const speakers = await api('/speakers');
  await p.goto(`${R}/speakers`);
  assert.equal(await p.locator('.speaker-grid > .card').count(), speakers.length);
  const stamp = Date.now() % 100000;
  await p.getByRole('link', { name: '+ Add speaker' }).click();
  await p.fill('#f-name', `Dr Check ${stamp}`); await p.fill('#f-email', 'not-an-email');
  await p.getByRole('button', { name: 'Add speaker' }).click();
  assert.match(await p.getByRole('alert').innerText(), /That email address doesn't look right/);
  await p.fill('#f-email', `check${stamp}@example.com`); await p.fill('#f-topics', 'Gut health');
  await p.getByRole('button', { name: 'Add speaker' }).click();
  assert.match(await p.locator('.flash').innerText(), /Speaker added/);
  const added = (await api('/speakers')).find((s) => s.name === `Dr Check ${stamp}`);
  assert.equal(added.topics, 'Gut health');
  await p.goto(`${R}/speakers/${added.id}`);
  await p.fill('#f-organisation', 'Check Clinic');
  await p.getByRole('button', { name: 'Save changes' }).click();
  assert.equal((await api('/speakers')).find((s) => s.id === added.id).organisation, 'Check Clinic');
  const busy = speakers.find((s) => s.events.length);
  await p.goto(`${R}/speakers/${busy.id}`);
  await p.getByRole('button', { name: 'Remove speaker' }).click();
  assert.match(await p.locator('.error-box').innerText(), /Take them off/);
  await p.goto(`${R}/speakers/${added.id}`);
  await p.getByRole('button', { name: 'Remove speaker' }).click();
  assert.ok(!(await api('/speakers')).some((s) => s.id === added.id));
  log(`speakers: ${speakers.length} = Node; added (email checked), edited, removed; ${busy.name} (on an event) can't be removed`);

  const v = await razor(browser, 'viewer');
  await v.page.goto(`${R}/speakers`);
  assert.equal(await v.page.getByRole('link', { name: '+ Add speaker' }).count(), 0);
  assert.equal((await v.page.goto(`${R}/speakers/new`)).status(), 403);
  log('viewer: directory only (add refused, 403)');
  assert.deepEqual([...errors, ...v.errors], [], 'consoles clean');
  log('consoles clean');
  await browser.close();
})().catch((e) => { console.error(e); process.exit(1); });
