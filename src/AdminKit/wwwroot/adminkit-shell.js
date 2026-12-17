// Ctrl+K (or Cmd+K) moves focus to the menu filter field.
document.addEventListener('keydown', (event) => {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
    const field = document.querySelector('.adminkit-nav-filter input');
    if (field) {
      event.preventDefault();
      field.focus();
    }
  }
});

// The skip link moves focus to the main area. The page has <base href>, so a plain "#adminkit-main"
// link would navigate to the admin root; the click is handled here and the href stays as a fallback.
document.addEventListener('click', (event) => {
  const link = event.target instanceof Element ? event.target.closest('.adminkit-skip-link') : null;
  const main = document.getElementById('adminkit-main');
  if (link && main) {
    event.preventDefault();
    main.focus();
  }
});

// A picker option that gets the active class by an arrow key scrolls into view in its list.
new MutationObserver((records) => {
  for (const record of records) {
    const target = record.target;
    if (!(target instanceof Element) || !target.closest('.adminkit-picker-list')) {
      continue;
    }
    if (target.classList.contains('adminkit-picker-active')) {
      target.scrollIntoView({ block: 'nearest' });
    }
  }
}).observe(document.documentElement, { subtree: true, attributes: true, attributeFilter: ['class'] });
