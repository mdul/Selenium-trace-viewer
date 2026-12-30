using OpenQA.Selenium;
using SeleniumTraceViewer.Model;
using System.Text.Json;

namespace SeleniumTraceViewer.Capture;

/// <summary>
/// Captures DOM snapshots as nested arrays: <c>[NODENAME, {attrs}, ...children]</c>, with text
/// nodes as strings. Live state that isn't in the markup (input values, checked/selected, scroll
/// offsets, open dialogs, shadow roots, constructed stylesheets) is recorded in <c>__st_*</c>
/// attributes, which the viewer re-applies when it renders the snapshot.
///
/// Every snapshot is self-contained: scripts are dropped, readable &lt;link&gt; stylesheets are
/// inlined as &lt;style&gt;, and all URLs are made absolute so the viewer can map them to bodies
/// captured by <see cref="NetworkCollector"/>.
///
/// The serializer is adapted from Playwright's snapshotterInjected.ts (Apache-2.0, © Microsoft).
/// </summary>
internal class DomSnapshotCollector
{
    private static readonly string SerializerScript = @"/*trace:dom-snapshot*/
var targetElement = arguments[0], targetId = arguments[1], sensitiveSelector = arguments[2] || null;
var kRedacted = '[redacted]';
function isSensitive(el) {
  if (!sensitiveSelector) return false;
  try { return el.matches(sensitiveSelector); } catch (e) { return true; }
}
var kShadow = '__st_shadow_root_', kValue = '__st_value_', kChecked = '__st_checked_',
    kSelected = '__st_selected_', kScrollTop = '__st_scroll_top_', kScrollLeft = '__st_scroll_left_',
    kStyleSheet = '__st_style_sheet_', kTarget = '__st_target__', kCurrentSrc = '__st_current_src__',
    kBoundingRect = '__st_bounding_rect__', kPopoverOpen = '__st_popover_open_', kDialogOpen = '__st_dialog_open_',
    kCustomElements = '__st_custom_elements__', kFrameSrc = '__selenium_src__', kHref = '__selenium_href__';
var started = performance.now();
var nodeCount = 0, MAX_NODES = 60000;
var definedCustomElements = new Set();

function abs(url, base) {
  if (!url) return url;
  try { return new URL(url, base || document.baseURI).href; } catch (e) { return url; }
}
function sanitizeUrl(url) {
  return /^\s*(javascript|vbscript):/i.test(url) ? '' : url;
}
function absSrcSet(srcset) {
  return srcset.split(',').map(function (part) {
    part = part.trim();
    var i = part.lastIndexOf(' ');
    if (i === -1) return sanitizeUrl(abs(part));
    return sanitizeUrl(abs(part.substring(0, i).trim())) + part.substring(i);
  }).join(', ');
}
function absCss(text, base) {
  return text.replace(/url\(\s*(['""]?)([^'"")]+)\1\s*\)/g, function (m, q, u) {
    if (/^(data|blob|about):/i.test(u) || u.charAt(0) === '#') return m;
    return 'url(' + q + abs(u, base) + q + ')';
  });
}
function sheetText(sheet, base) {
  var rules = [];
  for (var i = 0; i < sheet.cssRules.length; i++) rules.push(sheet.cssRules[i].cssText);
  return absCss(rules.join('\n'), base);
}

