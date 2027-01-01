/* project_costing.js: the choices of the project cost report. What is at its usual value is not sent, so a
   saved link keeps meaning "every project" when a new one is added. */
(function () {
  'use strict';
  var form = document.getElementById('pcForm'); if (!form) return;
  function $$(s, c) { return Array.prototype.slice.call((c || form).querySelectorAll(s)); }
  var from = form.querySelector('#pcFrom'), to = form.querySelector('#pcTo'), period = form.querySelector('#pcPeriod');
  var err = form.querySelector('#pcErr'), sum = form.querySelector('#pcLedSum');

  function boxes(list) { return $$('[data-list="' + list + '"] input[type=checkbox]:not([name])'); }
  function ids(list) { return boxes(list).filter(function (b) { return b.checked; }).map(function (b) { return b.value; }); }
  function usual(list) {
    var u = form.querySelector('[data-list="' + list + '"]').dataset.usual;
    return u === undefined ? boxes(list).map(function (b) { return b.value; }) : u ? u.split(',') : [];
  }
  function same(a, b) { return a.length === b.length && a.every(function (x) { return b.indexOf(x) >= 0; }); }

  function ledgerText() {
    var on = ids('ledgers'), u = usual('ledgers');
    sum.textContent = same(on, u) ? 'All cost ledgers (' + u.length + ')' : on.length === 1
      ? boxes('ledgers').filter(function (b) { return b.checked; })[0].parentNode.querySelector('b').textContent : on.length + ' of ' + boxes('ledgers').length + ' ledgers';
  }
  $$('[data-set]').forEach(function (b) {
    b.addEventListener('click', function () {
      var list = b.closest('[data-list]').dataset.list, how = b.dataset.set, u = usual(list);
      boxes(list).forEach(function (x) {
        // With a search on, All and None act on what it shows.
        if (how !== 'usual' && x.parentNode.hidden) return;
        x.checked = how === 'usual' ? u.indexOf(x.value) >= 0 : how === '1';
      });
      ledgerText(); err.hidden = true;
    });
  });
  form.addEventListener('change', function () { ledgerText(); err.hidden = true; });

  // Period: a tax year fills the dates; the dates decide what the box says.
  function showPeriod() {
    var v = from.value + '|' + to.value;
    period.value = Array.prototype.some.call(period.options, function (o) { return o.value === v; }) ? v : 'custom';
  }
  period.addEventListener('change', function () {
    if (period.value === 'custom') { from.focus(); return; }
    var p = period.value.split('|'); from.value = p[0]; to.value = p[1];
  });
  from.addEventListener('change', showPeriod); to.addEventListener('change', showPeriod);

  // Ledger search.
  var find = form.querySelector('#pcLedFind'), led = form.querySelector('#pcLed');
  find.addEventListener('input', function () {
    var q = find.value.trim().toLowerCase(), any = false;
    $$('.pc-ledi').forEach(function (l) { l.hidden = !!q && l.textContent.toLowerCase().indexOf(q) < 0; any = any || !l.hidden; });
    $$('.pc-ledh').forEach(function (h) {
      var e = h.nextElementSibling, shown = false;
      while (e && e.classList.contains('pc-ledi')) { shown = shown || !e.hidden; e = e.nextElementSibling; }
      h.hidden = !shown;
    });
    form.querySelector('#pcLedNo').hidden = any;
  });
  find.addEventListener('keydown', function (e) { if (e.key === 'Enter') e.preventDefault(); });
  document.addEventListener('click', function (e) { if (led.open && !led.contains(e.target)) led.open = false; });
  led.addEventListener('keydown', function (e) { if (e.key === 'Escape' && led.open) { led.open = false; led.querySelector('summary').focus(); } });

  form.addEventListener('submit', function (e) {
    e.preventDefault();
    var q = [], bad = null;
    function put(k, v) { q.push(k + '=' + encodeURIComponent(v).replace(/%2C/g, ',')); }
    if (from.value && to.value && from.value > to.value) bad = 'The From date is after the To date.';
    if (from.value) put('from', from.value);
    if (to.value) put('to', to.value);
    [['projects', 'project'], ['stages', 'stage'], ['ledgers', 'ledger']].forEach(function (l) {
      var on = ids(l[0]);
      if (!on.length && boxes(l[0]).length) bad = bad || 'Choose at least one ' + l[1] + '.';
      if (!same(on, usual(l[0]))) put(l[0], on.join(','));
    });
    if (form.elements.transfers.checked) put('transfers', '1');
    if (form.elements.show.value !== 'both') put('show', form.elements.show.value);
    if (bad) { err.textContent = bad; err.hidden = false; return; }
    location.href = form.getAttribute('action') + (q.length ? '?' + q.join('&') : '');
  });
  showPeriod(); ledgerText();
})();
