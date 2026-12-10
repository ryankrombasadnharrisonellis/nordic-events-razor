const { chromium } = require('playwright');
const R = process.env.R || 'http://localhost:5080';
(async () => {
  const browser = await chromium.launch(process.env.CHANNEL ? { channel: process.env.CHANNEL } : {});
  const page = await (await browser.newContext({ viewport: { width: +(process.env.VW||1280), height: 900 } })).newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error') errors.push(m.text()); });
  page.on('pageerror', (e) => errors.push(String(e)));
  await page.goto(`${R}/login`);
  await page.getByLabel(/username/i).fill(process.env.U || 'demo'); await page.getByLabel(/password/i).fill('demo1234');
  await page.getByRole('button', { name: /sign in/i }).click();
  await page.waitForLoadState('networkidle');
  for (const [i, u] of process.argv.slice(2).entries()) {
    await page.goto(R + u); await page.waitForLoadState('networkidle');
    await page.screenshot({ path: `${process.env.OUT}/shot-${i}.png`, fullPage: !process.env.TOP, clip: process.env.TOP ? { x: 0, y: +(process.env.Y||0), width: +(process.env.VW||1280), height: 1100 } : undefined });
    console.log(i, u, page.url());
  }
  console.log('errors', errors);
  await browser.close();
})();