function visit(node, inHead) {
  if (++nodeCount > MAX_NODES) return null;
  var type = node.nodeType;
  var name = type === 11 ? 'template' : node.nodeName;
  if (type !== 1 && type !== 11 && type !== 3) return null;
  // The recorded browser runs JavaScript, so <noscript> content was never displayed.
  if (name === 'SCRIPT' || name === 'NOSCRIPT') return null;
  if (type === 3) return node.nodeValue || '';

  if (name === 'LINK') {
    var rel = (node.getAttribute('rel') || '').toLowerCase();
    if (rel === 'preload' || rel === 'prefetch' || rel === 'modulepreload') return null;
    if (rel.indexOf('stylesheet') !== -1 && node.sheet) {
      try {
        if (node.sheet.disabled) return null;
        var linkAttrs = {}; linkAttrs[kHref] = node.href;
        if (node.media) linkAttrs.media = node.media;
        return ['STYLE', linkAttrs, sheetText(node.sheet, node.href)];
      } catch (e) { /* cross-origin sheet: keep the <link> */ }
    }
  }
  if (name === 'META' && (node.httpEquiv || '').toLowerCase() === 'content-security-policy') return null;
  if ((name === 'IFRAME' || name === 'FRAME') && inHead) return null;
  if (name === 'STYLE') {
    var css = '';
    try { css = node.sheet ? sheetText(node.sheet, document.baseURI) : ''; } catch (e) {}
    var styleAttrs = {};
    if (node.media) styleAttrs.media = node.media;
    return ['STYLE', styleAttrs, css || absCss(node.textContent || '', document.baseURI)];
  }

  var attrs = {};
  var result = [name, attrs];
  if (type === 11) attrs[kShadow] = 'open';

  var sensitive = false;
  if (type === 1) {
    var el = node;
    sensitive = isSensitive(el);
    if (el.localName.indexOf('-') !== -1 && window.customElements && window.customElements.get(el.localName))
      definedCustomElements.add(el.localName);
    for (var i = 0; i < el.attributes.length; i++) {
      var an = el.attributes[i].name, av = el.attributes[i].value;
      if (name === 'LINK' && an === 'integrity') continue;
      if ((name === 'IFRAME' || name === 'FRAME') && (an === 'src' || an === 'srcdoc' || an === 'sandbox')) continue;
      if (name === 'DIALOG' && an === 'open') continue;
      if (an.indexOf('on') === 0) av = '';
      else if (an === 'href' || an === 'src' || an === 'action' || an === 'poster') av = sanitizeUrl(abs(av));
      else if (an === 'srcset') av = absSrcSet(av);
      else if (an === 'style') av = absCss(av, document.baseURI);
      else if (name === 'META' && an === 'charset') av = 'utf-8';
      else if (sensitive && an === 'value' && av) av = kRedacted;
      attrs[an] = av;
    }
    if (name === 'INPUT' || name === 'TEXTAREA') attrs[kValue] = sensitive && el.value ? kRedacted : el.value;
    if (name === 'INPUT' && (el.type === 'checkbox' || el.type === 'radio')) attrs[kChecked] = el.checked ? 'true' : 'false';
    if (name === 'OPTION') attrs[kSelected] = el.selected ? 'true' : 'false';
    if (name === 'CANVAS' || name === 'IFRAME' || name === 'FRAME') {
      var r = el.getBoundingClientRect();
      attrs[kBoundingRect] = JSON.stringify({ left: r.left, top: r.top, right: r.right, bottom: r.bottom });
    }
    if (name === 'IFRAME' || name === 'FRAME') {
      var src = el.getAttribute('src') || '';
      if (/^data:/i.test(src)) attrs[kFrameSrc] = src;
      attrs.src = '';
    }
    if (name === 'IMG') attrs[kCurrentSrc] = sanitizeUrl(el.currentSrc || '');
    try { if (el.popover && el.matches(':popover-open')) attrs[kPopoverOpen] = 'true'; } catch (e) {}
    if (name === 'DIALOG' && el.open) attrs[kDialogOpen] = el.matches(':modal') ? 'modal' : 'true';
    if (el.scrollTop) attrs[kScrollTop] = '' + el.scrollTop;
    if (el.scrollLeft) attrs[kScrollLeft] = '' + el.scrollLeft;
    if (targetElement && el === targetElement) attrs[kTarget] = targetId;
    if (el.shadowRoot) {
      var shadow = visit(el.shadowRoot, inHead);
      if (shadow) result.push(shadow);
    }
  }

  // A sensitive element other than a form field: keep the element, drop what's inside it.
  if (sensitive && name !== 'INPUT' && name !== 'SELECT') {
    if (node.firstChild) result.push(kRedacted);
    return result;
  }
  for (var child = node.firstChild; child; child = child.nextSibling) {
    var c = visit(child, inHead || name === 'HEAD');
    if (c !== null) result.push(c);
  }

  var root = node === document.documentElement ? document : (type === 11 ? node : null);
  if (root && root.adoptedStyleSheets) {
    for (var s = 0; s < root.adoptedStyleSheets.length; s++) {
      try {
        var t = {}; t[kStyleSheet] = sheetText(root.adoptedStyleSheets[s], document.baseURI);
        result.push(['template', t]);
      } catch (e) {}
    }
  }
  if (name === 'BODY' && definedCustomElements.size)
    attrs[kCustomElements] = Array.from(definedCustomElements).join(',');
  return result;
}

