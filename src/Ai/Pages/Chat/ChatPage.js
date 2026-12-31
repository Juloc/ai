// The chat page: sends a turn to the service and writes the answer while it streams. It only improves a page that works without it: the form posts to the page, which runs the whole turn (PAGE-01).
// No build step, no library (CODE-06). Every text comes from the data attributes of .chat (I18N-02); every text of the server is written as text, never as markup (SEC-05).
// stopgap until base has a chat part (C-14)

import { fragment } from '../c/dom.js';

const root = document.querySelector('.chat');
if (root) start(root);

function start(root) {
  const form = root.querySelector('form.composer');
  const box = form?.querySelector('textarea[name=text]');
  const send = form?.querySelector('button[type=submit]');
  const stop = form?.querySelector('.composer-stop');
  const thread = root.querySelector('#thread');
  const live = root.querySelector('#live');
  if (!form || !box || !send || !stop || !thread || !live || !window.fetch || !window.TextDecoder) return;
  const model = form.querySelector('select[name=model]');
  const effort = form.querySelector('select[name=effort]');
  const data = root.dataset;
  const key = (prefix, name) => root.getAttribute('data-' + prefix + '-' + String(name).replace(/[._]/g, '-')) ?? '';
  const off = root.dataset.off === '1';          // the AI is off or no provider is on: the page says so and the button stays shut
  let running = false;
  let control = null;

  // ---- the composer ----
  const grow = () => {
    if (CSS.supports('field-sizing', 'content')) return;
    box.style.height = 'auto';
    box.style.height = Math.min(box.scrollHeight, window.innerHeight * 0.4) + 'px';
  };
  box.addEventListener('input', grow);
  box.addEventListener('keydown', (e) => {
    if (e.key !== 'Enter' || e.shiftKey || e.isComposing) return;
    // a phone's Enter is a new line; a keyboard sends (Ctrl or Cmd and Enter send everywhere)
    if (e.ctrlKey || e.metaKey || matchMedia('(pointer: fine)').matches) { e.preventDefault(); form.requestSubmit(); }
  });
  // only the efforts the chosen model knows are offered
  const fitEffort = () => {
    if (!model || !effort) return;
    const known = (model.selectedOptions[0]?.dataset.efforts ?? '').split(',').filter(Boolean);
    for (const o of effort.options) { const off = o.value !== '' && !known.includes(o.value); o.hidden = off; o.disabled = off; }
    if (effort.selectedOptions[0]?.disabled) effort.value = '';
    effort.hidden = known.length === 0;          // a model without levels has nothing to choose: the picker is not there
  };
  // the star of the chosen model: sent without leaving the page; the option keeps the mark, so the button follows the model
  const star = form.querySelector('button[value=star]');
  const paintStar = () => {
    if (!star || !model) return;
    const on = model.selectedOptions[0]?.dataset.fav === '1';
    star.classList.toggle('go', on);
    star.classList.toggle('ghost', !on);
    star.setAttribute('aria-pressed', String(on));
  };
  star?.addEventListener('click', async (e) => {
    e.preventDefault();
    const option = model?.selectedOptions[0];
    if (!option?.value) return;
    const body = new URLSearchParams(new FormData(form));
    body.set('do', 'star');
    try {
      const res = await fetch(star.getAttribute('formaction'), { method: 'POST', credentials: 'same-origin', body });
      if (!res.ok) return;
      if (option.dataset.fav === '1') delete option.dataset.fav; else option.dataset.fav = '1';
      paintStar();
    } catch { /* not sent: nothing changed, the button shows what is true */ }
  });
  model?.addEventListener('change', () => { fitEffort(); paintStar(); });
  fitEffort();
  paintStar();

  // ---- what is written ----
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };
  const toBottom = (smooth = true) => window.scrollTo({ top: document.documentElement.scrollHeight, behavior: smooth ? 'smooth' : 'instant' });
  const nearBottom = () => document.documentElement.scrollHeight - window.scrollY - window.innerHeight < 160;
  const bubble = (who, text) => {
    const msg = el('div', 'msg ' + who);
    const b = el('div', 'bubble');
    b.append(el('p', 'plain', text));
    msg.append(b);
    return { msg, p: b.firstChild };
  };
  let lastText = '';          // what the last turn sent: "Nochmal senden" sends it again
  const note = (text, cls) => { const p = el('p', 'chat-note ' + (cls ?? ''), text); p.setAttribute('role', 'status'); live.append(p); return p; };
  const step = (name, state) => {
    const row = el('div', 'tool-step');
    const said = key('p', name);          // a step of the chat's own in words; a tool of an app keeps its name
    row.append(el('span', said ? '' : 'tool-step-name', said || name), el('span', 'tool-step-state'));
    row.setAttribute('role', 'status');
    setStep(row, state);
    return row;
  };
  const setStep = (row, state) => {
    row.className = 'tool-step st-' + (state === 'ok' ? 'ok' : state === 'running' ? 'run' : state === 'waiting' ? 'wait' : state === 'error' || state === 'unavailable' || state === 'unknown_tool' ? 'bad' : 'no');
    row.querySelector('.tool-step-state').textContent = key('s', state) || state;
  };
  const errorText = (code) => key('e', code || '') || key('e', 'failed');

  // ---- one turn ----
  const setRunning = (on) => {
    running = on;
    send.disabled = on || off;
    send.hidden = on;          // the Stop button takes the place of Send, so nothing around them moves
    stop.hidden = !on;
    box.readOnly = on;
    root.classList.toggle('streaming', on);
  };

  async function run(text) {
    lastText = text;
    setRunning(true);
    thread.querySelector('.thread-empty')?.remove();
    const mine = bubble('me', text);
    thread.append(mine.msg);
    live.replaceChildren();
    live.hidden = false;
    box.value = '';
    grow();
    toBottom();

    let answer = null, answerText = null, messageId = null, failed = null, aborted = false;
    const steps = new Map();
    control = new AbortController();
    const refuse = (why) => { mine.msg.remove(); box.value = text; grow(); note(errorText(why), 'chat-error'); setRunning(false); };

    try {
      const body = { text, model: model?.value || null, effort: effort ? effort.value : null };
      const res = await fetch(data.turn, {
        method: 'POST', credentials: 'same-origin', signal: control.signal,
        headers: { 'Content-Type': 'application/json', 'X-Base': '1', Accept: 'text/event-stream' },
        body: JSON.stringify(body),
      });
      if (!res.ok || !res.body) {
        let code = 'failed';
        try { code = (await res.json()).error ?? code; } catch { /* not a JSON answer */ }
        refuse(code);
        return;
      }
      const reader = res.body.getReader();
      const decoder = new TextDecoder();
      let buffer = '';
      const handle = (name, raw) => {
        let d = {};
        try { d = JSON.parse(raw); } catch { return; }
        if (name === 'start') messageId = d.messageId;
        else if (name === 'notice') note(key('n', d.code) || d.code);
        else if (name === 'text') {
          if (!answer) { const b = bubble('ai', ''); answer = b.msg; answerText = b.p; live.append(answer); }
          answerText.textContent += d.text;
        } else if (name === 'tool') {
          let row = steps.get(d.name);
          if (!row || row.dataset.done) { row = step(d.name, d.state); steps.set(d.name, row); live.append(row); answer = null; }
          else setStep(row, d.state);
          if (d.state !== 'running' && d.state !== 'waiting') row.dataset.done = '1';
        } else if (name === 'approval') note((data.tWaiting || '').replace('{id}', String(d.id).slice(0, 8)), 'chat-wait');
        else if (name === 'error') failed = d.error ?? 'failed';
      };
      for (;;) {
        const { value, done } = await reader.read();
        if (done) break;
        buffer += decoder.decode(value, { stream: true });
        let at;
        while ((at = buffer.indexOf('\n\n')) >= 0) {
          const frame = buffer.slice(0, at); buffer = buffer.slice(at + 2);
          let name = 'message'; const lines = [];
          for (const line of frame.split('\n')) {
            if (line.startsWith('event:')) name = line.slice(6).trim();
            else if (line.startsWith('data:')) lines.push(line.slice(5).replace(/^ /, ''));
          }
          if (lines.length) { const follow = nearBottom(); handle(name, lines.join('\n')); if (follow) toBottom(); }
        }
      }
    } catch (e) {
      if (e?.name === 'AbortError') aborted = true; else failed = failed ?? 'stream.failed';
    } finally {
      control = null;
    }

    // the turn is over: what the server stored takes the place of what was built while it ran
    if (messageId) {
      // after Stop the server writes what was said when it sees the stop: the part is fetched again (up to 5 times, 400 ms apart) until it holds the stopped answer
      let markup = null;
      for (let tries = 0; tries < (aborted ? 5 : 1); tries++) {
        if (aborted) await new Promise((r) => setTimeout(r, 400));
        try {
          const part = await fetch(data.part + messageId, { credentials: 'same-origin', headers: { 'X-Base-Part': '1', Accept: 'text/html' } });
          if (part.ok) { markup = await part.text(); if (!aborted || markup.includes('msg-stopped')) break; }
        } catch { /* try again, or the stored messages show after a reload */ }
      }
      try {
        if (markup !== null) {
          const made = fragment(markup);          // the markup of the server's own part, the one place that parses markup (SEC-05)
          // the first turn names the chat: the head shows the name at once
          const named = made.querySelector?.('[data-chat-title]');
          if (named) {
            const title = named.dataset.chatTitle;
            // the page's own head (wide) and the phone's bar title (.shell-title) both carry the name
            if (title) for (const head of document.querySelectorAll('.page-head h1, main h1, .shell-head .shell-title')) head.textContent = title;
            if (title) document.title = document.title.replace(/^[^·]*/, title + ' ');
            named.remove();
          }
          thread.append(made);
        }
      } catch { /* the stored messages show after a reload */ }
    }
    live.replaceChildren();
    live.hidden = true;
    if (failed) {
      note(errorText(failed), 'chat-error'); live.hidden = false;
      const again = el('button', 'btn outline', data.tRetry || '');
      again.type = 'button';
      again.addEventListener('click', () => { if (!running) run(lastText); });
      live.append(again);
    }
    else if (aborted) { note(data.tStopped); live.hidden = false; }
    setRunning(false);
    box.focus({ preventScroll: true });
    toBottom();
  }

  form.addEventListener('submit', (e) => {
    if (e.submitter === star) return;
    e.preventDefault();
    const text = box.value.trim();
    if (running || !text) return;
    run(text);
  });
  stop.addEventListener('click', () => control?.abort());
  // a chat opens at its last message: at once (no slow scroll that the layout can still change under), and again when the page and its fonts are done
  toBottom(false);
  window.addEventListener('load', () => toBottom(false));
  document.fonts?.ready.then(() => toBottom(false));
}
