/* return_rates.js: what a return takes back of the figures its invoice carries on the whole document
   (one discount, one tax rate, one freight for all lines) rather than on each line.
   `doc` is the "document" part of the return lookup (Returns: ReturnRules.Document). */
(function () {
  'use strict';
  function n(v) { return parseFloat(v) || 0; }

  /** One line's share. afterLine: its value after its own discount; own: the taxes on the line itself, in percent. */
  window.returnShare = function (doc, afterLine, reverse, own) {
    doc = doc || {};
    var before = n(doc.goods) + n(doc.discount);
    var disc = before > 0 ? afterLine * n(doc.discount) / before : 0;
    var goods = Math.max(0, afterLine - disc);
    var share = n(doc.goods) > 0 ? goods / n(doc.goods) : 0;
    // With the charges reversed the tax on them goes back too: the same share of the whole tax.
    return {
      discount: disc, goods: goods,
      charges: reverse ? share * n(doc.charges) : 0,
      tax: doc.tax_general ? (reverse ? share * n(doc.tax) : goods * n(doc.tax_pct) / 100) : goods * n(own.tax) / 100,
      wht: n(doc.wht) > 0 ? (reverse ? share * n(doc.wht) : goods * n(doc.wht_pct) / 100) : goods * n(own.wht) / 100
    };
  };

  /** The rates a line's cells show: its own, else the document's. */
  window.returnRates = function (doc, item) {
    doc = doc || {};
    var before = n(doc.goods) + n(doc.discount), r = function (v) { return Math.round(v * 100) / 100; };
    return {
      discount: r(n(item.discount_pct) || (before > 0 ? n(doc.discount) / before * 100 : 0)),
      tax: r(doc.tax_general ? n(doc.tax_pct) : n(item.sales_tax_pct)),
      wht: r(n(doc.wht) > 0 ? n(doc.wht_pct) : n(item.withholding_tax_pct))
    };
  };

  /** Puts each saved line back on its own row: an invoice may carry one product on several lines. */
  window.restoreReturn = function (lines) {
    var rows = Array.prototype.slice.call(document.querySelectorAll('#itemsBody tr')), same = function (a, b) { return Math.abs(n(a) - n(b)) < 0.0001; };
    lines.forEach(function (l) {
      var mine = rows.filter(function (r, i) {
        var item = itemsData[i];
        return item && !r.savedLine && (l.product_id ? item.product_id === l.product_id : !item.product_id && (item.description || '') === l.description);
      });
      var row = mine.find(function (r) { var it = itemsData[rows.indexOf(r)]; return same(it.unit_price, l.price) && same(it.original_quantity, l.original) && (it.description || '') === l.description; }) || mine[0];
      if (!row) return;
      row.savedLine = l;
      row.querySelector('[data-col="return_qty"]').value = l.qty;
    });
    recalc();
  };

  /** An approved return shows what was posted, never a fresh calculation. */
  window.showSavedReturn = function (s) {
    var f = function (v) { return window.formatAmount(v, 2); }, shown = 0;
    document.querySelectorAll('#itemsBody tr').forEach(function (tr) {
      // Only what was returned, as the printed note lists it.
      if (!tr.savedLine) { tr.hidden = true; return; }
      tr.cells[0].textContent = ++shown;
      var l = tr.savedLine || { discount: 0, tax: 0, net: 0 };
      [['prop_discount', l.discount], ['prop_tax', l.tax], ['net_return', l.net]].forEach(function (c) {
        var el = tr.querySelector('[data-col="' + c[0] + '"]'); if (!el) return; el.value = c[1].toFixed(2);
        if (c[0] === 'net_return') el.nextElementSibling.textContent = f(c[1]);
      });
    });
    document.getElementById('itemsTitle').textContent = 'Items returned (' + shown + ' of the ' + itemsData.length + ' on the invoice)';
    [['summaryGrossReturn', f(s.gross)], ['summaryDiscount', (s.discount > 0 ? '-' : '') + f(s.discount)], ['summaryCharges', f(s.charges)], ['summaryExpenses', f(s.charges)],
     ['summarySalesTax', f(s.tax)], ['summaryWithholdingTax', (s.wht > 0 ? '-' : '') + f(s.wht)], ['summaryNetReturn', 'Rs. ' + f(s.net)]].forEach(function (c) {
      var el = document.getElementById(c[0]); if (el) el.textContent = c[1];
    });
  };

  /** Saved, approved or unapproved: the page opens again as the return now stands, with its number and the buttons it allows. */
  window.openReturn = function (base, id, message) {
    try { sessionStorage.setItem('returnMessage', message || ''); } catch (e) { /* private mode: no message */ }
    location.replace(base + '/' + id);
  };
  // Print shows the saved return, so changes on screen are saved first (the invoice form asks the same).
  var changed = false;
  document.addEventListener('input', function (e) { if (e.target.closest('.sheet')) changed = true; });
  document.addEventListener('change', function (e) { if (e.target.closest('.sheet')) changed = true; });
  document.addEventListener('click', function (e) {
    if (e.target.closest('[onclick="returnAll()"],[onclick="resetQuantities()"]')) changed = true;
    if (changed && e.target.closest('#printBtn')) { e.preventDefault(); toast('Save your changes before printing', 'error'); }
  }, true);

  window.addEventListener('DOMContentLoaded', function () {
    try { var m = sessionStorage.getItem('returnMessage'); sessionStorage.removeItem('returnMessage'); if (m) toast(m, 'success'); } catch (e) { /* nothing kept */ }
  });
})();
