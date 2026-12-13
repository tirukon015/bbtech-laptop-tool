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
  // Coming back with the Back button restores the page as it was left.
  window.addEventListener('pageshow', function (e) {
    if (!e.persisted) return;
    document.querySelectorAll('form[data-busy]').forEach(function (f) {
      delete f.dataset.busy;
      f.querySelectorAll('button').forEach(function (b) { b.disabled = false; b.removeAttribute('aria-busy'); if (b.dataset.label) b.textContent = b.dataset.label; });
    });
  });
})();
