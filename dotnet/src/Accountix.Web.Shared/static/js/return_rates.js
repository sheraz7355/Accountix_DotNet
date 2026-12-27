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

  /** An approved return shows what was posted, never a fresh calculation. */
  window.showSavedReturn = function (s) {
    var f = function (v) { return window.formatAmount(v, 2); };
    document.querySelectorAll('#itemsBody tr').forEach(function (tr) {
      var l = s.lines[tr.dataset.productId] || { discount: 0, tax: 0, net: 0 };
      [['prop_discount', l.discount], ['prop_tax', l.tax], ['net_return', l.net]].forEach(function (c) {
        var el = tr.querySelector('[data-col="' + c[0] + '"]'); if (el) el.value = c[1].toFixed(2);
      });
    });
    [['summaryGrossReturn', f(s.gross)], ['summaryDiscount', '-' + f(s.discount)], ['summaryCharges', f(s.charges)], ['summaryExpenses', f(s.charges)],
     ['summarySalesTax', f(s.tax)], ['summaryWithholdingTax', '-' + f(s.wht)], ['summaryNetReturn', 'Rs. ' + f(s.net)]].forEach(function (c) {
      var el = document.getElementById(c[0]); if (el) el.textContent = c[1];
    });
  };
})();
