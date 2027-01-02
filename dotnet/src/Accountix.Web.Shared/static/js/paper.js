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
  // A voucher longer than a page: the lines to sign on go to the foot of its last page, as on a short one.
  window.addEventListener('beforeprint', function () {
    document.querySelectorAll('.paper-voucher').forEach(function (v) {
      var k = v.getBoundingClientRect().width / SHEET, page = 271 * 96 / 25.4, mm = 96 / 25.4;
      function h(e) { return e.getBoundingClientRect().height / k; }
      var t = v.querySelector('.pp-items'), head = h(t.tHead), end = v.querySelector('.pp-end'), words = v.querySelector('.pp-vwords'), pages = 1;
      var y = (t.getBoundingClientRect().top - v.getBoundingClientRect().top) / k - 14 * mm + head;
      Array.prototype.forEach.call(t.tBodies[0].rows, function (r) { if (y + h(r) > page) { pages++; y = head; } y += h(r); });
      y += h(words) + 4 * mm;
      var left = page - y - h(end);
      // Kept a little short of the foot: a guess one line too long would open an empty page.
      if (left < 0) left = page - h(end); else if (pages === 1) { v.style.removeProperty('--end'); return; }
      v.style.setProperty('--end', Math.max(0, left - 9 * mm) + 'px');
    });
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
