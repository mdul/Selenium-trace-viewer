// The page for one trace. trace.js comes before it in the same script.

const model = loadTrace(readJson('trace-data'), readJson('trace-resources'));
const { actions, captured, snapshots, screenshots, network, commands, actionById, snapshotById, consoleMsgs, items, bounds, bodies } = model;
const itemForCommand = c => c.actionId ? items.find(i => i.id === c.actionId) : items.find(i => i.id === c.commandId);

// ── State ────────────────────────────────────────────────────────────────────
const state = {
  time: bounds.min,
  item: null,
  snap: null,
  phase: 'action',
  mode: 'dom',
  tab: 'call',
  picking: false,
  playing: false,
  speed: 1,
  showCommands: true,
  showInternal: false,
  allNetwork: false,
  allConsole: false,
  domSearch: '',
};
const $ = id => document.getElementById(id);

// ── Init ─────────────────────────────────────────────────────────────────────
function init() {
  const meta = model.meta;
  const name = [meta.testName || 'Trace', meta.recordingName].filter(Boolean).join(' › ');
  const testName = meta.testId && meta.testId !== meta.testName ? `${meta.testId} · ${name}` : name;
  document.title = testName;
  $('test-name').textContent = testName;
  $('test-name').title = [meta.suiteName, meta.testName].filter(Boolean).join('.');
  const st = lower(meta.status) || 'unknown';
  $('status-badge').textContent = st;
  $('status-badge').className = 'status-' + st;
  $('status-badge').title = st + (meta.testErrorMessage ? ': ' + meta.testErrorMessage : '');
  $('counts').textContent = [
    [meta.browserName, (meta.browserVersion || '').split('.')[0]].filter(Boolean).join(' '),
    meta.frameworkName,
    fmtTime(bounds.max - bounds.min),
  ].filter(Boolean).join(' · ');

  // A failed trace opens on what went wrong.
  if (st === 'failed' && errorList(model).length) state.tab = 'errors';

  renderActionList();
  renderMetadata();
  wireSplitters(layoutFrame, () => { renderTimeline(); updatePlayhead(); });
  renderTimeline();
  wireTimeline();
  wireControls();
  wireTraceJumps($('jump-to'), items.map(({ data }) => ({
    step: data.step, bookmark: data.category === 'Bookmark' && data.title
  })), i => {
    stop();
    $('search').value = '';
    if (items[i].kind === 'cmd') state.showCommands = $('show-commands').checked = true;
    renderActionList();
    selectItem(items[i]);
    markSelectedItem(true);
  });
  window.addEventListener('resize', () => { renderTimeline(); layoutFrame(); updatePlayhead(); });
  document.addEventListener('keydown', onKey);

  // Deep link: index.html#call-0007, optionally #call-0007/before|action|after.
  const [hashId, hashPhase] = decodeURIComponent(location.hash.slice(1)).split('/');
  if (['before', 'action', 'after'].includes(hashPhase)) state.phase = hashPhase;
  const first = items.find(i => i.id === hashId) || items.find(i => i.kind === 'action') || items[0];
  if (first) selectItem(first); else renderDetails();
}

// ── Navigation in time ───────────────────────────────────────────────────────
function snapshotAt(t) {
  let found = null;
  for (const s of snapshots) { if (s.timestamp <= t) found = s; else break; }
  return found || snapshots[0] || null;
}
function screenshotAt(t) {
  let found = null;
  for (const s of screenshots) { if (s.timestamp <= t) found = s; else break; }
  return found || screenshots[0] || null;
}
function itemAt(t) {
  let found = null;
  for (const i of items) { if (i.start <= t) found = i; else break; }
  return found || items[0] || null;
}
function phaseSnapshot(action, phase) {
  const id = phase === 'before' ? action.beforeSnapshotId
    : phase === 'after' ? action.afterSnapshotId
    : (action.inputSnapshotId || action.afterSnapshotId);
  return id ? snapshotById.get(id) : null;
}
function phaseOf(snap) {
  if (!snap) return null;
  const p = lower(snap.phase);
  return p === 'input' ? 'action' : p === 'failure' ? 'after' : p;
}

// Moves the playhead; the item and snapshot follow unless given explicitly.
function seek(t, opts = {}) {
  state.time = Math.max(bounds.min, Math.min(bounds.max, t));
  updatePlayhead();
  const item = opts.item || itemAt(state.time);
  if (item !== state.item) {
    state.item = item;
    markSelectedItem(!state.playing || opts.reveal);
    renderDetails();
    renderTimelineSelection();
  }
  const snap = opts.snap || snapshotAt(state.time);
  if (snap !== state.snap || opts.forceRender) showSnapshot(snap);
  else updateSnapshotChrome();
  markCurrentCommand();
}

function selectItem(item) {
  if (!item) return;
  if (item.kind === 'action') {
    const snap = phaseSnapshot(item.data, state.phase) || phaseSnapshot(item.data, 'after') || phaseSnapshot(item.data, 'before');
    seek(snap ? snap.timestamp : item.start, { item, snap, reveal: true });
  } else {
    seek(item.start, { item, reveal: true });
  }
}

function stepSnapshot(delta) {
  stop();
  if (!snapshots.length) return;
  const idx = state.snap ? snapshots.indexOf(state.snap) : -1;
  const next = snapshots[Math.max(0, Math.min(snapshots.length - 1, idx + delta))];
  const owner = items.find(i => i.id === next.actionId);
  seek(next.timestamp, { snap: next, item: owner, reveal: true });
}

