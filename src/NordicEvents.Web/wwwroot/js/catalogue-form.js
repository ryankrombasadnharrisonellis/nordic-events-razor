// Add to the catalogue: picking "What is it?" sets "How it is used" to that kind's usual choice (it can still be changed)
(() => {
  const form = document.querySelector('[data-kind-of-type]');
  const type = form?.querySelector('[name="type"]');
  const kind = form?.querySelector('[name="kind"]');
  if (!type || !kind) return;
  const map = Object.fromEntries(form.dataset.kindOfType.split(',').map((p) => p.split('=')));
  type.addEventListener('change', () => {
    if (map[type.value]) { kind.value = map[type.value]; kind.dispatchEvent(new Event('change', { bubbles: true })); }
  });
})();
