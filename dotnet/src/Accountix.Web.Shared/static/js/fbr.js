/* FBR Digital Invoicing: ticking rows, sending ticked invoices one after the other, small dialogs. */
(function () {
  'use strict';
  function $(s, r) { return (r || document).querySelector(s); }
  function $$(s, r) { return Array.prototype.slice.call((r || document).querySelectorAll(s)); }
  function ticked() { return $$('.fbr-row:checked'); }

  function counts() {
    var n = ticked().length;
    $$('[data-ticked]').forEach(function (b) { b.disabled = !n; });
    $$('[data-ticked-count]').forEach(function (s) { s.textContent = n ? n + ' ticked' : ''; });
  }
  document.addEventListener('change', function (e) {
    if (e.target.matches('.fbr-all')) { $$('.fbr-row').forEach(function (c) { if (!c.disabled) c.checked = e.target.checked; }); counts(); }
    else if (e.target.matches('.fbr-row')) counts();
  });

  // ── Dialogs ──
  window.fbrOpen = function (id) { var m = document.getElementById(id); m.hidden = false; var f = $('input:not([type=hidden]),select,textarea', m); if (f) f.focus(); };
  window.fbrClose = function (el) { el.closest('.modal-overlay').hidden = true; };
  document.addEventListener('keydown', function (e) { if (e.key === 'Escape') $$('.modal-overlay:not([hidden])').forEach(function (m) { if (!m.dataset.busy) m.hidden = true; }); });
  document.addEventListener('click', function (e) {
    var o = e.target.closest('[data-open]');
    if (o) {
      var m = document.getElementById(o.dataset.open), form = $('form', m);
      if (form && o.dataset.action) form.action = o.dataset.action;
      var values = o.dataset.values ? JSON.parse(o.dataset.values) : {};
      Object.keys(values).forEach(function (k) {
        if (k === 'title') { var t = $('[data-title]', m); if (t) t.textContent = values[k]; return; }
        var f = form && form.elements[k];
        if (!f) return;
        // A value kept earlier that is no longer in the list stays choosable.
        if (f.tagName === 'SELECT' && values[k] && !$$('option', f).some(function (x) { return x.value === values[k]; })) f.add(new Option(values[k], values[k]));
        f.value = values[k] == null ? '' : values[k];
      });
      if (o.dataset.ids !== undefined) setIds(form, o.dataset.ids ? [o.dataset.ids] : ticked().map(function (c) { return c.value; }));
      fbrOpen(o.dataset.open);
    }
    if (e.target.matches('.modal-overlay') && !e.target.dataset.busy) e.target.hidden = true;
    var x = e.target.closest('.modal-close,[data-close]');
    if (x && !x.disabled) fbrClose(x);
  });
  function setIds(form, ids) {
    $$('input[name=ids]', form).forEach(function (i) { i.remove(); });
    ids.forEach(function (v) { var i = document.createElement('input'); i.type = 'hidden'; i.name = 'ids'; i.value = v; form.appendChild(i); });
  }

  // ── Calls ──
  function call(url) {
    return fetch(url, { method: 'POST', headers: { 'Accept': 'application/json' } }).then(function (r) {
      return r.json().then(function (d) { return { ok: !!d.ok, down: !d.ok && d.state === 'ready', text: d.ok ? d.message : d.error || 'Refused (' + r.status + ')' }; },
        function () { return { ok: false, text: 'The server answered ' + r.status + '.' }; });
    }, function () { return { ok: false, text: 'No connection to the server. Reload the page to see what happened.' }; });
  }

  /* One at a time: FBR answers each invoice on its own, and a stop in the middle leaves the rest untouched. */
  var stop = false;
  window.fbrRun = function (verb, label, list) {
    list = list || ticked().map(function (c) { return { id: c.value, name: c.dataset.name }; });
    if (!list.length) return;
    var m = document.getElementById('fbrRun'), bar = $('i', m), log = $('[data-log]', m), done = $('[data-done]', m), halt = $('[data-stop]', m), close = $('[data-finish]', m);
    $('[data-title]', m).textContent = label;
    log.textContent = ''; bar.style.width = '0'; stop = false; halt.hidden = false; halt.disabled = false; close.hidden = true; m.dataset.busy = '1'; m.hidden = false;
    var i = 0, good = 0, tried = false;
    function next() {
      done.textContent = i + ' of ' + list.length + (good ? ', ' + good + ' accepted' : '');
      bar.style.width = (100 * i / list.length) + '%';
      if (i >= list.length || stop) { halt.hidden = true; close.hidden = false; close.focus(); return; }
      var d = list[i];
      call('/fbr/invoices/' + d.id + '/' + verb).then(function (r) {
        // Never sent: once more, then the rest is left for later instead of waiting on each.
        if (r.down && verb === 'upload') {
          if (!tried && !stop) { tried = true; done.textContent = 'No connection to FBR, trying again…'; setTimeout(next, 3000); return; }
          stop = true;
          r.text += ' ' + (list.length - i === 1 ? 'This invoice was' : 'These ' + (list.length - i) + ' invoices were') + ' not sent. Upload again when the connection is back.';
        } else tried = false;
        var row = document.createElement('div');
        row.className = 'fbr-issue ' + (r.ok ? 'ok' : 'error');
        row.textContent = d.name + ': ' + r.text;
        log.appendChild(row); row.scrollIntoView({ block: 'nearest' });
        if (r.ok) good++;
        i++; next();
      });
    }
    next();
  };
  window.fbrStop = function (b) { stop = true; b.disabled = true; };
  window.fbrAskUpload = function () {
    var n = ticked().length;
    $('#fbrAsk [data-n]').textContent = n === 1 ? '1 invoice' : n + ' invoices';
    fbrOpen('fbrAsk');
  };
  window.fbrCall = function (btn, url, box) {
    var out = document.getElementById(box), was = btn.textContent;
    btn.disabled = true; btn.textContent = 'Please wait…';
    call(url).then(function (r) {
      btn.disabled = false; btn.textContent = was;
      out.className = 'fbr-issue ' + (r.ok ? 'ok' : 'error'); out.textContent = r.text; out.hidden = false;
    });
  };
  window.fbrFetchAll = function (btn) {
    var rows = $$('[data-kind]'); btn.disabled = true;
    (function go(i) {
      if (i >= rows.length) { btn.disabled = false; return; }
      var cell = $('[data-state]', rows[i]); cell.textContent = 'Fetching…';
      call('/fbr/settings/fetch/' + rows[i].dataset.kind).then(function (r) { cell.textContent = r.text; go(i + 1); });
    })(0);
  };
  window.fbrRecord = function (id) {
    fetch('/fbr/record/' + id, { headers: { 'Accept': 'application/json' } }).then(function (r) { return r.json(); }).then(function (d) {
      function pretty(s) { try { return JSON.stringify(JSON.parse(s), null, 2); } catch (e) { return s || ''; } }
      $('#recSent').textContent = pretty(d.request_json); $('#recAnswer').textContent = pretty(d.response_json) || d.error_message || 'No answer';
      $('#recMeta').textContent = [d.kind, d.environment, d.http_status ? 'HTTP ' + d.http_status : '', d.status, d.request_sha256 ? 'SHA-256 ' + d.request_sha256 : ''].filter(Boolean).join(' · ');
      fbrOpen('recModal');
    });
  };

  // ── Lookups on an item or a line: options in the field's own datalist ──
  var timer;
  function fill(input, items, value) {
    var dl = document.getElementById(input.getAttribute('list')); if (!dl) return;
    dl.textContent = '';
    items.forEach(function (x) { var o = document.createElement('option'); o.value = value(x); o.label = x.text; o.dataset.id = x.id; dl.appendChild(o); });
  }
  function get(url) { return fetch(url, { headers: { 'Accept': 'application/json' } }).then(function (r) { return r.json(); }).catch(function () { return { items: [] }; }); }
  function near(el, sel) { var b = el.closest('.fbr-scope'); return b && $(sel, b); }
  function chosen(input) { var dl = document.getElementById(input.getAttribute('list')); var o = dl && $$('option', dl).filter(function (x) { return x.value === input.value; })[0]; return o && o.dataset.id; }
  document.addEventListener('input', function (e) {
    if (!e.target.matches('.fbr-hs')) return;
    clearTimeout(timer);
    var el = e.target;
    timer = setTimeout(function () {
      if (el.value.trim().length < 2) return;
      fetch('/fbr/lookup/hs?q=' + encodeURIComponent(el.value.trim())).then(function (r) { return r.json(); }).then(function (l) { fill(el, l, function (x) { return x.id; }); }).catch(function () { });
    }, 400);
  });
  document.addEventListener('focusin', function (e) {
    var el = e.target;
    if (el.matches('.fbr-rate')) {
      var t = near(el, '.fbr-type');
      if (t && t.value && el.dataset.asked !== t.value) { el.dataset.asked = t.value; get('/fbr/lookup/rates?sale_type=' + encodeURIComponent(t.value)).then(function (d) { fill(el, d.items || [], function (x) { return x.text; }); }); }
    } else if (el.matches('.fbr-uom')) {
      var h = near(el, '.fbr-hs');
      if (h && h.value && el.dataset.asked !== h.value) { el.dataset.asked = h.value; get('/fbr/lookup/uoms?hs=' + encodeURIComponent(h.value)).then(function (d) { if (d.items && d.items.length) fill(el, d.items, function (x) { return x.text; }); }); }
    } else if (el.matches('.fbr-sro')) {
      var r = near(el, '.fbr-rate'), id = r && chosen(r);
      if (id && el.dataset.asked !== id) { el.dataset.asked = id; get('/fbr/lookup/schedules?rate_id=' + encodeURIComponent(id)).then(function (d) { fill(el, d.items || [], function (x) { return x.text; }); }); }
    } else if (el.matches('.fbr-sroitem')) {
      var s = near(el, '.fbr-sro'), sid = s && chosen(s);
      if (sid && el.dataset.asked !== sid) { el.dataset.asked = sid; get('/fbr/lookup/sro-items?sro_id=' + encodeURIComponent(sid)).then(function (d) { fill(el, d.items || [], function (x) { return x.text; }); }); }
    }
  });
  counts();
})();