function stepItem(delta) {
  stop();
  const visible = visibleItems();
  if (!visible.length) return;
  const idx = visible.indexOf(state.item);
  selectItem(visible[Math.max(0, Math.min(visible.length - 1, idx + delta))]);
}

// ── Playback ─────────────────────────────────────────────────────────────────
let rafId = 0;
function play() {
  if (state.playing) return;
  if (state.time >= bounds.max - 1) seek(bounds.min);
  state.playing = true;
  $('btn-play').textContent = '⏸';
  let last = performance.now();
  const tick = now => {
    if (!state.playing) return;
    const t = state.time + (now - last) * state.speed;
    last = now;
    seek(t);
    if (t >= bounds.max) { stop(); return; }
    rafId = requestAnimationFrame(tick);
  };
  rafId = requestAnimationFrame(tick);
}
function stop() {
  if (!state.playing) return;
  state.playing = false;
  cancelAnimationFrame(rafId);
  $('btn-play').textContent = '▶';
  markSelectedItem(true);
}

function onKey(e) {
  const tag = (e.target && e.target.tagName) || '';
  if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return;
  switch (e.key) {
    case 'ArrowLeft': stepSnapshot(-1); break;
    case 'ArrowRight': stepSnapshot(1); break;
    case 'ArrowUp': stepItem(-1); break;
    case 'ArrowDown': stepItem(1); break;
    case 'Home': stop(); seek(bounds.min); break;
    case 'End': stop(); seek(bounds.max); break;
    case ' ': state.playing ? stop() : play(); break;
    case 'Escape': setPicking(false); break;
    default: return;
  }
  e.preventDefault();
}

function wireControls() {
  $('btn-first').onclick = () => { stop(); if (snapshots[0]) stepSnapshot(-snapshots.length); };
  $('btn-prev').onclick = () => stepSnapshot(-1);
  $('btn-play').onclick = () => state.playing ? stop() : play();
  $('btn-next').onclick = () => stepSnapshot(1);
  $('btn-last').onclick = () => { stop(); if (snapshots.length) stepSnapshot(snapshots.length); };
  $('speed').onchange = e => { state.speed = +e.target.value; };
  $('search').oninput = () => renderActionList();
  $('show-commands').onchange = e => { state.showCommands = e.target.checked; renderActionList(); };
  $('btn-pick').onclick = () => setPicking(!state.picking);
  $('btn-copy-locator').onclick = () => {
    const text = $('locator-text').textContent;
    navigator.clipboard?.writeText(text).catch(() => {});
    $('btn-copy-locator').textContent = 'Copied';
    setTimeout(() => $('btn-copy-locator').textContent = 'Copy', 1000);
  };
  // Not inline: the page's security policy blocks inline handlers.
  $('dom-content').onclick = e => { if (e.target.classList.contains('dom-toggle')) toggleDomNode(e.target); };
  $('dom-search').oninput = e => { state.domSearch = lower(e.target.value); if (state.mode === 'tree') renderTree(); };
  document.querySelectorAll('#phase-tabs button').forEach(b => b.onclick = () => {
    stop();
    state.phase = b.dataset.phase;
    if (state.item && state.item.kind === 'action') {
      const snap = phaseSnapshot(state.item.data, state.phase);
      if (snap) seek(snap.timestamp, { item: state.item, snap });
    }
  });
  document.querySelectorAll('#mode-tabs button').forEach(b => b.onclick = () => {
    state.mode = b.dataset.mode;
    if (state.mode !== 'dom') setPicking(false);
    showSnapshot(state.snap);
  });
  document.querySelectorAll('.dtab').forEach(t => {
    t.dataset.label = t.textContent.trim();
    t.onclick = () => { state.tab = t.dataset.tab; renderDetails(); };
  });
  document.querySelectorAll('#side-tabs .tab').forEach(t => t.onclick = () => {
    document.querySelectorAll('#side-tabs .tab').forEach(x => x.classList.toggle('active', x === t));
    $('side-actions').hidden = t.dataset.side !== 'actions';
    $('side-metadata').hidden = t.dataset.side !== 'metadata';
  });
  wireThemeButton($('btn-theme'));
}

function renderMetadata() {
  const m = model.meta;
  const when = v => { const d = v && new Date(v); return d && !isNaN(d) ? d.toLocaleString() : ''; };
  let html = '<div class="detail-label">Test</div>'
    + (m.testId ? kv('Test ID', m.testId) : '') + kv('Name', m.testName) + kv('Class', m.suiteName) + (m.recordingName ? kv('Recorded piece', m.recordingName) : '') + kv('Framework', m.frameworkName) + kv('Status', m.status)
    + kv('Started', when(m.startedAtUtc)) + kv('Duration', fmtTime(bounds.max - bounds.min))
    + (m.traceId ? kv('Run', m.runId) : ''); // older traces have no run: their runId is the trace's own
  if (m.testErrorMessage) html += `<div class="error-block" style="margin-top:8px"><div class="error-msg">${esc(m.testErrorMessage)}</div></div>`;
  html += '<div class="detail-label">Browser</div>'
    + kv('Browser', [m.browserName, m.browserVersion].filter(Boolean).join(' '))
    + kv('Viewport', m.viewport ? `${m.viewport.width}×${m.viewport.height}` : '')
    + kv('Scale factor', m.deviceScaleFactor) + kv('User agent', m.userAgent)
    + kv('Platform', m.os || m.platform) + kv('Selenium', m.seleniumVersion);
  html += '<div class="detail-label">Trace</div>'
    + kv('Detail', m.traceDetail) + kv('Actions', actions.length) + kv('WebDriver commands', commands.length)
    + kv('Snapshots', captured.length) + kv('Screenshots', screenshots.length)
    + kv('Requests', network.length) + kv('Console messages', consoleMsgs.length);
  $('side-metadata').innerHTML = html;
}

