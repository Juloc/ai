// The list of chats: the round "+" (a link to /chat/new, the page for a person without script) sends the page's own form instead, so a new chat takes one press (PAGE-01: without script the link still works).
// No build step, no library (CODE-06).

const form = document.querySelector('main form[action="/chat"]');
if (form) {
  document.addEventListener('click', (event) => {
    const link = event.target instanceof Element ? event.target.closest('a[href="/chat/new"]') : null;
    if (!link || event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    if (form.dataset.sent) return;                  // a second press while the first is on its way makes no second chat
    form.dataset.sent = '1';
    form.requestSubmit();
  });
  window.addEventListener('pageshow', () => { delete form.dataset.sent; });
}
