// Step-by-step forms: one section at a time with Back / Next and a row of numbered steps at the top.
// Markup: sections marked <… data-step data-step-title="Basics"> inside a <form>. Optional on the form:
//   data-steps="create"  → the submit button shows on the last step only (a new thing, filled in step by step)
//   data-steps="edit"    → (default) Save is there on every step, so a quick change needs no clicking through
// Without this script every section simply shows, one under the other, and the form works the same.
(() => {
  const forms = new Set([...document.querySelectorAll('[data-step]')].map((s) => s.closest('form')).filter(Boolean));

  for (const form of forms) {
    const steps = [...form.querySelectorAll('[data-step]')].filter((s) => !s.parentElement.closest('[data-step]'));
    if (steps.length < 2) continue;
    const creating = form.dataset.steps === 'create';
    const bar = form.querySelector('.form-bar');
    const submits = bar ? [...bar.querySelectorAll('button[type="submit"], button:not([type])')] : [];

    // A step with fields that are all hidden (by "show if" rules) has nothing to fill in: skip it
    const isEmpty = (step) => {
      const fields = step.querySelectorAll('.field');
      return fields.length > 0 && [...fields].every((f) => f.hidden || f.closest('[hidden]'));
    };

    // The row of steps
    const nav = document.createElement('nav');
    nav.className = 'steps-nav';
    nav.setAttribute('aria-label', 'Steps');
    const list = document.createElement('ol');
    const chips = steps.map((step, i) => {
      step.classList.add('form-step');
      step.id ||= `step-${i + 1}`;
      step.setAttribute('tabindex', '-1');
      const li = document.createElement('li');
      const b = document.createElement('button');
      b.type = 'button';
      b.className = 'steps-chip';
      b.innerHTML = '<span class="steps-num" aria-hidden="true"></span><span class="steps-label"></span>';
      b.querySelector('.steps-num').textContent = String(i + 1);
      b.querySelector('.steps-label').textContent = step.dataset.stepTitle || `Step ${i + 1}`;
      b.addEventListener('click', () => go(i, true));
      li.append(b);
      list.append(li);
      return b;
    });
    const count = document.createElement('p');
    count.className = 'steps-count';
    count.setAttribute('aria-live', 'polite');
    nav.append(list, count);
    steps[0].before(nav);

    // Back / Next in the form's button bar
    const back = document.createElement('button');
    back.type = 'button';
    back.className = 'btn-ghost';
    back.textContent = '← Back';
    const next = document.createElement('button');
    next.type = 'button';
    next.className = 'btn';
    next.textContent = 'Next →';
    if (bar) {
      bar.classList.add('steps-bar');
      bar.prepend(back);
      bar.insertBefore(next, submits[0] || back.nextSibling);
    }

    const visited = new Set();
    let current = 0;
    const live = () => steps.map((s, i) => (isEmpty(s) ? -1 : i)).filter((i) => i >= 0);

    function paint() {
      const order = live();
      const pos = order.indexOf(current);
      const last = pos === order.length - 1;
      steps.forEach((s, i) => { s.classList.toggle('is-current', i === current); });
      chips.forEach((c, i) => {
        c.classList.toggle('is-current', i === current);
        c.classList.toggle('is-done', i !== current && visited.has(i));
        c.classList.toggle('has-error', !!steps[i].querySelector('.has-error, .field-error'));
        c.parentElement.hidden = !order.includes(i);
        if (i === current) c.setAttribute('aria-current', 'step'); else c.removeAttribute('aria-current');
      });
      count.textContent = `Step ${pos + 1} of ${order.length} · ${steps[current].dataset.stepTitle || ''}`;
      back.hidden = pos <= 0;
      next.hidden = last;
      for (const s of submits) s.hidden = creating && !last;
      // While editing, Save stays on every step; Next leads until the last step
      if (!creating && submits[0]) { submits[0].classList.toggle('btn', last); submits[0].classList.toggle('btn-ghost', !last); }
    }

    function go(i, focus) {
      if (i < 0 || i >= steps.length) return;
      visited.add(current);
      current = i;
      paint();
      try { history.replaceState(null, '', `#${steps[i].id}`); } catch { /* a sandboxed page may refuse */ }
      if (focus) {
        const top = nav.getBoundingClientRect().top + window.scrollY - 90;
        if (window.scrollY > top) window.scrollTo({ top, behavior: 'smooth' });
        steps[i].focus({ preventScroll: true });
      }
    }

    // Next checks the fields marked required on this step first
    const valid = () => {
      for (const el of steps[current].querySelectorAll('input[required], select[required], textarea[required]')) {
        if (el.disabled || el.closest('[hidden]')) continue;
        if (!el.checkValidity()) { el.reportValidity(); el.focus(); return false; }
      }
      return true;
    };
    const step = (dir) => {
      const order = live();
      const pos = order.indexOf(current);
      const to = order[pos + dir];
      if (to === undefined) return;
      if (dir > 0 && !valid()) return;
      go(to, true);
    };
    next.addEventListener('click', () => step(1));
    back.addEventListener('click', () => step(-1));

    // Enter in a text box moves on instead of sending a half-filled new form
    form.addEventListener('keydown', (e) => {
      if (e.key !== 'Enter' || !creating || e.target.tagName === 'TEXTAREA' || e.target.type === 'submit' || e.target.tagName === 'BUTTON') return;
      if (!next.hidden) { e.preventDefault(); step(1); }
    });
    // The step in the address is for this page only: don't carry it to the page the form leads to
    form.addEventListener('submit', () => {
      try { history.replaceState(null, '', location.pathname + location.search); } catch { /* ignore */ }
    });
    // "Show if" rules can empty or fill a step
    form.addEventListener('change', () => requestAnimationFrame(paint));

    // Start on the first step with a problem, else the step in the address, else the first
    const withError = steps.findIndex((s) => s.querySelector('.has-error, .field-error'));
    const fromHash = steps.findIndex((s) => `#${s.id}` === location.hash);
    current = withError >= 0 ? withError : fromHash >= 0 ? fromHash : 0;
    if (isEmpty(steps[current])) current = live()[0] ?? 0;
    form.classList.add('steps-on');
    paint();
  }
})();