// ── Action list ──────────────────────────────────────────────────────────────
function visibleItems() {
  const q = lower($('search').value);
  return items.filter(i => (state.showCommands || i.kind === 'action')
    && (!q || lower(i.title).includes(q) || lower(i.data.step).includes(q)
      || lower(i.data.seleniumCommandName || i.data.name).includes(q) || lower(i.data.displaySelector).includes(q)));
}

function renderActionList() {
  const list = $('action-list');
  list.innerHTML = '';
  let step;
  for (const item of visibleItems()) {
    if (item.data.step && item.data.step !== step) list.appendChild(stepHeading(item.data.step));
    step = item.data.step;
    const div = document.createElement('div');
    div.className = 'action-item' + (item.kind === 'cmd' ? ' command' : '') + (item === state.item ? ' selected' : '');
    div.dataset.id = item.id;
    if (item.failed) div.classList.add('failed');
    const duration = fmtTime(item.end - item.start);
    if (item.kind === 'action') {
      const a = item.data;
      div.title = `${a.title}\n${a.seleniumCommandName || ''} · started at ${fmtTime(item.start - bounds.min)}`;
      div.innerHTML = `<span class="action-icon${item.failed ? ' failed' : ''}">${item.failed ? '✕' : ''}</span>
        <span class="action-title">${titleHtml(a)}</span>
        <span class="action-time">${duration}</span>`;
    } else {
      div.title = `${item.title}\nWebDriver command sent outside a traced action`;
      div.innerHTML = `<span class="action-icon${item.failed ? ' failed' : ' cmd'}">${item.failed ? '✕' : '·'}</span>
        <span class="action-title">${esc(item.title)}</span>
        <span class="action-time">${duration}</span>`;
    }
    div.onclick = () => { stop(); selectItem(item); };
    list.appendChild(div);
  }
}

function markSelectedItem(reveal) {
  document.querySelectorAll('.action-item').forEach(el => {
    const on = state.item && el.dataset.id === state.item.id;
    el.classList.toggle('selected', on);
    if (on && reveal) el.scrollIntoView({ block: 'nearest' });
  });
}

// ── Timeline ─────────────────────────────────────────────────────────────────
const track = $('tl-track');
const trackWidth = () => track.clientWidth;
const xOf = t => (t - bounds.min) / (bounds.max - bounds.min) * trackWidth();
const tOf = x => bounds.min + x / Math.max(1, trackWidth()) * (bounds.max - bounds.min);

function renderTimeline() {
  const W = trackWidth();
  // Ticks
  const span = bounds.max - bounds.min;
  const steps = [10, 25, 50, 100, 250, 500, 1000, 2000, 5000, 10000, 30000, 60000];
  const step = steps.find(s => span / s <= W / 90) || 60000;
  let html = '';
  for (let t = 0; t <= span; t += step)
    html += `<div class="tl-tick" style="left:${xOf(bounds.min + t)}px"><span>${fmtTime(t)}</span></div>`;
  $('tl-grid').innerHTML = html;

  // Film strip: one tile per slot, showing the screenshot current at the slot's middle.
  const film = $('tl-film');
  film.innerHTML = '';
  if (screenshots.length) {
    const h = film.clientHeight || 46;
    const tileW = Math.round(h * 16 / 9);
    for (let x = 0; x < W; x += tileW) {
      const ss = screenshotAt(tOf(x + tileW / 2));
      const img = document.createElement('img');
      img.src = ss.resourcePath;
      img.style.width = tileW + 'px';
      img.loading = 'lazy';
      film.appendChild(img);
    }
  }

  const bar = (start, end, cls, title) =>
    `<div class="tl-bar ${cls}" style="left:${xOf(start)}px;width:${Math.max(2, xOf(end) - xOf(start))}px" title="${esc(title)}"></div>`;
  $('lane-actions').innerHTML = actions.map(a => bar(a.startTime, a.endTime, `action ${esc(lower(a.status))}" data-id="${esc(a.actionId)}`, a.title)).join('');
  $('lane-commands').innerHTML = commands.map(c =>
    bar(c.startTime, c.endTime, `command${c.isInternal ? ' internal' : ''}${lower(c.status) === 'failed' ? ' failed' : ''}`, `${c.isInternal ? '[trace] ' : ''}${c.title}`)).join('');
  $('lane-network').innerHTML = network.map(n =>
    bar(n.monotonicTime, n.monotonicTime + netTime(n), `network${n.failureText || n.status >= 400 ? ' failed' : ''}`, `${n.method} ${n.status} ${n.url}`)).join('');
  $('lane-console').innerHTML = consoleMsgs.map(m =>
    `<div class="tl-bar console ${esc(m.level)}" style="left:${xOf(m.time)}px" title="${esc(m.level + ': ' + m.text)}"></div>`).join('');
  renderTimelineSelection();
}

function renderTimelineSelection() {
  document.querySelectorAll('#lane-actions .tl-bar').forEach(b => b.classList.toggle('selected', !!state.item && b.dataset.id === state.item.id));
}

