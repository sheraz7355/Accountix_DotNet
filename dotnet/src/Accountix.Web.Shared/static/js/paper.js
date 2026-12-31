/* The preview shows A4 whole on any screen: one measurement sets one scale for every sheet. */
(function () {
  var SHEET = 210 * 96 / 25.4, last = 0;
  function fit() {
    var box = document.querySelector('[data-sheets]') || document.body;
    var cs = getComputedStyle(box), w = box.clientWidth - parseFloat(cs.paddingLeft) - parseFloat(cs.paddingRight);
    if (!w || w === last) return;
    last = w;
    box.style.setProperty('--fit', Math.min(1, w / SHEET).toFixed(4));
  }
  fit();
  window.addEventListener('resize', fit);
  document.addEventListener('click', function (e) {
    if (e.target.closest('[data-print]')) window.print();
  });
  // A column switched: the same page again with that choice; PDF and Excel links follow it.
  document.addEventListener('change', function (e) {
    if (!e.target.matches('[data-col]')) return;
    var on = Array.prototype.filter.call(document.querySelectorAll('[data-col]'), function (c) { return c.checked; });
    var u = new URL(location.href);
    u.searchParams.set('cols', on.map(function (c) { return c.value; }).join(',')); u.searchParams.delete('auto');
    try { sessionStorage.setItem('pvCols', '1'); } catch (x) { }
    location.replace(u);
  });
  var menu = document.querySelector('.pv-cols');
  if (menu) {
    try { if (sessionStorage.getItem('pvCols')) { sessionStorage.removeItem('pvCols'); menu.open = true; } } catch (x) { }
    document.addEventListener('click', function (e) { if (!menu.contains(e.target)) menu.open = false; });
    document.addEventListener('keydown', function (e) { if (e.key === 'Escape') menu.open = false; });
  }
  if (/[?&]auto=1(&|$)/.test(location.search)) window.addEventListener('load', function () { setTimeout(function () { window.print(); }, 150); });
})();
