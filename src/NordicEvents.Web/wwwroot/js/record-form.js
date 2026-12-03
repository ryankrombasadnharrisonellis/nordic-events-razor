// Record forms: show a field only while the field it depends on has one of its values
// (<div data-show-field="status" data-show-values="PAID">). The server applies the same rule when saving.
(() => {
  for (const form of document.querySelectorAll('[data-record-form]')) {
    const valueOf = (name) => {
      const els = form.querySelectorAll(`[name="${CSS.escape(name)}"]`);
      if (!els.length) return form.querySelector(`[data-value-of="${CSS.escape(name)}"]`)?.dataset.value ?? '';
      const el = els[0];
      if (el.type === 'checkbox') return el.checked ? 'true' : '';
      return el.value;
    };
    const update = () => {
      for (const box of form.querySelectorAll('[data-show-field]')) {
        const want = box.dataset.showValues.split('|');
        const hit = want.includes(valueOf(box.dataset.showField));
        box.hidden = box.dataset.showNot ? hit : !hit;
      }
    };
    form.addEventListener('change', update);
    form.addEventListener('input', update);
    update();
  }
})();
