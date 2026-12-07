// Crawl every page a login can reach (same-site GET links only) and report server errors, broken links and console errors.
// node crawl.cjs [username ...]   (BASE=http://localhost:5080, MAX=pages per login, PER=pages per URL shape)
const { chromium } = require('playwright');
const BASE = process.env.BASE || 'http://localhost:5080';
const MAX = Number(process.env.MAX || 900);
const PER = Number(process.env.PER || 4);
const users = process.argv.slice(2).length ? process.argv.slice(2) : ['demo', 'sofie', 'tom', 'laura', 'niamh', 'viewer'];

// The shape of a URL: ids become :id, so one page per shape is enough (PER of each)
const shape = (u) => {
  const url = new URL(u);
  const p = url.pathname.replace(/\/c[a-z0-9]{20,}/g, '/:id').replace(/\/[0-9a-f-]{32,36}/g, '/:id').replace(/\/\d+(?=\/|$)/g, '/:n');
  const q = [...url.searchParams.keys()].sort().map((k) => {
    const v = url.searchParams.get(k);
    return /^(tab|view|kind|mode|handler|filter|status|group|show)$/i.test(k) ? `${k}=${v}` : k;
  }).join('&');
  return `${p}?${q}`;
};
const skip = (u) => /\/(logout|account\/switch)|\/health|\.(pdf|png|jpe?g|zip|csv|svg)(\?|$)|handler=(download|picture|file)/i.test(u);

(async () => {
  const browser = await chromium.launch({ channel: 'chrome' });
  const problems = [];
  for (const user of users) {
    const ctx = await browser.newContext({ viewport: { width: Number(process.env.VW || 1280), height: 900 } });
    const page = await ctx.newPage();
    let current = '';
    page.on('console', (m) => { if (m.type() === 'error' && !/favicon/.test(m.text())) problems.push({ user, url: current, kind: 'console', msg: m.text().slice(0, 300) }); });
    page.on('pageerror', (e) => problems.push({ user, url: current, kind: 'js', msg: String(e).slice(0, 300) }));
    page.on('response', (r) => { if (r.status() >= 500 || (r.status() === 404 && r.url().startsWith(BASE) && r.request().resourceType() !== 'document')) problems.push({ user, url: current, kind: `asset ${r.status()}`, msg: r.url() }); });
    await page.goto(`${BASE}/login`);
    await page.getByLabel(/username/i).fill(user);
    await page.getByLabel(/password/i).fill('demo1234');
    await Promise.all([page.waitForNavigation(), page.getByRole('button', { name: /sign in/i }).click()]);
    const queue = [`${BASE}/`];
    const seen = new Set();
    const shapes = new Map();
    let visited = 0;
    const statuses = {};
    while (queue.length && visited < MAX) {
      const u = queue.shift();
      if (seen.has(u)) continue;
      seen.add(u);
      const sh = shape(u);
      if ((shapes.get(sh) || 0) >= PER) continue;
      shapes.set(sh, (shapes.get(sh) || 0) + 1);
      current = u;
      let status = 0;
      try {
        const resp = await page.goto(u, { waitUntil: 'load', timeout: 30000 });
        status = resp ? resp.status() : 0;
      } catch (e) { problems.push({ user, url: u, kind: 'nav', msg: String(e).slice(0, 200) }); continue; }
      visited++;
      statuses[status] = (statuses[status] || 0) + 1;
      if (status >= 500 || status === 404 || status === 400) problems.push({ user, url: u, kind: `http ${status}`, msg: (await page.title()) });
      if (page.url().includes('/login')) { problems.push({ user, url: u, kind: 'logged out', msg: page.url() }); break; }
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth).catch(() => 0);
      if (overflow > 4) problems.push({ user, url: u, kind: 'overflow', msg: `${overflow}px sideways scroll at ${process.env.VW || 1280}` });
      const links = await page.$$eval('a[href]', (as) => as.map((a) => a.href)).catch(() => []);
      for (const l of links) {
        if (!l.startsWith(BASE)) continue;
        const clean = l.split('#')[0];
        if (!clean || seen.has(clean) || skip(clean)) continue;
        queue.push(clean);
      }
    }
    console.log(`${user}: ${visited} pages`, JSON.stringify(statuses), `queue left ${queue.length}`);
    await ctx.close();
  }
  await browser.close();
  const key = (p) => `${p.kind}|${p.msg}|${p.url.replace(/c[a-z0-9]{20,}/g, ':id')}`;
  const uniq = new Map();
  for (const p of problems) if (!uniq.has(key(p))) uniq.set(key(p), p);
  console.log(`\n${uniq.size} distinct problems`);
  for (const p of uniq.values()) console.log(`[${p.user}] ${p.kind} ${p.url}\n    ${p.msg}`);
})();
