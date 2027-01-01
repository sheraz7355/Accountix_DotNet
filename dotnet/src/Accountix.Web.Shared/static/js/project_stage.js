/* project_stage.js: the stage of each project on a voucher or invoice: a small drop-down button beside the
   project label. A document has one stage per project it names, so there is one button per project. It is grey
   until a project is chosen; a name that is not in the company's list is added to it when the document is saved.
   projectStages({mount, list:[{id,name,off}], chosen:{label:stage}, projects:fn->[{id,name}], editable:fn, field, watch}) */
(function () {
  'use strict';
  function esc(s) { return String(s == null ? '' : s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;'); }
  function tidy(s) { return (s || '').replace(/\s+/g, ' ').trim().slice(0, 120); }
  var serial = 0;

  window.projectStages = function (o) {
    var chosen = o.chosen || {}, list = o.list || [], uid = 'ps' + (++serial), drawn = null, at = null, hl = 0;
    var pop = document.createElement('div');
    pop.className = 'ps-pop'; pop.hidden = true;
    pop.innerHTML = '<input type="text" class="ps-in" role="combobox" aria-expanded="true" aria-autocomplete="list" aria-controls="' + uid + 'list" aria-label="Find a stage or type a new one" placeholder="Find, or type a new stage" autocomplete="off" maxlength="120">'
      + '<div class="ps-list" id="' + uid + 'list" role="listbox" aria-label="Stages"></div>';
    document.body.appendChild(pop);
    var inp = pop.firstChild, box = pop.lastChild;

    function editable() { return !o.editable || o.editable(); }
    function byName(n) { n = tidy(n).toLowerCase(); return list.filter(function (s) { return s.name.toLowerCase() === n; })[0]; }
    function nameOf(v) {
      if (!v) return '';
      if (String(v).indexOf('n:') === 0) return String(v).slice(2);
      var s = list.filter(function (x) { return String(x.id) === String(v); })[0];
      return s ? s.name : '';
    }
    function isNew(v) { return !!v && String(v).indexOf('n:') === 0 && !byName(String(v).slice(2)); }
    /** Each project once, in the order the document names them. */
    function projects() {
      var seen = {}, out = [];
      o.projects().forEach(function (p) { if (p.id && !seen[p.id]) { seen[p.id] = 1; out.push(p); } });
      return out;
    }
    function value() {
      var v = {};
      projects().forEach(function (p) { if (chosen[p.id]) v[p.id] = String(chosen[p.id]); });
      return v;
    }

    // ── the buttons ──
    function button(p, many, on) {
      var v = p && chosen[p.id], name = nameOf(v), what = many ? p.name : 'Stage';
      if (!on) return name ? '<span class="ps-txt"><span>' + esc(what) + ':</span> ' + esc(name) + '</span>' : '';
      return '<button type="button" class="ps-btn' + (name ? ' set' : '') + '"' + (p ? ' data-project="' + esc(p.id) + '" aria-haspopup="listbox" aria-expanded="false"' : ' disabled title="Choose a project first"') + '>'
        + '<span class="ps-k">' + esc(what) + (name || many ? ':' : '') + '</span>'
        + (name ? '<b>' + esc(name) + '</b>' : many ? '<span class="ps-k">choose stage</span>' : '')
        + (isNew(v) ? '<i title="Added to the list when you save">new</i>' : '')
        + '<svg viewBox="0 0 12 12" width="10" height="10" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M2.5 4.5 6 8l3.5-3.5"/></svg></button>';
    }
    /** Draws the buttons again only when something they show has changed. */
    function refresh() {
      var ps = projects(), on = editable();
      var html = ps.length ? ps.map(function (p) { return button(p, ps.length > 1, on); }).join('') : button(null, false, on);
      if (html !== drawn) { close(); o.mount.innerHTML = drawn = html; }
      if (o.field) o.field.value = JSON.stringify(value());
    }
    function buttonOf(id) {
      return Array.prototype.filter.call(o.mount.querySelectorAll('.ps-btn'), function (b) { return b.dataset.project === id; })[0];
    }

    // ── the list ──
    function options() { return Array.prototype.slice.call(box.querySelectorAll('[role=option]')); }
    function paint() {
      inp.removeAttribute('aria-activedescendant');
      options().forEach(function (e, i) {
        e.classList.toggle('hl', i === hl); e.setAttribute('aria-selected', i === hl ? 'true' : 'false');
        if (i === hl) { inp.setAttribute('aria-activedescendant', e.id); e.scrollIntoView({ block: 'nearest' }); }
      });
    }
    function place() {
      var r = at.getBoundingClientRect(), w = Math.min(280, window.innerWidth - 16), below = window.innerHeight - r.bottom - 12, up = below < 240 && r.top > below;
      pop.style.width = w + 'px'; pop.style.left = Math.max(8, Math.min(r.left, window.innerWidth - w - 8)) + 'px';
      pop.style.maxHeight = Math.min(340, up ? r.top - 12 : below) + 'px';
      pop.style.top = up ? 'auto' : (r.bottom + 4) + 'px'; pop.style.bottom = up ? (window.innerHeight - r.top + 4) + 'px' : 'auto';
    }
    function fill() {
      var typed = tidy(inp.value), q = typed.toLowerCase(), now = chosen[at.dataset.project], html = '', n = 0;
      function opt(v, text, cls) { html += '<div role="option" id="' + uid + 'o' + (n++) + '" class="ps-opt' + cls + '" data-v="' + esc(v) + '">' + text + '</div>'; }
      list.forEach(function (s) {
        var on = String(s.id) === String(now);
        if ((s.off && !on) || (q && s.name.toLowerCase().indexOf(q) < 0)) return;
        opt(s.id, esc(s.name), on ? ' on' : '');
      });
      if (q && !byName(q)) opt('n:' + typed, '+ Add “' + esc(typed) + '”', ' add');
      if (!q && now) opt('', 'No stage', ' none');
      box.innerHTML = html || '<div class="ps-empty">No stages yet. Type a name to add the first one.</div>';
      hl = 0;
      if (!q) options().forEach(function (e, i) { if (e.classList.contains('on')) hl = i; });
      paint();
    }
    function open(b) {
      close(); at = b; b.setAttribute('aria-expanded', 'true');
      pop.hidden = false; inp.value = ''; place(); fill(); inp.focus({ preventScroll: true });
    }
    function close(back) {
      if (pop.hidden) return;
      pop.hidden = true; at.setAttribute('aria-expanded', 'false');
      if (back === true) at.focus();
    }
    function pick(v) {
      var id = at.dataset.project, known = String(v).indexOf('n:') === 0 ? byName(String(v).slice(2)) : null;
      if (known) v = known.id;
      var changed = String(chosen[id] || '') !== String(v || '');
      if (v) chosen[id] = String(v); else delete chosen[id];
      close(); refresh();
      var b = buttonOf(id);
      if (b) { b.focus(); if (changed) b.dispatchEvent(new Event('change', { bubbles: true })); }
    }

    o.mount.classList.add('ps-mount');
    o.mount.addEventListener('click', function (e) {
      var b = e.target.closest('.ps-btn[data-project]'); if (!b) return;
      if (!pop.hidden && at === b) close(true); else open(b);
    });
    o.mount.addEventListener('keydown', function (e) {
      var b = e.target.closest('.ps-btn[data-project]');
      if (b && e.key === 'ArrowDown') { e.preventDefault(); e.stopPropagation(); open(b); }
    });
    inp.addEventListener('input', fill);
    pop.addEventListener('keydown', function (e) {
      var c = options().length;
      e.stopPropagation();   // the form's own keys (Enter moves on, Ctrl+S…) stay out of the list
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); if (c) { hl = (hl + (e.key === 'ArrowDown' ? 1 : c - 1)) % c; paint(); } }
      else if (e.key === 'Enter') { e.preventDefault(); var p = options()[hl]; if (p) pick(p.dataset.v); }
      else if (e.key === 'Escape') { e.preventDefault(); close(true); }
      else if (e.key === 'Tab') { e.preventDefault(); close(true); }
    });
    box.addEventListener('mousedown', function (e) { e.preventDefault(); });
    box.addEventListener('click', function (e) { var t = e.target.closest('[role=option]'); if (t) pick(t.dataset.v); });
    document.addEventListener('mousedown', function (e) { if (!pop.hidden && !pop.contains(e.target) && !o.mount.contains(e.target)) close(); }, true);
    window.addEventListener('resize', function () { if (!pop.hidden) place(); });
    window.addEventListener('scroll', function (e) { if (!pop.hidden && !pop.contains(e.target)) place(); }, true);
    // The document's lines may name other projects: added, removed or labelled again.
    if (o.watch) {
      new MutationObserver(refresh).observe(o.watch, { childList: true });
      o.watch.addEventListener('change', refresh);
    }
    refresh();
    return { refresh: refresh, value: value };
  };
})();