function updatePlayhead() {
  $('tl-playhead').style.left = xOf(state.time) + 'px';
  $('clock').textContent = `${fmtTime(state.time - bounds.min)} / ${fmtTime(bounds.max - bounds.min)}`;
}

function wireTimeline() {
  const hover = $('tl-hover'), preview = $('tl-preview');
  const xFromEvent = e => Math.max(0, Math.min(trackWidth(), e.clientX - track.getBoundingClientRect().left));
  let scrubbing = false;

  const showPreview = e => {
    const x = xFromEvent(e), t = tOf(x);
    hover.style.display = 'block';
    hover.style.left = x + 'px';
    const ss = screenshotAt(t), item = itemAt(t);
    preview.querySelector('img').src = ss ? ss.resourcePath : '';
    preview.querySelector('img').style.display = ss ? 'block' : 'none';
    preview.querySelector('.pv-time').textContent = fmtTime(t - bounds.min);
    preview.querySelector('.pv-title').textContent = item ? item.title : '';
    const r = $('timeline').getBoundingClientRect();
    preview.style.left = Math.max(4, Math.min(window.innerWidth - 268, e.clientX - 130)) + 'px';
    preview.style.top = (r.bottom + 6) + 'px';
    preview.style.display = 'block';
  };
  const hidePreview = () => { hover.style.display = 'none'; preview.style.display = 'none'; };

  track.addEventListener('mousemove', e => { if (!scrubbing) showPreview(e); });
  track.addEventListener('mouseleave', () => { if (!scrubbing) hidePreview(); });
  track.addEventListener('mousedown', e => {
    stop();
    scrubbing = true;
    hidePreview();
    seek(tOf(xFromEvent(e)), { reveal: true });
    e.preventDefault();
  });
  window.addEventListener('mousemove', e => { if (scrubbing) seek(tOf(xFromEvent(e)), { reveal: true }); });
  window.addEventListener('mouseup', () => { scrubbing = false; });
}

// ── Snapshot display ─────────────────────────────────────────────────────────
function showSnapshot(snap) {
  state.snap = snap;
  updateSnapshotChrome();
  const has = !!snap;
  $('stage-empty').style.display = has || state.mode === 'screenshot' ? 'none' : 'flex';
  $('browser-frame').style.display = state.mode === 'dom' && has ? 'block' : 'none';
  $('screenshot-view').style.display = state.mode === 'screenshot' ? 'flex' : 'none';
  $('tree-view').style.display = state.mode === 'tree' && has ? 'flex' : 'none';
  $('pick-highlight').style.display = 'none';
  const dialog = has && typeof snap.dialog === 'string' && state.mode !== 'tree';
  $('page-dialog').hidden = !dialog;
  if (dialog) $('page-dialog-text').textContent = snap.dialog || '(no text)';
  if (state.mode === 'dom' && has) renderFrame(snap);
  else if (state.mode === 'screenshot') renderScreenshot();
  else if (state.mode === 'tree' && has) renderTree();
}

function updateSnapshotChrome() {
  const snap = state.snap;
  $('snapshot-url').textContent = snap ? snap.frameUrl : '';
  $('snapshot-url').title = snap ? snap.frameUrl : '';
  const owner = snap && actionById.get(snap.actionId);
  $('snapshot-when').textContent = snap && typeof snap.dialog === 'string'
    ? `dialog open ${lower(snap.phase)} ${owner ? owner.title : 'the action'} · the page as last captured`
    : snap
    ? `${lower(snap.phase)} snapshot${owner ? ' of ' + owner.title : ''} · ${fmtTime(snap.timestamp - bounds.min)}`
    : '';
  const isAction = state.item && state.item.kind === 'action';
  const shownPhase = snap && isAction && snap.actionId === state.item.id ? phaseOf(snap) : null;
  document.querySelectorAll('#phase-tabs button').forEach(b => {
    b.disabled = !isAction || !phaseSnapshot(state.item.data, b.dataset.phase);
    b.classList.toggle('active', b.dataset.phase === shownPhase);
  });
  document.querySelectorAll('#mode-tabs button').forEach(b => b.classList.toggle('active', b.dataset.mode === state.mode));
  if (state.mode === 'screenshot') renderScreenshot();
}

function renderScreenshot() {
  const snap = state.snap;
  const ss = (snap && screenshots.find(s => s.actionId === snap.actionId && lower(s.phase) === lower(snap.phase)))
    || screenshotAt(state.time);
  const view = $('screenshot-view');
  const src = ss ? ss.resourcePath : null;
  if (!src) { view.innerHTML = '<span class="no-data">No screenshot</span>'; return; }
  const img = view.querySelector('img');
  if (img) { if (img.getAttribute('src') !== src) img.src = src; }
  else view.innerHTML = `<img src="${esc(src)}" alt="screenshot">`;
}

// ── DOM snapshot display ─────────────────────────────────────────────────────
const htmlCache = new Map();
let frameToken = 0;
function renderFrame(snap) {
  const frame = $('snapshot-frame');
  if (!snap.compactDomTree) {
    $('browser-frame').style.display = 'none';
    $('stage-empty').style.display = 'flex';
    $('stage-empty').textContent = 'DOM capture failed for this snapshot';
    return;
  }
  if (!htmlCache.has(snap.snapshotId)) htmlCache.set(snap.snapshotId, buildHtml(snap, bodies));
  const token = ++frameToken;
  frame.style.width = snap.viewport.width + 'px';
  frame.style.height = snap.viewport.height + 'px';
  layoutFrame();
  frame.onload = () => {
    if (token !== frameToken) return;
    try { restoreState(frame.contentDocument, snap, bodies, actionById.get(snap.actionId)); wirePicking(frame.contentDocument); } catch (e) { console.warn('snapshot restore failed', e); }
  };
  frame.srcdoc = htmlCache.get(snap.snapshotId);
}

