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
