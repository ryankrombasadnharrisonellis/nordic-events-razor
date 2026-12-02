// Event desk (Pages/Events/Desk): scanning, the arrivals / session lists and the device queue.
// Port of the Node app's client/src/components/plan/EventDesk.jsx and client/src/lib/deskQueue.js.
// - Every check-in, attendance mark and walk-in is saved on this device first (localStorage, per event), then sent to
//   POST /events/{id}/desk with a reference made here. The server does each reference once, so resending after a
//   dropped connection can never check someone in twice.
// - Queue items: sending → gone (done) | pending (no connection: retried every 15 s) | failed (the server said no,
//   e.g. a cancelled ticket: shown with the reason until someone retries or removes it).
// - Names and badge codes only, for this event, and the queue empties itself as items are sent.
(() => {
  const dataEl = document.getElementById('desk-data');
  if (!dataEl) return;
  const data = JSON.parse(dataEl.textContent);
  const token = document.getElementById('desk-token').value;
  const tz = data.timezone;
  const $ = (sel) => document.querySelector(sel);
  const el = (tag, props = {}, ...kids) => {
    const n = document.createElement(tag);
    for (const [k, v] of Object.entries(props)) {
      if (k === 'class') n.className = v; else if (k === 'text') n.textContent = v; else if (k.startsWith('on')) n.addEventListener(k.slice(2), v); else if (v != null) n.setAttribute(k, v);
    }
    for (const kid of kids.flat()) if (kid != null) n.append(kid);
    return n;
  };
  const timeIn = (d) => (d ? new Intl.DateTimeFormat('en-GB', { timeZone: tz, hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(new Date(d)) : '');
  const money = (v, cur) => (v == null ? '' : new Intl.NumberFormat('en-GB', { style: 'currency', currency: cur || data.currency, maximumFractionDigits: 0 }).format(v));
  const fullName = (a) => `${a.firstName} ${a.lastName}`;
  const normaliseCode = (code) => String(code || '').toUpperCase().replace(/^NE[:-]?/, '').replace(/[^A-Z0-9]/g, '');
  const looksLikeCode = (v) => /^[A-Z0-9]{10,14}$/.test(normaliseCode(v)) && !/\s/.test(v.trim()) && /\d/.test(v);
  const searchable = (a) => [a.firstName, a.lastName, a.badgeName, a.email, a.orderNo, a.organisation, a.badgeCode].filter(Boolean).join(' ').toLowerCase();
  // Same rule as the server (Services/DeskService.cs Blocked)
  const blocked = (a) => {
    if (a.payment === 'CANCELLED' || a.status === 'CANCELLED') return 'Ticket cancelled - send them to the help desk';
    if (a.payment === 'RECORDINGS_ONLY') return 'Recordings only - no ticket for the venue';
    if (a.status === 'WAITLISTED') return 'On the waiting list - check with the event lead';
    if (a.status === 'INVITED') return 'Invited but not registered - register them first';
    return null;
  };

  // ── State ──
  let attendees = data.attendees;
  const sessions = data.sessions;
  let mode = 'arrivals';
  let view = 'expected';
  const now = Date.now();
  let sessionId = (sessions.find((s) => new Date(s.startsAt) - 15 * 60000 <= now && now < new Date(s.endsAt)) || sessions.find((s) => new Date(s.startsAt) > now) || sessions[0])?.id || null;
  const session = () => sessions.find((s) => s.id === sessionId) || null;
  const byCode = () => new Map(attendees.map((a) => [a.badgeCode, a]));
  const onDay = (a) => ((a.days || {})[data.day] || 'YES') === 'YES';

  // ── Device queue ──
  const KEY = `nge-razor-desk-queue:${data.eventId}`;
  const RETRY_MS = 15000;
  const load = () => {
    try {
      const items = JSON.parse(localStorage.getItem(KEY) || '[]');
      // Something was mid-send when the page closed: we don't know if it arrived, so send it again (same ref = safe)
      return Array.isArray(items) ? items.map((i) => (i.state === 'sending' ? { ...i, state: 'pending' } : i)) : [];
    } catch { return []; }
  };
  let items = load();
  const save = () => { try { localStorage.setItem(KEY, JSON.stringify(items)); } catch { /* storage full or blocked: the queue still works in memory */ } };
  const setItem = (ref, patch) => { items = items.map((i) => (i.ref === ref ? { ...i, ...patch } : i)); save(); render(); };
  const dropItem = (ref) => { items = items.filter((i) => i.ref !== ref); save(); render(); };
  const newRef = () => {
    const rand = globalThis.crypto?.randomUUID?.().replace(/-/g, '') || `${Math.random().toString(36).slice(2)}${Math.random().toString(36).slice(2)}`;
    return `desk-${Date.now().toString(36)}-${rand.slice(0, 12)}`;
  };
  const sending = new Set();

  // The server did it: put the answer into the lists straight away
  const apply = (r) => {
    if (r.attendee) attendees = attendees.some((x) => x.id === r.attendee.id) ? attendees.map((x) => (x.id === r.attendee.id ? { ...x, ...r.attendee } : x)) : [...attendees, r.attendee];
    if (r.sessionId && r.attendance) {
      const s = sessions.find((x) => x.id === r.sessionId);
      if (s) s.attendance = [...s.attendance.filter((x) => x.attendeeId !== r.attendance.attendeeId), r.attendance];
    }
  };

  async function send(item) {
    if (sending.has(item.ref)) return { state: 'sending' };
    sending.add(item.ref);
    setItem(item.ref, { state: 'sending' });
    try {
      const body = { ref: item.ref, kind: item.kind, at: item.at, attendeeId: item.attendeeId, code: item.code, sessionId: item.sessionId, walkIn: item.walkIn };
      const res = await fetch(`/events/${encodeURIComponent(data.eventId)}/desk`, {
        method: 'POST', credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
        body: JSON.stringify(body),
      });
      if (res.status >= 500 || res.status === 0) throw new Error('server');
      if (res.redirected || res.status === 401) { setItem(item.ref, { state: 'failed', message: 'Logged out - log in again, then try again' }); return { state: 'failed', message: 'Logged out - log in again' }; }
      const answer = await res.json().catch(() => ({}));
      if (res.ok && answer.ok) { apply(answer); dropItem(item.ref); return { state: 'done', result: answer }; }
      const message = answer.message || answer.error || 'The desk could not do that';
      setItem(item.ref, { state: 'failed', message, outcome: answer.outcome, otherId: answer.attendeeId });
      return { state: 'failed', message };
    } catch {
      setItem(item.ref, { state: 'pending' });
      return { state: 'pending' };
    } finally { sending.delete(item.ref); }
  }
  async function enqueue(action) {
    const item = { ...action, ref: newRef(), at: new Date().toISOString(), state: 'pending' };
    items = [...items, item]; save(); render();
    return send(item);
  }
  async function flush() { for (const i of items.filter((x) => x.state === 'pending')) await send(i); }
  setInterval(() => { if (navigator.onLine) flush(); }, RETRY_MS);
  window.addEventListener('online', () => { render(); flush(); });
  window.addEventListener('offline', render);

  // ── Messages ──
  const resultEl = $('[data-result]');
  const show = (tone, text) => {
    resultEl.hidden = false;
    resultEl.className = `desk-result ${tone}`;
    resultEl.setAttribute('role', tone === 'red' ? 'alert' : 'status');
    resultEl.textContent = text;
  };
  const say = (r, a) => {
    if (r.state === 'done') show(['already', 'already_attended'].includes(r.result.outcome) ? 'amber' : 'green', r.result.message);
    else if (r.state === 'pending') show('amber', `${a ? fullName(a) : 'Scan'} saved on this device - it will be sent when the connection is back`);
    else show('red', r.message);
  };
  const input = $('[data-scan-input]');
  const arrivalLabel = input.getAttribute('aria-label');
  const arrivalPlaceholder = input.placeholder;
  const refocus = () => setTimeout(() => input?.focus(), 0);
  const waitingCheckIn = () => new Set(items.filter((i) => i.state !== 'failed' && i.kind === 'checkin' && i.attendeeId).map((i) => i.attendeeId));
  const waitingSession = () => new Set(items.filter((i) => i.state !== 'failed' && i.kind === 'session' && i.attendeeId).map((i) => `${i.sessionId}:${i.attendeeId}`));

  // Check in or record session attendance. Check the local queue first to avoid duplicate writes.
  async function act(a) {
    if (!data.canAct) return;
    if (mode === 'session') {
      const s = session();
      if (!s) { show('red', 'Choose a session first'); return; }
      const why = blocked(a);
      if (why) { show('red', `${fullName(a)}: ${why}`); return; }
      const seen = s.attendance.find((x) => x.attendeeId === a.id);
      if (seen) { show('amber', `${fullName(a)} was already marked as attending ${s.title} at ${timeIn(seen.scannedAt)}`); return; }
      if (waitingSession().has(`${s.id}:${a.id}`)) { show('amber', `Attendance for ${fullName(a)} is waiting to send`); return; }
      say(await enqueue({ kind: 'session', attendeeId: a.id, sessionId: s.id, label: `${fullName(a)} → ${s.title}` }), a);
    } else {
      if (a.status === 'CHECKED_IN') { show('amber', `${fullName(a)} was already checked in at ${timeIn(a.checkedInAt)}${a.checkedInBy ? ` by ${a.checkedInBy}` : ''}`); return; }
      if (waitingCheckIn().has(a.id)) { show('amber', `${fullName(a)} is already scanned - waiting to send`); return; }
      const why = blocked(a);
      if (why) { show('red', `${fullName(a)}: ${why}`); return; }
      say(await enqueue({ kind: 'checkin', attendeeId: a.id, label: `Check in ${fullName(a)}` }), a);
    }
    render();
  }

  // Scanner or keyboard: Enter on a badge code acts on it; on a name, acts if exactly one person matches
  async function submitValue(value) {
    value = value.trim();
    if (!value) return;
    if (mode === 'session') return;
    const code = normaliseCode(value);
    const match = byCode().get(code);
    input.value = '';
    refocus();
    if (match) { await act(match); return; }
    if (looksLikeCode(value)) {
      // A badge issued after this page loaded can still be looked up by the server.
      if (!data.canAct) return;
      say(await enqueue({ kind: 'checkin', code, label: `Badge ${code}` }));
      render();
      return;
    }
    const found = attendees.filter((a) => searchable(a).includes(value.toLowerCase()));
    if (found.length === 1) { await act(found[0]); return; }
    input.value = value;
    show('amber', found.length ? `${found.length} people match "${value}" - pick one from the list` : `Nobody matches "${value}"`);
    render();
  }

  // ── Drawing the lists ──
  function render() {
    const s = session();
    const wc = waitingCheckIn();
    const ws = waitingSession();
    const dayPeople = attendees.filter(onDay);
    const arrived = (a) => a.status === 'CHECKED_IN' || wc.has(a.id);
    const eligible = dayPeople.filter((a) => !blocked(a) || a.status === 'CHECKED_IN');
    const lists = { expected: eligible.filter((a) => !arrived(a)), arrived: eligible.filter(arrived), all: dayPeople };
    for (const [k, list] of Object.entries(lists)) { const c = $(`[data-count="${k}"]`); if (c) c.textContent = list.length; }
    const raw = input?.value || '';
    const query = mode === 'arrivals' && looksLikeCode(raw) ? '' : raw.trim().toLowerCase();
    const inSession = new Map((s?.attendance || []).map((x) => [x.attendeeId, x]));
    const sessionRows = attendees.filter((a) => inSession.has(a.id) || ws.has(`${s?.id}:${a.id}`));
    const sessionMode = mode === 'session';
    const roster = sessionMode
      ? (s ? attendees.filter((a) => (onDay(a) && !blocked(a)) || inSession.has(a.id) || ws.has(`${s.id}:${a.id}`)) : [])
      : lists[view];
    const listed = roster.filter((a) => !query || searchable(a).includes(query));

    $('[data-scan-title]').textContent = sessionMode ? (s ? s.title : 'Session attendance') : 'Check in';
    const btn = $('[data-scan-button]');
    if (btn) btn.hidden = sessionMode;
    if (camBtn) camBtn.hidden = sessionMode;
    input.placeholder = sessionMode ? 'Search delegates by name, email or organisation' : arrivalPlaceholder;
    input.setAttribute('aria-label', sessionMode ? 'Search delegates for this session' : arrivalLabel);
    $('[data-list-title]').textContent = sessionMode ? `Session roster · ${sessionRows.length} attended` : 'Arrivals';
    $('[data-arrival-views]').hidden = mode === 'session';
    $('[data-session-pick]').hidden = mode !== 'session';
    const info = $('[data-session-info]');
    info.hidden = !(mode === 'session' && s);
    if (s) info.textContent = `${timeIn(s.startsAt)}–${timeIn(s.endsAt)}${s.room ? ` · ${s.room}` : ''} · ${inSession.size}${s.capacity ? ` of ${s.capacity}` : ''} marked attended${s.cpdPoints ? ` · ${s.cpdPoints} CPD point${s.cpdPoints === 1 ? '' : 's'}` : ''}`;

    const ul = $('[data-people]');
    ul.replaceChildren(...listed.slice(0, 60).map((a) => {
      const why = blocked(a);
      const sent = mode === 'session' ? inSession.get(a.id) : a.status === 'CHECKED_IN' ? { scannedAt: a.checkedInAt } : null;
      const queued = mode === 'session' ? ws.has(`${s?.id}:${a.id}`) : wc.has(a.id);
      const status = sent ? el('span', { class: 'badge green', text: `${sessionMode ? 'Attended' : 'Checked in'} ${timeIn(sent.scannedAt)}` })
        : queued ? el('span', { class: 'badge amber', text: 'Waiting to send' })
          : why ? el('span', { class: 'badge red', text: why.split(' - ')[0] })
            : data.canAct ? el('button', { type: 'button', class: 'btn small', 'aria-label': `${sessionMode ? 'Mark attended' : 'Check in'} ${fullName(a)}`, text: sessionMode ? 'Mark attended' : 'Check in', onclick: () => act(a) }) : null;
      return el('li', { class: 'wrap', id: `d-${a.id}` },
        el('div', {}, el('strong', { text: fullName(a) }), a.isWalkIn ? el('span', { class: 'muted small', text: ' · walk-in' }) : null,
          el('div', { class: 'muted small', text: [a.organisation, a.ticketType, a.orderNo].filter(Boolean).join(' · ') })),
        el('div', { class: 'row gap wrap' },
          a.payment === 'PENDING' ? el('span', { class: 'badge amber', text: `Payment pending${data.money && a.total != null ? ` · ${money(a.total, a.currency)}` : ''}` }) : null,
          status,
          sessionMode ? null : el('a', { class: 'btn-ghost small', href: `/events/${encodeURIComponent(data.eventId)}/badges?ids=${encodeURIComponent(a.id)}`, 'aria-label': `Print badge for ${fullName(a)}`, text: 'Badge' })));
    }));
    $('[data-people-note]').textContent = listed.length > 60 ? `Showing 60 of ${listed.length}. Search by name to find someone.`
      : !listed.length ? (sessionMode && !s ? 'There are no sessions for this day.' : 'Nobody matches this list.') : '';

    // The queue on this device
    const waiting = items.filter((i) => i.state !== 'failed');
    const failed = items.filter((i) => i.state === 'failed');
    $('[data-queue-card]').hidden = !items.length;
    $('[data-queue-title]').textContent = `On this device · ${waiting.length} waiting${failed.length ? ` · ${failed.length} failed` : ''}`;
    $('[data-queue-flush]').hidden = !waiting.length;
    $('[data-queue-list]').replaceChildren(...items.map((i) => el('li', { class: 'wrap' },
      el('div', {}, el('strong', { text: i.label }), el('div', { class: 'muted small', text: `Recorded ${timeIn(i.at)}${i.message ? ` · ${i.message}` : ''}` })),
      el('div', { class: 'row gap wrap' },
        el('span', { class: `badge ${i.state === 'failed' ? 'red' : 'amber'}`, text: i.state === 'failed' ? 'Failed' : i.state === 'sending' ? 'Sending' : 'Waiting to send' }),
        i.state === 'failed' && i.outcome === 'duplicate' && i.otherId ? el('button', { type: 'button', class: 'btn small', text: 'Check in existing', onclick: () => { dropItem(i.ref); const a = attendees.find((x) => x.id === i.otherId); if (a) act(a); } }) : null,
        i.state === 'failed' ? el('button', { type: 'button', class: 'btn-ghost small', text: 'Try again', onclick: () => send(i) }) : null,
        i.state !== 'sending' ? el('button', { type: 'button', class: 'btn-ghost small', 'aria-label': `Remove ${i.label} from this device`, text: 'Remove', onclick: () => dropItem(i.ref) }) : null))));

    const net = $('[data-net]');
    const status = !navigator.onLine ? 'offline' : waiting.length ? 'sending' : 'online';
    net.className = `desk-status ${status}`;
    net.textContent = status === 'offline' ? 'Offline · changes are saved on this device' : status === 'sending' ? `Sending ${waiting.length}…` : 'Online';
  }

  // ── Controls ──
  document.querySelectorAll('[data-mode]').forEach((b) => b.addEventListener('click', () => {
    if (mode !== b.dataset.mode) {
      mode = b.dataset.mode;
      input.value = '';
      resultEl.hidden = true;
      if (mode === 'session') closeCamera();
    }
    document.querySelectorAll('[data-mode]').forEach((x) => { x.classList.toggle('active', x === b); x.setAttribute('aria-pressed', String(x === b)); });
    render(); refocus();
  }));
  document.querySelectorAll('[data-view]').forEach((b) => b.addEventListener('click', () => {
    view = b.dataset.view;
    document.querySelectorAll('[data-view]').forEach((x) => { x.classList.toggle('active', x === b); x.setAttribute('aria-pressed', String(x === b)); });
    render();
  }));
  const sessionSelect = $('[data-session-select]');
  sessionSelect.replaceChildren(...(sessions.length ? sessions.map((s) => el('option', { value: s.id, text: `${timeIn(s.startsAt)} ${s.title}${s.room ? ` · ${s.room}` : ''}` })) : [el('option', { value: '', text: 'No sessions this day' })]));
  if (sessionId) sessionSelect.value = sessionId;
  sessionSelect.addEventListener('change', () => { sessionId = sessionSelect.value || null; render(); refocus(); });
  $('[data-scan-form]')?.addEventListener('submit', (e) => { e.preventDefault(); submitValue(input.value); });
  input?.addEventListener('input', render);
  $('[data-queue-flush]').addEventListener('click', flush);

  // Camera: the browser's own QR reader where there is one, else jsQR on video frames
  const camBox = $('[data-camera]');
  const camBtn = $('[data-camera-toggle]');
  let stream = null; let lastCode = ''; let lastAt = 0;
  const fromCamera = (text) => {
    const code = normaliseCode(text);
    if (code === lastCode && Date.now() - lastAt < 3000) return;
    lastCode = code; lastAt = Date.now();
    const match = byCode().get(code);
    if (match) act(match);
    else if (looksLikeCode(text)) { input.value = code; show('amber', `Badge ${code} is not on this device's list - press Enter to look it up`); }
    else show('red', 'That QR code is not a Nordic Events badge');
  };
  async function startCamera() {
    const video = $('[data-camera-video]');
    try {
      const requested = await navigator.mediaDevices.getUserMedia({ video: { facingMode: 'environment' } });
      if (camBox.hidden) { requested.getTracks().forEach((track) => track.stop()); return; }
      stream = requested;
    } catch { $('[data-camera-note]').textContent = 'The camera could not start - allow camera access, or use a scanner or type the code.'; return; }
    video.srcObject = stream;
    await video.play();
    let detector = null;
    if ('BarcodeDetector' in window) {
      try { if ((await window.BarcodeDetector.getSupportedFormats()).includes('qr_code')) detector = new window.BarcodeDetector({ formats: ['qr_code'] }); } catch { detector = null; }
    }
    const canvas = document.createElement('canvas');
    const ctx = canvas.getContext('2d', { willReadFrequently: true });
    const tick = async () => {
      if (!stream) return;
      try {
        if (detector) {
          const found = await detector.detect(video);
          if (found[0]?.rawValue) fromCamera(found[0].rawValue);
        } else if (window.jsQR && video.videoWidth) {
          canvas.width = video.videoWidth; canvas.height = video.videoHeight;
          ctx.drawImage(video, 0, 0);
          const hit = window.jsQR(ctx.getImageData(0, 0, canvas.width, canvas.height).data, canvas.width, canvas.height);
          if (hit?.data) fromCamera(hit.data);
        }
      } catch { /* a frame that couldn't be read */ }
      setTimeout(tick, 250);
    };
    tick();
  }
  const stopCamera = () => { stream?.getTracks().forEach((t) => t.stop()); stream = null; };
  function closeCamera() {
    stopCamera();
    camBox.hidden = true;
    camBtn?.setAttribute('aria-pressed', 'false');
    if (camBtn) camBtn.textContent = 'Use camera';
  }
  camBtn?.addEventListener('click', () => {
    const on = camBox.hidden;
    camBox.hidden = !on;
    camBtn.setAttribute('aria-pressed', String(on));
    camBtn.textContent = on ? 'Camera on' : 'Use camera';
    if (on) startCamera(); else { closeCamera(); refocus(); }
  });

  // Walk-in: saved through the queue so it works offline too
  const dialog = $('[data-walkin]');
  $('[data-walkin-open]')?.addEventListener('click', () => { dialog.querySelector('form').reset(); $('[data-walkin-error]').hidden = true; dialog.showModal(); });
  $('[data-walkin-close]')?.addEventListener('click', () => { dialog.close(); refocus(); });
  $('[data-walkin-form]')?.addEventListener('submit', async (e) => {
    e.preventDefault();
    const f = new FormData(e.target);
    const walk = {
      firstName: f.get('firstName'), lastName: f.get('lastName'), email: f.get('email'), phone: f.get('phone'), organisation: f.get('organisation'),
      practitionerType: f.get('practitionerType'), payment: f.get('payment'), total: f.get('total') || null, dietary: f.get('dietary'), marketingConsent: f.get('marketingConsent') === 'true',
    };
    const label = `Walk-in ${walk.firstName} ${walk.lastName}`;
    const r = await enqueue({ kind: 'walkin', walkIn: walk, label });
    if (r.state === 'failed') {
      const item = items.find((i) => i.state === 'failed' && i.label === label);
      if (item) dropItem(item.ref);
      const box = $('[data-walkin-error]'); box.hidden = false; box.textContent = r.message;
      return;
    }
    dialog.close();
    say(r);
    render(); refocus();
  });

  render();
  flush();
})();
