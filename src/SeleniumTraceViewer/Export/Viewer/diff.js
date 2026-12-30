// Finds what differs between two runs of the same test or script. trace.js comes before it in the same script,
// compare.js, which shows the result, after it.

const last = list => list[list.length - 1];

// What is new in every run or build: GUIDs, ULIDs, window handles, timestamps and Angular's component numbers. A time on the full minute was chosen
// by someone, like the start of an event, and long decimals are measurements.
const steady = s => s.length < 10 ? s : s.replace(/\b[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}\b|\b[0-9a-f]{24,}\b|\b[0-7][0-9a-hjkmnp-tv-z]{25}\b|\bng-(?:tns-)?c\d+(?:-\d+)?\b|(?<![\d.])\d{10,}(?!\d)|\b\d{4}-\d\d-\d\dT\d\d:\d\d:(?!00(?:\.0+)?(?![.\d]))\d\d(?:\.\d+)?/gi, '{id}');
// Pairs the items of two lists without changing their order, for the highest total score. A score of 0
// never pairs. Returns [x, y] with null where an item has no partner.
function align(xs, ys, equal, score) {
  const head = [], tail = [];
  let i = 0, n = xs.length, m = ys.length;
  while (i < n && i < m && equal(xs[i], ys[i])) { head.push([xs[i], ys[i]]); i++; }
  while (n > i && m > i && equal(xs[n - 1], ys[m - 1])) { n--; m--; tail.push([xs[n], ys[m]]); }
  xs = xs.slice(i, n); ys = ys.slice(i, m);
  n = xs.length; m = ys.length;
  const middle = [];
  if (!n || !m) {
    middle.push(...xs.map(x => [x, null]), ...ys.map(y => [null, y]));
  } else if (n * m > 4e6) {
    // Too long to look at every combination: look a bit ahead for the next equal item instead.
    let x = 0, y = 0;
    while (x < n && y < m) {
      let skipX = 0, skipY = 0;
      if (!equal(xs[x], ys[y]))
        for (let d = 1; d < 200 && !skipX && !skipY; d++) {
          if (x + d < n && equal(xs[x + d], ys[y])) skipX = d;
          else if (y + d < m && equal(xs[x], ys[y + d])) skipY = d;
        }
      while (skipX--> 0) middle.push([xs[x++], null]);
      while (skipY--> 0) middle.push([null, ys[y++]]);
      if (score(xs[x], ys[y]) > 0) middle.push([xs[x++], ys[y++]]);
      else middle.push([xs[x++], null], [null, ys[y++]]);
    }
    while (x < n) middle.push([xs[x++], null]);
    while (y < m) middle.push([null, ys[y++]]);
  } else {
    const step = new Uint8Array((n + 1) * (m + 1)); // 1 pair, 2 only x, 3 only y
    let above = new Float64Array(m + 1);
    for (let x = 1; x <= n; x++) {
      const row = new Float64Array(m + 1);
      for (let y = 1; y <= m; y++) {
        const s = score(xs[x - 1], ys[y - 1]);
        const pair = s > 0 ? above[y - 1] + s : -1;
        const best = Math.max(pair, above[y], row[y - 1]);
        row[y] = best;
        step[x * (m + 1) + y] = best === pair ? 1 : best === row[y - 1] ? 3 : 2;
      }
      above = row;
    }
    let x = n, y = m;
    while (x || y) {
      const s = !x ? 3 : !y ? 2 : step[x * (m + 1) + y];
      middle.push(s === 1 ? [xs[--x], ys[--y]] : s === 2 ? [xs[--x], null] : [null, ys[--y]]);
    }
    middle.reverse();
  }
  return [...head, ...middle, ...tail.reverse()];
}

