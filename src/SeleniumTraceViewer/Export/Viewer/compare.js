// The page that compares two or more traces of the same test or script. It shows two at a time: A, the
// baseline, on the left, and B, any of the others, on the right. trace.js and diff.js come before it in the same script.

const $ = id => document.getElementById(id);
const runs = [...document.querySelectorAll('script.trace')].map(e => ({
  trace: loadTrace(JSON.parse(e.textContent), JSON.parse(e.nextElementSibling.textContent)), file: e.dataset.file }));

// The comparison on the page. show() sets these.
let A, B, sites, same, tidy, rows, rowOf, stopped, requests, messages, hasNetwork, resultPairs, current;

// ── State ────────────────────────────────────────────────────────────────────
const state = { a: 0, b: 1, chosen: false, row: null, tab: 'step', mode: 'dom', show: 'both', outline: true, allNetwork: false, allConsole: false, onlyRequests: false, touched: false, get screenshotsDone() { return current.done; } };

const testName = m => { const n = [m.testName || 'Trace', m.recordingName].filter(Boolean).join(' › '); return m.testId && m.testId !== m.testName ? `${m.testId} · ${n}` : n; };
const browserOf = m => [m.browserName, (m.browserVersion || '').split('.')[0]].filter(Boolean).join(' ');
const whenOf = m => { const d = m.startedAtUtc && new Date(m.startedAtUtc); return d && !isNaN(d) ? d.toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' }) : ''; };
// Served by TraceViewer.Open or Compare, each trace can be opened by itself.
const served = /^\/compare\/([0-9a-f/]+)$/.exec(location.protocol.startsWith('http') ? location.pathname : '')?.[1].split('/');

// What to call each run: its run ID, or its file where that isn't enough to tell them apart.
runs.forEach(r => { r.name = r.trace.meta.traceId && r.trace.meta.runId || r.file; });
{
  const shared = (list, of) => list.filter(r => list.some(o => o !== r && of(o) === of(r)));
  for (const r of shared(runs, r => r.name)) r.unclear = true;
  for (const r of runs.filter(r => r.unclear)) r.name = shared(runs, r => r.file).includes(r) ? `${r.name} (${runs.indexOf(r) + 1})` : r.name === r.file ? r.name : `${r.name} · ${r.file}`;
}

const comparisons = new Map();
const keyOf = (a, b) => a + '-' + b;
function comparison(a, b) {
  const key = keyOf(a, b);
  if (!comparisons.has(key)) comparisons.set(key, compareRuns(runs[a].trace, runs[b].trace));
  return comparisons.get(key);
}
const others = () => runs.map((_, i) => i).filter(i => i !== state.a);

// Shows two of the runs, at a step of this comparison, or else at the step that was open if someone chose it.
function show(a, b, n) {
  const from = state.chosen && state.row, was = { [state.a]: from?.a, [state.b]: from?.b };
  Object.assign(state, { a, b, row: null });
  current = comparison(a, b);
  ({ A, B, sites, same, tidy, rows, rowOf, stopped, requests, messages, hasNetwork, resultPairs } = current);
  const there = (step, run) => !!step && !!was[run] && step.item.id === was[run].item.id;
  const row = n ? rows[n - 1] : from && rows.find(r => there(r.a, a) || there(r.b, b));

  const nameA = testName(A.meta), nameB = testName(B.meta);
  $('test-name').textContent = nameA === nameB ? nameA : `${nameA} ↔ ${nameB}`;
  $('test-name').title = [A.meta.suiteName, A.meta.testName].filter(Boolean).join('.');
  document.title = 'Compare: ' + $('test-name').textContent;
  for (const [id, t, i] of [['side-a', A, a], ['side-b', B, b]]) {
    const st = lower(t.meta.status) || 'unknown';
    $(id).innerHTML = `<span class="letter">${id === 'side-a' ? 'A' : 'B'}</span><span class="outcome ${esc(st)}">${esc(st)}</span>
      <b title="${esc(runs[i].name)}">${esc(runs[i].name)}</b>
      <span class="facts">${esc([whenOf(t.meta), browserOf(t.meta), fmtTime(t.bounds.max - t.bounds.min)].filter(Boolean).join(' · '))}</span>
      ${st === 'failed' && t.meta.testErrorMessage ? `<span class="facts outcome failed" title="${esc(t.meta.testErrorMessage)}">${esc(short(errorText(t.meta.testErrorMessage), 160))}</span>` : ''}
      ${served ? `<a href="/trace/${served[i]}">Open trace</a>` : ''}`;
  }
  renderRuns();
  renderRunBar();
  wireTraceJumps($('jump-to'), rows.map(r => ({
    step: rowStep(r), bookmark: rowLabels(r, d => d.category === 'Bookmark' && d.title)
  })), i => {
    $('search').value = '';
    $('only-different').checked = false;
    renderList();
    choose(rows[i]);
  });
  renderList();
  renderSummary();
  select(row || rows.find(differs) || rows[0]);
  work();
}

function init() {
  wire();
  $('only-different').checked = false;
  const many = runs.length > 2;
  $('run-bar').hidden = $('tab-all').hidden = !many;
  $('change-runs').hidden = !served;
  if (served) $('change-runs').href = '/#compare=' + served.join(',');
  // Which runs and step are open is in the address, so that a link leads to them.
  const wanted = new URLSearchParams(location.hash.slice(1)), number = (name, max) => { const n = Number(wanted.get(name)); return Number.isInteger(n) && n >= 1 && n <= max ? n : 0; };
  const a = Math.max(number('a', runs.length), 1) - 1;
  let b = number('b', runs.length) - 1;
  if (b < 0 || b === a) b = a === 0 ? 1 : 0;
  const n = number('step', comparison(a, b).rows.length);
  state.touched = !!n;
  show(a, b, n);
  if (many) showSide('all');
}

// Compares the baseline with every other run, a little at a time: first all steps, then the screenshots,
// starting with the runs on the page.
let working = false;
async function work() {
  if (working) return;
  working = true;
  let painted = 0;
  for (;;) {
    await new Promise(done => setTimeout(done));
    const order = [state.b, ...others().filter(i => i !== state.b)];
    const next = order.find(i => !comparisons.has(keyOf(state.a, i)));
    const c = next !== undefined ? comparison(state.a, next) : order.map(i => comparison(state.a, i)).find(x => !x.done);
    if (!c) break;
    if (next === undefined) {
      const found = await compareScreenshots(c);
      if (c === current) {
        for (const r of found) updateRow(r);
        if (found.includes(state.row)) renderDetails();
        if (c.done) {
          renderSummary();
          const first = rows.find(differs);
          if (!state.touched && first && !differs(state.row)) select(first);
        }
      }
    }
    if (performance.now() - painted > 300) { renderRunBar(); painted = performance.now(); }
  }
  working = false;
  renderRunBar();
}

// ── All runs ─────────────────────────────────────────────────────────────────
function renderRunBar() {
  if (runs.length < 3) return;
  const name = (i, text = runs[i].name) => `${i + 1} · ${text}`;
  if (document.activeElement !== $('baseline'))
    $('baseline').innerHTML = runs.map((r, i) => `<option value="${i}"${i === state.a ? ' selected' : ''}>${esc(name(i))}</option>`).join('');
  const focused = $('run-tabs').contains(document.activeElement) && document.activeElement.dataset.run;
  $('run-tabs').innerHTML = others().map(i => {
    const c = comparisons.get(keyOf(state.a, i)), n = c ? c.rows.filter(differs).length : 0, failed = lower(runs[i].trace.meta.status) === 'failed';
    const first = c && c.rows.find(differs), title = [runs[i].name, first ? `First difference, step ${first.n}: ${first.reasons[0].text}` : c && c.done ? 'No differences' : ''].filter(Boolean).join('\n');
    return `<button role="tab" data-run="${i}" aria-selected="${i === state.b}" title="${esc(title)}"><span class="no">${i + 1}</span><span class="outcome ${failed ? 'failed' : 'passed'}" aria-label="${failed ? 'failed' : 'passed'}">${failed ? '✕' : '✓'}</span>
      <span class="run-name">${esc(runs[i].name)}</span><span class="badge${n ? '' : ' again'}">${!c || !n && !c.done ? '…' : n ? n : 'same'}</span></button>`;
  }).join('');
  if (focused) $('run-tabs').querySelector(`[data-run="${focused}"]`)?.focus();
  if (!$('side-all').hidden) renderMatrix();
}

// One line for each step of the baseline and one column for each other run.
function renderMatrix() {
  const columns = others().map(i => ({ i, c: comparisons.get(keyOf(state.a, i)) }));
  for (const column of columns) {
    column.byStep = new Map();
    column.added = new Map(); // steps that only this run has, by the step of the baseline before them
    let before = '';
    for (const r of column.c ? column.c.rows : []) {
      if (r.a) column.byStep.set(before = r.a.item.id, r);
      else if (!r.extra) column.added.set(before, [...(column.added.get(before) || []), r]);
    }
  }
  const cell = (i, r, cls, text, title) => `<td>${r ? `<button class="cell ${cls}${i === state.b && r === state.row ? ' open' : ''}" data-run="${i}" data-n="${r.n}" title="${esc(`${runs[i].name}: ${title}`)}">${text}</button>` : ''}</td>`;
  const outcome = (i, r) => !r ? cell(i) : r.rest ? cell(i, r, 'none', '', 'had already stopped') : !r.b ? r.extra ? cell(i, r, 'none', '·', 'no difference') : cell(i, r, 'missing', '−', 'didn’t run this step')
    : r.b.failed && !r.a.failed ? cell(i, r, 'failed', '✕', r.reasons[0].text) : differs(r) ? cell(i, r, 'differs', '●', r.reasons.filter(counts).map(x => x.text).slice(0, 4).join('\n'))
    : r.reasons.some(x => x.again) ? cell(i, r, 'again', '○', 'nothing new, but still different from an earlier step') : cell(i, r, 'none', '·', 'no difference');
  const more = id => {
    if (!columns.some(x => x.added.has(id))) return '';
    return `<tr class="added"><td></td><th>steps the baseline doesn’t have</th>${columns.map(({ i, added }) => { const list = added.get(id); return list ? cell(i, list[0], 'extra', '+' + list.length, list.map(r => short(r.b.title)).slice(0, 6).join('\n')) : cell(i); }).join('')}</tr>`;
  };
  const steps = current.rows.filter(r => r.a).map(r => r.a), scroll = $('side-all').scrollTop;
  $('side-all').innerHTML = `<table class="matrix"><thead><tr><th></th><th>Steps of ${esc(runs[state.a].name)}</th>${columns.map(({ i }) => `<th class="${i === state.b ? 'open' : ''}"><button data-run="${i}" title="${esc(runs[i].name)}">${i + 1}</button></th>`).join('')}</tr></thead><tbody>${more('')}${steps.map((s, k) =>
    `<tr${columns.some(({ byStep }) => byStep.has(s.item.id) && differs(byStep.get(s.item.id))) ? '' : ' class="same"'}><td class="no">${k + 1}</td><th title="${esc(s.title)}">${stepTitle(s)}</th>${columns.map(({ i, byStep }) => outcome(i, byStep.get(s.item.id))).join('')}</tr>${more(s.item.id)}`).join('')}</tbody></table>
    <p class="legend"><span><i class="cell differs">●</i> differs</span><span><i class="cell failed">✕</i> failed</span><span><i class="cell again">○</i> still different</span><span><i class="cell missing">−</i> not run</span><span><i class="cell extra">+1</i> extra step</span></p>`;
  $('side-all').scrollTop = scroll;
}

function showSide(side) {
  for (const x of document.querySelectorAll('#side-tabs .tab')) x.classList.toggle('active', x.dataset.side === side);
  for (const name of ['all', 'steps', 'runs']) $('side-' + name).hidden = name !== side;
  if (side === 'all') { renderMatrix(); showOpenCell(); }
}
const showOpenCell = () => $('side-all').querySelector('.cell.open')?.scrollIntoView({ block: 'nearest' });
function switchRun(delta) {
  const list = others();
  show(state.a, list[(list.indexOf(state.b) + delta + list.length) % list.length]);
}

function renderSummary() {
  const different = rows.filter(differs), first = different[0], button = $('verdict');
  button.disabled = !first;
  button.classList.toggle('same', !first);
  if (first) button.textContent = `First difference, step ${first.n}: ${first.reasons[0].text}`;
  else if (!rows.length) button.textContent = 'These traces have no steps to compare.';
  else button.textContent = state.screenshotsDone ? `No differences found in ${count(rows.length, 'step')}.` : 'No differences so far. Comparing screenshots…';
  renderPosition();
}

function renderPosition() {
  const different = rows.filter(differs), at = different.indexOf(state.row);
  $('position').textContent = !different.length ? 'No differences' : at >= 0 ? `Difference ${at + 1} of ${different.length}` : count(different.length, 'difference');
  $('btn-prev').disabled = !different.some(r => state.row && r.n < state.row.n);
  $('btn-next').disabled = !different.some(r => !state.row || r.n > state.row.n);
}

// ── Steps list ───────────────────────────────────────────────────────────────
const rowLabels = (r, label) => [...new Set([r.a, r.b].filter(Boolean).map(s => label(s.data)).filter(Boolean))].join(' ↔ ');
const rowStep = r => rowLabels(r, d => d.step);
const CHIPS = { failed: 'failed', step: 'step', result: 'result', network: 'network', console: 'console', dom: 'DOM', ui: 'UI' };
function chipsHtml(r) {
  const shown = new Map();
  for (const reason of r.reasons) if (!reason.minor && (!shown.has(reason.type) || counts(reason))) shown.set(reason.type, reason);
  return [...shown.values()].map(chipHtml).join('');
}
function chipHtml(reason) {
  const cls = reason.again || reason.minor ? ' again' : reason.only ? ' only-' + reason.only : reason.type === 'failed' ? ' failed' : '';
  return `<span class="chip${cls}">${reason.only ? 'only ' + reason.only.toUpperCase() : CHIPS[reason.type]}</span>`;
}
const stepTitle = s => s.kind === 'action' ? titleHtml(s.data) : esc(isDisplayed(s.data) ? 'Displayed' : s.title).replace('css selector=', '');

function rowHtml(r) {
  const s = r.b || r.a, mark = x => !x ? '<span>·</span>' : x.failed ? '<span class="failed">✕</span>' : '<span>✓</span>';
  const longer = r.a && r.b ? (r.b.end - r.b.start) - (r.a.end - r.a.start) : 0;
  const time = Math.abs(longer) >= 500 ? (longer > 0 ? '+' : '−') + fmtTime(Math.abs(longer)) : '';
  return `<span class="no">${r.n}</span><span class="outcomes" title="A ${r.a ? r.a.failed ? 'failed' : 'passed' : 'didn’t run this'} · B ${r.b ? r.b.failed ? 'failed' : 'passed' : 'didn’t run this'}">${mark(r.a)}${mark(r.b)}</span>
    <span class="action-title" title="${esc(s.title)}">${stepTitle(s)}</span><span class="marks">${r.rest ? '' : chipsHtml(r)}</span>
    ${time ? `<span class="action-time" title="${esc(`A ${fmtTime(r.a.end - r.a.start)} · B ${fmtTime(r.b.end - r.b.start)}`)}">${time}</span>` : ''}`;
}
const rowClass = r => 'action-item' + (differs(r) ? '' : ' same') + (r.rest || r.extra ? ' quiet' : '') + (r === state.row ? ' selected' : '') + (!r.b ? ' only-a' : !r.a ? ' only-b' : '')
  + ((r.b || r.a).failed ? ' failed' : '');

function visibleRows() {
  const q = lower($('search').value), only = $('only-different').checked;
  return rows.filter(r => (!only || differs(r) || r === state.row)
    && (!q || [r.a, r.b].some(s => s && (lower(s.title).includes(q) || lower(s.data.step).includes(q)))));
}
function renderList() {
  const list = $('action-list'), scroll = list.scrollTop;
  const shown = visibleRows();
  list.replaceChildren(...shown.flatMap((r, i) => {
    const step = rowStep(r);
    const heading = step && (!i || step !== rowStep(shown[i - 1])) ? [stepHeading(step)] : [];
    const div = document.createElement('div');
    div.dataset.n = r.n;
    div.className = rowClass(r);
    div.innerHTML = rowHtml(r);
    div.onclick = () => choose(r);
    if (!stopped || r !== stopped.row) return [...heading, div];
    const note = document.createElement('div');
    note.className = 'row-note';
    note.textContent = `${stopped.other.toUpperCase()} failed and stopped here. ${count(stopped.count, 'more step')} ran in ${stopped.side.toUpperCase()}:`;
    return [...heading, note, div];
  }));
  if (!shown.length) list.innerHTML = `<div class="row-note">${rows.length ? 'No steps match.' : 'No steps were recorded.'}</div>`;
  list.scrollTop = scroll;
}
function updateRow(r) {
  const div = document.querySelector(`.action-item[data-n="${r.n}"]`);
  if (div) { div.className = rowClass(r); div.innerHTML = rowHtml(r); }
  else if ($('only-different').checked) renderList();
  renderPosition();
}

function select(r) {
  if (!r) { renderDetails(); return; }
  const before = state.row;
  state.row = r;
  if (before) updateRow(before);
  if (!document.querySelector(`.action-item[data-n="${r.n}"]`)) renderList();
  updateRow(r);
  document.querySelector(`.action-item[data-n="${r.n}"]`)?.scrollIntoView({ block: 'nearest' });
  try { history.replaceState(null, '', '#' + new URLSearchParams({ ...(runs.length > 2 ? { a: state.a + 1, b: state.b + 1 } : {}), step: r.n })); } catch {}
  if (runs.length > 2 && !$('side-all').hidden) { renderMatrix(); showOpenCell(); }
  renderPages();
  renderDetails();
}
// A step that someone picked stays open when another run is shown.
function choose(r) { state.chosen = true; select(r); }
function stepBy(delta) {
  const shown = visibleRows(), i = shown.indexOf(state.row);
  if (shown.length) choose(shown[Math.max(0, Math.min(shown.length - 1, i + delta))]);
}
function jump(delta) {
  const different = rows.filter(differs), n = state.row ? state.row.n : 0;
  choose((delta > 0 ? different.find(r => r.n > n) : last(different.filter(r => r.n < n))) || state.row);
}

// ── Pages ────────────────────────────────────────────────────────────────────
let pageToken = 0;
const loaded = { a: null, b: null }; // promises, for the pages now in the panes
function renderPages() {
  const r = state.row, token = ++pageToken;
  $('panes').className = 'show-' + state.show;
  $('panes').hidden = state.mode === 'pixels';
  $('pixel-view').hidden = state.mode !== 'pixels';
  $('show-tabs').hidden = state.mode === 'pixels';
  $('outline-toggle').hidden = state.mode !== 'dom';
  $('pixel-note').textContent = '';
  for (const b of document.querySelectorAll('#mode-tabs button')) b.classList.toggle('active', b.dataset.mode === state.mode);
  for (const b of document.querySelectorAll('#show-tabs button')) b.classList.toggle('active', b.dataset.show === state.show);
  if (!r) return;
  if (state.mode === 'pixels') { renderPixels(r, token); return; }
  // Also outline differences on steps that weren't captured themselves, when both show the same page.
  const pageA = r.a && pageAt(A, r.a), pageB = r.b && pageAt(B, r.b);
  let marks = r.dom && r.dom.marks;
  if (!marks) {
    const from = rows.find(x => x.dom && x.a.page === pageA && x.b.page === pageB);
    marks = from && from.dom.marks;
  }
  renderPane('a', A, r.a, pageA, marks && marks.a, token);
  renderPane('b', B, r.b, pageB, marks && marks.b, token);
  const urls = [pageA && steady(pageA.frameUrl), pageB && steady(same.b(pageB.frameUrl))];
  for (const e of document.querySelectorAll('.pane-url')) e.classList.toggle('differs', !!(pageA && pageB) && urls[0] !== urls[1]);
}

function renderPane(side, t, step, page, marks, token) {
  loaded[side] = null;
  const pane = $('pane-' + side), find = s => pane.querySelector(s);
  const [wrap, frame, img, empty, dialog] = ['.frame-wrap', 'iframe', 'img', '.pane-empty', '.pane-dialog'].map(find);
  const show = (what, text) => {
    wrap.style.display = what === wrap ? 'block' : 'none';
    img.style.display = what === img ? 'block' : 'none';
    empty.style.display = what === empty ? 'flex' : 'none';
    empty.textContent = text || '';
  };
  find('.pane-url').textContent = find('.pane-url').title = page ? page.frameUrl : '';
  dialog.style.display = page && typeof page.dialog === 'string' ? 'block' : 'none';
  dialog.textContent = page && page.dialog;
  const captured = step && (state.mode === 'dom' ? step.page : step.shot);
  const owner = step && !captured && page && t.actionById.get(page.actionId);
  const when = !step ? '' : captured ? 'after this step' : owner ? `last captured after: ${owner.title}` : '';
  find('.pane-when').textContent = find('.pane-when').title = when;
  if (!step) { show(empty, `${side.toUpperCase()} didn’t run this step.`); return; }
  if (state.mode === 'screenshot') {
    const shot = shotAt(t, step);
    if (!shot || !shot.resourcePath) { show(empty, 'No screenshot'); return; }
    img.src = shot.resourcePath;
    show(img);
    return;
  }
  if (!page || !page.compactDomTree) { show(empty, page ? 'DOM capture failed for this snapshot' : 'No snapshot was captured yet.'); return; }
  show(wrap);
  let ready;
  loaded[side] = new Promise(done => { ready = done; });
  frame.onload = () => {
    if (token !== pageToken) { ready(); return; }
    const doc = frame.contentDocument;
    // Without the viewer's highlight on the element the step used: it's blue, like B.
    try { restoreState(doc, page, t.bodies, t.actionById.get(page.actionId),
        { onRoot: root => state.outline && outline(root, side), highlight: false }); } catch (e) { console.warn('snapshot restore failed', e); }
    doc.addEventListener('keydown', onKey);
    for (const event of ['pointerdown', 'wheel', 'keydown']) doc.addEventListener(event, touch, { capture: true, passive: true });
    // Each page starts where its run had scrolled to.
    const { scrollX, scrollY } = doc.defaultView;
    moved[side] = scrollX || scrollY ? { x: scrollX, y: scrollY } : null;
    doc.addEventListener('scroll', e => { if (e.target === doc) scrollOther(side, doc.defaultView); }, true);
    ready();
  };
  frame.srcdoc = buildHtml(page, t.bodies, marks);
  layoutPanes();
}

const PAINT = { a: '#d9730d', b: '#0b7bdc' };
function outline(root, side) {
  root.querySelectorAll('[__st_diff__]').forEach(e => {
    e.style.outline = `2px solid ${PAINT[side]}`;
    e.style.outlineOffset = '1px';
    e.style.boxShadow = `inset 0 0 0 9999px ${PAINT[side]}26`;
  });
}

const frameOf = side => document.querySelector(`#pane-${side} iframe`);
// Where this page itself scrolled a pane to. The event for that comes later and must not scroll the
// other pane in turn: the shorter page would pull the longer one back from its end.
const moved = { a: null, b: null };
function scrollOther(side, win) {
  const own = moved[side];
  moved[side] = null;
  if (own && Math.abs(own.x - win.scrollX) < 1 && Math.abs(own.y - win.scrollY) < 1) return;
  const to = side === 'a' ? 'b' : 'a', other = frameOf(to).contentWindow;
  if (!other) return;
  const { scrollX, scrollY } = other;
  other.scrollTo({ left: win.scrollX, top: win.scrollY, behavior: 'instant' });
  if (other.scrollX !== scrollX || other.scrollY !== scrollY) moved[to] = { x: other.scrollX, y: other.scrollY };
}

// Scrolls both pages to a difference and lets it flash.
async function reveal(on) {
  const hidden = state.show !== 'both' && on[state.show] === undefined;
  if (hidden) state.show = 'both';
  if (hidden || state.mode !== 'dom') { state.mode = 'dom'; renderPages(); }
  const token = pageToken;
  await Promise.all([loaded.a, loaded.b]);
  if (token !== pageToken) return;
  for (const side of ['a', 'b']) {
    if (on[side] === undefined) continue;
    const win = frameOf(side).contentWindow, doc = win && win.document;
    const find = root => root.querySelector(`[__st_diff__="${on[side]}"]`) || [...root.querySelectorAll('*')].filter(e => e.shadowRoot).map(e => find(e.shadowRoot)).find(Boolean);
    const e = doc && find(doc);
    if (!e) continue;
    const box = e.getBoundingClientRect();
    if (box.top < 0 || box.bottom > win.innerHeight) win.scrollTo({ top: win.scrollY + box.top - win.innerHeight / 3, behavior: 'instant' });
    e.animate(['10px', '2px'].map(width => ({ outline: `${width} solid ${PAINT[side]}` })), { duration: 500, iterations: 2 });
  }
}

function layoutPanes() {
  for (const [side, t] of [['a', A], ['b', B]]) {
    const step = state.row && state.row[side], page = step && pageAt(t, step);
    if (!page) continue;
    const pane = $('pane-' + side), stage = pane.querySelector('.stage'), wrap = pane.querySelector('.frame-wrap'), frame = pane.querySelector('iframe');
    const { width, height } = page.viewport, pad = 8;
    const scale = Math.max(0.05, Math.min((stage.clientWidth - pad * 2) / width, (stage.clientHeight - pad * 2) / height, 1));
    frame.style.width = width + 'px';
    frame.style.height = height + 'px';
    wrap.style.transform = `scale(${scale})`;
    wrap.style.left = Math.max(pad, (stage.clientWidth - width * scale) / 2) + 'px';
    wrap.style.top = Math.max(pad, (stage.clientHeight - height * scale) / 2) + 'px';
  }
}

async function renderPixels(r, token) {
  const canvas = $('pixel-view').querySelector('canvas'), empty = $('pixel-view').querySelector('.pane-empty');
  const show = text => { canvas.style.display = text ? 'none' : 'block'; empty.style.display = text ? 'flex' : 'none'; empty.textContent = text || ''; };
  const shotA = r.a && shotAt(A, r.a), shotB = r.b && shotAt(B, r.b);
  if (!shotA || !shotB || !shotA.resourcePath || !shotB.resourcePath) { show(!r.a || !r.b ? 'Only one run has this step, so there is nothing to compare.' : 'There is no screenshot of both runs.'); return; }
  try {
    const drawn = document.createElement('canvas');
    const result = await comparePixels(shotA, shotB, cssWidthOf(B), drawn);
    if (token !== pageToken) return;
    canvas.width = drawn.width; canvas.height = drawn.height;
    canvas.getContext('2d').drawImage(drawn, 0, 0);
    show('');
    $('pixel-note').textContent = !result.changed ? 'The screenshots are the same.'
      : `${percentText(result.percent)} of the pixels differ, marked in pink over B` + (result.sizes ? ` · sizes ${result.sizes.join(' → ')}` : '')
        + (r.a.shot && r.b.shot ? '' : ' · last screenshots taken before this step ended');
  } catch { if (token === pageToken) show('The screenshots can’t be read.'); }
}

// ── Details ──────────────────────────────────────────────────────────────────
function renderDetails() {
  const r = state.row, content = $('detail-content');
  const errors = [A, B].map(errorList);
  const badges = r ? {
    step: r.reasons.filter(counts).length,
    dom: r.dom ? r.dom.fresh || r.dom.total : 0,
    network: r.requests.filter(p => p.differs).length,
    console: r.messages.filter(p => p.differs).length,
    errors: errors[0].length + errors[1].length,
  } : {};
  for (const t of document.querySelectorAll('#detail-tabs .tab')) {
    t.dataset.label = t.dataset.label || t.textContent;
    t.classList.toggle('active', t.dataset.tab === state.tab);
    const n = badges[t.dataset.tab], quiet = t.dataset.tab === 'dom' && r && r.dom && !r.dom.fresh || t.dataset.tab === 'errors';
    t.innerHTML = esc(t.dataset.label) + (n ? ` <span class="badge${quiet ? ' again' : ''}">${n}</span>` : '');
  }
  if (!r) { content.innerHTML = '<div class="no-data">Nothing to compare</div>'; return; }
  content.innerHTML = state.tab === 'step' ? stepTab(r) : state.tab === 'dom' ? domTab(r) : state.tab === 'network' ? networkTab(r)
    : state.tab === 'console' ? consoleTab(r) : errorsTab(errors);
  wireDetails(r);
}

const pairRow = (name, a, b, differ) => a == null && b == null || a === '' && b === '' ? ''
  : `<tr class="${differ ? 'differs' : ''}"><td>${esc(name)}</td><td class="a">${esc(a ?? '—')}</td><td class="b">${esc(b ?? '—')}</td></tr>`;
const pairTable = (html, first = '130px') => `<table class="pairs"><colgroup><col style="width:${first}"><col><col></colgroup><thead><tr><th></th><th class="a">A</th><th class="b">B</th></tr></thead><tbody>${html}</tbody></table>`;

function stepTab(r) {
  const of = f => [r.a && f(r.a), r.b && f(r.b)];
  const differ = ([a, b]) => !!(r.a && r.b) && tidy('a', a) !== tidy('b', b);
  const line = (name, f, compare = true) => { const v = of(f); return pairRow(name, v[0], v[1], compare && differ(v)); };
  const source = s => s.data.sourceFile ? `${s.data.sourceFile.split(/[/\\]/).pop()}:${s.data.sourceLine}${s.data.sourceMember ? ` (${s.data.sourceMember})` : ''}` : null;
  const list = r.reasons.length ? `<ul class="reasons">${r.reasons.map((x, i) => `<li><button data-reason="${i}">${chipHtml(x)}<span class="words${counts(x) ? '' : ' quiet-text'}">${esc(x.text)}</span></button></li>`).join('')}</ul>`
    : '<div class="no-data">No differences at this step.</div>';
  const results = r.a && r.b ? resultPairs(r) : (r.a || r.b).results.map(c => ({ name: commandName(c), [r.a ? 'a' : 'b']: c.error ?? c.result }));
  return list + pairTable(line('Step', s => isDisplayed(s.data) ? 'Is the element displayed?' : s.title)
    + line('Group', s => s.data.step, false)
    + line('Outcome', s => s.failed ? 'failed' : 'passed')
    + (of(s => s.failed).some(Boolean) ? line('Error', s => s.failed ? errorText(s.error) || 'no message' : null) : '')
    + line('Took', s => fmtTime(s.end - s.start) + (s.tries.length > 1 ? `, ${s.tries.length} attempts` : ''), false)
    + results.filter(x => (x.a ?? x.b) !== 'element').map(x => pairRow(x.name, x.a, x.b, x.differs)).join('')
    + line('Page', s => { const p = pageAt(s.side === 'a' ? A : B, s); return p ? p.frameUrl : null; })
    + line('Dialog', s => typeof s.data.afterDialog === 'string' ? s.data.afterDialog || '(no text)' : null)
    + line('Source', source, false));
}

function domTab(r) {
  if (!r.dom) {
    const why = !r.a || !r.b ? 'Only one run has this step.' : 'No DOM was captured in both runs at this step, so there is nothing to compare. By default only steps that can change the page are captured.';
    return `<div class="no-data">${why}</div>`;
  }
  if (r.dom.otherPage) return `<div class="no-data">The runs are on different pages here, so their DOM isn’t compared.</div>${pairTable(pairRow('Page', r.dom.otherPage[0], r.dom.otherPage[1], true))}`;
  if (!r.dom.changes.length) return '<div class="no-data">The DOM is the same.</div>';
  const cut = s => s.length > 400 ? s.slice(0, 400) + '…' : s;
  const what = c => {
    const was = c.before === undefined ? '' : `<span class="was">${esc(cut(c.before) || '(empty)')}</span>`, now = c.after === undefined ? '' : `<span class="now">${esc(cut(c.after) || '(empty)')}</span>`;
    if (c.kind === 'added' || c.kind === 'removed') return `only in ${c.kind === 'removed' ? 'A' : 'B'} ${c.before || c.after ? was + now : ''}`;
    return `${was || '<span class="quiet-text">not there</span>'} → ${now || '<span class="quiet-text">not there</span>'}`;
  };
  const row = c => `<button class="change" data-change="${c.id}"><span class="chip${c.kind === 'removed' ? ' only-a' : c.kind === 'added' ? ' only-b' : ''}">${esc(c.kind)}</span>
    <span class="where">${esc(c.where)}${c.name ? ` <span class="quiet-text">${esc(c.name)}</span>` : ''}</span><span class="what">${what(c)}</span></button>`;
  const fresh = r.dom.changes.filter(c => !c.again), again = r.dom.changes.filter(c => c.again);
  return fresh.map(row).join('') + (again.length ? `<div class="detail-label">Already different at an earlier step</div>${again.map(row).join('')}` : '')
    + (r.dom.changes.length >= MAX_CHANGES ? `<div class="no-data">Only the first ${MAX_CHANGES} differences are listed.</div>` : '');
}

const option = (id, text, on) => `<label><input type="checkbox" id="${id}" ${on ? 'checked' : ''}> ${text}</label>`;
function networkTab(r) {
  const list = (state.allNetwork ? requests : r.requests).filter(p => !state.onlyRequests || p.diffs.length);
  const bar = `<div class="tab-toolbar">${option('opt-all-network', 'whole test', state.allNetwork)}${option('opt-only-requests', 'only differences', state.onlyRequests)}</div>`;
  if (!hasNetwork)
    return bar + `<div class="no-data">${!A.network.length && !B.network.length ? 'Neither trace has' : `${A.network.length ? 'B' : 'A'} has no`} network requests recorded. They need Chrome or Edge.</div>`;
  if (!list.length) return bar + `<div class="no-data">${state.onlyRequests ? 'No requests differ.' : 'No requests at this step.'}</div>`;
  const time = n => n ? Math.round(netTime(n)) + ' ms' : '—', size = n => n ? n.fromCache ? 'cache' : fmtBytes(n.response.bodySize || 0) : '—', status = n => n ? statusOf(n) : '—';
  return bar + `<table class="pairs net-table"><colgroup><col><col style="width:62px"><col style="width:70px"><col style="width:70px"><col style="width:72px"><col style="width:72px"><col style="width:72px"><col style="width:72px"><col style="width:32%"></colgroup>
    <thead><tr><th>Request</th><th>Method</th><th class="a">A</th><th class="b">B</th><th class="a">A time</th><th class="b">B time</th><th class="a">A size</th><th class="b">B size</th><th>Difference</th></tr></thead><tbody>`
    + list.map(p => {
      const n = p.b || p.a;
      return `<tr data-request="${requests.indexOf(p)}" class="${p.differs ? 'differs' : ''}${[p.a, p.b].some(x => x && failedRequest(x)) ? ' bad' : ''}"><td title="${esc(n.url)}">${esc(fileOf(n.url))}</td><td>${esc(n.method)}</td>
        <td class="a">${esc(status(p.a))}</td><td class="b">${esc(status(p.b))}</td><td>${time(p.a)}</td><td>${time(p.b)}</td><td>${size(p.a)}</td><td>${size(p.b)}</td>
        <td class="why">${p.diffs.map(d => `<span class="${d.minor ? 'quiet-text' : ''}">${esc(d.text)}</span>`).join(' · ')}</td></tr>`;
    }).join('') + '</tbody></table>';
}
function requestDetails({ a, b }) {
  const of = f => [a && f(a), b && f(b)];
  const line = (name, f) => { const v = of(f); return pairRow(name, v[0], v[1], !!(a && b) && tidy('a', v[0]) !== tidy('b', v[1])); };
  const headers = part => {
    const maps = [a, b].map(n => new Map(Object.entries(n && n[part].headers || {}).map(([k, v]) => [lower(k), v])));
    return [...new Set([...maps[0].keys(), ...maps[1].keys()])].sort().map(k => pairRow(k, maps[0].get(k), maps[1].get(k), !!(a && b) && tidy('a', maps[0].get(k)) !== tidy('b', maps[1].get(k)))).join('');
  };
  return pairTable(line('URL', n => n.url) + line('Status', n => `${n.status} ${n.statusText || ''}`.trim()) + line('Failure', n => n.failureText) + line('Sent data', n => n.request.postData), '160px')
    + '<div class="detail-label">Response headers</div>' + pairTable(headers('response'), '160px')
    + '<div class="detail-label">Request headers</div>' + pairTable(headers('request'), '160px');
}

function consoleTab(r) {
  const list = state.allConsole ? messages : r.messages;
  return `<div class="tab-toolbar">${option('opt-all-console', 'whole test', state.allConsole)}</div>`
    + (list.length ? `<div class="lines">${list.map(p => {
      const m = p.b || p.a, where = p.a && p.b ? '<span class="quiet-text">both</span>' : `<span class="chip only-${p.a ? 'a' : 'b'}">only ${p.a ? 'A' : 'B'}</span>`;
      return `<div class="line"><span>${where}</span><span class="console-level level-${esc(m.level)}">${esc(m.level)}</span><span class="console-text">${p.numbers ? `<span class="was">${esc(p.a.text)}</span> → <span class="now">${esc(p.b.text)}</span>` : esc(m.text)}</span></div>`;
    }).join('')}</div>` : '<div class="no-data">No console messages</div>');
}

function errorsTab(errors) {
  const column = (list, side) => `<div class="${side}"><h3>${side.toUpperCase()}</h3>${list.length ? list.map(e => {
    const row = e.item && rowOf(side, e.item.id, e.item.start);
    return `${row ? `<div class="error-where" data-row="${row.n}">Step ${row.n} · ${esc(e.item.title)}${e.attempts > 1 ? ` · failed ${e.attempts} times` : ''}</div>` : ''}
      <div class="error-block"><div class="error-type">${esc(e.type)}</div>${e.message ? `<div class="error-msg">${esc(errorText(e.message))}</div>` : ''}${e.stack ? `<div class="error-stack">${esc(e.stack)}</div>` : ''}</div>`;
  }).join('') : '<div class="no-data">No errors</div>'}</div>`;
  return `<div class="two">${column(errors[0], 'a')}${column(errors[1], 'b')}</div>`;
}

function wireDetails(r) {
  const content = $('detail-content');
  const bind = (id, key) => { if ($(id)) $(id).onchange = e => { state[key] = e.target.checked; renderDetails(); }; };
  bind('opt-all-network', 'allNetwork');
  bind('opt-only-requests', 'onlyRequests');
  bind('opt-all-console', 'allConsole');
  content.querySelectorAll('[data-reason]').forEach(b => b.onclick = () => {
    const reason = r.reasons[b.dataset.reason];
    if (reason.tab === 'ui') { state.mode = 'pixels'; renderPages(); return; }
    if (reason.change) reveal(reason.change);
    if (reason.tab !== 'step') { state.tab = reason.tab; renderDetails(); }
  });
  content.querySelectorAll('[data-change]').forEach(b => b.onclick = () => reveal(r.dom.changes[b.dataset.change].on));
  content.querySelectorAll('[data-row]').forEach(e => e.onclick = () => choose(rows[e.dataset.row - 1]));
  content.querySelectorAll('[data-request]').forEach(tr => tr.onclick = () => {
    const next = tr.nextElementSibling;
    if (next && next.classList.contains('more')) { next.remove(); return; }
    const more = document.createElement('tr');
    more.className = 'more';
    more.innerHTML = `<td colspan="9">${requestDetails(requests[tr.dataset.request])}</td>`;
    tr.after(more);
  });
}

function renderRuns() {
  const a = A.meta, b = B.meta;
  const line = (name, f, compare = true) => { const x = f(a), y = f(b); return pairRow(name, x, y, compare && String(x ?? '') !== String(y ?? '')); };
  const size = v => v ? `${v.width}×${v.height}` : '', totals = (name, f) => pairRow(name, f(A), f(B), f(A) !== f(B));
  $('side-runs').innerHTML = pairTable(line('Test', testName) + line('Class', m => m.suiteName) + line('Status', m => lower(m.status))
    + line('Run', m => m.traceId ? m.runId : '', false) + line('Started', whenOf, false) + pairRow('Took', fmtTime(A.bounds.max - A.bounds.min), fmtTime(B.bounds.max - B.bounds.min))
    + line('Browser', m => [m.browserName, m.browserVersion].filter(Boolean).join(' ')) + line('Viewport', m => size(m.viewport)) + line('Scale factor', m => m.deviceScaleFactor)
    + line('Platform', m => m.os || m.platform) + line('Framework', m => m.frameworkName) + line('Selenium', m => m.seleniumVersion) + line('Detail', m => m.traceDetail)
    + totals('Actions', t => t.actions.length) + totals('Requests', t => t.network.length) + totals('Console', t => t.consoleMsgs.length)
    + sites.map(s => pairRow('Address', s.a, s.b)).join(''), '80px')
    + (sites.length ? '<p class="no-data">The addresses differ and are treated as the same site.</p>' : '');
}

// Once someone uses the page, it no longer moves to another step by itself.
const touch = () => { state.touched = true; };

// ── Controls ─────────────────────────────────────────────────────────────────
function onKey(e) {
  if (['INPUT', 'TEXTAREA', 'SELECT'].includes(e.target && e.target.tagName) && e.target.type !== 'checkbox' || e.ctrlKey || e.altKey || e.metaKey) return;
  const show = { 1: 'a', 2: 'b', 3: 'both' }[e.key];
  if (show) { state.show = show; renderPages(); }
  else if (e.key === 'ArrowDown') stepBy(1);
  else if (e.key === 'ArrowUp') stepBy(-1);
  else if (e.shiftKey && runs.length > 2 && /^Arrow(Left|Right)$/.test(e.key)) switchRun(e.key === 'ArrowRight' ? 1 : -1);
  else if (e.key === 'ArrowRight') jump(1);
  else if (e.key === 'ArrowLeft') jump(-1);
  else return;
  e.preventDefault();
}

function wire() {
  document.addEventListener('keydown', onKey);
  for (const event of ['click', 'input', 'keydown']) document.addEventListener(event, touch, true);
  window.addEventListener('resize', layoutPanes);
  wireThemeButton($('btn-theme'));
  wireSplitters(layoutPanes);
  $('btn-prev').onclick = () => jump(-1);
  $('btn-next').onclick = () => jump(1);
  $('verdict').onclick = () => { state.tab = 'step'; choose(rows.find(differs)); };
  $('search').oninput = $('only-different').onchange = renderList;
  $('outline').onchange = e => { state.outline = e.target.checked; renderPages(); };
  for (const b of document.querySelectorAll('#mode-tabs button')) b.onclick = () => { state.mode = b.dataset.mode; renderPages(); };
  for (const b of document.querySelectorAll('#show-tabs button')) b.onclick = () => { state.show = b.dataset.show; renderPages(); };
  for (const b of document.querySelectorAll('#detail-tabs .tab')) b.onclick = () => { state.tab = b.dataset.tab; renderDetails(); };
  for (const b of document.querySelectorAll('#side-tabs .tab')) b.onclick = () => showSide(b.dataset.side);
  $('baseline').onchange = e => { const a = Number(e.target.value); e.target.blur(); show(a, a === state.b ? state.a : state.b); };
  $('run-tabs').onclick = e => { const b = e.target.closest('[data-run]'); if (b) show(state.a, Number(b.dataset.run)); };
  $('side-all').onclick = e => {
    const b = e.target.closest('[data-run]');
    if (!b) return;
    if (b.dataset.n) state.chosen = true;
    show(state.a, Number(b.dataset.run), Number(b.dataset.n));
  };
}

init();
