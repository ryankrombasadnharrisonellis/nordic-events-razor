// Name badges: ticking a badge picks it for printing (only picked badges print); "Pick all" / "Clear"
(() => {
  const boxes = [...document.querySelectorAll('[data-badge-pick]')];
  const count = document.querySelector('[data-picked-count]');
  const show = () => {
    boxes.forEach((b) => b.closest('.name-badge').classList.toggle('picked', b.checked));
    if (count) count.textContent = boxes.filter((b) => b.checked).length;
  };
  boxes.forEach((b) => b.addEventListener('change', show));
  document.querySelector('[data-pick-all]')?.addEventListener('click', () => { boxes.forEach((b) => { b.checked = true; }); show(); });
  document.querySelector('[data-pick-none]')?.addEventListener('click', () => { boxes.forEach((b) => { b.checked = false; }); show(); });
  show();
})();
