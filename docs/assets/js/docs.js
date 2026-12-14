'use strict';

const menu = document.querySelector('#docs-menu');
if (menu && matchMedia('(max-width: 650px)').matches) menu.open = false;
for (const group of document.querySelectorAll('[data-nav-group]')) {
  const key = 'merconiq-nav-' + group.dataset.navGroup;
  const active = group.querySelector('[aria-current="page"]');
  try { group.open = Boolean(active) || localStorage.getItem(key) !== 'closed'; } catch { /* Keep open. */ }
  group.addEventListener('toggle', () => {
    try { localStorage.setItem(key, group.open ? 'open' : 'closed'); } catch { /* Applies for this page. */ }
  });
}

const theme = document.querySelector('#theme');
let preference;
try { preference = localStorage.getItem('merconiq-docs-theme'); } catch { /* Use system theme. */ }
if (preference === 'dark' || preference === 'light') document.documentElement.dataset.theme = preference;
theme.hidden = false;
theme.addEventListener('click', () => {
  const current = document.documentElement.dataset.theme || 'dark';
  const next = current === 'dark' ? 'light' : 'dark';
  document.documentElement.dataset.theme = next;
  try { localStorage.setItem('merconiq-docs-theme', next); } catch { /* Applies for this page. */ }
});

const dialog = document.querySelector('#doc-search');
const opener = document.querySelector('#search-open');
const query = document.querySelector('#doc-query');
const results = document.querySelector('#search-results');
const status = document.querySelector('#search-status');
const entries = Array.from(document.querySelectorAll('[data-doc-index]'), a => ({
  href: a.href, name: a.textContent.trim(), description: a.dataset.description, group: a.dataset.group
}));

function updateSearch() {
  const terms = query.value.toLowerCase().trim().split(/\s+/).filter(Boolean);
  const matches = terms.length ? entries.filter(e => terms.every(t => (e.name + ' ' + e.description + ' ' + e.group).toLowerCase().includes(t))) : entries.slice(1, 7);
  results.replaceChildren();
  for (const entry of matches.slice(0, 10)) {
    const li = document.createElement('li');
    const a = document.createElement('a');
    const small = document.createElement('small');
    a.href = entry.href;
    a.textContent = entry.name;
    small.textContent = entry.group + ' · ' + entry.description;
    a.append(small);
    li.append(a);
    results.append(li);
  }
  status.textContent = terms.length ? (matches.length ? matches.length + ' matching guide(s)' : 'No matching guides. Try a shorter keyword.') : 'Popular starting points';
}

function openSearch() {
  if (dialog.open) return;
  query.value = '';
  updateSearch();
  dialog.showModal();
  query.focus();
}

if (typeof dialog.showModal === 'function') {
  opener.hidden = false;
  if (!/Mac|iPhone|iPad/.test(navigator.platform)) {
    document.querySelector('#search-key').textContent = 'Ctrl K';
  }
  opener.addEventListener('click', openSearch);
  query.addEventListener('input', updateSearch);
  dialog.addEventListener('close', () => opener.focus());
  document.addEventListener('keydown', event => {
    if (event.key.toLowerCase() === 'k' && (event.metaKey || event.ctrlKey) &&
        !event.altKey && !event.shiftKey && !event.isComposing && !dialog.open) {
      event.preventDefault();
      openSearch();
    }
  });
}

const toc = document.querySelector('#toc');
if (toc) {
  const list = toc.querySelector('ul');
  const headings = Array.from(document.querySelectorAll('article h2[id], article h3[id]'));
  const links = [];
  for (const heading of headings) {
    const li = document.createElement('li');
    const a = document.createElement('a');
    a.href = '#' + encodeURIComponent(heading.id);
    a.textContent = heading.textContent.trim();
    if (heading.tagName === 'H3') a.classList.add('sub');
    li.append(a);
    list.append(li);
    links.push(a);
  }
  toc.hidden = !links.length;
  let pending = false;
  let active = -1;
  function updateActive() {
    pending = false;
    let current = 0;
    for (let i = 0; i < headings.length; i++) {
      if (headings[i].getBoundingClientRect().top <= 118) current = i;
      else break;
    }
    if (current !== active) {
      if (links[active]) links[active].removeAttribute('aria-current');
      if (links[current]) links[current].setAttribute('aria-current', 'location');
      active = current;
    }
  }
  function queueActive() {
    if (!pending) { pending = true; requestAnimationFrame(updateActive); }
  }
  if (links.length) {
    updateActive();
    addEventListener('scroll', queueActive, {passive:true});
    addEventListener('resize', queueActive);
    addEventListener('hashchange', queueActive);
  }
}

if (navigator.clipboard) {
  for (const pre of document.querySelectorAll('article pre')) {
    const text = pre.innerText.replace(/\n$/, '');
    const wrap = document.createElement('div');
    const button = document.createElement('button');
    wrap.className = 'copy-wrap';
    button.className = 'copy';
    button.type = 'button';
    button.textContent = 'Copy';
    button.setAttribute('aria-label', 'Copy code block');
    pre.before(wrap);
    wrap.append(pre, button);
    button.addEventListener('click', async () => {
      try { await navigator.clipboard.writeText(text); button.textContent = 'Copied'; }
      catch { button.textContent = 'Select code to copy'; }
      setTimeout(() => { button.textContent = 'Copy'; }, 1700);
    });
  }
}
