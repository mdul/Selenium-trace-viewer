'use strict';
// Shared by the viewer (viewer.js) and the comparison (compare.js): reading a trace and rendering its
// DOM snapshots. The snapshot renderer and state restoration are adapted from Playwright's trace
// viewer (snapshotRenderer.ts, Apache-2.0, © Microsoft).

// ── Reading a trace ──────────────────────────────────────────────────────────
const readJson = id => JSON.parse(document.getElementById(id).textContent);
const byTime = key => (a, b) => a[key] - b[key];
const lower = s => (s || '').toLowerCase();
const netTime = n => { const t = n.timings || {}; return (t.blocked || 0) + (t.send || 0) + (t.wait || 0) + (t.receive || 0); };

// Selenium's codes for keys such as Keys.Enter, which have no glyph of their own.
const KEYS = ['Null', 'Cancel', 'Help', 'Backspace', 'Tab', 'Clear', 'Return', 'Enter', 'Shift', 'Control', 'Alt', 'Pause', 'Escape', 'Space', 'PageUp', 'PageDown',
  'End', 'Home', 'Left', 'Up', 'Right', 'Down', 'Insert', 'Delete', ';', '=', 'Num0', 'Num1', 'Num2', 'Num3', 'Num4', 'Num5', 'Num6', 'Num7', 'Num8', 'Num9',
  'Num*', 'Num+', 'Num,', 'Num-', 'Num.', 'Num/', , 'F1', 'F2', 'F3', 'F4', 'F5', 'F6', 'F7', 'F8', 'F9', 'F10', 'F11', 'F12', 'Meta'];
const keyNames = s => typeof s === 'string' ? s.replace(/[\uE000-\uE03F]/g, c => KEYS[c.charCodeAt(0) - 0xE000] ? `[${KEYS[c.charCodeAt(0) - 0xE000]}]` : c) : s;

function loadTrace(TRACE, RESOURCES) {
  for (const a of TRACE.actions || []) {
    a.title = keyNames(a.title);
    if (a.params) a.params.text = keyNames(a.params.text);
  }
  const actions = (TRACE.actions || []).slice().sort(byTime('startTime'));
  const captured = (TRACE.snapshots || []).slice().sort(byTime('timestamp'));
  const snapshots = [...captured, ...dialogSnapshots()].sort(byTime('timestamp'));
  // Never resolve missing files relative to the viewer or fetch from the recorded site.
  const res = p => typeof RESOURCES[p] === 'string' ? RESOURCES[p] : '';
  const screenshots = (TRACE.screenshots || []).map(s => ({ ...s, resourcePath: res(s.resourcePath) })).sort(byTime('timestamp'));
  const network = (TRACE.network || []).slice().sort(byTime('monotonicTime'));
  const commands = (TRACE.commands || []).slice().sort(byTime('startTime'));
  const actionById = new Map(actions.map(a => [a.actionId, a]));
  const snapshotById = new Map(snapshots.map(s => [s.snapshotId, s]));

  // Console timestamps are browser wall-clock; map them onto the monotonic trace clock.
  const wallOffset = snapshots.length ? snapshots[0].wallTime - snapshots[0].timestamp : 0;
  const consoleMsgs = (TRACE.console || []).map(m => ({ ...m, time: m.timestamp - wallOffset })).sort(byTime('time'));

  // The page can't be captured while an alert, confirm or prompt is open. Those moments show the
  // last captured page with the dialog on top; `dialog` holds its text.
  function dialogSnapshots() {
    if (!captured.length) return [];
    const made = [];
    for (const a of actions) {
      for (const [phase, text, time] of [['Before', a.beforeDialog, a.startTime], ['After', a.afterDialog, a.endTime]]) {
        const id = phase === 'Before' ? 'beforeSnapshotId' : 'afterSnapshotId';
        if (typeof text !== 'string' || a[id]) continue;
        const page = captured.filter(s => s.timestamp <= time).pop();
        const base = page || { ...captured[0], compactDomTree: ['HTML', {}, ['BODY', {}]] };
        a[id] = `${phase === 'Before' ? 'dialog-before' : 'dialog-after'}-${a.actionId}`;
        made.push({ ...base, snapshotId: a[id], actionId: a.actionId, phase, timestamp: time,
          wallTime: captured[0].wallTime + time - captured[0].timestamp, dialog: text });
      }
    }
    return made;
  }

  // Sidebar items: traced actions plus WebDriver commands the test sent outside of them.
  const items = [
    ...actions.map(a => ({ kind: 'action', id: a.actionId, start: a.startTime, end: a.endTime, title: a.title, failed: lower(a.status) === 'failed', data: a })),
    ...commands.filter(c => !c.isInternal && !c.actionId).map(c => ({ kind: 'cmd', id: c.commandId, start: c.startTime, end: c.endTime, title: c.title, failed: lower(c.status) === 'failed', data: c })),
  ].sort(byTime('start'));

  const bounds = (() => {
    const starts = [...items.map(i => i.start), ...snapshots.map(s => s.timestamp), ...network.map(n => n.monotonicTime), ...commands.map(c => c.startTime)];
    const ends = [...items.map(i => i.end), ...snapshots.map(s => s.timestamp), ...network.map(n => n.monotonicTime + netTime(n)), ...commands.map(c => c.endTime)];
    if (!starts.length) return { min: 0, max: 1 };
    const min = Math.min(...starts), max = Math.max(...ends);
    return { min, max: max > min ? max : min + 1 };
  })();

  // Response bodies captured during the run, so snapshots render offline.
  const bodies = new Map();
  for (const n of network) if (n.bodyPath) bodies.set(stripHash(n.url), res(n.bodyPath));

  return { meta: TRACE.metadata || {}, actions, captured, snapshots, screenshots, network, commands, actionById, snapshotById, consoleMsgs, items, bounds, bodies, res };
}

