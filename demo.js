'use strict';

// The files are standalone exports of the synthetic Demo Shop tests. The action
// fragments are the viewer's built-in deep links, specific to these recordings.
const examples = {
  delivery: {
    action: 'call-0021/after',
    guide: 'The test looked for the delivery estimate 12 times. Compare the cart snapshot with the Errors tab.',
    jump: 'Jump to timeout'
  },
  cart: {
    action: 'call-0022/after',
    guide: 'The test expected €2.50. Compare the cart total in the snapshot with the NUnit assertion in Errors.',
    jump: 'Jump to cart'
  },
  checkout: {
    action: 'call-0026/action',
    guide: 'Switch between Before and After to see the cart change when the shopper adds a second product.',
    jump: 'Jump to click'
  }
};

const links = Array.from(document.querySelectorAll('nav a'));
const replay = document.querySelector('#replay');
const jump = document.querySelector('#jump');
const loading = document.querySelector('#loading');
const download = document.querySelector('#download');
let viewer = document.querySelector('#viewer');

function openExample() {
  const active = links.find(link => link.hash === location.hash) || links[0];
  const key = active.hash.slice(1);
  const example = examples[key];
  const file = 'traces/' + key + '.html';
  for (const link of links) {
    if (link === active) link.setAttribute('aria-current', 'page');
    else link.removeAttribute('aria-current');
  }
  document.title = active.textContent + ' · Selenium Trace Viewer demo';
  document.querySelector('#guide').textContent = example.guide;
  jump.textContent = example.jump;
  download.href = file;
  download.download = 'TraceViewer.Selenium-' + key + '.html';
  replay.disabled = jump.disabled = true;
  loading.textContent = 'Opening the recording…';
  loading.hidden = false;

  // Make a fresh frame so the back button changes examples in a single step.
  const next = viewer.cloneNode(false);
  next.title = active.textContent + ' trace';
  next.addEventListener('load', () => {
    if (next !== viewer) return;
    const doc = next.contentDocument;
    loading.hidden = true;
    if (!doc) return; // Local file previews can have separate browser origins.
    if (!doc.getElementById('btn-first')) {
      loading.hidden = false;
      loading.textContent = 'Unable to open this recording. Pick another example or reload the page.';
      return;
    }
    doc.head.append(document.querySelector('#compact').content.cloneNode(true));
    next.contentWindow.dispatchEvent(new Event('resize'));
    doc.querySelector('.action-item.selected')?.scrollIntoView({ block: 'center' });
    replay.disabled = jump.disabled = false;
  }, { once: true });
  next.src = file + '#' + example.action;
  viewer.replaceWith(next);
  viewer = next;
}

replay.addEventListener('click', () => {
  const doc = viewer.contentDocument;
  doc.getElementById('btn-first').click();
  doc.getElementById('btn-play').click();
  viewer.focus();
});
jump.addEventListener('click', openExample);
window.addEventListener('hashchange', openExample);
openExample();
