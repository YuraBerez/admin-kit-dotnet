// The theme switch: light, dark or automatic (the system setting). The choice is kept in the
// browser (localStorage) and set as data-theme on <html>; automatic removes the attribute, so the
// colour tokens follow prefers-color-scheme. This script runs in the head, before the first paint.
(() => {
  const key = 'adminkit-theme';
  const root = document.documentElement;

  // When the storage is blocked, the choice is kept in memory only, so it lasts until the next full
  // page load. The sign-in pages are static, so it resets to automatic after each form post or link.
  let chosen = 'auto';

  const read = () => {
    try {
      const value = localStorage.getItem(key);
      return value === 'light' || value === 'dark' ? value : 'auto';
    } catch {
      return chosen;
    }
  };

  const apply = (mode) => {
    if (mode === 'auto') {
      root.removeAttribute('data-theme');
    } else {
      root.setAttribute('data-theme', mode);
    }
  };

  // The buttons are server-rendered (and rendered again by the circuit): mark the one that is on.
  const mark = () => {
    const mode = read();
    for (const button of document.querySelectorAll('[data-adminkit-theme]')) {
      const pressed = String(button.getAttribute('data-adminkit-theme') === mode);
      if (button.getAttribute('aria-pressed') !== pressed) {
        button.setAttribute('aria-pressed', pressed);
      }
    }
  };

  apply(read());

  document.addEventListener('click', (event) => {
    const button = event.target instanceof Element ? event.target.closest('[data-adminkit-theme]') : null;
    if (!button) {
      return;
    }
    const value = button.getAttribute('data-adminkit-theme');
    chosen = value === 'light' || value === 'dark' ? value : 'auto';
    try {
      if (chosen === 'auto') {
        localStorage.removeItem(key);
      } else {
        localStorage.setItem(key, chosen);
      }
    } catch {
      // Blocked storage: the choice is kept in memory only.
    }
    apply(chosen);
    mark();
  });

  // Another tab changed the choice.
  window.addEventListener('storage', (event) => {
    if (event.key === key) {
      apply(read());
      mark();
    }
  });

  document.addEventListener('DOMContentLoaded', () => {
    mark();
    new MutationObserver(mark).observe(document.body, { childList: true, subtree: true });
  });
})();