try {
  var html = document.documentElement ? visit(document.documentElement, false) : ['HTML'];
  return JSON.stringify({
    doctype: document.doctype ? document.doctype.name : '',
    url: location.href,
    title: document.title,
    viewport: { width: window.innerWidth, height: window.innerHeight },
    truncated: nodeCount > MAX_NODES,
    collectionTime: performance.now() - started,
    html: html
  });
} catch (e) { return JSON.stringify({ error: String(e && e.message || e) }); }
";

    public TraceSnapshot Collect(IWebDriver driver, string snapshotId, string actionId,
        SnapshotPhase phase, string pageId, TraceContext ctx, IWebElement? target = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var snap = new TraceSnapshot
        {
            SnapshotId = snapshotId,
            ActionId = actionId,
            Phase = phase,
            PageId = pageId,
            Timestamp = Clock.MonotonicMs(),
            WallTime = Clock.WallTimeMs(),
            IsMainFrame = true,
        };

        try
        {
            var js = (IJavaScriptExecutor)driver;
            string? result;
            var sensitive = ctx.Redactor.SensitiveSelector;
            try { result = js.ExecuteScript(SerializerScript, target, actionId, sensitive) as string; }
            catch (StaleElementReferenceException) { result = js.ExecuteScript(SerializerScript, null, actionId, sensitive) as string; }

            if (result != null)
            {
                var doc = JsonSerializer.Deserialize<JsonElement>(result);
                snap.FrameUrl = doc.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                snap.Doctype = doc.TryGetProperty("doctype", out var dt) ? dt.GetString() ?? "" : "";
                if (doc.TryGetProperty("viewport", out var vp))
                {
                    snap.Viewport = new ViewportSize
                    {
                        Width = vp.TryGetProperty("width", out var w) ? w.GetInt32() : 1280,
                        Height = vp.TryGetProperty("height", out var h) ? h.GetInt32() : 720
                    };
                }
                if (doc.TryGetProperty("html", out var tree))
                    Store(snap, tree.GetRawText(), ctx);
                else ctx.Diagnose($"{phase} DOM snapshot failed in the page serializer.");
                if (doc.TryGetProperty("truncated", out var truncated) && truncated.ValueKind == JsonValueKind.True)
                    ctx.Diagnose($"{phase} DOM snapshot reached the node limit and was truncated.");
            }
            else ctx.Diagnose($"{phase} DOM snapshot returned no data.");
        }
        catch (Exception ex) { ctx.Diagnose($"{phase} DOM snapshot failed ({ex.GetType().Name})."); }

        snap.CollectionDurationMs = sw.Elapsed.TotalMilliseconds;
        ctx.AddSnapshot(snap);
        return snap;
    }

    /// <summary>
    /// Writes the DOM tree to the work folder, so a long trace doesn't hold every snapshot in
    /// memory. Falls back to memory if the folder can't be written.
    /// </summary>
    private static void Store(TraceSnapshot snap, string domJson, TraceContext ctx)
    {
        try
        {
            Directory.CreateDirectory(ctx.DomDir);
            var path = Path.Combine(ctx.DomDir, snap.SnapshotId + ".json");
            File.WriteAllText(path, domJson, Utf8);
            snap.DomFile = path;
        }
        catch
        {
            snap.CompactDomTree = JsonSerializer.Deserialize<object>(domJson);
        }
    }

    private static readonly System.Text.UTF8Encoding Utf8 = new(false);
}
