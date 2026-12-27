/* How Accountix behaves, on every page (looks: css/ux.css). No page needs to know about it:
 * it works from the markup they already have.
 *
 *  1. phone chrome      bottom bar, section tabs, plus button (from <template id="ux-phone">)
 *  2. finder            Ctrl/Cmd+K: every page and job this person may open
 *  3. confirmations     confirm() in a click or submit handler becomes a window in the page
 *  4. waiting           a line across the top, and a turning mark on the button that was pressed
 *  5. lists on a phone  tables get data-as, so ux.css can lay them out as lists
 *  6. long forms        their Save stays in reach
 */
(function () {
  'use strict';
  var root = document.documentElement;
  var $ = function (s, c) { return (c || document).querySelector(s); };
  var $$ = function (s, c) { return Array.prototype.slice.call((c || document).querySelectorAll(s)); };
  function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }
  function openDialog(d) {
    d.addEventListener('click', function (e) { if (e.target === d) d.close(); });   // a press on the dimmed page
    d.showModal();
  }

  // ── 1. phone chrome ───────────────────────────────────────────────────
  var phone = window.matchMedia('(max-width: 768px)');
  function chrome() {
    var t = $('#ux-phone');
    if (!t || !phone.matches || root.classList.contains('ux-phone')) return;
    var part = t.content.cloneNode(true), tabs = $('.ux-tabs', part), top = $('.topbar');
    root.classList.add('ux-phone');
    if (tabs && top) {
      top.after(tabs);
      var on = $('.on', tabs);
      if (on) tabs.scrollLeft = on.offsetLeft - (tabs.clientWidth - on.offsetWidth) / 2;
    }
    document.body.appendChild(part);
    var menu = $('.ux-bar [data-menu]');
    if (menu) menu.addEventListener('click', function () { var b = $('#sidebar-toggle'); if (b) b.click(); });
    var plus = $('[data-jobs]');
    if (plus) plus.addEventListener('click', function () { openDialog($('#ux-jobs')); });
  }
  // A page that is a form keeps its corner for the form's own buttons.
  function filling() {
    return $$('.content-area :is(input:not([type=hidden],[type=file],[type=checkbox],[type=radio]),select,textarea)').filter(function (i) {
      return i.offsetParent && !(i.form && i.form.getAttribute('method') !== null && i.form.method === 'get');
    }).length > 3;
  }
  if (filling()) root.classList.add('ux-form');
  chrome();
  if (phone.addEventListener) phone.addEventListener('change', chrome);
  // Reading down puts the tabs and the plus away; a little way up brings them back.
  var last = 0;
  window.addEventListener('scroll', function () {
    var y = window.scrollY;
    if (Math.abs(y - last) < 8) return;
    root.classList.toggle('ux-down', y > last && y > 90);
    last = y;
  }, { passive: true });
  // The keyboard needs the room the bar takes. Only after a touch: a page that focuses a field by itself keeps its bar.
  var types = /^(?:text|search|number|email|tel|password|url|date|time|month|datetime-local)$/;
  document.addEventListener('focusin', function (e) {
    var t = e.target, typing = t.matches && !t.closest('dialog') && (t.matches('textarea') || (t.matches('input') && types.test(t.type)));
    clearTimeout(calm);
    if (!typing && root.classList.contains('ux-typing')) { settle(); return; }
    root.classList.toggle('ux-typing', !!typing && phone.matches && !!(navigator.userActivation && navigator.userActivation.hasBeenActive));
  });
  // The bar comes back only after the press that left the field is over: it moves a form's Save, and a button
  // that moves between press and release is not pressed.
  var calm, held = false;
  function settle() { clearTimeout(calm); calm = setTimeout(function () { if (held) settle(); else root.classList.remove('ux-typing'); }, 350); }
  ['pointerdown', 'pointerup', 'pointercancel'].forEach(function (n) { window.addEventListener(n, function () { held = n === 'pointerdown'; }, true); });
  document.addEventListener('focusout', settle);

  // The heading in the page repeats the one in the topbar: keep it for screen readers only.
  var name = $('.page-title'), h1 = $('.content-area .page-header h1');
  if (name && h1 && h1.textContent.trim().toLowerCase() === name.textContent.trim().toLowerCase()) h1.classList.add('ux-same');

  // ── 2. finder ─────────────────────────────────────────────────────────
  var finder, input, found, all, icons, picked = 0;
  var mac = /Mac|iPhone|iPad/.test(navigator.platform || '');
  $$('[data-finder-key]').forEach(function (k) { k.textContent = mac ? '\u2318K' : 'Ctrl K'; });
  function build() {
    finder = el('dialog', 'ux-finder'); finder.setAttribute('aria-label', 'Find a page or job');
    finder.innerHTML = '<form role="search"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" aria-hidden="true"><circle cx="11" cy="11" r="6.5"/><path d="M16 16l4.5 4.5"/></svg>' +
      '<input type="text" role="combobox" aria-expanded="true" aria-controls="ux-found" aria-label="Find a page or job" placeholder="Where to?" autocomplete="off" autocapitalize="off" spellcheck="false" enterkeyhint="go">' +
      '<button type="button">Close</button></form><ul class="ux-found" id="ux-found" role="listbox" aria-label="Pages and jobs"></ul>';
    document.body.appendChild(finder);
    input = $('input', finder); found = $('ul', finder);
    $('button', finder).addEventListener('click', function () { finder.close(); });
    input.addEventListener('input', function () { picked = 0; draw(); });
    $('form', finder).addEventListener('submit', function (e) {
      e.preventDefault(); e.stopPropagation();
      var a = $('[aria-selected=true] a', found); if (a) a.click();
    });
    input.addEventListener('keydown', function (e) {
      if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
      e.preventDefault();
      var rows = $$('[role=option]', found); if (!rows.length) return;
      picked = (picked + (e.key === 'ArrowDown' ? 1 : rows.length - 1)) % rows.length;
      select(rows);
    });
  }
  function select(rows) {
    rows.forEach(function (r, i) { r.setAttribute('aria-selected', i === picked ? 'true' : 'false'); });
    if (rows[picked]) { rows[picked].scrollIntoView({ block: 'nearest' }); input.setAttribute('aria-activedescendant', rows[picked].id); }
  }
  // Every typed word must start a word of the name or its module: "sal inv" finds Sales Invoice.
  function score(x, words) {
    var hay = (' ' + x.l + ' ' + x.m).toLowerCase(), n = 0;
    for (var i = 0; i < words.length; i++) {
      var at = hay.indexOf(' ' + words[i]);
      if (at < 0) return -1;
      n += at === 0 ? 3 : at <= x.l.length ? 2 : 1;
    }
    return n + (x.k === root.dataset.mod ? .5 : 0);
  }
  function note(text) { found.textContent = ''; var li = el('li', 'ux-none', text); li.setAttribute('role', 'presentation'); found.appendChild(li); }
  function draw() {
    if (!all) return;
    var words = input.value.toLowerCase().split(/\s+/).filter(Boolean), here = root.dataset.mod;
    var list = words.length
      ? all.map(function (x) { return { x: x, s: score(x, words) }; }).filter(function (r) { return r.s >= 0; })
          .sort(function (a, b) { return b.s - a.s; }).slice(0, 30).map(function (r) { return r.x; })
      : all.filter(function (x) { return x.k === here; }).concat(all.filter(function (x) { return x.k !== here; }));
    if (!list.length) { note('Nothing called \u201c' + input.value.trim() + '\u201d. Try the name of a page, such as Trial Balance.'); return; }
    found.textContent = '';
    list.forEach(function (x, i) {
      var li = el('li'), a = el('a'), chip = el('span', 'ux-chip');
      li.id = 'ux-f' + i; li.setAttribute('role', 'option'); a.href = x.u; a.tabIndex = -1;
      chip.dataset.mod = x.k; chip.innerHTML = icons[x.i] || '';
      a.append(chip, el('span', '', x.l), el('small', '', x.m));
      li.appendChild(a); found.appendChild(li);
    });
    select($$('[role=option]', found));
  }
  function find() {
    if (!finder) build();
    if (finder.open) { finder.close(); return; }
    var other = $('dialog[open]'); if (other) return;
    input.value = ''; picked = 0; openDialog(finder); input.focus();
    if (all) { draw(); return; }
    note('Loading your pages');
    fetch('/ui/finder', { headers: { Accept: 'application/json' }, credentials: 'same-origin' })
      .then(function (r) { if (!r.ok) throw 0; return r.json(); })
      .then(function (d) {
        icons = d.icons; all = [];
        d.groups.forEach(function (g) {
          g.jobs.concat(g.pages).forEach(function (p) { all.push({ l: p.l, u: p.u, i: p.i, m: g.label, k: g.key }); });
        });
        draw();
      })
      .catch(function () { note('The list of pages did not load. Close this and open it again.'); });
  }
  document.addEventListener('click', function (e) { if (e.target.closest && e.target.closest('[data-finder]')) find(); });
  document.addEventListener('keydown', function (e) {
    if ((e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey && (e.key || '').toLowerCase() === 'k' && $('[data-finder]')) { e.preventDefault(); find(); }
  });

  // ── 3. confirmations ──────────────────────────────────────────────────
  // Pages ask with "return confirm(...)". While a click or submit is being handled, confirm() notes the
  // question and answers no, so the page stops; the person is asked in the page; on yes the same click or
  // submit is made again, and that one question is answered yes. Another question is asked again in turn.
  var plain = window.confirm, agreed = null, now = null, depth = 0;
  function listen(e) {
    // Each event keeps its own question: the yes of one window may already have started the next press.
    var mine = now = { question: null };
    depth++;
    window.confirm = function (text) {
      text = String(text);
      if (agreed && agreed.indexOf(text) >= 0) return true;
      if (now && now.question === null) now.question = text;
      return false;
    };
    var target = e.target, by = e.submitter, type = e.type, said = agreed || [];
    // After every handler of this event (a microtask would run between them).
    setTimeout(function () {
      if (--depth === 0) window.confirm = plain;
      if (mine.question === null) return;
      var q = mine.question, shown;
      // "Delete?" beside one of forty rows does not say which: name the row.
      if (/^\w+\?$/.test(q)) {
        var row = target.closest && target.closest('tr'), named = row && ($('td[data-as=title]', row) || $('td strong', row) || row.cells[0]);
        var called = named && named.textContent.replace(/\s+/g, ' ').trim();
        if (called && called.length < 60) shown = q.slice(0, -1) + ' ' + called + '?';
      }
      ask(shown || q, by || (target.closest && target.closest('button,a')) || target).then(function (yes) {
        if (!yes) return;
        agreed = said.concat(q);
        try { if (type === 'submit') target.requestSubmit(by && by.form === target ? by : undefined); else target.click(); }
        finally { agreed = null; }
      });
    }, 0);
  }
  window.addEventListener('click', listen, true);
  window.addEventListener('submit', listen, true);
  /** Asks in the page. The first sentence is the title, the button says what it does. Resolves true or false. */
  function ask(text, from) {
    return new Promise(function (done) {
      var d = el('dialog', 'ux-ask'), cut = text.search(/[?.!](\s|$)/), verb = (from && from.textContent || '').replace(/\s+/g, ' ').trim();
      if (!verb || verb.length > 28) verb = (text.match(/^\w+/) || ['Continue'])[0];
      var bad = /delete|remove|discard|dispose|revoke|cancel|reset|deactivate|reverse/i.test(verb + ' ' + text);
      var title = el('h2', '', cut > 0 ? text.slice(0, cut + 1) : text), rest = cut > 0 ? text.slice(cut + 1).trim() : '';
      title.id = 'ux-ask-t'; d.setAttribute('role', 'alertdialog'); d.setAttribute('aria-labelledby', title.id);
      d.appendChild(title); if (rest) d.appendChild(el('p', '', rest));
      var foot = el('div', 'ux-ask-do'), no = el('button', 'btn btn-outline', /^cancel/i.test(verb) ? 'Go back' : 'Cancel'), yes = el('button', 'btn ' + (bad ? 'btn-danger' : 'btn-primary'), verb);
      no.type = yes.type = 'button'; yes.dataset.yes = '';
      foot.append(no, yes); d.appendChild(foot); document.body.appendChild(d);
      var answer = false;
      no.addEventListener('click', function () { d.close(); });
      yes.addEventListener('click', function () { answer = true; d.close(); });
      d.addEventListener('close', function () { d.remove(); done(answer); });
      openDialog(d); no.focus();
    });
  }
  window.axAsk = ask;

  // ── 4. waiting ────────────────────────────────────────────────────────
  var file = /[?&](format|export|download)=|\/(export|download|template|pdf|excel|csv|print)(\/|\?|-|$)|\.(xlsx?|pdf|csv|zip)(\?|$)/i, timer;
  function arrived() { clearTimeout(timer); root.classList.remove('ux-going'); $$('.ux-busy').forEach(function (b) { b.classList.remove('ux-busy'); b.removeAttribute('aria-busy'); }); }
  function going() { root.classList.add('ux-going'); clearTimeout(timer); timer = setTimeout(arrived, 10000); }
  window.addEventListener('pageshow', arrived);
  window.addEventListener('click', function (e) {
    var a = e.target.closest && e.target.closest('a[href]');
    if (!a || e.defaultPrevented || e.button || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey || (a.target && a.target !== '_self') || a.hasAttribute('download')) return;
    if (a.origin !== location.origin || file.test(a.href) || (a.hash && a.pathname === location.pathname && a.search === location.search)) return;
    going();
  });
  window.addEventListener('submit', function (e) {
    var f = e.target, b = e.submitter;
    if (e.defaultPrevented || (f.target && f.target !== '_self') || f.method === 'dialog') return;
    if (file.test(f.action) || (b && (file.test(b.formAction || '') || /format|export|download/i.test(b.name)))) return;   // a file comes back, not a page
    going();
    // Not disabled: a disabled button's own name and value would not be sent.
    if (b && b.matches('button')) { b.classList.add('ux-busy'); b.setAttribute('aria-busy', 'true'); }
  });

  // ── 5. lists on a phone ───────────────────────────────────────────────
  var small = window.matchMedia('(max-width: 640px)');
  var who = /^(name|title|customer|supplier|employee|product|asset|account|project|company|member|user|description)\b/i;
  var much = /(total|amount|balance|value|price|net|salary)\b/i, acts = /^(actions?|)$/i;
  function parts(table) {
    if (table.dataset.uxList || !table.tHead || table.tHead.rows.length !== 1 || table.closest('[data-no-list],.br-stmt') || table.matches('.statement,.report-table')) return;
    var heads = Array.prototype.slice.call(table.tHead.rows[0].cells), rows = table.tBodies.length === 1 ? table.tBodies[0].rows : [];
    // Not a list to read: spanning headings, a wide report, a grid to type in, its own phone layout, or very long.
    if (table.tFoot || heads.length < 3 || heads.length > 13 || !table.tBodies.length || table.tBodies.length > 1 || rows.length > 400 ||
        heads.some(function (h) { return h.colSpan > 1; }) || $('td[data-label],tbody th,td[rowspan],td input:not([type=hidden]),td select,td textarea', table)) return;
    var names = heads.map(function (h) { return h.textContent.trim(); });
    var title = names.findIndex(function (n) { return who.test(n); }); if (title < 0) title = names[0] === '' ? 1 : 0;
    var end = -1; names.forEach(function (n, i) { if (i !== title && much.test(n) && !/limit/i.test(n)) end = i; });
    table.dataset.uxList = '1'; table.classList.add('ux-list');
    function mark() {
      Array.prototype.forEach.call(rows, function (r) {
        Array.prototype.forEach.call(r.cells, function (c, i) {
          var as, text = c.textContent.trim();
          if (c.colSpan > 1) { as = 'all'; if (rows.length === 1 && !c.children.length) c.classList.add('ux-none'); }
          else if (i === title) as = 'title';
          else if (i === end) as = 'end';
          else if ($('.btn,button,form', c) || (acts.test(names[i]) && $('a', c))) as = 'do';
          else if (!text || (/^0(\.0+)?$/.test(text) && c.classList.contains('ux-num')) || /^(-|\u2013|\u2014|none|n\/a)$/i.test(text)) as = 'none';
          else { as = $('.badge', c) && !/^[\d.,\s]+$/.test(text) ? 'pill' : 'fact'; c.dataset.name = names[i]; }
          c.dataset.as = as;
        });
      });
    }
    mark();
    new MutationObserver(mark).observe(table.tBodies[0], { childList: true });
  }
  // Every width: figures stand on the right under each other, dates keep to one line, and a row opens what its own button opens.
  function columns(table) {
    var head = table.tHead && table.tHead.rows.length === 1 && table.tHead.rows[0], rows = head ? [].slice.call(table.tBodies[0] ? table.tBodies[0].rows : []) : [];
    if (!head || table.dataset.uxCols) return;
    table.dataset.uxCols = '1';
    [].forEach.call(head.cells, function (th, i) {
      var cells = rows.filter(function (r) { return r.cells.length === head.cells.length; }).map(function (r) { return r.cells[i]; });
      var said = cells.map(function (c) { return c.querySelector('input,select,button,.badge') ? '?' : c.textContent.trim(); }).filter(function (t) { return t && t !== '-' && t !== '—'; });
      if (!said.length) return;
      if (said.every(function (t) { return /^(Rs\.?\s*)?[-(]?[\d,]+(\.\d+)?\)?\s*%?$/.test(t); }) && !/^#$|code|\bno\b|number|\bid\b|phone|mobile|cnic|ntn|year/i.test(th.textContent))
        [th].concat(cells).forEach(function (c) { c.classList.add('ux-num'); });
      else if (said.every(function (t) { return /^\d{4}-\d\d-\d\d( \d\d:\d\d)?$|^\d\d[\/ -]/.test(t); })) cells.forEach(function (c) { c.classList.add('ux-date'); });
    });
    rows.forEach(function (r) {
      var a = $$('a[href]', r).find(function (x) { return /^(view|open|edit|manage|details)/i.test(x.textContent.trim()) && !x.target; });
      if (a) r.dataset.href = a.getAttribute('href');
    });
  }
  document.addEventListener('click', function (e) {
    var r = e.target.closest && e.target.closest('tr[data-href]');
    if (!r || e.defaultPrevented || e.button || e.target.closest('a,button,input,select,textarea,label,summary') || String(getSelection())) return;
    if (e.metaKey || e.ctrlKey) window.open(r.dataset.href); else location.href = r.dataset.href;
  });
  $$('.content-area table.table,.content-area table.data-table,.content-area .table-wrap>table').forEach(columns);
  function lists() { if (small.matches) $$('.content-area table.table,.content-area table.data-table,.content-area .table-wrap>table').forEach(parts); }
  lists();
  if (small.addEventListener) small.addEventListener('change', lists);
  // An empty list says so in the middle, with a picture, at any width.
  $$('.content-area :is(table.table,table.data-table,.table-wrap>table) tbody').forEach(function (b) {
    var c = b.rows.length === 1 && b.rows[0].cells.length === 1 && b.rows[0].cells[0];
    if (c && c.colSpan > 1 && !c.children.length) c.classList.add('ux-none');
  });

  // ── 6. long forms ─────────────────────────────────────────────────────
  $$('.content-area form').forEach(function (f) {
    if (f.method !== 'post' || f.offsetHeight < innerHeight * 1.05 || $('.pg-a,.vactions,.ab,.trk-mobile-save') || f.parentElement.closest('form')) return;
    var submits = $$('button[type=submit],button:not([type])', f).filter(function (b) { return b.offsetParent && !b.closest('td,.modal-overlay,.modal-o'); });
    if (submits.length !== 1) return;
    var foot = submits[0].parentElement;
    if (foot !== f && foot.matches('div') && !$('input:not([type=hidden]),select,textarea,label', foot) && foot.offsetHeight < 90) foot.classList.add('ux-savebar');
  });

  // The side menu stays as narrow as it was left.
  var side = $('#sidebar'), toggle = $('#sidebar-toggle');
  if (side && toggle) {
    // Remembered; until someone chooses, a tablet starts with the narrow menu so the page gets the room.
    var was = null; try { was = localStorage.getItem('ax-side'); } catch (e) { /* not allowed to remember */ }
    if (!phone.matches && (was || (matchMedia('(max-width:1024px)').matches ? 'narrow' : 'wide')) === 'narrow') side.classList.add('collapsed');
    window.addEventListener('pagehide', function () {
      if (!phone.matches) try { localStorage.setItem('ax-side', side.classList.contains('collapsed') ? 'narrow' : 'wide'); } catch (e) { /* the same */ }
    });
    // A group's pages do not fit the narrow menu: pressing its icon opens the menu on that group.
    side.addEventListener('click', function (e) {
      var head = e.target.closest('.nav-group-header');
      if (!head || phone.matches || !side.classList.contains('collapsed')) return;
      e.stopPropagation(); side.classList.remove('collapsed'); head.parentElement.classList.add('expanded');
    }, true);
    if (!phone.matches) side.querySelectorAll('.nav-item,.nav-group-header').forEach(function (n) { n.title = n.textContent.replace('\u25BE', '').trim(); });
    document.addEventListener('keydown', function (e) {
      if (e.key !== 'Escape' || !side.classList.contains('open')) return;
      side.classList.remove('open'); var o = $('#sidebar-overlay'); if (o) o.classList.remove('show'); toggle.focus();
    });
  }

  /* A report prints as its own PDF: every column, page numbers, totals once at the end.
     The link beside the button already carries the filters. No PDF: the page itself prints. */
  document.addEventListener('click', function (e) {
    var b = e.target.closest && e.target.closest('[data-print]'); if (!b) return;
    var near = b.parentElement, link = null;
    while (near && !link && near !== document.body) { link = near.querySelector('a[href*="format=pdf"],a[href*="fmt=pdf"]'); near = near.parentElement; }
    if (link) window.open(link.href + (link.href.indexOf('?') < 0 ? '?' : '&') + 'inline=1', '_blank'); else window.print();
  });
})();
