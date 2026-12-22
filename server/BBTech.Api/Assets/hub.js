// Small conveniences only. Every page and form works without this file.
(function () {
  'use strict';
  document.querySelectorAll('.login__eye').forEach(function (b) {
    var input = document.getElementById(b.getAttribute('aria-controls'));
    if (!input) return;
    b.hidden = false;
    b.addEventListener('click', function () {
      var show = input.type === 'password';
      input.type = show ? 'text' : 'password';
      b.setAttribute('aria-pressed', String(show));
      b.setAttribute('aria-label', show ? 'Hide password' : 'Show password');
    });
  });
  // Copy a USB id (or any short reference); the button says it worked.
  document.addEventListener('click', function (e) {
    var b = e.target.closest && e.target.closest('[data-copy]');
    if (b) {
      var text = b.getAttribute('data-copy'), done = function () { b.classList.add('copied'); b.setAttribute('title', 'Copied'); setTimeout(function () { b.classList.remove('copied'); b.setAttribute('title', 'Copy the id'); }, 1500); };
      if (navigator.clipboard) navigator.clipboard.writeText(text).then(done, function () {}); else { var t = document.createElement('textarea'); t.value = text; document.body.appendChild(t); t.select(); try { document.execCommand('copy'); done(); } catch (x) {} t.remove(); }
      return;
    }
    if (e.target.closest && e.target.closest('[data-print]')) window.print();
  });
  // A link from an email: hand the token over in a form and take it out of the address and the history at once.
  function openLink() {
    var link = document.querySelector('form[data-open-link]'), token = window.location.hash.slice(1);
    if (!link || !token) return;
    window.history.replaceState(null, '', window.location.pathname);
    link.elements.link.value = token;
    link.requestSubmit ? link.requestSubmit() : link.submit();
  }
  // One submit per click; the button says what is happening.
  document.addEventListener('submit', function (e) {
    var f = e.target;
    if (e.defaultPrevented) return;
    if (f.dataset.busy) { e.preventDefault(); return; }
    var ask = f.getAttribute('data-confirm');
    if (ask && !f.dataset.confirmed) {
      // A dialog of the page's own where the browser has one; the browser's question otherwise. Either way nothing is sent before a yes.
      if (!window.HTMLDialogElement || !f.requestSubmit) { if (!window.confirm(ask)) { e.preventDefault(); return; } }
      else { e.preventDefault(); confirmDialog(f, e.submitter || f.querySelector('button[type=submit]'), ask); return; }
    }
    delete f.dataset.confirmed;
    if ((f.method || '').toLowerCase() !== 'post') return;
    f.dataset.busy = '1';
    var b = e.submitter || f.querySelector('button[type=submit]');
    if (b) {
      b.setAttribute('aria-busy', 'true');
      var label = b.getAttribute('data-busy');
      if (label) { b.dataset.label = b.textContent; b.textContent = label; }
      setTimeout(function () { b.disabled = true; }, 0);
    }
  });
  function el(tag, cls, text) { var x = document.createElement(tag); if (cls) x.className = cls; if (text) x.textContent = text; return x; }
  function confirmDialog(form, submitter, text) {
    var danger = form.classList.contains('danger') || (submitter && submitter.classList.contains('danger'));
    var d = el('dialog', 'ask' + (danger ? ' danger' : '')), id = 'ask-' + Date.now();
    var h = el('h2', '', danger ? 'Please confirm' : 'Confirm'), p = el('p', '', text), row = el('div', 'askrow');
    h.id = id + 't'; p.id = id + 'd'; d.setAttribute('aria-labelledby', h.id); d.setAttribute('aria-describedby', p.id);
    var no = el('button', '', 'Cancel'), yes = el('button', danger ? 'dangerbtn' : 'primary', submitter ? (submitter.dataset.label || submitter.textContent).trim() : 'Continue');
    no.type = 'button'; yes.type = 'button'; row.append(no, yes); d.append(h, p, row); document.body.appendChild(d);
    var close = function (go) {
      d.close(); d.remove();
      if (go) { form.dataset.confirmed = '1'; form.requestSubmit(submitter && submitter.form === form ? submitter : undefined); }
      else if (submitter) submitter.focus();
    };
    no.addEventListener('click', function () { close(false); });
    yes.addEventListener('click', function () { close(true); });
    d.addEventListener('cancel', function (ev) { ev.preventDefault(); close(false); });          // Escape
    d.addEventListener('click', function (ev) { if (ev.target === d) close(false); });           // the dimmed page around it
    d.showModal(); (danger ? no : yes).focus();
  }
  // The result of the last action: a message that floats above the page. Good news leaves by itself; a refusal stays until closed.
  (function () {
    var notes = document.querySelectorAll('p.notice');
    if (!notes.length) return;
    var box = el('div', 'toasts'); box.setAttribute('aria-live', 'polite'); document.body.appendChild(box);
    Array.prototype.forEach.call(notes, function (n) {
      var t = el('div', 'toast ' + (n.classList.contains('bad') ? 'bad' : 'good')), x = el('button', 'toastx', '\u00d7'), timer = null;
      t.setAttribute('role', n.getAttribute('role') || 'status');
      while (n.firstChild) t.appendChild(n.firstChild);
      x.type = 'button'; x.setAttribute('aria-label', 'Dismiss this message'); t.appendChild(x);
      var go = function () { t.classList.add('out'); setTimeout(function () { t.remove(); }, 200); };
      var arm = function () { if (t.classList.contains('good')) timer = setTimeout(go, 7000); };
      x.addEventListener('click', go);
      t.addEventListener('mouseenter', function () { clearTimeout(timer); }); t.addEventListener('mouseleave', arm);
      t.addEventListener('focusin', function () { clearTimeout(timer); }); t.addEventListener('focusout', arm);
      n.remove(); box.appendChild(t); arm();
    });
    // Reloading or sharing the address must not show the message again.
    try {
      var u = new URL(window.location.href);
      if (u.searchParams.has('msg')) { u.searchParams.delete('msg'); u.searchParams.delete('ok'); window.history.replaceState(null, '', u.pathname + (u.searchParams.toString() ? '?' + u.searchParams.toString() : '') + u.hash); }
    } catch (err) { /* the message simply stays in the address */ }
  })();
  openLink();
  window.addEventListener('hashchange', openLink);   // a second link opened in the same tab
  // Coming back with the Back button restores the page as it was left.
  window.addEventListener('pageshow', function (e) {
    if (!e.persisted) return;
    document.querySelectorAll('form[data-busy]').forEach(function (f) {
      delete f.dataset.busy;
      f.querySelectorAll('button').forEach(function (b) { b.disabled = false; b.removeAttribute('aria-busy'); if (b.dataset.label) b.textContent = b.dataset.label; });
    });
  });
})();
(function () {
  'use strict';
  // Sidebar: switch without reloading (the link itself works too) and remember the choice.
  document.querySelectorAll('a.collapse, a.expand').forEach(function (a) {
    a.addEventListener('click', function (e) {
      e.preventDefault();
      var mini = a.classList.contains('collapse');
      document.documentElement.dataset.nav = mini ? 'mini' : 'full';
      document.cookie = 'bbtech_nav=' + (mini ? 'mini' : 'full') + ';path=/dashboard;max-age=31536000;samesite=lax' + (location.protocol === 'https:' ? ';secure' : '');
      var other = document.querySelector(mini ? 'a.expand' : 'a.collapse');
      if (other) other.focus();
    });
  });
  document.addEventListener('keydown', function (e) {
    var m = document.getElementById('menu');
    if (e.key === 'Escape' && m && m.checked) { m.checked = false; m.focus(); }
  });
  var on = document.querySelector('nav.main a.on');
  // Scrolling the list itself, not scrollIntoView: that would move the first Tab stop into the menu.
  if (on) { var list = on.closest('nav'), low = on.offsetTop + on.offsetHeight - list.offsetTop; if (low > list.clientHeight) list.scrollTop = low - list.clientHeight + 80; }

  // A table wider than its box can be scrolled with the keyboard.
  document.querySelectorAll('.tablewrap').forEach(function (w) {
    if (w.scrollWidth > w.clientWidth) { w.tabIndex = 0; w.setAttribute('role', 'region'); w.setAttribute('aria-label', 'Table, scrolls sideways'); }
  });

  // Longer tables: find, sort, page and save as CSV. Without this file the whole table is simply shown.
  var SIZE = 25;
  document.querySelectorAll('.tablewrap > table').forEach(function (t) {
    var head = t.rows[0];
    if (!head || t.closest('form, .served') || head.querySelector('td')) return;
    var rows = Array.prototype.slice.call(t.rows, 1);
    if (rows.length < 2) return;
    var body = rows[0].parentNode, wrap = t.parentNode, page = 0, shown = rows.slice();
    var text = function (c) { return c ? c.innerText.replace(/\s+/g, ' ').trim() : ''; };
    Array.prototype.forEach.call(head.cells, function (th, i) {
      if (!text(th) || text(th) === 'Actions') return;
      var b = document.createElement('button'); b.type = 'button'; b.className = 'sort'; b.textContent = text(th); th.textContent = ''; th.appendChild(b);
      b.addEventListener('click', function () {
        var up = th.getAttribute('aria-sort') !== 'ascending';
        Array.prototype.forEach.call(head.cells, function (x) { x.removeAttribute('aria-sort'); });
        th.setAttribute('aria-sort', up ? 'ascending' : 'descending');
        var key = function (r) { var s = text(r.cells[i]); var n = /^-?[\d,.]+( ?%| ?[KMGT]?B)?$/.test(s) ? parseFloat(s.replace(/,/g, '')) : /\d{4}/.test(s) && /^\d/.test(s) ? Date.parse(s) : NaN; return isNaN(n) ? s.toLowerCase() : n; };
        var cmp = function (a, b) { var x = key(a), y = key(b); if (typeof x !== typeof y) return typeof x === 'number' ? -1 : 1; return x < y ? -1 : x > y ? 1 : 0; };
        rows.sort(function (a, b) { return up ? cmp(a, b) : cmp(b, a); });
        rows.forEach(function (r) { body.appendChild(r); });
        page = 0; draw();
      });
    });
    var tools, find, count, pager;
    var draw = function () {
      var q = find ? find.value.trim().toLowerCase() : '';
      shown = rows.filter(function (r) { return !q || r.textContent.toLowerCase().indexOf(q) >= 0; });
      var pages = Math.max(1, Math.ceil(shown.length / SIZE)); page = Math.min(page, pages - 1);
      rows.forEach(function (r) { r.hidden = true; });
      shown.slice(page * SIZE, page * SIZE + SIZE).forEach(function (r) { r.hidden = false; });
      if (count) count.textContent = q ? shown.length + ' of ' + rows.length + ' rows match' : rows.length + ' rows';
      if (pager) { pager.hidden = pages < 2; pager.children[1].textContent = 'Page ' + (page + 1) + ' of ' + pages; pager.children[0].disabled = page === 0; pager.children[2].disabled = page >= pages - 1; }
    };
    if (rows.length <= 8) return;
    var button = function (label, act) { var b = document.createElement('button'); b.type = 'button'; b.textContent = label; b.addEventListener('click', act); return b; };
    tools = document.createElement('div'); tools.className = 'tabletools';
    find = document.createElement('input'); find.type = 'search'; find.placeholder = 'Find in this table'; find.setAttribute('aria-label', 'Find in this table');
    find.addEventListener('input', function () { page = 0; draw(); });
    count = document.createElement('span'); count.setAttribute('role', 'status'); var grow = document.createElement('span'); grow.className = 'grow';
    tools.append(find, count, grow);
    if (!t.querySelector('input[type=checkbox]')) tools.append(button('Save as CSV', function () {
      var use = []; Array.prototype.forEach.call(head.cells, function (th, i) { if (text(th) && text(th) !== 'Actions') use.push(i); });
      // A leading = + - @ would be run as a formula by spreadsheet programs.
      var cell = function (s) { if (/^[=+\-@\t\r]/.test(s) && !/^-?[\d.,]+$/.test(s)) s = "'" + s; return '"' + s.replace(/"/g, '""') + '"'; };
      var line = function (r) { return use.map(function (i) { return cell(r.cells[i] ? r.cells[i].textContent.replace(/\s+/g, ' ').trim() : ''); }).join(','); };
      var a = document.createElement('a');
      a.href = URL.createObjectURL(new Blob(['\ufeff' + [line(head)].concat(shown.map(line)).join('\r\n')], { type: 'text/csv' }));
      a.download = (document.title.split(' · ')[0] || 'table').replace(/[^\w-]+/g, '-').toLowerCase() + '.csv';
      a.click(); setTimeout(function () { URL.revokeObjectURL(a.href); }, 1000);
    }));
    wrap.parentNode.insertBefore(tools, wrap);
    if (rows.length > SIZE) {
      pager = document.createElement('div'); pager.className = 'pager';
      pager.append(button('Previous', function () { page--; draw(); }), document.createElement('span'), button('Next', function () { page++; draw(); }));
      wrap.parentNode.insertBefore(pager, wrap.nextSibling);
    }
    draw();
  });
})();
(function () {
  'use strict';
  // USB Management: the row checkboxes, Select all, Clear selection and the counter of the bulk bar. The form works
  // without this: the checkboxes and "select all that match the filter" are ordinary form fields the server reads.
  var bar = document.querySelector('[data-bulk]');
  if (!bar) return;
  var form = bar.closest('form'), rows = Array.prototype.slice.call(form.querySelectorAll('[data-bulk-row]'));
  var all = bar.querySelector('[data-bulk-all]'), head = form.querySelector('[data-bulk-head]'), clear = bar.querySelector('[data-bulk-clear]');
  var count = bar.querySelector('[data-bulk-count]'), acts = Array.prototype.slice.call(bar.querySelectorAll('[data-bulk-act]'));
  function chosen() { return rows.filter(function (r) { return r.checked; }).length; }
  function draw() {
    var n = chosen(), every = n === rows.length && n > 0;
    count.firstChild.textContent = String(n);
    all.checked = every;
    if (head) { head.checked = every; head.indeterminate = n > 0 && !every; }
    clear.hidden = n === 0;
    acts.forEach(function (b) { b.disabled = n === 0; });
    rows.forEach(function (r) { var tr = r.closest('tr'); if (tr) tr.classList.toggle('picked', r.checked); });
    bar.classList.toggle('on', n > 0);
  }
  function setAll(on) { rows.forEach(function (r) { r.checked = on; }); draw(); }
  if (head) { head.hidden = false; head.addEventListener('change', function () { setAll(head.checked); }); }
  all.addEventListener('change', function () { setAll(all.checked); });
  clear.addEventListener('click', function () { setAll(false); });
  rows.forEach(function (r) { r.addEventListener('change', draw); });
  window.addEventListener('pageshow', draw);
  draw();
})();
// Help & Support: say at once when a chosen image is too large or there are too many (the server checks again).
(function () {
  'use strict';
  document.querySelectorAll('input[type=file][data-max-bytes]').forEach(function (input) {
    input.addEventListener('change', function () {
      var maxBytes = Number(input.getAttribute('data-max-bytes')), maxFiles = Number(input.getAttribute('data-max-files') || 1), files = Array.prototype.slice.call(input.files || []), message = '';
      if (files.length > maxFiles) message = 'Choose at most ' + maxFiles + (maxFiles === 1 ? ' image.' : ' images.');
      else if (files.some(function (f) { return f.size > maxBytes; })) message = 'An image may be at most 4 MB.';
      else if (files.reduce(function (n, f) { return n + f.size; }, 0) > 18 * 1024 * 1024) message = 'These images are too large together. Send some of them later, from the report.';
      input.setCustomValidity(message);
      if (message) input.reportValidity();
    });
  });
})();