// Failed actions and WebDriver calls, then the test's own error if no action explains it.
// A failed call repeated later with success (a wait polling for an element) isn't listed.
function errorList({ items, meta }) {
  const recovered = i => items.some(j => j.start > i.start && !j.failed && j.title === i.title);
  // Retries of the same failing call (a wait timing out) count once: the last attempt is shown.
  const failed = items.filter(i => i.failed && !recovered(i));
  const attempts = new Map();
  for (const i of failed) attempts.set(i.title, (attempts.get(i.title) || 0) + 1);
  const last = failed.filter((i, n) => !failed.slice(n + 1).some(j => j.title === i.title));
  const list = last.map(i => ({
    attempts: attempts.get(i.title),
    item: i,
    type: i.kind === 'action' ? (i.data.errorType || 'Error') : 'WebDriver error',
    message: i.kind === 'action' ? i.data.errorMessage : i.data.error,
    stack: i.kind === 'action' ? i.data.stackTrace : '',
  }));
  if (meta.testErrorMessage && !list.some(e => e.message && meta.testErrorMessage.includes(e.message)))
    list.push({ item: null, type: 'Test failed', message: meta.testErrorMessage, stack: '' });
  return list;
}

// ── DOM snapshot rendering ───────────────────────────────────────────────────
const VOID = new Set(['AREA', 'BASE', 'BR', 'COL', 'COMMAND', 'EMBED', 'HR', 'IMG', 'INPUT', 'KEYGEN', 'LINK', 'MENUITEM', 'META', 'PARAM', 'SOURCE', 'TRACK', 'WBR']);