// Fits the snapshot, at most at 100%, in a browser-like frame centred in the stage.
function layoutFrame() {
  const snap = state.snap;
  if (!snap) return;
  const stage = $('snapshot-stage'), frame = $('browser-frame'), wrap = $('snapshot-frame-wrap');
  const pad = 16, chrome = 31, { width, height } = snap.viewport;
  const scale = Math.max(0.05, Math.min((stage.clientWidth - pad * 2) / width, (stage.clientHeight - pad * 2 - chrome) / height, 1));
  frame.style.width = Math.round(width * scale) + 2 + 'px';
  frame.style.height = Math.round(height * scale) + chrome + 2 + 'px';
  frame.style.left = Math.max(pad, (stage.clientWidth - width * scale) / 2) + 'px';
  frame.style.top = Math.max(pad / 2, (stage.clientHeight - height * scale - chrome) / 2) + 'px';
  wrap.style.transform = `scale(${scale})`;
  wrap.dataset.scale = scale;
}

function wirePicking(doc) {
  doc.addEventListener('click', e => { if (state.picking) { e.preventDefault(); e.stopPropagation(); pickElement(e.target); } }, true);
  doc.addEventListener('mousemove', e => { if (state.picking) highlightElement(e.target); });
  doc.addEventListener('mouseleave', () => { $('pick-highlight').style.display = 'none'; });
  doc.addEventListener('keydown', onKey);
}

// ── Locator picker ───────────────────────────────────────────────────────────
function setPicking(on) {
  state.picking = on && state.mode === 'dom';
  $('btn-pick').classList.toggle('active', state.picking);
  $('locator-bar').classList.toggle('visible', state.picking || $('locator-text').dataset.picked === '1');
  if (!state.picking) $('pick-highlight').style.display = 'none';
  layoutFrame();
}

function highlightElement(el) {
  if (!el || el.nodeType !== 1) return;
  const wrap = $('snapshot-frame-wrap');
  const scale = +wrap.dataset.scale || 1;
  const r = el.getBoundingClientRect();
  const w = wrap.getBoundingClientRect(), stage = $('snapshot-stage').getBoundingClientRect();
  const hl = $('pick-highlight');
  hl.style.display = 'block';
  hl.style.left = (w.left - stage.left + r.left * scale) + 'px';
  hl.style.top = (w.top - stage.top + r.top * scale) + 'px';
  hl.style.width = r.width * scale + 'px';
  hl.style.height = r.height * scale + 'px';
  hl.innerHTML = `<span>${esc(locatorFor(el).by)}</span>`;
}

function pickElement(el) {
  if (!el || el.nodeType !== 1) return;
  const loc = locatorFor(el);
  const text = $('locator-text');
  text.textContent = loc.by;
  text.dataset.picked = '1';
  $('locator-count').textContent = `${loc.count} match${loc.count === 1 ? '' : 'es'} in this snapshot`;
  $('locator-bar').classList.add('visible');
}

