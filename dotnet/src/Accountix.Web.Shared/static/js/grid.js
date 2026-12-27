// The line grids of invoices, orders and vouchers, made to work like the ruled page they look like.
// The page's own script owns the lines (addRow, recalc); this adds what every grid shares:
//  - blank ruled rows under the last line: press one and it becomes a line, with the cursor in it;
//  - rows copied from Excel or Sheets paste in, one line each (code, description, quantity, rate; or account, description, amount);
//  - the document's name and total head the paper, its state is a line of steps, its buttons one bar at the foot;
//  - an invoice's delivery particulars are a tab beside its lines.
(function () {
  "use strict";
  var body = document.getElementById("itemsBody") || document.getElementById("entriesBody") || document.getElementById("items-body");
  var phone = matchMedia("(max-width:768px)");
  function clean(t) { return t.replace(/[^\d.\-]/g, ""); }

  // On a phone a line is a small form, each box under its own name (the invoices' markup has the names already).
  var table = body && body.closest("table#itemsTable");
  if (table && !table.querySelector("td[data-label]") && table.tHead) {
    table.classList.add("ax-stack");
    var label = function () {
      var heads = [].map.call(table.tHead.rows[0].cells, function (h) { return h.textContent.replace(/[*\s]+$/, "").trim(); });
      [].forEach.call(body.rows, function (r) { if (r.cells.length === heads.length) [].forEach.call(r.cells, function (c, i) { if (heads[i] !== "#") c.dataset.label = heads[i]; }); });
    };
    new MutationObserver(label).observe(body, { childList: true }); label();
  }

  var press = document.getElementById("addLineBtn") || document.getElementById("addRowBtn") || document.getElementById("addItemBtn");
  if (body && press && !press.matches(":disabled")) {
    var items = body.id === "itemsBody", stock = body.id === "items-body";
    var LEAST = 4, blank = document.createElement("tbody");
    blank.className = "grid-blank"; blank.setAttribute("aria-hidden", "true");
    body.after(blank);
    var fill = function () {
      var first = body.rows[0], want = phone.matches || !first ? 0 : Math.max(1, LEAST - body.rows.length);
      var shape = first ? [].map.call(first.cells, function (c) { return c.className + "|" + (c.style.display || ""); }).join() : "";
      if (blank.dataset.shape === shape && blank.rows.length === want) return;
      blank.dataset.shape = shape; blank.replaceChildren();
      for (var i = 0; i < want; i++) {
        var tr = document.createElement("tr");
        [].forEach.call(first.cells, function (c, k) {
          var td = tr.insertCell(); td.className = k || stock ? "" : "rn"; td.style.display = c.style.display;
          if (!k && !stock) td.textContent = body.rows.length + i + 1;
        });
        blank.append(tr);
      }
    };
    new MutationObserver(fill).observe(body, { childList: true, subtree: true, attributes: true, attributeFilter: ["style"] });
    phone.addEventListener("change", fill); fill();
    blank.addEventListener("click", function (e) {
      var tr = e.target.closest("tr"); if (!tr) return;
      press.click();
      if (stock) body.lastElementChild.querySelector(".product-auto").focus();
    });
    // A stock voucher's grid has no script of its own for these: Enter goes to the next box, and from
    // the last one to a new line (it used to send the form); a line's total follows its quantity.
    if (stock) {
      var names = [].map.call(body.parentElement.tHead.rows[0].cells, function (h) { return h.textContent.trim(); });
      var name = function () { [].forEach.call(body.rows, function (r) { [].forEach.call(r.cells, function (c, i) { c.dataset.l = names[i]; }); }); };
      body.parentElement.dataset.noList = ""; new MutationObserver(name).observe(body, { childList: true }); name();
      window.axStockTotals = function (tr) {
        var total = tr.querySelector(".total-display"), q = tr.querySelector("[name='qty[]']"), cost = tr.querySelector(".cost-display");
        if (total && q && cost) total.value = ((parseFloat(q.value) || 0) * (parseFloat(cost.value) || 0)).toFixed(2);
      };
      body.addEventListener("input", function (e) { if (e.target.name === "qty[]") window.axStockTotals(e.target.closest("tr")); });
      body.addEventListener("keydown", function (e) {
        if (e.key !== "Enter" || !e.target.matches("input")) return;
        e.preventDefault();
        var boxes = [].slice.call(body.querySelectorAll("input:not([type=hidden]):not([readonly])")), next = boxes[boxes.indexOf(e.target) + 1];
        if (!next) { press.click(); next = body.lastElementChild.querySelector(".product-auto"); }
        next.focus(); if (next.select) next.select();
      });
    }

    // A pasted description is text already chosen: it must not open the product search under every line.
    var put = function (box, v) { if (!box || v === undefined || v === "") return; box.value = v; if (!box.matches("[data-col=description]")) box.dispatchEvent(new Event("input", { bubbles: true })); box.dispatchEvent(new Event("change", { bubbles: true })); };
    if (items && typeof window.addRow === "function") body.addEventListener("paste", function (e) {
      var text = e.clipboardData.getData("text/plain").replace(/\r/g, "").replace(/\n+$/, "");
      if (!/[\t\n]/.test(text) || (!/\t/.test(text) && e.target.matches("textarea"))) return;
      e.preventDefault();
      var tr = e.target.closest("tr"), cols = ["code", "description", "quantity", "unit_price"], from = Math.max(0, cols.indexOf(e.target.dataset.col));
      text.split("\n").slice(0, 200).forEach(function (l) {
        if (!l.trim()) return;
        while (tr && (tr.querySelector("[data-col=code]").value || tr.querySelector("[data-col=description]").value) && tr !== e.target.closest("tr")) tr = tr.nextElementSibling;
        if (!tr) tr = window.addRow({}, true) || body.lastElementChild;
        var row = tr;
        l.split("\t").forEach(function (v, i) {
          var c = cols[from + i]; if (!c) return;
          put(row.querySelector("[data-col=" + c + "]"), c === "quantity" || c === "unit_price" ? clean(v) : v.trim());
        });
        tr = tr.nextElementSibling;
      });
      if (typeof window.recalc === "function") window.recalc();
    });
  }

  // The head of the paper: what it is and what it comes to. The buttons go to one bar under it.
  var sum = ["summaryNetTotal", "summaryNetPayable", "summaryNetReturn", "sumTotal", "sumDr"].map(function (i) { return document.getElementById(i); }).find(Boolean);
  var top = document.querySelector(".pg-h, .vhead"), bar = top && top.querySelector(".pg-a, .vactions"), paper = document.querySelector(".sheet, .vbody"), entry = document.getElementById("gleFab");
  if (bar && paper) {
    var foot = document.createElement("div"); foot.className = "doc-bar"; paper.after(foot); foot.append(bar);
    var head = document.createElement("div"); head.className = "doc-head"; paper.prepend(head);
    head.append(top.querySelector(".pg-t, .vtitle"));
    if (sum) {
      var box = document.createElement("div"), name = document.createElement("small"), fig = document.createElement("span");
      box.className = "doc-total"; box.setAttribute("aria-hidden", "true");
      name.textContent = { summaryNetReturn: "Return value", sumTotal: "Total", sumDr: "Total debit", summaryNetPayable: "Invoice total" }[sum.id] || (/^\/inventory\/(sales|purchases)\//.test(location.pathname) ? "Order total" : "Invoice total");
      box.append(name, fig); head.append(box);
      var copy = function () { fig.textContent = sum.textContent; };
      new MutationObserver(copy).observe(sum, { childList: true, characterData: true, subtree: true }); copy();
    }
    // Draft, approved, paid: where the document stands. A state outside those keeps its own badge.
    var badge = document.getElementById("statusBadge"), paid = document.getElementById("paymentBadge");
    if (badge) {
      var steps = document.createElement("ol"); steps.className = "doc-steps"; steps.setAttribute("aria-label", "Where this document stands"); top.append(steps);
      var show = function () {
        var word = badge.textContent.trim().toLowerCase(), done = word === "approved", known = done || word === "draft" || word === "unapproved" || word === "new";
        var due = paid && done ? paid.textContent.trim().toLowerCase() : "", list = ["Draft", "Approved"];
        if (paid) list.push(due === "partial" ? "Partly paid" : due === "overdue" ? "Overdue" : "Paid");
        var at = !done ? 0 : due === "paid" || due === "partial" || due === "overdue" ? 2 : 1;
        steps.hidden = !known; document.body.classList.toggle("has-steps", known);
        steps.replaceChildren.apply(steps, list.map(function (t, i) {
          var li = document.createElement("li"); li.textContent = t; if (i < at) li.className = "past"; if (i === at) li.setAttribute("aria-current", "step"); return li;
        }));
      };
      [badge, paid].forEach(function (b) { if (b) new MutationObserver(show).observe(b, { childList: true, characterData: true, subtree: true, attributes: true }); });
      show();
    }
  }

  // Items | Delivery
  var lines = document.getElementById("linesTab"), ship = document.getElementById("logisticsToggle"), card = document.getElementById("logisticsCard");
  if (lines && ship && card) {
    var mark = function () { var has = [].some.call(card.querySelectorAll("input"), function (i) { return i.value.trim(); }); ship.classList.toggle("has", has); card.classList.toggle("has", has); };
    var open = function (delivery) {
      card.classList.toggle("collapsed", !delivery); document.getElementById("linesPart").classList.toggle("off", delivery);
      lines.setAttribute("aria-selected", !delivery); ship.setAttribute("aria-selected", delivery); mark();
    };
    lines.addEventListener("click", function () { open(false); }); ship.addEventListener("click", function () { open(true); });
    [lines, ship].forEach(function (t) { t.addEventListener("keydown", function (e) { if (e.key === "ArrowLeft" || e.key === "ArrowRight") { var o = t === lines ? ship : lines; if (!o.hidden) { o.focus(); o.click(); } } }); });
    card.addEventListener("input", mark); mark();
  }
  // the ledger entry behind the document belongs with its other buttons, where there is room for it
  var under = document.querySelector(".voucher-form .form-actions");
  if (entry && !bar && under) under.append(entry);
  if (entry && bar) {
    var seat = function () { if (phone.matches) { (document.querySelector(".sheet,.vbody") || document.body.lastElementChild).after(entry); } else bar.before(entry); };
    seat(); phone.addEventListener("change", seat);
  }
})();
