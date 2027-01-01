(function () {
  'use strict';
  var root = document.documentElement;
  var stored = null;
  try { stored = localStorage.getItem('veyra-theme'); } catch (_) { /* storage disabled */ }
  function setTheme(theme, persist) {
    root.dataset.theme = theme;
    if (persist) { try { localStorage.setItem('veyra-theme', theme); } catch (_) { /* ignore */ } }
    document.querySelectorAll('[data-theme-toggle]').forEach(function (button) {
      button.setAttribute('aria-label', theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme');
      button.setAttribute('aria-pressed', theme === 'light' ? 'true' : 'false');
      button.textContent = theme === 'dark' ? 'Light' : 'Dark';
    });
  }
  setTheme(stored === 'light' ? 'light' : 'dark', false);

  document.addEventListener('click', function (event) {
    var toggle = event.target.closest('[data-theme-toggle]');
    if (toggle) {
      setTheme(root.dataset.theme === 'dark' ? 'light' : 'dark', true);
      return;
    }
    var menu = event.target.closest('.menu-btn');
    if (menu) {
      var nav = document.getElementById('site-nav');
      if (!nav) return;
      var open = nav.classList.toggle('open');
      menu.setAttribute('aria-expanded', open ? 'true' : 'false');
      return;
    }
    var copy = event.target.closest('[data-copy]');
    if (copy) {
      var windowEl = copy.closest('.code-window');
      var text = copy.getAttribute('data-copy');
      if (text === 'self') {
        var code = windowEl ? windowEl.querySelector('pre.code code') : null;
        text = code ? code.textContent : '';
      }
      if (!text) return;
      copyText(text).then(function () {
        var old = copy.textContent;
        copy.textContent = 'Copied';
        setTimeout(function () { copy.textContent = old; }, 1400);
      });
      return;
    }
    var link = event.target.closest('a[href^="#"]');
    if (link && link.getAttribute('href') !== '#') {
      var target = document.getElementById(link.getAttribute('href').slice(1));
      if (target) {
        target.scrollIntoView({ behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
        history.replaceState(null, '', link.getAttribute('href'));
      }
    }
  });

  function copyText(text) {
    if (navigator.clipboard && window.isSecureContext) return navigator.clipboard.writeText(text).catch(function () { return fallbackCopy(text); });
    return Promise.resolve(fallbackCopy(text));
  }
  function fallbackCopy(text) {
    var area = document.createElement('textarea');
    area.value = text;
    area.setAttribute('readonly', '');
    area.style.position = 'fixed';
    area.style.left = '-9999px';
    document.body.appendChild(area);
    area.select();
    try { document.execCommand('copy'); } catch (_) { /* ignore */ }
    document.body.removeChild(area);
  }
  window.veyraCopyText = copyText;

  var search = document.getElementById('docs-search');
  if (search) {
    var cards = Array.prototype.slice.call(document.querySelectorAll('.docs-card'));
    var empty = document.getElementById('docs-empty');
    search.addEventListener('input', function () {
      var query = search.value.trim().toLowerCase();
      var visible = 0;
      cards.forEach(function (card) {
        var match = !query || card.textContent.toLowerCase().indexOf(query) !== -1;
        card.style.display = match ? '' : 'none';
        if (match) visible++;
      });
      if (empty) empty.hidden = visible !== 0;
    });
  }
})();