// Suggests a Selenium C# locator, preferring stable attributes over structure.
function locatorFor(el) {
  const doc = el.ownerDocument;
  const count = sel => { try { return doc.querySelectorAll(sel).length; } catch { return 0; } };
  const cs = s => s.replace(/\\/g, '\\\\').replace(/"/g, '\\"');
  const tag = el.localName;
  const q = v => `"${v.replace(/"/g, '\\"')}"`;

  if (el.id && count('#' + CSS.escape(el.id)) === 1)
    return { by: `By.Id("${cs(el.id)}")`, count: 1 };
  for (const attr of ['data-testid', 'data-test-id', 'data-test', 'data-qa', 'name', 'aria-label', 'placeholder', 'title']) {
    const v = el.getAttribute(attr);
    if (!v) continue;
    if (attr === 'name' && count(`[name=${q(v)}]`) === 1) return { by: `By.Name("${cs(v)}")`, count: 1 };
    const sel = `${tag}[${attr}=${q(v)}]`;
    if (count(sel) === 1) return { by: `By.CssSelector("${cs(sel)}")`, count: 1 };
  }
  if (tag === 'a') {
    const text = (el.textContent || '').trim();
    if (text && text.length < 60 && [...doc.querySelectorAll('a')].filter(a => (a.textContent || '').trim() === text).length === 1)
      return { by: `By.LinkText("${cs(text)}")`, count: 1 };
  }
  // Structural CSS path, shortest unique suffix.
  const segments = [];
  for (let node = el; node && node.nodeType === 1 && node.localName !== 'html'; node = node.parentElement) {
    let seg = node.localName;
    if (node.id) { segments.unshift('#' + CSS.escape(node.id)); break; }
    const classes = [...node.classList].filter(c => /^[a-zA-Z][\w-]*$/.test(c) && !/\d{3,}/.test(c)).slice(0, 2);
    if (classes.length) seg += '.' + classes.map(c => CSS.escape(c)).join('.');
    const parent = node.parentElement;
    if (parent) {
      const same = [...parent.children].filter(c => c.localName === node.localName);
      if (same.length > 1) seg += `:nth-of-type(${same.indexOf(node) + 1})`;
    }
    segments.unshift(seg);
    if (count(segments.join(' > ')) === 1) break;
  }
  const sel = segments.join(' > ');
  return { by: `By.CssSelector("${cs(sel)}")`, count: count(sel) };
}

// ── DOM tree view ────────────────────────────────────────────────────────────
function renderTree() {
  const snap = state.snap;
  $('dom-content').innerHTML = snap && snap.compactDomTree
    ? renderDomNode(snap.compactDomTree, state.domSearch, snap.actionId)
    : '<span class="no-data">No DOM snapshot</span>';
}

function renderDomNode(node, search, targetId) {
  if (typeof node === 'string') {
    const t = node.trim();
    if (!t) return '';
    const hl = search && lower(t).includes(search);
    return `<div class="dom-node"><span class="dom-text${hl ? ' dom-highlight' : ''}">${esc(t.length > 300 ? t.slice(0, 300) + '…' : t)}</span></div>`;
  }
  if (!Array.isArray(node) || typeof node[0] !== 'string') return '';
  const tag = lower(node[0]);
  const hasAttrs = node[1] && typeof node[1] === 'object' && !Array.isArray(node[1]);
  const attrs = hasAttrs ? node[1] : {};
  const children = node.slice(hasAttrs ? 2 : 1);
  if (tag === 'base') return '';
  const attrStr = Object.entries(attrs).map(([k, v]) => {
    const internal = k.startsWith('__');
    const val = String(v);
    return ` <span class="dom-attr-name${internal ? ' internal' : ''}">${esc(k)}</span>=<span class="dom-attr-val">"${esc(val.length > 120 ? val.slice(0, 120) + '…' : val)}"</span>`;
  }).join('');
  const matches = search && (tag.includes(search) || Object.entries(attrs).some(([k, v]) => lower(k).includes(search) || lower(String(v)).includes(search)));
  const isTarget = attrs.__st_target__ === targetId;
  const cls = 'dom-node' + (matches ? ' dom-highlight' : '') + (isTarget ? ' dom-target' : '');
  if (!children.length) return `<div class="${cls}"><span class="dom-tag">&lt;${esc(tag)}${attrStr}/&gt;</span></div>`;
  const inner = tag === 'style'
    ? `<div class="dom-node"><span class="dom-text">${esc(String(children[0] || '').slice(0, 200))}${String(children[0] || '').length > 200 ? '…' : ''}</span></div>`
    : children.map(c => renderDomNode(c, search, targetId)).join('');
  return `<div class="${cls}"><span class="dom-toggle">▾</span><span class="dom-tag">&lt;${esc(tag)}${attrStr}&gt;</span><div>${inner}</div><span class="dom-tag">&lt;/${esc(tag)}&gt;</span></div>`;
}

function toggleDomNode(toggle) {
  const body = toggle.nextElementSibling && toggle.nextElementSibling.nextElementSibling;
  if (!body) return;
  const hidden = body.style.display === 'none';
  body.style.display = hidden ? '' : 'none';
  toggle.textContent = hidden ? '▾' : '▸';
}

// ── Details panel ────────────────────────────────────────────────────────────
function renderDetails() {
  const item = state.item;
  const counts = {
    log: item ? (item.kind === 'action' ? commands.filter(c => c.actionId === item.id && !c.isInternal).length : 1) : 0,
    errors: errorList(model).length,
    console: item && item.kind === 'action' ? consoleMsgs.filter(m => m.actionId === item.id).length : 0,
    network: item && item.kind === 'action' ? network.filter(n => n.actionId === item.id).length : 0,
  };
  document.querySelectorAll('.dtab').forEach(t => {
    t.classList.toggle('active', t.dataset.tab === state.tab);
    const n = counts[t.dataset.tab];
    t.innerHTML = esc(t.dataset.label || t.textContent) + (n ? ` <span class="badge${t.dataset.tab === 'errors' ? ' error' : ''}">${n}</span>` : '');
  });
  const content = $('detail-content');
  if (state.tab === 'errors') { content.innerHTML = renderErrorsTab(); wireDetailToggles(); return; }
  if (!item && state.tab !== 'commands') { content.innerHTML = '<div class="no-data">Select an action</div>'; return; }
  switch (state.tab) {
    case 'call': content.innerHTML = item.kind === 'action' ? renderCallTab(item.data) : renderCommandCall(item.data); break;
    case 'log': content.innerHTML = renderLogTab(item); break;
    case 'console': content.innerHTML = renderConsoleTab(item); break;
    case 'network': content.innerHTML = renderNetworkTab(item); break;
    case 'commands': content.innerHTML = renderCommandsTab(); markCurrentCommand(true); break;
    case 'raw': content.innerHTML = `<pre class="raw">${esc(JSON.stringify(item.data, null, 2))}</pre>`; break;
  }
  wireDetailToggles();
}

function wireDetailToggles() {
  const bind = (id, key) => { const el = $(id); if (el) el.onchange = e => { state[key] = e.target.checked; renderDetails(); }; };
  bind('opt-all-network', 'allNetwork');
  bind('opt-all-console', 'allConsole');
  bind('opt-internal', 'showInternal');
  document.querySelectorAll('#detail-content [data-goto]').forEach(el => el.onclick = () => {
    const item = items.find(i => i.id === el.dataset.goto);
    if (item) { stop(); selectItem(item); }
  });
  document.querySelectorAll('#detail-content .network-row').forEach(row => row.onclick = () => {
    const detail = row.nextElementSibling;
    if (detail && detail.classList.contains('net-detail')) detail.hidden = !detail.hidden;
    row.classList.toggle('open', detail && !detail.hidden);
  });
  document.querySelectorAll('#detail-content .cmd-row[data-cmd]').forEach(row => row.onclick = () => {
    const c = commands.find(x => x.commandId === row.dataset.cmd);
    if (!c) return;
    stop();
    seek(c.startTime, { item: itemForCommand(c), reveal: true });
  });
}

function renderCallTab(a) {
  let html = '';
  if (lower(a.status) === 'failed' && (a.errorType || a.errorMessage)) {
    html += `<div class="error-block"><div class="error-type">${esc(a.errorType || 'Error')}</div>
      <div class="error-msg">${esc(a.errorMessage || '')}</div>
      ${a.stackTrace ? `<div class="error-stack">${esc(a.stackTrace)}</div>` : ''}</div>`;
  }
  html += kv('Title', a.title);
  if (a.step) html += kv('Step', a.step);
  html += kv('Command', a.seleniumCommandName);
  html += kv('Selector', a.displaySelector);
  html += kv('Status', a.status);
  html += kv('Start', fmtTime(a.startTime - bounds.min));
  html += kv('Duration', Math.round(a.durationMs || 0) + ' ms');
  if (typeof a.beforeDialog === 'string') html += kv('Dialog before', a.beforeDialog || '(no text)');
  if (typeof a.afterDialog === 'string') html += kv('Dialog after', a.afterDialog || '(no text)');
  if (a.clickPoint) html += kv('Click point', `(${Math.round(a.clickPoint.x)}, ${Math.round(a.clickPoint.y)})`);
  if (a.elementRect) html += kv('Element rect', `${Math.round(a.elementRect.width)}×${Math.round(a.elementRect.height)} @ (${Math.round(a.elementRect.x)},${Math.round(a.elementRect.y)})`);
  if (a.sourceFile || a.sourceLine) {
    const loc = [a.sourceFile ? a.sourceFile.split(/[/\\]/).pop() : '', a.sourceLine ? ':' + a.sourceLine : '', a.sourceMember ? ' (' + a.sourceMember + ')' : ''].join('');
    html += `<div class="detail-label">Source</div><div class="source-loc">${esc(loc)}</div>`;
  }
  if (a.params && Object.keys(a.params).length) {
    html += '<div class="detail-label">Params</div>';
    for (const [k, v] of Object.entries(a.params)) html += kv(k, v != null ? String(v) : '');
  }
  const snaps = ['before', 'action', 'after'].map(p => [p, phaseSnapshot(a, p)]).filter(([, s]) => s && !('dialog' in s));
  if (snaps.length) {
    html += '<div class="detail-label">Snapshots</div>';
    for (const [p, s] of snaps) html += kv(p, `${s.snapshotId} · captured in ${Math.round(s.collectionDurationMs)} ms`);
  }
  return html;
}

function renderErrorsTab() {
  const list = errorList(model);
  if (!list.length) return '<div class="no-data">No errors</div>';
  return list.map(e => `${e.item ? `<div class="error-where" data-goto="${esc(e.item.id)}">${esc(e.item.title)} · ${fmtTime(e.item.start - bounds.min)}${e.attempts > 1 ? ` · failed ${e.attempts} times` : ''}</div>` : ''}
    <div class="error-block"><div class="error-type">${esc(e.type)}</div>
    ${e.message ? `<div class="error-msg">${esc(e.message)}</div>` : ''}
    ${e.stack ? `<div class="error-stack">${esc(e.stack)}</div>` : ''}</div>`).join('');
}

function renderCommandCall(c) {
  let html = '';
  if (c.error) html += `<div class="error-block"><div class="error-type">WebDriver error</div><div class="error-msg">${esc(c.error)}</div></div>`;
  html += kv('Command', c.name);
  html += kv('Title', c.title);
  if (c.step) html += kv('Step', c.step);
  html += kv('Status', c.status);
  html += kv('Start', fmtTime(c.startTime - bounds.min));
  html += kv('Duration', Math.round(c.durationMs || 0) + ' ms');
  html += kv('Parameters', c.params);
  html += kv('Result', c.result);
  html += '<div class="detail-label">Note</div><div class="no-data">Sent by the test outside a traced action, so it has no snapshots of its own; the DOM shown is the state just before it ran.</div>';
  return html;
}

function commandRow(c, showTime = true) {
  const failed = lower(c.status) === 'failed';
  const detail = failed ? c.error : c.result;
  return `<div class="cmd-row${c.isInternal ? ' internal' : ''}" data-cmd="${esc(c.commandId)}">
    <span class="t">${showTime ? fmtTime(c.startTime - bounds.min) : ''}</span>
    <span class="n${failed ? ' failed' : ''}">${c.isInternal ? '<span class="cmd-tag">trace</span>' : ''}${esc(c.title)}</span>
    <span class="d">${Math.round(c.durationMs || 0)} ms</span>
    ${detail ? `<span class="r${failed ? ' failed' : ''}">${esc(detail)}</span>` : ''}
  </div>`;
}

function renderLogTab(item) {
  if (item.kind === 'cmd') return commandRow(item.data);
  const list = commands.filter(c => c.actionId === item.id && (state.showInternal || !c.isInternal));
  const hidden = commands.filter(c => c.actionId === item.id && c.isInternal).length;
  return `<div class="tab-toolbar"><label><input type="checkbox" id="opt-internal" ${state.showInternal ? 'checked' : ''}> show tracer commands (${hidden})</label></div>`
    + (list.length ? list.map(c => commandRow(c)).join('') : '<div class="no-data">No WebDriver commands recorded for this action</div>');
}

function renderCommandsTab() {
  const list = commands.filter(c => state.showInternal || !c.isInternal);
  const internal = commands.filter(c => c.isInternal).length;
  const byName = {};
  for (const c of commands) if (!c.isInternal) byName[c.name] = (byName[c.name] || 0) + 1;
  const summary = Object.entries(byName).sort((a, b) => b[1] - a[1]).map(([n, k]) => `${esc(n)} ×${k}`).join(' · ');
  return `<div class="tab-toolbar"><label><input type="checkbox" id="opt-internal" ${state.showInternal ? 'checked' : ''}> show tracer commands (${internal})</label></div>
    <div class="net-summary">${commands.length - internal} test commands: ${summary || '—'}</div>`
    + (list.length ? list.map(c => commandRow(c)).join('') : '<div class="no-data">No WebDriver commands recorded</div>');
}

function markCurrentCommand(reveal) {
  if (state.tab !== 'commands') return;
  let current = null;
  for (const c of commands) { if (c.startTime <= state.time && (state.showInternal || !c.isInternal)) current = c; else if (c.startTime > state.time) break; }
  document.querySelectorAll('#detail-content .cmd-row').forEach(r => {
    const on = !!current && r.dataset.cmd === current.commandId;
    r.classList.toggle('current', on);
    if (on && (reveal || state.playing)) r.scrollIntoView({ block: 'nearest' });
  });
}

function renderConsoleTab(item) {
  const scoped = item.kind === 'action' && !state.allConsole;
  const msgs = scoped ? consoleMsgs.filter(m => m.actionId === item.id) : consoleMsgs;
  return `<div class="tab-toolbar"><label><input type="checkbox" id="opt-all-console" ${state.allConsole ? 'checked' : ''}> whole test</label></div>`
    + (msgs.length ? msgs.map(m => `<div class="console-entry"><span class="console-level level-${esc(m.level)}">${esc(m.level)}</span><span class="console-text">${esc(m.text)}</span></div>`).join('')
      : '<div class="no-data">No console messages</div>');
}

function renderNetworkTab(item) {
  const scoped = item.kind === 'action' && !state.allNetwork;
  const entries = scoped ? network.filter(n => n.actionId === item.id) : network;
  let html = `<div class="tab-toolbar"><label><input type="checkbox" id="opt-all-network" ${state.allNetwork ? 'checked' : ''}> whole test</label></div>`;
  if (!entries.length) return html + '<div class="no-data">No network entries</div>';
  const total = entries.reduce((sum, n) => sum + (n.response.bodySize || 0), 0);
  const failed = entries.filter(n => n.failureText || n.status >= 400).length;
  html += `<div class="net-summary">${entries.length} requests · ${fmtBytes(total)} transferred${failed ? ` · <span class="net-failed">${failed} failed</span>` : ''}</div>`;
  html += '<div class="net-grid"><div class="net-head"><span>Name</span><span>Method</span><span>Status</span><span>Type</span><span>Duration</span><span>Size</span></div>';
  html += entries.map(n => {
    const bad = n.failureText || n.status >= 400;
    const t = n.timings || {};
    const status = n.failureText && !n.status ? esc(n.failureText) : `${n.status}`;
    const name = (n.url.split('?')[0].split('/').filter(Boolean).pop() || n.url);
    return `<div class="network-row${bad ? ' bad' : ''}">
        <span class="net-name" title="${esc(n.url)}">${esc(name)}</span>
        <span class="net-method">${esc(n.method)}</span>
        <span class="${bad ? 'net-status-err' : 'net-status-ok'}">${status}</span>
        <span class="net-type">${esc(n.mimeType || n.resourceType)}</span>
        <span class="net-meta">${Math.round(netTime(n))} ms</span>
        <span class="net-meta">${n.fromCache ? '(cache)' : fmtBytes(n.response.bodySize || 0)}</span>
      </div>
      <div class="net-detail" hidden>
        <div class="net-url">${esc(n.url)}</div>
        <div class="net-headers">
        ${kv('Status', `${n.status} ${n.statusText || ''}`)}
        ${kv('Resource type', n.resourceType)}
        ${kv('Started', fmtTime(n.monotonicTime - bounds.min))}
        ${kv('Timing', `blocked ${Math.round(t.blocked || 0)} · send ${Math.round(t.send || 0)} · wait ${Math.round(t.wait || 0)} · receive ${Math.round(t.receive || 0)} ms`)}
        ${n.bodyPath ? `<div class="kv-row"><span class="kv-key">Body</span><a class="kv-val" href="${esc(model.res(n.bodyPath))}" download="${esc(n.bodyPath.split('/').pop())}">${esc(n.bodyPath)}</a></div>` : ''}
        ${n.failureText ? kv('Failure', n.failureText) : ''}
        <h4>Request headers</h4>${Object.entries(n.request.headers || {}).map(([k, v]) => kv(k, v)).join('')}
        ${n.request.postData ? `<h4>Post data</h4><div class="kv-val">${esc(n.request.postData)}</div>` : ''}
        <h4>Response headers</h4>${Object.entries(n.response.headers || {}).map(([k, v]) => kv(k, v)).join('')}
        </div>
      </div>`;
  }).join('') + '</div>';
  return html;
}

init();