function stripHash(url) { const i = (url || '').indexOf('#'); return i === -1 ? url : url.substring(0, i); }
function rewriteUrl(url, bodies) {
  if (typeof url !== 'string' || !url) return '';
  if (/^(data:|#)/i.test(url)) return url;
  const hashIdx = url.indexOf('#');
  const local = bodies.get(stripHash(url));
  return local ? local + (hashIdx === -1 ? '' : url.substring(hashIdx)) : 'data:,';
}
function rewriteCss(text, bodies) {
  return text.replace(/url\(\s*(['"]?)([^'")]+)\1\s*\)/g, (m, q, u) => `url(${q}${rewriteUrl(u, bodies)}${q})`);
}
function rewriteSrcSet(v, bodies) {
  return v.split(',').map(part => {
    part = part.trim();
    const i = part.lastIndexOf(' ');
    return i === -1 ? rewriteUrl(part, bodies) : rewriteUrl(part.substring(0, i).trim(), bodies) + part.substring(i);
  }).join(', ');
}

// The page of a snapshot as HTML. `marks` maps nodes of its tree to a number, which ends up in the
// element's __st_diff__ attribute, so the comparison can find the elements that differ.
function buildHtml(snap, bodies, marks) {
  const out = [];
  const visit = (n, parentName) => {
    if (typeof n === 'string') {
      out.push(parentName === 'STYLE' ? rewriteCss(n, bodies).replace(/<\/(style)/gi, '<\\/$1') : escHtml(n));
      return;
    }
    if (!Array.isArray(n) || typeof n[0] !== 'string') return;
    const name = n[0];
    const hasAttrs = n[1] && typeof n[1] === 'object' && !Array.isArray(n[1]);
    const attrs = hasAttrs ? n[1] : {};
    const children = n.slice(hasAttrs ? 2 : 1);
    const upper = name.toUpperCase();
    if (!/^[a-z][a-z0-9._:-]*$/i.test(name) || ['BASE', 'SCRIPT', 'META', 'OBJECT', 'EMBED'].includes(upper)) return;
    if (upper === 'LINK' && String(attrs.rel).toLowerCase() !== 'stylesheet') return;
    const tag = upper === 'NOSCRIPT' ? 'X-NOSCRIPT' : name;
    const isFrame = upper === 'IFRAME' || upper === 'FRAME';
    const currentSrc = upper === 'IMG' && '__st_current_src__' in attrs;
    out.push('<', tag);
    for (let [k, v] of Object.entries(attrs)) {
      const lk = k.toLowerCase();
      // Handlers are already blanked at capture; dropping them keeps the script-free sandbox quiet.
      if (lk === '__selenium_href__' || lk === '__selenium_src__' || lk.startsWith('on')) continue;
      if (lk === 'srcdoc' || lk === 'ping' || lk === 'action' || lk === 'formaction') continue;
      if ((upper === 'A' || upper === 'AREA') && (lk === 'href' || lk === 'xlink:href')) continue;
      if (isFrame && lk === 'src') v = /^data:/i.test(attrs.__selenium_src__) ? attrs.__selenium_src__ : '';
      else if (lk === 'background' || lk === 'xlink:href') v = rewriteUrl(v, bodies);
      else if (currentSrc && (lk === 'src' || lk === 'srcset')) k = '_' + k;
      else if (currentSrc && k === '__st_current_src__') { k = 'src'; v = rewriteUrl(v, bodies); }
      else if (lk === 'href' || lk === 'src' || lk === 'poster') v = rewriteUrl(v, bodies);
      else if (lk === 'srcset') v = rewriteSrcSet(v, bodies);
      else if (lk === 'style') v = rewriteCss(v, bodies);
      if (!/^[^\s"'>\/=]+$/.test(k)) continue;
      out.push(' ', k, '="', escAttr(v), '"');
    }
    if (marks && marks.has(n)) out.push(` __st_diff__="${marks.get(n)}"`);
    out.push('>');
    for (const c of children) visit(c, upper);
    if (!VOID.has(upper)) out.push('</', tag, '>');
  };
  visit(snap.compactDomTree, undefined);
  return (snap.doctype ? '<!DOCTYPE html>' : '') + out.join('');
}

// Re-applies live state captured as __st_* attributes (values, checked, scroll, shadow DOM…). Calls
// onRoot for the document and each shadow root once it's restored.
function restoreState(doc, snap, bodies, action, { onRoot, highlight = true } = {}) {
  const win = doc.defaultView;
  const scrollTops = [], scrollLefts = [], targets = [];
  const visit = root => {
    root.querySelectorAll('[__st_scroll_top_]').forEach(e => scrollTops.push(e));
    root.querySelectorAll('[__st_scroll_left_]').forEach(e => scrollLefts.push(e));
    root.querySelectorAll('[__st_value_]').forEach(e => {
      if (e.type !== 'file') e.value = e.getAttribute('__st_value_');
      e.removeAttribute('__st_value_');
    });
    root.querySelectorAll('[__st_checked_]').forEach(e => {
      e.checked = e.getAttribute('__st_checked_') === 'true';
      e.removeAttribute('__st_checked_');
    });
    root.querySelectorAll('[__st_selected_]').forEach(e => {
      e.selected = e.getAttribute('__st_selected_') === 'true';
      e.removeAttribute('__st_selected_');
    });
    root.querySelectorAll('[__st_popover_open_]').forEach(e => {
      try { e.showPopover(); } catch {}
      e.removeAttribute('__st_popover_open_');
    });
    root.querySelectorAll('[__st_dialog_open_]').forEach(e => {
      try { e.getAttribute('__st_dialog_open_') === 'modal' ? e.showModal() : e.show(); } catch {}
      e.removeAttribute('__st_dialog_open_');
    });
    root.querySelectorAll(`[__st_target__="${snap.actionId}"]`).forEach(e => {
      if (highlight) {
        e.style.outline = '2px solid #006ab1';
        e.style.backgroundColor = '#6fa8dc7f';
      }
      targets.push(e);
    });
    root.querySelectorAll('iframe, frame').forEach(f => {
      f.removeAttribute('__st_bounding_rect__');
      if (!f.getAttribute('src')) f.setAttribute('src', 'data:text/html,<body style="background:#ddd"></body>');
    });
    root.querySelectorAll('template[__st_shadow_root_]').forEach(t => {
      try {
        const shadow = t.parentElement.attachShadow({ mode: 'open' });
        shadow.appendChild(t.content);
        t.remove();
        visit(shadow);
      } catch {}
    });
    if ('adoptedStyleSheets' in root) {
      const sheets = [...root.adoptedStyleSheets];
      root.querySelectorAll('template[__st_style_sheet_]').forEach(t => {
        try {
          const sheet = new win.CSSStyleSheet();
          sheet.replaceSync(rewriteCss(t.getAttribute('__st_style_sheet_'), bodies));
          sheets.push(sheet);
        } catch {}
        t.remove();
      });
      root.adoptedStyleSheets = sheets;
    }
    if (onRoot) onRoot(root);
  };
  visit(doc);
  for (const e of scrollTops) { e.scrollTop = +e.getAttribute('__st_scroll_top_'); e.removeAttribute('__st_scroll_top_'); }
  for (const e of scrollLefts) { e.scrollLeft = +e.getAttribute('__st_scroll_left_'); e.removeAttribute('__st_scroll_left_'); }

  // Click marker in the middle of the target element.
  // Light traces have no action-phase snapshot: mark the click on the after snapshot instead.
  const markPhase = action && action.inputSnapshotId ? 'input' : null;
  if (action && action.clickPoint && (lower(snap.phase) === 'input' || (!markPhase && ['after', 'failure'].includes(lower(snap.phase))))) {
    const anchors = targets.length ? targets : [];
    for (const t of anchors) {
      const box = t.getBoundingClientRect();
      const dot = doc.createElement('x-st-pointer');
      dot.style.cssText = 'position:fixed;width:20px;height:20px;border-radius:10px;margin:-10px 0 0 -10px;background:#f44336;z-index:2147483646;pointer-events:none;'
        + `left:${box.left + box.width / 2}px;top:${box.top + box.height / 2}px`;
      doc.documentElement.appendChild(dot);
    }
  }

  // Snapshots are inert: no navigation, no form submission, but scroll/hover/select work.
  doc.addEventListener('click', e => {
    if (e.target.closest && e.target.closest('a')) e.preventDefault();
  }, true);
  doc.addEventListener('submit', e => e.preventDefault(), true);
}

// Light or dark: the saved choice, else the system setting.
(() => {
  let saved = null;
  try { saved = localStorage.getItem('selenium-trace-theme'); } catch {}
  const dark = saved ? saved === 'dark' : !!(window.matchMedia && matchMedia('(prefers-color-scheme: dark)').matches);
  document.documentElement.classList.toggle('dark', dark);
})();

function wireThemeButton(button) {
  button.onclick = () => {
    const dark = !document.documentElement.classList.contains('dark');
    document.documentElement.classList.toggle('dark', dark);
    try { localStorage.setItem('selenium-trace-theme', dark ? 'dark' : 'light'); } catch {}
  };
}

// ── Page parts ───────────────────────────────────────────────────────────────
// Both viewers navigate the same labels. Use positions, since a step or bookmark can recur.
function wireTraceJumps(select, entries, go) {
  const options = [new Option('Jump to step or bookmark…', '')];
  entries.forEach(({ step, bookmark }, i) => {
    if (step && step !== entries[i - 1]?.step) options.push(new Option('Step · ' + step, String(i)));
    if (bookmark) options.push(new Option('Bookmark · ' + bookmark, String(i)));
  });
  select.replaceChildren(...options);
  select.hidden = options.length === 1;
  select.onchange = () => {
    const value = select.value;
    select.selectedIndex = 0;
    if (value) go(Number(value));
  };
}

function stepHeading(name) {
  const heading = document.createElement('div');
  heading.className = 'step-heading';
  heading.title = heading.textContent = name;
  return heading;
}

// "Click css selector=#login" -> Click, then the selector styled as a locator, like Playwright's list.
function titleHtml(a) {
  const title = a.title || '', sel = a.displaySelector || '';
  if (a.category === 'Bookmark') return `<span class="bookmark">⚑ ${esc(title)}</span>`;
  const i = sel ? title.indexOf(sel) : -1;
  if (i < 0) return esc(title);
  let rest = esc(title.substring(i + sel.length));
  rest = rest.replace(/^( with )(&quot;.*&quot;|\[redacted\])$/, '$1<span class="value">$2</span>');
  // "css selector=#id" reads as just "#id"; other strategies keep their name (xpath=, id=, link text=).
  const shown = sel.replace(/^css selector=/, '');
  return `${esc(title.substring(0, i))}<span class="locator" title="${esc(sel)}">${esc(shown)}</span>${rest}`;
}

// Drag the borders between the action list and the snapshot, and above the details panel.
function wireSplitters(relayout, done) {
  const $ = id => document.getElementById(id);
  const drag = (splitter, onMove) => splitter.addEventListener('mousedown', e => {
    e.preventDefault();
    splitter.classList.add('dragging');
    document.body.classList.add('resizing');
    const move = ev => { onMove(ev); relayout(); };
    const up = () => {
      splitter.classList.remove('dragging');
      document.body.classList.remove('resizing');
      window.removeEventListener('mousemove', move);
      window.removeEventListener('mouseup', up);
      if (done) done();
    };
    window.addEventListener('mousemove', move);
    window.addEventListener('mouseup', up);
  });
  drag($('split-side'), e => {
    const left = $('workbench').getBoundingClientRect().left;
    $('sidebar').style.width = Math.max(180, Math.min(window.innerWidth - 300, e.clientX - left)) + 'px';
  });
  drag($('split-details'), e => {
    const bottom = $('workbench').getBoundingClientRect().bottom;
    $('details').style.height = Math.max(80, Math.min(bottom - 160, bottom - e.clientY)) + 'px';
  });
}

// ── Helpers ──────────────────────────────────────────────────────────────────
function kv(label, value) {
  if (value === undefined || value === null || value === '') return '';
  return `<div class="kv-row"><span class="kv-key">${esc(label)}</span><span class="kv-val">${esc(String(value))}</span></div>`;
}
function esc(s) {
  if (s == null) return '';
  return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
}
function escHtml(s) { return s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;'); }
function escAttr(s) { return String(s).replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;').replace(/>/g, '&gt;'); }
function fmtTime(ms) {
  if (ms < 0) ms = 0;
  return ms < 1000 ? Math.round(ms) + 'ms' : (ms / 1000).toFixed(2) + 's';
}
function fmtBytes(b) {
  if (b < 1024) return b + ' B';
  if (b < 1024 * 1024) return (b / 1024).toFixed(1) + ' KB';
  return (b / 1024 / 1024).toFixed(1) + ' MB';
}