// ── Words ────────────────────────────────────────────────────────────────────
const words = s => s.replace(/\s+/g, ' ').trim();
// Selenium adds browser versions and memory addresses below the message itself.
const errorText = s => (s || '').split(/\n\s*\((?:Session info|Driver info)|\nBuild info|\nStacktrace/)[0].trim();
const short = (s, n = 90) => { s = words(String(s)); return s.length > n ? s.slice(0, n) + '…' : s; };
const count = (n, one, many = one + 's') => `${n} ${n === 1 ? one : many}`;
// Two values that differ only far into the text are cut before that place, not after it.
function quoteBoth(a, b, n = 60) {
  if (a == null || b == null) return `${quote(a, n)} → ${quote(b, n)}`;
  const x = words(String(a)), y = words(String(b));
  let i = 0;
  while (i < x.length && x[i] === y[i]) i++;
  const from = Math.max(x.length, y.length) > n && i > n / 2 ? i - (n / 4 | 0) : 0;
  return [x, y].map(s => quote(from ? '…' + s.slice(from) : s, n)).join(' → ');
}
const quote = (s, n = 60) => s == null ? 'nothing' : s === '' ? 'empty' : `“${short(s, n)}”`;

// ── Steps ────────────────────────────────────────────────────────────────────
const readsOnly = i => i.kind === 'action' ? /^FindElements?$/.test(i.data.seleniumCommandName) : /^(get|find|is|execute|screenshot|elementScreenshot)/.test(i.data.name);
const PAUSE = 40; // ms. A wait pauses between attempts; code that reads a list doesn't.

function stepScore(a, b) {
  if (a.kind !== b.kind || a.command !== b.command) return 0;
  const line = a.data.sourceLine && a.data.sourceLine === b.data.sourceLine && a.data.sourceFile === b.data.sourceFile ? 5 : 0;
  // Of several equal steps, those with the same outcome belong together: a wait first reads "Loading".
  if (a.name === b.name) return 100 + line + (a.outcome === b.outcome ? 3 : 0);
  if (a.data.displaySelector && a.data.displaySelector === b.data.displaySelector) return 70 + line;
  return (a.kind === 'action' ? 20 : 10) + line;
}

// ── DOM ──────────────────────────────────────────────────────────────────────
// Snapshots are [NAME, {attributes}, ...children], with text as strings (DomSnapshotCollector.cs).
const attrsOf = n => n[1] && typeof n[1] === 'object' && !Array.isArray(n[1]) ? n[1] : {};
const blank = n => typeof n === 'string' ? !n.trim() : !Array.isArray(n) || ['META', 'BASE'].includes(n[0]);
const childrenOf = n => n.slice(n[1] && typeof n[1] === 'object' && !Array.isArray(n[1]) ? 2 : 1).filter(c => !blank(c));
const LIVE = { __st_value_: 'value', __st_checked_: 'checked', __st_selected_: 'selected', __st_dialog_open_: 'dialog open', __st_popover_open_: 'popover open' };
const GENERATED = /^(?:_ng(?:content|host)-|data-v-[0-9a-f]+$)/; // marks which component's styles apply
const TOKEN = /token|csrf|nonce|viewstate|eventvalidation/i;

// cyrb53, public domain.
function hashText(s) {
  let h1 = 0xdeadbeef, h2 = 0x41c6ce57;
  for (let i = 0; i < s.length; i++) {
    const c = s.charCodeAt(i);
    h1 = Math.imul(h1 ^ c, 2654435761);
    h2 = Math.imul(h2 ^ c, 1597334677);
  }
  h1 = Math.imul(h1 ^ (h1 >>> 16), 2246822507) ^ Math.imul(h2 ^ (h2 >>> 13), 3266489909);
  h2 = Math.imul(h2 ^ (h2 >>> 16), 2246822507) ^ Math.imul(h1 ^ (h1 >>> 13), 3266489909);
  return 4294967296 * (2097151 & h2) + (h1 >>> 0);
}

const nameIn = attrs => attrs.id || attrs['data-testid'] || attrs['data-test'] || attrs['data-qa'] || attrs.name || attrs.__selenium_href__ || '';
const textIn = n => { if (typeof n === 'string') return words(n); for (const c of childrenOf(n)) { const t = textIn(c); if (t) return t; } return ''; };
function label(n) {
  const attrs = attrsOf(n), tag = lower(n[0]);
  if (attrs.__st_shadow_root_) return '(shadow root)';
  if (attrs.id) return `${tag}#${attrs.id}`;
  for (const k of ['data-testid', 'data-test', 'data-qa', 'name']) if (attrs[k]) return `${tag}[${k}="${attrs[k]}"]`;
  return tag + String(attrs.class || '').split(/\s+/).filter(Boolean).slice(0, 2).map(c => '.' + c).join('');
}
// A style caught in motion, like a progress bar at 69.58% and 68.18%.
function inMotion(a, b) {
  const numbers = s => s.match(/\d+(?:\.\d+)?/g) || [], x = numbers(a), y = numbers(b);
  return a.replace(/\d+(?:\.\d+)?/g, '#') === b.replace(/\d+(?:\.\d+)?/g, '#') && x.every((v, i) => v === y[i] || (v + y[i]).includes('.') && Math.abs(v - y[i]) <= 2);
}
// Where an element is: itself, and the nearest one around it that has an ID.
function placeOf(path) {
  const own = label(last(path));
  const around = attrsOf(last(path)).id ? null : path.slice(0, -1).reverse().find(n => attrsOf(n).id);
  return around ? `#${attrsOf(around).id} › ${own}` : own;
}

// The rules of a stylesheet that differ. For a rule in both, only the declarations that do.
function diffStyles(textA, textB) {
  const rulesA = textA.split('\n'), rulesB = textB.split('\n'), inA = new Set(rulesA), inB = new Set(rulesB);
  const parse = rule => { const m = /^([^{}]+)\{([^{}]*)\}$/.exec(rule.trim()); return m && { selector: m[1].trim(), lines: m[2].split(';').map(l => l.trim()).filter(Boolean) }; };
  const changed = { before: rulesA.filter(r => !inB.has(r)), after: rulesB.filter(r => !inA.has(r)) };
  const trim = (rules, others) => {
    const bySelector = new Map(others.map(parse).filter(Boolean).map(r => [r.selector, new Set(r.lines)]));
    return rules.map(rule => {
      const r = parse(rule), other = r && bySelector.get(r.selector);
      return other ? `${r.selector} { ${r.lines.filter(l => !other.has(l)).join('; ')} }` : rule;
    }).join('\n');
  };
  return { before: trim(changed.before, changed.after) || undefined, after: trim(changed.after, changed.before) || undefined };
}

const MAX_CHANGES = 500;
const pathOf = url => { try { const u = new URL(url); return (u.origin === 'null' ? url.split(/[?#]/)[0] : u.origin + u.pathname) + (/^#!?\/./.test(u.hash) ? u.hash.split('?')[0] : ''); } catch { return url || ''; } };

const pageAt = (t, step) => step.page || last(t.snapshots.filter(s => s.timestamp <= step.end)) || null;
const shotAt = (t, step) => step.shot || last(t.screenshots.filter(s => s.timestamp <= step.end)) || null;

// ── Requests and console messages ────────────────────────────────────────────
// Pairs the k-th occurrence of a key in A with the k-th in B, for each key function in turn: requests
// that run side by side finish in any order.
function pairUp(as, bs, keys) {
  const pairs = [];
  for (const key of keys) {
    const waiting = new Map();
    for (const b of bs) { const k = key(b, 'b'); waiting.has(k) ? waiting.get(k).push(b) : waiting.set(k, [b]); }
    as = as.filter(a => {
      const b = (waiting.get(key(a, 'a')) || []).shift();
      if (b) { pairs.push({ a, b }); bs = bs.filter(x => x !== b); }
      return !b;
    });
  }
  return [...pairs, ...as.map(a => ({ a, b: null })), ...bs.map(b => ({ a: null, b }))];
}

const header = (n, name) => { const e = Object.entries(n.response.headers || {}).find(([k]) => lower(k) === name); return e ? e[1] : undefined; };
const aborted = n => /ERR_ABORTED/.test(n.failureText || '');
// Still running when the trace ended, and not for long: that says when the test ended, not what the server did.
const cutOff = (n, t) => /^Pending/.test(n.failureText || '') && t.bounds.max - n.monotonicTime < 1000;
const failedRequest = n => !!n.failureText && !aborted(n) || n.status >= 400;
const fileOf = url => { const path = url.split(/[?#]/)[0]; return path.split('/').filter(Boolean).pop() || url; };
const shortUrl = url => { try { const u = new URL(url); return u.origin === 'null' ? url : u.pathname + u.search + (/^#!?\/./.test(u.hash) ? u.hash : ''); } catch { return url; } };
const statusOf = n => n.failureText && !n.status ? n.failureText.replace(/^net::/, '') : String(n.status || '—');

// The sites that the test was on, so that api.shop.example belongs to www.shop.example.
const siteOf = url => { try { const h = new URL(url).hostname; return /^[\d.]+$|:/.test(h) ? h : h.split('.').slice(-2).join('.'); } catch { return ''; } };
const isPing = n => n.resourceType === 'Ping';

// ── Words for a step's differences ───────────────────────────────────────────
const isDisplayed = c => /^executeScript.*is_displayed/.test(c.title);
const commandName = c => isDisplayed(c) ? 'Displayed' : c.name;

const SIZE_ONLY = /^<(?:image )?[\d.,]+ KB>$/; // recorded instead of a page's source or a screenshot
function describeChange(c) {
  if (c.kind === 'text' || c.kind === 'attribute') {
    const what = `${c.where}: ${c.name || 'text'}`;
    if (c.before !== undefined && c.after !== undefined) return `${what} ${quoteBoth(c.before, c.after)}`;
    const value = c.before ?? c.after;
    return `${what}${value ? ' ' + quote(value) : ''} only in ${c.after === undefined ? 'A' : 'B'}`;
  }
  if (c.kind === 'style') return `stylesheet changed: ${c.name}`;
  return `${c.where} only in ${c.kind === 'removed' ? 'A' : 'B'}`;
}

const counts = reason => !reason.minor && !reason.again;
const MAX_LISTED = 5; // per step, of requests and of DOM differences. The tabs have all.
function rank(reason) { return ['failed', 'step', 'result', 'network', 'console', 'dom', 'ui'].indexOf(reason.type) + (reason.minor || reason.again ? 10 : 0); }
const differs = r => r.reasons.some(counts);

// ── Screenshots ──────────────────────────────────────────────────────────────
async function pixelsOf(src) {
  const img = new Image();
  img.src = src;
  await img.decode();
  const canvas = document.createElement('canvas');
  canvas.width = img.naturalWidth; canvas.height = img.naturalHeight;
  const g = canvas.getContext('2d', { willReadFrequently: true });
  g.drawImage(img, 0, 0);
  return g.getImageData(0, 0, canvas.width, canvas.height);
}

const CELL = 32, TOLERANCE = 24; // of 255 per color: text smoothing varies a little
// Counts the pixels that differ and which cells of a grid they're in. Draws them over B, if given a canvas.
async function comparePixels(shotA, shotB, cssWidth, canvas) {
  const [a, b] = await Promise.all([pixelsOf(shotA.resourcePath), pixelsOf(shotB.resourcePath)]);
  const width = Math.max(a.width, b.width), height = Math.max(a.height, b.height);
  const out = canvas && new ImageData(width, height), cells = new Map();
  let changed = 0;
  for (let y = 0; y < height; y++)
    for (let x = 0; x < width; x++) {
      const i = (y * a.width + x) * 4, j = (y * b.width + x) * 4;
      const inA = x < a.width && y < a.height, inB = x < b.width && y < b.height;
      const differ = !inA || !inB || Math.abs(a.data[i] - b.data[j]) > TOLERANCE
        || Math.abs(a.data[i + 1] - b.data[j + 1]) > TOLERANCE || Math.abs(a.data[i + 2] - b.data[j + 2]) > TOLERANCE;
      if (differ) {
        changed++;
        const cell = (y / CELL | 0) * 1000 + (x / CELL | 0);
        cells.set(cell, (cells.get(cell) || 0) + 1);
      }
      if (out) {
        const o = (y * width + x) * 4, gray = inB ? 200 + (b.data[j] * 0.3 + b.data[j + 1] * 0.59 + b.data[j + 2] * 0.11) * 55 / 255 : 230;
        out.data[o] = differ ? 214 : gray; out.data[o + 1] = differ ? 0 : gray; out.data[o + 2] = differ ? 110 : gray; out.data[o + 3] = 255;
      }
    }
  if (out) { canvas.width = width; canvas.height = height; canvas.getContext('2d').putImageData(out, 0, 0); }
  // Less than a few letters: a blinking text cursor, for example.
  const ratio = b.width / (cssWidth || b.width);
  return { changed, percent: changed / (width * height) * 100, cells, sizes: a.width !== b.width || a.height !== b.height ? [`${a.width}×${a.height}`, `${b.width}×${b.height}`] : null, visible: changed >= 40 * Math.max(1, ratio * ratio), least: 40 * Math.max(1, ratio * ratio) };
}
const percentText = p => p < 0.1 ? 'under 0.1%' : p.toFixed(1) + '%';

// ── Comparing ────────────────────────────────────────────────────────────────
// Compares two traces, as read by loadTrace. A is the baseline.
function compareRuns(A, B) {
  // What counts as the same.
  // Two runs of one app often have different addresses: a free port, or staging and production. Those
  // are treated as the same site, by reading B's address as A's.
  const sites = (() => {
    const originOf = u => { try { const o = new URL(u); return /^https?:$/.test(o.protocol) ? o.origin : null; } catch { return null; } };
    const originsOf = t => [...new Set([...t.captured.map(s => s.frameUrl), ...t.network.map(n => n.url)].map(originOf).filter(Boolean))];
    const inA = originsOf(A), inB = originsOf(B);
    const onlyA = inA.filter(o => !inB.includes(o)), onlyB = inB.filter(o => !inA.includes(o));
    const pairs = [];
    const pair = (a, b) => { pairs.push({ a, b }); onlyA.splice(onlyA.indexOf(a), 1); onlyB.splice(onlyB.indexOf(b), 1); };
    if (inA[0] && inA[0] === onlyA[0] && inB[0] === onlyB[0]) pair(onlyA[0], onlyB[0]);
    for (const a of [...onlyA]) {
      const b = onlyB.find(o => new URL(o).hostname === new URL(a).hostname);
      if (b) pair(a, b);
    }
    // api.shop.example and api.staging.shop.example: whichever answered the most of the same requests.
    const asked = (t, origin) => new Set(t.network.filter(n => originOf(n.url) === origin).map(n => n.method + new URL(n.url).pathname).filter(p => !/^[A-Z]+\/(favicon\.ico)?$/.test(p)));
    for (const a of [...onlyA]) {
      const inBoth = o => [...asked(B, o)].filter(p => mine.has(p)).length, mine = asked(A, a);
      const b = onlyB.filter(inBoth).sort((x, y) => inBoth(y) - inBoth(x))[0];
      if (b) pair(a, b);
    }
    return pairs;
  })();
  const readAsA = (() => {
    const swap = new Map();
    for (const { a, b } of sites) {
      swap.set(b, a);
      swap.set(encodeURIComponent(b), encodeURIComponent(a));
      if (new URL(b).port) swap.set(new URL(b).host, new URL(a).host);
    }
    if (!swap.size) return s => s;
    // Whole addresses only: ":500" isn't the start of ":5001", and "shop.test" isn't "shop.test.example" or "my-shop.test".
    const literal = k => k.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    const addresses = [...swap.keys()].map(k => (k.startsWith('http') ? '' : '(?<![\\w.-])') + literal(k));
    const pattern = new RegExp(`(?:${addresses.join('|')})(?![\\w-]|\\.\\w|:\\d|%3A\\d)`, 'g');
    return s => s.replace(pattern, m => swap.get(m));
  })();
  const same = { a: s => s == null ? '' : String(s), b: s => s == null ? '' : readAsA(String(s)) };
  const tidy = (side, s) => steady(same[side](s));
  // Math.random() is a common way to get past the cache.
  const tidyUrl = (side, s) => tidy(side, s).replace(/\b0\.\d{10,}/g, '{id}');

  // The steps of one run. What a wait repeated until it passed or gave up is one step, because how often
  // it asked says nothing: [find, read text] × 7 and × 3 are the same two steps.
  function stepsOf(t, side) {
    const inner = new Map();
    for (const c of t.commands) if (c.actionId && !c.isInternal) inner.set(c.actionId, [...(inner.get(c.actionId) || []), c]);
    const steps = [];
    for (const item of t.items) {
      steps.push({ tries: [item], name: tidy(side, item.title), reads: readsOnly(item) });
      for (let k = 1; k <= 4 && 2 * k <= steps.length; k++) {
        const now = steps.slice(-k), before = steps.slice(-2 * k, -k);
        // A click can be tried again too, but one that worked and is repeated is another click.
        if (!now.every((s, i) => s.name === before[i].name && (s.reads || last(before[i].tries).failed)
          && s.tries[0].data.step === before[i].tries[0].data.step)) continue;
        const paused = now[0].tries[0].start - last(last(before).tries).end >= PAUSE;
        if (!paused && !before.some(s => last(s.tries).failed)) continue;
        before.forEach((s, i) => s.tries.push(...now[i].tries));
        steps.length -= k;
        break;
      }
    }
    for (const s of steps) {
      const item = last(s.tries);
      Object.assign(s, {
        side, item, data: item.data, kind: item.kind, title: item.title, failed: item.failed,
        start: s.tries[0].start, end: item.end,
        command: item.kind === 'action' ? item.data.seleniumCommandName : item.data.name,
        results: item.kind === 'action' ? inner.get(item.id) || [] : [item.data], // null results aren't in the trace
        error: item.kind === 'action' ? item.data.errorMessage : item.data.error,
      });
      s.outcome = s.failed + ' ' + s.results.map(c => tidy(side, c.error ?? c.result));
      // The page after the step. A wait that gives up is only captured at its first attempt.
      const withPage = item.kind !== 'action' ? null
        : item.data.afterSnapshotId || !s.failed ? item : s.tries.find(i => i.data.afterSnapshotId) || item;
      s.page = withPage && t.snapshotById.get(withPage.data.afterSnapshotId) || null;
      s.shot = withPage && t.screenshots.find(x => x.screenshotId === withPage.data.afterScreenshotId) || null;
    }
    return steps;
  }

  const rows = align(stepsOf(A, 'a'), stepsOf(B, 'b'), (a, b) => a.name === b.name && a.kind === b.kind && a.outcome === b.outcome, stepScore)
    .map(([a, b], i) => ({ n: i + 1, a, b, reasons: [], requests: [], messages: [], dom: null, ui: null }));

  // Where one run stopped early, the other one's remaining steps aren't differences of their own.
  const stopped = (() => {
    const both = rows.map(r => r.a && r.b ? 1 : 0).lastIndexOf(1);
    const rest = rows.slice(both + 1);
    for (const [side, other, t] of [['a', 'b', B], ['b', 'a', A]])
      if (both >= 0 && rest.length && rest.every(r => r[side]) && lower(t.meta.status) === 'failed') {
        for (const r of rest) r.rest = true;
        return { row: rest[0], side, other, count: rest.length };
      }
    return null;
  })();

  // A wait can also end on a slightly different sequence of lookups. An extra lookup next to the same
  // one in both runs is that, not a difference.
  for (let from = 0; from < rows.length;) {
    let to = from;
    while (to < rows.length && (rows[to].a || rows[to].b).reads) to++;
    const stretch = rows.slice(from, to), shared = new Set(stretch.filter(r => r.a && r.b).map(r => r.a.name));
    for (const r of stretch) if (!(r.a && r.b) && !(r.a || r.b).failed && shared.has((r.a || r.b).name)) r.extra = true;
    from = to + 1;
  }

  // The attributes worth comparing, by the name to show. Live state replaces the markup it started from.
  function comparable(n, side) {
    const attrs = attrsOf(n), out = {};
    for (const [k, v] of Object.entries(attrs)) {
      if (k in LIVE) out[LIVE[k]] = same[side](v);
      else if (!k.startsWith('__') && k !== 'nonce' && !GENERATED.test(k) && !/^on/i.test(k) && !(`__st_${k}_` in attrs)) out[k] = same[side](v);
    }
    if (lower(attrs.type) === 'hidden' && TOKEN.test(attrs.name || attrs.id || '')) delete out.value;
    return out;
  }

  // Browsers write the rules of a stylesheet differently, so styles only compare within one browser.
  const sameBrowser = lower(A.meta.browserName) === lower(B.meta.browserName);

  const hashes = { a: new WeakMap(), b: new WeakMap() };
  function hash(n, side) {
    if (typeof n === 'string') return hashText(words(tidy(side, n)));
    if (n[0] === 'STYLE' && !sameBrowser) return 0;
    let h = hashes[side].get(n);
    if (h === undefined) {
      const attrs = comparable(n, side);
      const parts = [n[0], ...Object.keys(attrs).sort().map(k => k + '=' + steady(attrs[k])), '>', ...childrenOf(n).map(c => hash(c, side))];
      hashes[side].set(n, h = hashText(parts.join('\n')));
    }
    return h;
  }
  function nodeScore(a, b) {
    const textA = typeof a === 'string', textB = typeof b === 'string';
    if (textA || textB) return textA && textB ? 1 : 0;
    if (a[0] !== b[0]) return 0;
    const nameA = tidy('a', nameIn(attrsOf(a))), nameB = tidy('b', nameIn(attrsOf(b)));
    // "item-17" and "item-23" are the same element with a generated number.
    if (nameA && nameB) return nameA === nameB ? 80 : nameA.replace(/\d+/g, '#') === nameB.replace(/\d+/g, '#') ? 30 : 0;
    if (nameA || nameB) return 5;
    return 10 + (attrsOf(a).class === attrsOf(b).class ? 20 : 0) + (textIn(a) === textIn(b) ? 30 : 0);
  }

  // The differences between two snapshots, and which nodes to outline on either side.
  function diffPages(snapA, snapB) {
    const changes = [], marks = { a: new Map(), b: new Map() };
    const urlA = pathOf(snapA.frameUrl), urlB = pathOf(same.b(snapB.frameUrl));
    if (steady(urlA) !== steady(urlB)) return { changes, marks, otherPage: [urlA, pathOf(snapB.frameUrl)] };
    if (!snapA.compactDomTree || !snapB.compactDomTree) return null;

    const add = (kind, path, nodeA, nodeB, what = {}) => {
      if (changes.length >= MAX_CHANGES) return;
      const where = placeOf(path), id = changes.length;
      if (nodeA && !marks.a.has(nodeA)) marks.a.set(nodeA, id);
      if (nodeB && !marks.b.has(nodeB)) marks.b.set(nodeB, id);
      changes.push({ kind, where, id, ...what, key: steady([kind, where, what.name, what.before, same.b(what.after)].join('\n')), on: { a: marks.a.get(nodeA), b: marks.b.get(nodeB) } });
    };
    const summary = n => { const t = everyText(n); return t.length > 160 ? t.slice(0, 160) + '…' : t; };
    const everyText = n => typeof n === 'string' ? words(n) : lower(n[0]) === 'style' ? '' : childrenOf(n).map(everyText).filter(Boolean).join(' ');

    const visit = (a, b, path) => {
      if (hash(a, 'a') === hash(b, 'b')) return;
      const here = [...path, a];
      if (a[0] === 'STYLE') {
        const href = attrsOf(b).__selenium_href__;
        add('style', here, null, null, { name: href ? href.split('?')[0].split('/').pop() : 'styles in the page',
          ...diffStyles(same.a(childrenOf(a).join('\n')), same.b(childrenOf(b).join('\n'))) });
        return;
      }
      const attrsA = comparable(a, 'a'), attrsB = comparable(b, 'b');
      for (const name of new Set([...Object.keys(attrsA), ...Object.keys(attrsB)]))
        if (attrsA[name] === undefined || attrsB[name] === undefined || steady(attrsA[name]) !== steady(attrsB[name]) && !(name === 'style' && inMotion(attrsA[name], attrsB[name]))) add('attribute', here, a, b, { name, before: attrsA[name], after: attrsB[name] });
      const kids = align(childrenOf(a), childrenOf(b), (x, y) => hash(x, 'a') === hash(y, 'b'),
        (x, y) => hash(x, 'a') === hash(y, 'b') ? 100 : nodeScore(x, y));
      for (const [x, y] of kids) {
        if (x && y && typeof x !== 'string') { visit(x, y, here); continue; }
        if (x && y) { if (words(tidy('a', x)) !== words(tidy('b', y))) add('text', here, a, b, { before: words(x), after: words(y) }); continue; }
        const n = x || y;
        if (typeof n === 'string') add('text', here, a, b, x ? { before: words(x) } : { after: words(y) });
        else add(x ? 'removed' : 'added', [...here, n], x, y, x ? { before: summary(x) } : { after: summary(y) });
      }
    };
    visit(snapA.compactDomTree, snapB.compactDomTree, []);
    return { changes, marks };
  }

  // Snapshots without one of their own show the page as last captured. Those aren't compared: they can be
  // from before the page finished loading in one run only.
  const comparesPages = r => r.a && r.b && (r.a.page && r.b.page || (r.a.page || r.b.page) && r.a.failed !== r.b.failed);
  let known = new Set(); // differences that were already there at the previous compared step
  for (const r of rows) {
    if (!comparesPages(r)) continue;
    const pageA = pageAt(A, r.a), pageB = pageAt(B, r.b);
    const diff = pageA && pageB && typeof pageA.dialog !== 'string' && typeof pageB.dialog !== 'string' ? diffPages(pageA, pageB) : null;
    if (!diff) continue;
    const keys = diff.otherPage ? ['page ' + diff.otherPage] : diff.changes.map(c => c.key);
    for (const c of diff.changes) c.again = known.has(c.key);
    r.dom = { ...diff, fresh: keys.filter(k => !known.has(k)).length, total: keys.length };
    known = new Set(keys);
  }
  // Which of them are gone the next time the same page was captured: the page may just have been loading.
  const compared = rows.filter(r => r.dom && !r.dom.otherPage), place = c => steady(`${c.where}\n${c.name}`);
  compared.forEach((r, i) => {
    const next = compared[i + 1];
    if (!next || pathOf(pageAt(A, r.a).frameUrl) !== pathOf(pageAt(A, next.a).frameUrl)) return;
    const still = new Set(next.dom.changes.map(place));
    for (const c of r.dom.changes) if (!still.has(place(c))) c.gone = next.n;
  });

  const rowOf = (() => {
    const byAction = { a: new Map(), b: new Map() };
    for (const r of rows) for (const side of ['a', 'b']) if (r[side]) for (const i of r[side].tries) byAction[side].set(i.id, r);
    return (side, actionId, time) => byAction[side].get(actionId)
      || last(rows.filter(r => r[side] && r[side].start <= time)) || rows.find(r => r[side]) || null;
  })();

  const visited = new Set([A, B].flatMap(t => t.captured.map(s => siteOf(s.frameUrl))));
  const elsewhere = n => !visited.has(siteOf(n.url));
  // Analytics, sent without waiting for an answer or to another site that answers with nothing to use, and Cloudflare's checks.
  const reportsOnly = n => isPing(n) || /^https?:\/\/[^/]+\/cdn-cgi\//.test(n.url)
    || elsewhere(n) && /collect|beacon|analytic|telemetry|track|metric|event|log/i.test(n.url.split('?')[0]) && (!n.status || n.status === 204 || Number(header(n, 'content-length') ?? NaN) < 64);

  // The parts of an address that differ, as one with many parameters is too long to read.
  function urlChange(a, b) {
    const parts = url => { const [path, query = ''] = url.split('#')[0].split('?'); return { path, query: query.split('&').map(p => p.split(/=(.*)/s)) }; };
    const x = parts(a), y = parts(b), readable = v => { try { return decodeURIComponent(v); } catch { return v; } };
    const changed = x.query.map(([name, value = ''], i) => ({ name, a: value, b: (y.query[i] || [])[1] || '' })).filter(p => tidyUrl('a', p.a) !== tidyUrl('b', p.b));
    if (tidyUrl('a', x.path) !== tidyUrl('b', y.path) || !changed.length || x.query.map(p => p[0]).join() !== y.query.map(p => p[0]).join())
      return `URL: ${quoteBoth(shortUrl(a), shortUrl(b), 120)}`;
    return changed.slice(0, 3).map(p => `${p.name} ${quoteBoth(readable(p.a), readable(p.b))}`).join(', ') + (changed.length > 3 ? ` and ${count(changed.length - 3, 'more parameter')}` : '');
  }

  // What differs in a request. `minor` is shown, but isn't counted.
  function requestDiffs({ a, b }) {
    if (!a || !b) return [];
    const out = [], add = (text, minor) => out.push({ text, minor });
    const unchanged = n => n.status === 304 ? 200 : n.status;
    if (unchanged(a) !== unchanged(b) || !!a.failureText !== !!b.failureText)
      add(`${statusOf(a)} → ${statusOf(b)}`, aborted(a) || aborted(b) || cutOff(a, A) || cutOff(b, B));
    const report = reportsOnly(a) && reportsOnly(b);
    if (tidyUrl('a', a.url) !== tidyUrl('b', b.url)) add(urlChange(a.url, b.url), report);
    if (tidy('a', a.request.postData) !== tidy('b', b.request.postData)) add('sent data differs', report);
    if (a.bodyPath && b.bodyPath) {
      if (tidyBody('a', a) !== tidyBody('b', b)) add('content changed');
    } else if (unchanged(a) === unchanged(b)) {
      const sizeA = header(a, 'content-length'), sizeB = header(b, 'content-length');
      if (sizeA && sizeB && sizeA !== sizeB && a.status !== 304 && b.status !== 304)
        // Another site changes its scripts whenever it likes, and random IDs compress a few bytes differently.
        add(`response size ${sizeA} → ${sizeB} bytes`, elsewhere(a) || !!header(a, 'content-encoding') && Math.abs(sizeA - sizeB) <= 16);
    }
    if (a.mimeType !== b.mimeType && a.status === b.status) add(`type ${a.mimeType || '—'} → ${b.mimeType || '—'}`);
    const slower = netTime(b) - netTime(a);
    if (Math.abs(slower) >= 1000 && Math.max(netTime(a), netTime(b)) > 3 * Math.min(netTime(a), netTime(b)))
      add(`${fmtTime(Math.abs(slower))} ${slower > 0 ? 'slower' : 'faster'}`, true);
    return out;
  }
  function tidyBody(side, n) {
    const url = (side === 'a' ? A : B).res(n.bodyPath);
    if (!sites.length || !url.startsWith('data:text/css;base64,')) return url;
    return same[side](new TextDecoder().decode(Uint8Array.from(atob(url.slice(url.indexOf(',') + 1)), c => c.charCodeAt(0))));
  }

  // A run without any requests wasn't able to record them (Firefox, or turned off). That isn't a difference.
  const hasNetwork = A.network.length > 0 && B.network.length > 0;
  const asked = t => !hasNetwork ? [] : t.network.filter(n => /^(https?|file|wss?):/.test(n.url));
  const requests = pairUp(asked(A), asked(B), [
    (n, s) => n.method + ' ' + same[s](n.url),
    (n, s) => n.method + ' ' + tidyUrl(s, n.url),
    (n, s) => { const [path, query = ''] = same[s](n.url).split('?'); return `${n.method} ${path}?${query.split('&').map(p => p.split('=')[0]).sort()}`; },
    (n, s) => n.method + ' ' + steady(same[s](n.url).split('?')[0]).replace(/\/\d+(?=\/|$)/g, '/#'),
  ]);
  const seen = new Set();
  for (const p of requests) {
    p.rowA = p.a && rowOf('a', p.a.actionId, p.a.monotonicTime);
    p.rowB = p.b && rowOf('b', p.b.actionId, p.b.monotonicTime);
    p.row = p.rowB || p.rowA;
    p.start = p.a ? p.a.monotonicTime - A.bounds.min : p.b.monotonicTime - B.bounds.min;
    p.diffs = requestDiffs(p);
    if (!p.a || !p.b) {
      const n = p.a || p.b, side = p.a ? 'a' : 'b';
      const again = n.method === 'GET' && requests.some(q => q.a && q.b && same.a(q.a.url) === same[side](n.url));
      p.diffs.push({ text: again ? `once more in ${side.toUpperCase()}` : `only in ${side.toUpperCase()}`, minor: again || aborted(n) || reportsOnly(n) || p.row && p.row.rest });
    }
  }
  requests.sort((x, y) => x.start - y.start);
  for (const p of requests) {
    p.differs = p.diffs.some(d => !d.minor);
    const key = `${(p.a || p.b).method} ${p.a ? p.a.url : same.b(p.b.url)} ${p.diffs.map(d => d.text)}`;
    p.again = p.differs && seen.has(key);
    seen.add(key);
    for (const r of new Set([p.rowA, p.rowB])) if (r) r.requests.push(p);
  }

  const messageKey = (m, s) => m.level + ' ' + tidy(s, m.text);
  const messages = pairUp(A.consoleMsgs, B.consoleMsgs, [
    messageKey,
    (m, s) => m.level + ' ' + tidy(s, m.text).replace(/\d+/g, '#'),
  ]);
  const inBoth = new Set(messages.filter(p => p.a && p.b).map(p => messageKey(p.a, 'a')));
  for (const p of messages) {
    p.rowA = p.a && rowOf('a', p.a.actionId, p.a.time);
    p.rowB = p.b && rowOf('b', p.b.actionId, p.b.time);
    p.row = p.rowB || p.rowA;
    p.start = p.a ? p.a.time - A.bounds.min : p.b.time - B.bounds.min;
    p.numbers = p.a && p.b && tidy('a', p.a.text) !== tidy('b', p.b.text);
    // One that both runs have, but not as often: how often says little, as with the attempts of a wait.
    p.more = (!p.a || !p.b) && inBoth.has(messageKey(p.a || p.b, p.a ? 'a' : 'b'));
    p.differs = (!p.a || !p.b) && !p.more && !(p.row && p.row.rest);
    for (const r of new Set([p.rowA, p.rowB])) if (r) r.messages.push(p);
  }
  messages.sort((x, y) => x.start - y.start);

  // The commands of a step in both runs, for as long as they are the same ones.
  function resultPairs(r) {
    const out = [];
    for (let i = 0; i < Math.max(r.a.results.length, r.b.results.length); i++) {
      const a = r.a.results[i], b = r.b.results[i];
      if (a && b && a.name !== b.name) break;
      const name = commandName(a || b), textA = a && (a.error ?? a.result), textB = b && (b.error ?? b.result);
      out.push({ name, a: textA, b: textB, differs: !!a && !!b && !a.error && !b.error && !SIZE_ONLY.test(textA)
        && ((textA == null) !== (textB == null) || tidy('a', textA) !== tidy('b', textB)) });
    }
    return out;
  }

  const read = new Set(); // results that differed before: a test often reads the same text twice
  for (const r of rows) {
    const say = (type, text, tab, more = {}) => r.reasons.push({ type, text, tab, ...more });
    const only = r.a ? 'a' : 'b', step = r.a || r.b;
    if (!r.a || !r.b) {
      if (r.rest) say('step', `${stopped.other.toUpperCase()} had already stopped`, 'step', { again: true });
      else if (r.extra) say('step', `A lookup that ran once more in ${only.toUpperCase()}`, 'step', { minor: true });
      else say('step', `Only in ${only.toUpperCase()}: ${short(step.title)}`, 'step', { only });
    } else {
      if (r.a.failed !== r.b.failed) say('failed', `Failed in ${r.a.failed ? 'A' : 'B'} only: ${short(errorText((r.a.failed ? r.a : r.b).error) || 'no message', 200)}`, 'step');
      else if (r.a.failed && tidy('a', errorText(r.a.error)) !== tidy('b', errorText(r.b.error))) say('failed', 'Failed in both, with different errors', 'step');
      if (r.a.name !== r.b.name) say('step', `${short(r.a.title)} → ${short(r.b.title)}`, 'step');
      for (const p of resultPairs(r)) {
        if (!p.differs) continue;
        const of = p.name === 'Displayed' ? '' : r.a.data.displaySelector || r.a.title.slice(r.a.data.name?.length + 1);
        const text = `${p.name}${of ? ' of ' + short(of, 50).replace(/^css selector=/, '') : ''}: ${quoteBoth(p.a, p.b)}`;
        say('result', text, 'step', { again: read.has(text) });
        read.add(text);
      }
      const dialog = d => typeof d.afterDialog === 'string' ? d.afterDialog : undefined;
      if (tidy('a', dialog(r.a.data)) !== tidy('b', dialog(r.b.data)) || (dialog(r.a.data) === undefined) !== (dialog(r.b.data) === undefined))
        say('step', `Dialog: ${quote(dialog(r.a.data))} → ${quote(dialog(r.b.data))}`, 'step');
    }
    const said = [];
    for (const p of r.requests) if (p.row === r) for (const d of p.diffs)
      said.push({ text: `${(p.a || p.b).method} ${short(shortUrl((p.b || p.a).url), 120)}: ${d.text}`, minor: d.minor, again: p.again, bad: [p.a, p.b].some(n => n && failedRequest(n)) });
    // Failed requests first. Another page can mean dozens of others.
    const news = said.filter(counts).sort((x, y) => y.bad - x.bad), listed = news.length > MAX_LISTED + 1 ? news.slice(0, MAX_LISTED) : news;
    for (const { text } of listed) say('network', text, 'network');
    if (news.length > listed.length) say('network', count(news.length - listed.length, 'more network difference'), 'network');
    for (const { text, minor, again } of said.filter(x => !counts(x))) say('network', text, 'network', { minor, again });
    const logged = new Map();
    for (const p of r.messages) if (p.row === r && p.differs) {
      const text = `Console ${(p.a || p.b).level} only in ${p.a ? 'A' : 'B'}: ${short((p.a || p.b).text)}`;
      logged.set(text, (logged.get(text) || 0) + 1);
    }
    for (const [text, times] of logged) say('console', text + (times > 1 ? ` (${times} times)` : ''), 'console');
    if (r.dom && r.dom.otherPage) say('dom', `Different page: ${shortUrl(r.dom.otherPage[0])} → ${shortUrl(r.dom.otherPage[1])}`, 'dom', { again: !r.dom.fresh });
    else if (r.dom) {
      const fresh = r.dom.changes.filter(c => !c.again);
      for (const c of fresh.slice(0, MAX_LISTED)) say('dom', describeChange(c) + (c.gone ? ` (gone at step ${c.gone})` : ''), 'dom', { change: c.on });
      if (fresh.length > MAX_LISTED) say('dom', `${count(fresh.length - MAX_LISTED, 'more DOM difference')}`, 'dom');
      if (r.dom.total > fresh.length) say('dom', `${count(r.dom.total - fresh.length, 'DOM difference')} from an earlier step`, 'dom', { again: true });
    }
    r.reasons.sort((x, y) => rank(x) - rank(y));
  }

  return { A, B, sites, same, tidy, rows, rowOf, stopped, requests, messages, hasNetwork, resultPairs, shots: { at: 0, before: new Map(), sizes: '', shown: null }, done: false };
}

const cssWidthOf = t => last(t.snapshots)?.viewport?.width;
// Compares the screenshots of a comparison for about 50 ms, as all of them take a while for a long trace,
// and remembers where it was. Returns the rows that got a difference.
async function compareScreenshots(c) {
  const started = performance.now(), shots = c.shots, found = [];
  const scrolled = page => Math.round(page && attrsOf(page.compactDomTree || []).__st_scroll_top_ || 0);
  while (shots.at < c.rows.length && performance.now() - started < 50) {
    const r = c.rows[shots.at++];
    if (!(r.a && r.b && r.a.shot && r.b.shot && r.a.shot.resourcePath && r.b.shot.resourcePath)) continue;
    const shown = shots.shown;
    shots.shown = null;
    if (r.a.shot.resourcePath !== r.b.shot.resourcePath)
      try { r.ui = await comparePixels(r.a.shot, r.b.shot, cssWidthOf(c.B)); } catch { continue; }
    const visible = r.ui && r.ui.visible;
    // Only when the page is still the same one, and nothing is left of it.
    const samePage = shown && r.a.page && shown.row.a.page && pathOf(r.a.page.frameUrl) === pathOf(shown.row.a.page.frameUrl);
    if (samePage && !(visible && (r.ui.sizes || [...shown.row.ui.cells.keys()].some(cell => r.ui.cells.has(cell))))) {
      shown.reason.text += ` (gone at step ${r.n})`;
      found.push(shown.row);
    }
    if (!visible) {
      shots.before = new Map();
      continue;
    }
    r.ui.again = r.ui.sizes ? shots.sizes === String(r.ui.sizes) : [...r.ui.cells].reduce((sum, [cell, n]) => shots.before.has(cell) ? sum : sum + n, 0) < r.ui.least;
    const [topA, topB] = [scrolled(r.a.page), scrolled(r.b.page)];
    const reason = { type: 'ui', tab: 'ui', again: r.ui.again, text: r.ui.sizes ? `Screenshots have different sizes: ${r.ui.sizes.join(' → ')}`
      : `${percentText(r.ui.percent)} of the screenshot looks different${r.ui.again ? ', in the same places as before' : ''}${topA === topB ? '' : `; the page is scrolled to ${topA} px in A and ${topB} px in B`}` };
    r.reasons.push(reason);
    r.reasons.sort((x, y) => rank(x) - rank(y));
    found.push(r);
    if (r.ui.sizes) shots.sizes = String(r.ui.sizes);
    shots.before = r.ui.cells;
    shots.shown = r.ui.again ? null : { reason, row: r };
  }
  c.done = shots.at >= c.rows.length;
  return found;
}
