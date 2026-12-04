// The one-time link pages (invitation, password reset). The token is in the URL fragment
// (#t=...), which the browser never sends to a server, so it is not in access logs, proxies or a
// Referer. This script copies it into the token form, removes the fragment from the address bar
// and history, and sends the form once. Without JavaScript the admin pastes the token.
(() => {
  const form = document.querySelector('form[data-adminkit-token]');
  const match = /^#t=([A-Za-z0-9_-]+)$/.exec(window.location.hash);
  if (!form || !match) {
    return;
  }

  history.replaceState(null, '', window.location.pathname + window.location.search);
  const field = form.querySelector('input[name="Token"]');
  if (field && !form.dataset.adminkitSent) {
    form.dataset.adminkitSent = 'true';
    field.value = match[1];
    form.submit();
  }
})();
