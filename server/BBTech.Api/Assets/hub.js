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
    if (ask && !window.confirm(ask)) { e.preventDefault(); return; }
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
