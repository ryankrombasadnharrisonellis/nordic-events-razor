// Delegate guide / staff handbook: tabs by #hash, the day picker, "Now" and "Next" on today's programme (in the
// event's time zone), copy buttons, and a quiet check for changes so an open page offers a refresh.
(() => {
  const body = document.body;
  const views = [...document.querySelectorAll('.view')];
  const tabs = [...document.querySelectorAll('nav.tabs a[data-tab]')];
  const nav = document.querySelector('nav.tabs');

  function show() {
    const id = location.hash.slice(1);
    const view = views.find((v) => v.dataset.view === id) || views[0];
    if (!view) return;
    for (const v of views) v.classList.toggle('on', v === view);
    for (const a of tabs) {
      if (a.dataset.tab === view.dataset.view) {
        a.setAttribute('aria-current', 'page');
        a.scrollIntoView({ block: 'nearest', inline: 'nearest' });
      } else a.removeAttribute('aria-current');
    }
  }
  addEventListener('hashchange', () => {
    show();
    if (nav && scrollY > nav.offsetTop) scrollTo(0, nav.offsetTop);
  });

  // Today in the event's time zone, as yyyy-mm-dd
  const tz = body.dataset.tz || 'UTC';
  const today = () => {
    try { return new Intl.DateTimeFormat('en-CA', { timeZone: tz, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date()); }
    catch { return new Date().toISOString().slice(0, 10); }
  };

  // Day picker: today's day if it's in the programme, else the first
  const dayButtons = [...document.querySelectorAll('.days button[data-day]')];
  const dayBlocks = [...document.querySelectorAll('.day[data-day]')];
  function pickDay(key) {
    for (const b of dayButtons) b.setAttribute('aria-pressed', String(b.dataset.day === key));
    for (const d of dayBlocks) d.classList.toggle('on', d.dataset.day === key);
  }
  for (const b of dayButtons) b.addEventListener('click', () => pickDay(b.dataset.day));
  if (dayBlocks.length) pickDay(dayBlocks.some((d) => d.dataset.day === today()) ? today() : dayBlocks[0].dataset.day);

  // Now / Next on today's programme
  function live() {
    const now = Date.now();
    for (const li of document.querySelectorAll('.tt li.now, .tt li.next')) li.classList.remove('now', 'next');
    const block = dayBlocks.find((d) => d.dataset.day === today());
    if (!block) return;
    let next = null;
    for (const li of block.querySelectorAll('.tt li[data-start]')) {
      const start = Number(li.dataset.start), end = Number(li.dataset.end);
      if (now >= start && now < end) li.classList.add('now');
      if (!next && start > now) next = li;
    }
    next?.classList.add('next');
  }
  live();
  setInterval(live, 30000);

  // Copy a phone number or email
  document.addEventListener('click', async (event) => {
    const button = event.target.closest('button[data-copy]');
    if (!button) return;
    try {
      await navigator.clipboard.writeText(button.dataset.copy);
      const label = button.textContent;
      button.textContent = 'Copied';
      setTimeout(() => { button.textContent = label; }, 1500);
    } catch { /* the text is selectable too */ }
  });

  // Has the guide changed since this page loaded? Ask every minute while the page is on screen.
  const versionUrl = body.dataset.versionUrl;
  let version = body.dataset.version;
  let stopped = false;
  async function check() {
    if (!versionUrl || stopped || document.visibilityState !== 'visible') return;
    try {
      const res = await fetch(versionUrl, { cache: 'no-store', credentials: 'same-origin' });
      if (!res.ok) { if (res.status === 404) stopped = true; return; }
      const { v } = await res.json();
      if (v && v !== version) {
        version = v;
        document.querySelector('.updated-bar')?.removeAttribute('hidden');
      }
    } catch { /* offline: try again later */ }
  }
  document.querySelector('.updated-bar button')?.addEventListener('click', () => location.reload());
  setInterval(check, 60000);
  document.addEventListener('visibilitychange', check);

  show();
})();
