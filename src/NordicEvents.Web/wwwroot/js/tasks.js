// Tasks page: "tick all" and the count of ticked tasks in the delegate bar. Without it, ticking one by one still works.
(() => {
  const all = document.querySelector('[data-pick-all]');
  const boxes = [...document.querySelectorAll('[data-pick]')];
  const count = document.querySelector('[data-picked-count]');
  const show = () => {
    const n = boxes.filter((b) => b.checked).length;
    if (count) count.textContent = n ? `${n} selected` : 'Select tasks below to give them an owner';
    if (all) { all.checked = n > 0 && n === boxes.length; all.indeterminate = n > 0 && n < boxes.length; }
  };
  all?.addEventListener('change', () => { boxes.forEach((b) => { b.checked = all.checked; }); show(); });
  boxes.forEach((b) => b.addEventListener('change', show));
  show();
})();
