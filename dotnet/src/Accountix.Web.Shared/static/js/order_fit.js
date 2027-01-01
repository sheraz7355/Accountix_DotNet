// Sales and purchase order forms: values that outgrow their box stay readable
// (with static/css/order_fit.css). Runs on load, after every edit or pick, and on resize.
(function () {
  'use strict';
  var cssGrows = !!(window.CSS && CSS.supports && CSS.supports('field-sizing', 'content'));
  function all(s) { return Array.prototype.slice.call(document.querySelectorAll(s)); }

  // Browsers without field-sizing: description height set here.
  function fitDesc(ta) {
    ta.style.height = 'auto';
    if (ta.scrollHeight) ta.style.height = (ta.scrollHeight + ta.offsetHeight - ta.clientHeight) + 'px';
  }
  // A one-line box whose value does not fit: the whole value under it.
  function showFull(inp) {
    var n = inp.nextElementSibling, has = n && n.classList.contains('vfull');
    if (inp.value && inp.scrollWidth > inp.clientWidth + 1) {
      if (!has) {
        n = document.createElement('div'); n.className = 'vfull'; n.setAttribute('aria-hidden', 'true');
        inp.insertAdjacentElement('afterend', n);
      }
      if (n.textContent !== inp.value) n.textContent = inp.value;
    } else if (has) n.remove();
  }
  function fit() {
    if (!cssGrows) all('#itemsBody .ac-desc-input').forEach(fitDesc);
    all('.hdr-strip input.inp[type=text], #itemsBody .ac-code').forEach(showFull);
  }
  var t;
  function soon() { clearTimeout(t); t = setTimeout(fit, 30); }
  ['input', 'change', 'focusout', 'click', 'mousedown'].forEach(function (e) { document.addEventListener(e, soon); });
  window.addEventListener('resize', soon);
  window.addEventListener('load', soon);
  var body = document.getElementById('itemsBody');
  if (body) new MutationObserver(soon).observe(body, { childList: true });   // rows added: loaded, imported, typed
  soon();
})();
