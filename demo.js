'use strict';

// The files are standalone exports of the synthetic Demo Shop tests. The action
// fragments are the viewer's built-in deep links, specific to these recordings.
// The first button in the footer presses these buttons of the viewer.
const replayFromStart = { text: 'Replay from start', press: ['btn-first', 'btn-play'] };
const examples = {
  delivery: {
    action: 'call-0021/after',
    guide: 'The test looked for the delivery estimate 12 times. Compare the cart snapshot with the Errors tab.',
    jump: 'Jump to timeout',
    main: replayFromStart
  },
  cart: {
    action: 'call-0022/after',
    guide: 'The test expected €2.50. Compare the cart total in the snapshot with the NUnit assertion in Errors.',
    jump: 'Jump to cart',
    main: replayFromStart
  },
  checkout: {
    action: 'call-0026/action',
    guide: 'Switch between Before and After to see the cart change when the shopper adds a second product.',
    jump: 'Jump to click',
    main: replayFromStart
  },
  compare: {
    action: 'b=3&step=43',
    guide: 'Four runs of one test. On Wednesday the price of apples changed and the order failed: see where it began to differ.',
    jump: 'Jump to cart',
    main: { text: 'Next difference', press: ['btn-next'] },
    layout: '#compact-compare'
  },
  partial: {
    action: 'b=3&step=1',
    guide: 'Only checkout was recorded. Jump to “Before payment” to see how the higher price changes the total for two bags.',
    jump: 'Jump to price',
    main: { text: 'Next difference', press: ['btn-next'] },
    layout: '#compact-compare'
  }
};

const links = Array.from(document.querySelectorAll('nav a'));
const scope = document.querySelector('#scope');
document.querySelector('#show-code').addEventListener('click', () => document.querySelector('#code').showModal());
const replay = document.querySelector('#replay');
const jump = document.querySelector('#jump');
const loading = document.querySelector('#loading');
const download = document.querySelector('#download');
let viewer = document.querySelector('#viewer');
let example;

function openExample() {
  const partial = location.hash === '#partial';
  const active = links.find(link => link.hash === (partial ? '#compare' : location.hash)) || links[0];
  const key = partial ? 'partial' : active.hash.slice(1);
  example = examples[key];
  scope.hidden = active.hash !== '#compare';
  for (const link of scope.querySelectorAll('a')) {
    if (link.hash === location.hash) link.setAttribute('aria-current', 'page');
    else link.removeAttribute('aria-current');
  }
  const file = 'traces/' + key + '.html';
  for (const link of links) {
    if (link === active) link.setAttribute('aria-current', 'page');
    else link.removeAttribute('aria-current');
  }
  document.title = (partial ? 'Compare checkout' : active.textContent) + ' · Selenium Trace Viewer demo';
  document.querySelector('#guide').textContent = example.guide;
  jump.textContent = example.jump;
  replay.querySelector('span').textContent = example.main.text;
  replay.classList.toggle('plain', example.main !== replayFromStart);
  download.href = file;
  download.download = 'TraceViewer.Selenium-' + key + '.html';
  replay.disabled = jump.disabled = true;
  loading.textContent = 'Opening the recording…';
  loading.hidden = false;

  // Make a fresh frame so the back button changes examples in a single step.
  const next = viewer.cloneNode(false);
  next.title = active.textContent + ' recording';
  next.addEventListener('load', () => {
    if (next !== viewer) return;
    const doc = next.contentDocument;
    loading.hidden = true;
    if (!doc) return; // Local file previews can have separate browser origins.
    if (!doc.getElementById(example.main.press[0])) {
      loading.hidden = false;
      loading.textContent = 'Unable to open this recording. Pick another example or reload the page.';
      return;
    }
    doc.head.append(document.querySelector(example.layout || '#compact').content.cloneNode(true));
    if (partial) doc.querySelector('#side-tabs [data-side="steps"]').click();
    next.contentWindow.dispatchEvent(new Event('resize'));
    doc.querySelector('.matrix button.open, .action-item.selected')?.scrollIntoView({ block: 'center' });
    replay.disabled = jump.disabled = false;
  }, { once: true });
  next.src = file + '#' + example.action;
  viewer.replaceWith(next);
  viewer = next;
}

replay.addEventListener('click', () => {
  const doc = viewer.contentDocument;
  for (const id of example.main.press) doc.getElementById(id).click();
  viewer.focus();
});
jump.addEventListener('click', openExample);
window.addEventListener('hashchange', openExample);
openExample();
