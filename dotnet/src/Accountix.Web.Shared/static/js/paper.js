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
  if (/[?&]auto=1(&|$)/.test(location.search)) window.addEventListener('load', function () { setTimeout(function () { window.print(); }, 150); });
})();
