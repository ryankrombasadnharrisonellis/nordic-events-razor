// Every "+ Add …" / "+ New …" form an admin can reach: open it, fill the required fields, step through, save.
// Reports forms that don't save (validation message, error page, or still on the form). Run on a scratch database.
// BASE=http://localhost:5091 node add-forms.cjs
const { chromium } = require('playwright');
const BASE = process.env.BASE || 'http://localhost:5080';
const USER = process.env.WHO || 'demo';

async function fillVisible(page, n) {
  return page.evaluate((n) => {
    const vis = (el) => !!(el.offsetWidth || el.offsetHeight || el.getClientRects().length) && getComputedStyle(el).visibility !== 'hidden';
    let filled = 0;
    for (const el of document.querySelectorAll('form input[required], form select[required], form textarea[required]')) {
      if (!vis(el) || el.disabled || el.readOnly) continue;
      if (el.tagName === 'SELECT') {
        if (el.value) continue;
        const opt = [...el.options].find((o) => o.value && !o.disabled && !/^__new/.test(o.value));
        if (opt) { el.value = opt.value; el.dispatchEvent(new Event('change', { bubbles: true })); filled++; }
        continue;
      }
      if (el.type === 'checkbox' || el.type === 'radio') { if (!el.checked) { el.click(); filled++; } continue; }
      if (el.value) continue;
      const t = el.type;
      el.value = t === 'email' ? `check${n}@example.com` : t === 'number' ? (el.min && Number(el.min) > 1 ? el.min : '1')
        : t === 'date' ? '2027-01-14' : t === 'datetime-local' ? '2027-01-14T10:00' : t === 'time' ? '10:00' : t === 'url' ? 'https://example.com/check'
        : t === 'tel' ? '+45 00 00 00 00' : `Demo check ${n}`;
      el.dispatchEvent(new Event('input', { bubbles: true })); el.dispatchEvent(new Event('change', { bubbles: true }));
      filled++;
    }
    return filled;
  }, n);
}

(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });
  const page = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
  const errors = [];
  page.on('pageerror', (e) => errors.push(`js: ${e}`));
  page.on('console', (m) => { if (m.type() === 'error') errors.push(`console: ${m.text()}`); });
  await page.goto(`${BASE}/login`);
  await page.getByLabel(/username/i).fill(USER); await page.getByLabel(/password/i).fill('demo1234');
  await Promise.all([page.waitForNavigation(), page.getByRole('button', { name: /sign in/i }).click()]);

  // Pages that hold add links: a planned event's tabs (the big conference, a live one, an online one) and the directories
  await page.goto(`${BASE}/events`);
  const eventLinks = await page.$$eval('a', (as) => as.filter((a) => /^\/events\/c[a-z0-9]+$/.test(new URL(a.href).pathname) && /Open event/.test(a.textContent)).map((a) => new URL(a.href).pathname));
  const picks = [...new Set(eventLinks)].slice(0, 6);
  const tabs = ['tasks', 'staff', 'agenda', 'food', 'kit', 'budget', 'attendees', 'sales', 'post', 'files'];
  const sources = [...picks.flatMap((e) => tabs.map((t) => `${e}?tab=${t}`)), '/speakers', '/suppliers', '/suppliers?tab=venues', '/staff', '/catalogue', '/design', '/catalogue/lists', '/checklists', '/events'];
  const forms = new Map();
  for (const src of sources) {
    await page.goto(`${BASE}${src}`);
    const links = await page.$$eval('main a[href]', (as, edit) => as.filter((a) => edit
      ? /\/(records\/[a-zA-Z]+|speakers|suppliers|venues|staff|catalogue|design)\/c[a-z0-9]{20,}(\/edit)?(\?|$)/.test(a.href) && !/^\s*\+/.test(a.textContent)
      : /^\s*\+/.test(a.textContent)).map((a) => [(edit ? 'edit ' : '') + a.textContent.trim().replace(/\s+/g, ' ').slice(0, 40), a.href]), !!process.env.EDIT);
    for (const [text, href] of links) {
      const key = process.env.EDIT ? new URL(href).pathname.replace(/c[a-z0-9]{20,}/g, ':id') : `${text}|${new URL(href).pathname.replace(/c[a-z0-9]{20,}/g, ':id')}`;
      if (!forms.has(key)) forms.set(key, { text, href, src });
    }
  }
  console.log(`${forms.size} add forms found`);
  let ok = 0; const failed = [];
  let n = 0;
  for (const { text, href, src } of forms.values()) {
    n++;
    errors.length = 0;
    const r = await page.goto(href);
    if (!r || r.status() >= 400) { failed.push(`${text} (${src}): opening gave ${r && r.status()}`); continue; }
    const start = page.url();
    let done = false, why = '';
    for (let step = 0; step < 10 && !done; step++) {
      await fillVisible(page, n);
      const next = page.locator('form button:visible', { hasText: /^\s*Next/ });
      if (await next.count()) { await next.first().click(); await page.waitForTimeout(150); continue; }
      const submit = page.locator('main form button[type="submit"]:visible, main form button:not([type]):visible, .hero-actions button[form][type="submit"]:visible').filter({ hasText: /Add|Save|Create|Send|Post|Upload|Make|Start/ });
      if (!(await submit.count())) { why = 'no submit button found'; break; }
      const resp = await Promise.all([page.waitForNavigation({ timeout: 15000 }).catch(() => null), submit.last().click()]).then((x) => x[0]);
      const msg = await page.locator('.field-error:visible, .validation-summary-errors:visible, .error:visible, [role="alert"]:visible').allInnerTexts().catch(() => []);
      if (resp && resp.status() >= 400) { why = `save gave ${resp.status()}`; break; }
      if (page.url() !== start || (resp && !msg.filter((m) => m.trim()).length)) { done = true; break; }
      why = msg.filter((m) => m.trim()).join(' | ').slice(0, 300) || 'stayed on the form';
      if (step > 3) break;
    }
    if (done && !errors.length) ok++;
    else failed.push(`${text} (${src} → ${new URL(href).pathname}): ${why || errors.join(' ; ')}`);
  }
  console.log(`${ok} saved, ${failed.length} problems`);
  for (const f of failed) console.log(' ✗', f);
  await browser.close();
})();
