// Guide editor (/events/{id}/guides/{kind}/edit), on top of steps.js:
// - Live preview: the guide as it would look with the text on screen, beside the form. Typing re-draws it (a POST to
//   ?handler=Draft into a hidden frame, which is swapped in once loaded, so it never flashes and keeps its tab, day and
//   scroll). Nothing is saved until Save. Changing step shows that step's tab; clicking a box in the preview opens it here.
// - Colours: each step's swatches set that section's colour (Default = the guide's blue).
// - ?focus=<field> (from "Edit on the page" on the full preview) opens with that box ready to type in.
// - Save comes back to the step that was open; leaving with unsaved changes asks first.
(() => {
  const form = document.querySelector('form[data-guide-form]');
  if (!form) return;
  const noun = form.dataset.liveNoun || 'guide'; // the offer sheet editor uses this preview too
  const steps = [...form.querySelectorAll('[data-step]')].filter((s) => !s.parentElement.closest('[data-step]'));
  const currentStep = () => form.querySelector('.form-step.is-current') || steps[0];
  const STEP_TAB = { overview: 'overview', setup: 'setup', days: 'programme', roles: 'roles', travel: 'travel', practical: 'practical', downloads: 'resources', contacts: 'contacts' };

  // --- Opening a step and a box -------------------------------------------------------------------------------------
  function goToStep(id) {
    const i = steps.findIndex((s) => s.id === id);
    const chip = document.querySelectorAll('.steps-chip')[i];
    if (chip && !steps[i].classList.contains('is-current')) chip.click();
  }
  function fieldFor(name) {
    // A programme day is named by its date ("day:2027-05-14:Eyebrow"), since the row number is only known here
    const day = /^day:([\d-]+):(.+)$/.exec(name || '');
    if (day) {
      const date = [...form.querySelectorAll('input[type="hidden"][name$="].Date"]')].find((i) => i.value === day[1]);
      const n = date && /^Input\.Days\[(\d+)\]/.exec(date.name);
      name = n ? `Input.Days[${n[1]}].${day[2]}` : '';
    }
    return name ? [...form.elements].find((el) => el.name === name && el.type !== 'hidden') : null;
  }
  function open(step, name) {
    if (step) goToStep(step);
    const field = fieldFor(name);
    requestAnimationFrame(() => {
      const target = field || (step && document.getElementById(step));
      if (!target) return;
      target.scrollIntoView({ block: field ? 'center' : 'start', behavior: 'smooth' });
      if (!field) return;
      field.focus({ preventScroll: true });
      const box = field.closest('.guide-row, .field') || field;
      box.classList.remove('just-picked');
      void box.offsetWidth; // restart the glow when the same box is picked twice
      box.classList.add('just-picked');
      setTimeout(() => box.classList.remove('just-picked'), 2500);
    });
  }
  window.guideEditor = { open: (step, name) => open(step, name) };

  // --- Colours ------------------------------------------------------------------------------------------------------
  function paintPicker(pick) {
    const value = pick.querySelector('[data-colour-value]').value.toLowerCase();
    let matched = false;
    for (const b of pick.querySelectorAll('button[data-colour]')) {
      const on = b.dataset.colour.toLowerCase() === value;
      matched ||= on;
      b.setAttribute('aria-pressed', String(on));
    }
    pick.querySelector('.swatch-custom')?.classList.toggle('is-on', !matched && value !== '');
    if (value) pick.querySelector('[data-colour-custom]').value = value;
  }
  function setColour(pick, value) {
    pick.querySelector('[data-colour-value]').value = value;
    paintPicker(pick);
  }
  form.addEventListener('click', (event) => {
    const swatch = event.target.closest('button[data-colour]');
    const all = event.target.closest('[data-colour-all]');
    if (swatch) setColour(swatch.closest('[data-colour-pick]'), swatch.dataset.colour);
    else if (all) {
      const value = all.closest('[data-colour-pick]').querySelector('[data-colour-value]').value;
      for (const pick of form.querySelectorAll('[data-colour-pick]')) setColour(pick, value);
    } else return;
    changed();
  });
  form.addEventListener('input', (event) => {
    if (event.target.matches('[data-colour-custom]')) setColour(event.target.closest('[data-colour-pick]'), event.target.value);
  });

  // --- Unsaved changes ----------------------------------------------------------------------------------------------
  let dirty = false;
  let saving = false;
  const status = document.querySelector('[data-live-status]');
  const setStatus = (text) => { if (status) status.textContent = text; };
  addEventListener('beforeunload', (event) => {
    if (dirty && !saving) { event.preventDefault(); event.returnValue = ''; }
  });
  const at = form.querySelector('[data-current-step]');
  form.addEventListener('submit', () => {
    saving = true;
    if (at) at.value = currentStep()?.id || '';
  });

  // --- Live preview -------------------------------------------------------------------------------------------------
  const split = document.querySelector('[data-guide-split]');
  const frames = [...document.querySelectorAll('[data-live-frame]')];
  const showBtn = document.querySelector('[data-live-show]');
  const boxes = document.querySelector('[data-live-boxes]');
  let front = frames[0];
  let pending = null;
  let timer = null;
  let drawn = false;

  const KEY = `${noun === 'guide' ? 'guide' : 'offer'}-live-hidden`;
  const wide = matchMedia('(min-width: 1180px)'); // narrower: no room beside the form (Save and preview opens the full page)
  const showing = () => !!split && wide.matches && !split.classList.contains('live-off');
  function setHidden(off) {
    split.classList.toggle('live-off', off);
    if (showBtn) showBtn.hidden = !off;
    try { localStorage.setItem(KEY, off ? '1' : '0'); } catch { /* private mode */ }
    if (!off) draw();
  }
  document.querySelector('[data-live-hide]')?.addEventListener('click', () => setHidden(true));
  showBtn?.addEventListener('click', () => setHidden(false));

  // What the reader is looking at in the shown frame, to keep it after a re-draw
  function where() {
    try {
      const w = front.contentWindow;
      return { hash: w.location.hash, y: w.scrollY, day: w.document.querySelector('.days button[aria-pressed="true"]')?.dataset.day };
    } catch { return {}; }
  }

  function draw() {
    if (frames.length < 2 || !showing()) return;
    clearTimeout(timer);
    const back = frames.find((f) => f !== front);
    const keep = drawn ? where() : { hash: `#${STEP_TAB[currentStep()?.id] || 'overview'}` };
    pending = { frame: back, keep };
    // Post the form as it is into the hidden frame; the page's own Save is untouched
    const action = form.getAttribute('action');
    const target = form.getAttribute('target');
    form.setAttribute('action', `${form.dataset.draftUrl}${keep.hash || ''}`);
    form.setAttribute('target', back.name);
    HTMLFormElement.prototype.submit.call(form);
    if (action === null) form.removeAttribute('action'); else form.setAttribute('action', action);
    if (target === null) form.removeAttribute('target'); else form.setAttribute('target', target);
    setStatus('Updating…');
  }

  for (const frame of frames) {
    frame.addEventListener('load', () => {
      if (!pending || pending.frame !== frame) return;
      const { keep } = pending;
      pending = null;
      try {
        const w = frame.contentWindow;
        const d = w.document;
        if (!d.body?.classList.contains('embedded')) { setStatus('The preview could not be drawn just now. Your text is safe here.'); return; }
        d.body.classList.toggle('editing', boxes?.checked !== false);
        if (keep.day) d.querySelector(`.days button[data-day="${keep.day}"]`)?.click();
        frame.hidden = false;
        if (keep.y) w.scrollTo(0, keep.y);
      } catch { frame.hidden = false; }
      for (const f of frames) if (f !== frame) f.hidden = true;
      front = frame;
      drawn = true;
      setStatus(dirty ? `Not saved yet: press Save to put these changes on the ${noun}.` : `Shows your changes as you type.${noun === 'guide' ? ' Click a box to change it.' : ''}`);
    });
  }

  function changed() {
    dirty = true;
    setStatus(`Not saved yet: press Save to put these changes on the ${noun}.`);
    clearTimeout(timer);
    timer = setTimeout(draw, 500);
  }
  // Fields marked data-no-draft (a search box) change nothing on the page
  const onEdit = (event) => { if (!event.target.closest?.('[data-no-draft]')) changed(); };
  form.addEventListener('input', onEdit);
  form.addEventListener('change', onEdit);

  boxes?.addEventListener('change', () => {
    for (const f of frames) {
      try { f.contentDocument.body.classList.toggle('editing', boxes.checked); } catch { /* not loaded */ }
    }
  });

  // A new step shows its tab in the preview
  let lastStep = currentStep()?.id;
  form.addEventListener('click', () => requestAnimationFrame(() => {
    const id = currentStep()?.id;
    if (id === lastStep) return;
    lastStep = id;
    const tab = STEP_TAB[id];
    try { if (tab && front.contentWindow.location.hash !== `#${tab}`) front.contentWindow.location.hash = tab; } catch { /* not loaded */ }
  }));

  if (split) {
    let startHidden = false;
    try { startHidden = localStorage.getItem(KEY) === '1'; } catch { /* private mode */ }
    split.classList.toggle('live-off', startHidden);
    if (showBtn) showBtn.hidden = !startHidden;
    wide.addEventListener('change', () => { if (!drawn) draw(); });
    draw();
  }

  // --- Arriving from the full preview with a box picked ------------------------------------------------------------
  const params = new URLSearchParams(location.search);
  const focus = params.get('focus');
  if (focus) {
    params.delete('focus');
    try { history.replaceState(null, '', location.pathname + (params.size ? `?${params}` : '') + location.hash); } catch { /* ignore */ }
    open(null, focus);
  }
})();
