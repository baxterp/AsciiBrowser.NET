// Runs inside Chromium. Walks the live DOM and returns a flat, paint-ordered list of
// drawable items in viewport pixel coordinates. All layout comes from Chromium itself.
(args) => {
  const CW = args.cw, CH = args.ch, MAX_WORDS = args.maxWords || 9000;
  const VW = window.innerWidth, VH = window.innerHeight;
  const items = [];
  const textOwner = new Map();              // text item -> the element it came from
  let words = 0, nbg = 0, nbox = 0, nvis = 0;

  const cvs = document.createElement('canvas'); cvs.width = cvs.height = 1;
  const cx = cvs.getContext('2d', { willReadFrequently: true });
  const ccache = new Map();
  function col(str) {                       // any CSS colour -> {hex, a} or null if transparent
    if (!str) return null;
    let r = ccache.get(str); if (r !== undefined) return r;
    cx.clearRect(0, 0, 1, 1); cx.fillStyle = '#000'; cx.fillStyle = str; cx.fillRect(0, 0, 1, 1);
    const d = cx.getImageData(0, 0, 1, 1).data;
    r = d[3] < 8 ? null : { hex: '#' + [d[0], d[1], d[2]].map(v => v.toString(16).padStart(2, '0')).join(''), a: d[3] / 255 };
    ccache.set(str, r); return r;
  }
  // ---- shadow DOM ------------------------------------------------------------------------------------------------------
  // Web components (such as BBC's video player) draw their content in a shadow tree. What is painted is the composed tree:
  // a host shows its shadow tree, and its own children only where a <slot> places them. These helpers see through that.
  const up = n => n.parentElement || (n.parentNode && n.parentNode.host) || null;      // parent in the composed tree
  function has(a, b) {                      // does a contain b, looking through shadow boundaries?
    for (let n = b; n; n = n.parentNode || n.host) if (n === a) return true;
    return false;
  }
  function kids(el) {                       // the nodes drawn inside an element
    if (el.tagName === 'SLOT') { const a = el.assignedNodes({ flatten: true }); if (a.length) return a; }
    return el.shadowRoot ? el.shadowRoot.childNodes : el.childNodes;
  }
  // The innermost open shadow root under a point (the document if there is none) and the topmost element there.
  function deepest(x, y) {
    let root = document, t = document.elementFromPoint(x, y);
    while (t && t.shadowRoot) {
      const i = t.shadowRoot.elementFromPoint(x, y);
      if (!i || i === t || !t.shadowRoot.contains(i)) break;
      root = t.shadowRoot; t = i;
    }
    return { root, top: t };
  }
  const deepAt = (x, y) => deepest(x, y).top;                    // elementFromPoint, down into open shadow trees
  // elementsFromPoint, topmost first. Asked of the innermost shadow root, the list holds that tree's elements followed by
  // its host and the page around it, so one call covers every level.
  const stackAt = (x, y) => deepest(x, y).root.elementsFromPoint(x, y);

  // ---- backgrounds -----------------------------------------------------------------------------------------------------
  const rgbOf = hex => [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16));
  const hexOf = rgb => '#' + rgb.map(v => Math.round(v).toString(16).padStart(2, '0')).join('');
  const over = (top, base) => top ? hexOf(rgbOf(top.hex).map((v, i) => v * top.a + rgbOf(base)[i] * (1 - top.a))) : base;
  // The colour an element paints behind its content, as {hex, a}: its background colour, with any gradient (taken as the
  // average of its colour stops) on top. Null if it paints nothing, or only the shape of a mask (an icon drawn that way
  // would otherwise become a solid square).
  function fillOf(style) {
    const mask = style.maskImage || style.webkitMaskImage;
    if (mask && mask !== 'none') return null;
    let fill = col(style.backgroundColor);
    const image = style.backgroundImage || '';
    if (image.includes('gradient(')) {
      const stops = (image.match(/(?:rgba?|hsla?|hwb|lab|lch|oklab|oklch|color)\([^()]*\)/g) || []).map(col);
      const total = stops.reduce((sum, c) => sum + (c ? c.a : 0), 0);
      if (total > 0) {
        const mean = [0, 1, 2].map(i => stops.reduce((sum, c) => sum + (c ? rgbOf(c.hex)[i] * c.a : 0), 0) / total);
        const a = total / stops.length, under = fill ? fill.a : 0, alpha = a + under * (1 - a);
        const base = fill ? rgbOf(fill.hex) : [0, 0, 0];
        fill = { hex: hexOf(mean.map((v, i) => (v * a + base[i] * under * (1 - a)) / alpha)), a: alpha };
      }
    }
    // A translucent element (such as a dialog's dimming backdrop, black at 30% opacity) paints its fill that much fainter.
    const opacity = parseFloat(style.opacity);
    if (fill && opacity < 1) fill = { hex: fill.hex, a: fill.a * opacity };
    return fill;
  }
  // As in CSS, the root's background covers the whole page; if it has none, the body's does.
  const rootFill = fillOf(getComputedStyle(document.documentElement));
  const bodyFill = document.body ? fillOf(getComputedStyle(document.body)) : null;
  const pageBg = over(rootFill || bodyFill, '#ffffff');
  const surfaces = new Map([[document.documentElement, pageBg]]);
  if (document.body) surfaces.set(document.body, rootFill ? over(bodyFill, pageBg) : pageBg);
  // The colour seen where an element's background is: its own fill blended over its ancestors'.
  function surface(el) {
    if (!el) return pageBg;
    let v = surfaces.get(el);
    if (v === undefined) { v = over(fillOf(getComputedStyle(el)), surface(up(el))); surfaces.set(el, v); }
    return v;
  }
  // Is an element's background on show at a point? Sites often lay content, or transparent layers, over a coloured box, so
  // look down through whatever does not paint over it.
  function bgAt(el, style, x, y) {
    for (const t of stackAt(x, y)) {
      if (t === el || has(el, t)) return true;
      if (has(t, el)) return style.pointerEvents === 'none';      // such elements cannot be hit, so assume it shows
      const s = getComputedStyle(t), f = fillOf(s);
      if (isVis(t) && (VISUAL.has(t.tagName.toLowerCase()) || s.backgroundImage.includes('url(') || (f && f.a >= 0.9))) return false;
    }
    return false;
  }
  // The parts of an element's background that show, as [top, bottom] slices. Painting a partly covered box whole would wipe
  // out whatever is on top of it, such as a cookie banner.
  function bgSlices(el, style, r) {
    const left = Math.max(r.left, 0), right = Math.min(r.right, VW), top = Math.max(r.top, 0), bottom = Math.min(r.bottom, VH);
    if (right <= left || bottom <= top) return [];
    const xs = [0.5, 0.03, 0.97].map(f => left + (right - left) * f);
    const ys = [0.5, 0.03, 0.97].map(f => top + (bottom - top) * f);
    if (ys.every(y => xs.every(x => bgAt(el, style, x, y)))) return [[r.top, r.bottom]];      // the usual case
    const slices = [];
    let open = null;
    for (let row = Math.floor(top / CH) * CH; row < bottom; row += CH) {
      const from = Math.max(row, top), to = Math.min(row + CH, bottom);
      if (xs.some(x => bgAt(el, style, x, (from + to) / 2))) {
        if (open) open[1] = to; else slices.push(open = [from, to]);
      } else open = null;
    }
    return slices;
  }
  function addBg(el, style, r, minAlpha) {
    const f = fillOf(style);
    if (!f || f.a < minAlpha || nbg >= 700) return;
    for (const [top, bottom] of bgSlices(el, style, r)) {
      nbg++; items.push({ t: 'bg', x: r.left, y: top, w: r.width, h: bottom - top, c: surface(el) });
    }
  }

  const visCache = new Map();
  function isVis(el) {
    let v = visCache.get(el);
    if (v === undefined) {
      v = el.checkVisibility ? el.checkVisibility({ checkOpacity: true, checkVisibilityCSS: true }) : true;
      visCache.set(el, v);
    }
    return v;
  }
  // ---- clipping --------------------------------------------------------------------------------------------------------
  // Hit testing alone cannot tell that something is clipped away (the point then lands on an ancestor, which counts as a
  // hit), so the slides waiting beside a carousel would be drawn. Work out the rectangle each element can show in.
  const NOCLIP = { left: -1e9, top: -1e9, right: 1e9, bottom: 1e9 };
  const insideCache = new Map(), aroundCache = new Map();
  const contains = s => s.transform !== 'none' || s.filter !== 'none' || /paint|layout|strict|content/.test(s.contain);
  function clipAround(el) {                 // limits on the element's own box, set by the boxes that contain it
    let v = aroundCache.get(el);
    if (v === undefined) {
      const position = getComputedStyle(el).position;
      let p = up(el);
      // Positioned elements escape the clipping of ancestors that are not their containing block.
      if (position === 'fixed') while (p && !contains(getComputedStyle(p))) p = up(p);
      else if (position === 'absolute') while (p && getComputedStyle(p).position === 'static' && !contains(getComputedStyle(p))) p = up(p);
      v = clipInside(p); aroundCache.set(el, v);
    }
    return v;
  }
  function clipInside(el) {                 // limits on the element's content, including its own overflow
    if (!el || el === document.body || el === document.documentElement) return NOCLIP;
    let v = insideCache.get(el);
    if (v === undefined) {
      v = clipAround(el);
      const s = getComputedStyle(el);
      if (s.display !== 'inline' && s.display !== 'contents') {
        const paint = /paint|strict|content/.test(s.contain), x = paint || s.overflowX !== 'visible', y = paint || s.overflowY !== 'visible';
        if (x || y) {
          const r = el.getBoundingClientRect();
          v = { left: x ? Math.max(v.left, r.left) : v.left, right: x ? Math.min(v.right, r.right) : v.right,
                top: y ? Math.max(v.top, r.top) : v.top, bottom: y ? Math.min(v.bottom, r.bottom) : v.bottom };
        }
      }
      insideCache.set(el, v);
    }
    return v;
  }
  const inside = (c, x, y) => x >= c.left && x <= c.right && y >= c.top && y <= c.bottom;
  function clipRect(r, c) {                 // the part of a rectangle inside the limits, or null
    const left = Math.max(r.left, c.left), top = Math.max(r.top, c.top), right = Math.min(r.right, c.right), bottom = Math.min(r.bottom, c.bottom);
    return right - left >= 1 && bottom - top >= 1 ? { left, top, right, bottom, width: right - left, height: bottom - top } : null;
  }
  function hit(el, x, y) {                  // is this element actually painted at (x,y)? (handles overlays)
    x = Math.min(Math.max(x, 0), VW - 1); y = Math.min(Math.max(y, 0), VH - 1);
    const t = deepAt(x, y);
    return !!t && (t === el || has(el, t) || has(t, el));
  }
  // Like hit(), for pictures: sites often lay transparent elements over them (e.g. a link stretched over a whole story card),
  // so look down the stack and only give up at something that really paints over the picture.
  function seen(el, x, y) {
    x = Math.min(Math.max(x, 0), VW - 1); y = Math.min(Math.max(y, 0), VH - 1);
    for (const t of stackAt(x, y)) {
      if (t === el || has(el, t) || has(t, el)) return true;
      const s = getComputedStyle(t), bg = col(s.backgroundColor);
      if (isVis(t) && (VISUAL.has(t.tagName.toLowerCase()) || s.backgroundImage !== 'none' || (bg && bg.a >= 0.5))) {
        if (small(t, el)) continue;
        return false;
      }
    }
    return false;
  }
  // A small widget on a picture, such as the play button on a video's poster, does not hide it: pictures are sampled from a
  // screenshot, which already has the widget in it, whereas treating it as a cover would cut the picture in two.
  function small(t, el) {
    const a = t.getBoundingClientRect(), b = el.getBoundingClientRect();
    return a.width < b.width * 0.3 && a.height < b.height * 0.3;
  }
  // The tallest visible vertical slice of a picture as [top, bottom], so that one partly under a banner or sticky header is
  // cropped rather than drawn over it.
  function seenSlice(el, r) {
    const top = Math.max(r.top, 0), bottom = Math.min(r.bottom, VH), x = r.left + r.width / 2;
    let best = null, from = null;
    for (let y = top; y < bottom; y += CH) {
      if (seen(el, x, y + Math.min(CH, bottom - y) / 2)) {
        if (from === null) from = y;
        const to = Math.min(y + CH, bottom);
        if (!best || to - from > best[1] - best[0]) best = [from, to];
      } else from = null;
    }
    return best;
  }
  // For text and controls: on top, or under nothing but transparent layers (such as a card's link stretched over all of it).
  const shown = (el, x, y) => hit(el, x, y) || seen(el, x, y);
  const SKIP = new Set(['script', 'style', 'noscript', 'template', 'head', 'meta', 'link', 'title', 'option', 'optgroup', 'datalist', 'source', 'track']);
  const VISUAL = new Set(['img', 'canvas', 'svg', 'video', 'iframe', 'object', 'embed']);
  const NOBORDER = new Set(['html', 'body', 'input', 'select', 'textarea', 'button', 'img', 'svg', 'hr', 'canvas', 'video', 'iframe']);
  const NONEDIT = ['checkbox', 'radio', 'button', 'submit', 'reset', 'range', 'file', 'image', 'color'];
  const tableForce = new Map();
  function forceGrid(tbl) {
    let v = tableForce.get(tbl);
    if (v === undefined) { v = !!tbl.querySelector('th, thead'); tableForce.set(tbl, v); }
    return v;
  }
  let lastLine = null;                      // previous inline item: keeps a one-cell gap where the page had a space
  function gapBefore(x, y, h) {
    const cy = y + h / 2;
    return !!lastLine && Math.abs(cy - lastLine.cy) < h * 0.5 && x - lastLine.right >= 1.5;
  }
  function clean(s) { return s.replace(/\s+/g, ' ').trim(); }
  function intersects(r) { return r.right > 0 && r.bottom > 0 && r.left < VW && r.top < VH; }

  function regionFor(el) {
    const a = el.closest('a[href]');
    if (a) return { k: 'link', href: a.href };
    const b = el.closest('[role=button],summary,label,[onclick]');
    if (b) return { k: b.tagName.toLowerCase() === 'label' ? 'label' : 'button' };
    return null;
  }

  // ---- text styling ----------------------------------------------------------------------------------------------------
  // The text colour as seen: translucent colours and opacity are blended into the background.
  function ink(el, style) {
    const c = col(style.color);
    if (!c) return null;
    let a = c.a;
    for (let e = el; e && a > 0; e = up(e)) a *= parseFloat(getComputedStyle(e).opacity);
    return a >= 0.99 ? c.hex : over({ hex: c.hex, a }, surface(el));
  }
  // Underlines and strike-throughs are not inherited in CSS, but are drawn across descendants, so look up the tree.
  const lineCache = new Map();
  function decorations(el) {
    if (!el) return '';
    let v = lineCache.get(el);
    if (v === undefined) {
      const s = getComputedStyle(el);
      v = s.textDecorationLine + ' ' + (s.display === 'inline-block' || s.position === 'absolute' || s.position === 'fixed' ? '' : decorations(up(el)));
      lineCache.set(el, v);
    }
    return v;
  }
  function textItem(el, style, x, y, w, h, text) {
    // Large text is drawn larger, by the ratio of its font to ordinary 16px text, but never wider than it is on the page.
    let sc = 1, s = text;
    const size = parseFloat(style.fontSize);
    if (size >= 18) {
      const words = text.replace(/ {2,}/g, ' ');
      sc = Math.floor(Math.min(4, size / 16, w / (words.length * CW)) * 10) / 10;
      // A whole number of cells, so that pieces which touch on the page still touch.
      if (sc >= 1.1) { s = words; sc = Math.floor(words.length * sc + 0.01) / words.length; } else sc = 1;
    }
    const lines = decorations(el);
    const hm = el.closest('h1,h2,h3,h4,h5,h6');
    const item = { t: 'text', x, y, w, h, s, sc, c: ink(el, style), b: parseInt(style.fontWeight, 10) >= 600,
                   u: lines.includes('underline'), st: lines.includes('line-through'), i: style.fontStyle !== 'normal',
                   hd: hm ? parseInt(hm.tagName[1], 10) : 0, rg: regionFor(el) };
    textOwner.set(item, el);
    return item;
  }
  const transformed = (text, transform) =>
    transform === 'uppercase' ? text.toUpperCase() : transform === 'lowercase' ? text.toLowerCase() :
    transform === 'capitalize' ? text.replace(/(^|\s)(\S)/g, (m, a, b) => a + b.toUpperCase()) : text;
  // Text added by ::before and ::after. It has no rectangle of its own to ask for, so it is measured and put against the
  // start or end of the element's text. Icon fonts and positioned decorations are left out.
  function generated(el, which) {
    const s = getComputedStyle(el, which), content = s.content;
    if (!content || content[0] !== '"' || s.display === 'none' || s.visibility === 'hidden' ||
        s.position === 'absolute' || s.position === 'fixed') return;
    const text = transformed(content.slice(1, content.lastIndexOf('"')).replace(/\\(["\\])/g, '$1'), s.textTransform);
    if (!text.trim() || /[\uE000-\uF8FF]/.test(text)) return;
    const range = document.createRange();
    range.selectNodeContents(el);
    const rects = Array.from(range.getClientRects()).filter(r => r.width > 0 && r.height > 0);
    if (!rects.length) return;
    const before = which === '::before', r = before ? rects[0] : rects[rects.length - 1];
    cx.font = `${s.fontStyle} ${s.fontWeight} ${s.fontSize} ${s.fontFamily}`;
    const w = cx.measureText(text).width;
    const x = before ? r.left - w - parseFloat(s.marginRight) : r.right + parseFloat(s.marginLeft);
    const mid = x + w / 2, y = r.top + r.height / 2;
    if (mid < 0 || mid > VW || y < 0 || y > VH || !inside(clipInside(el), mid, y) || !shown(el, mid, y)) return;
    items.push(textItem(el, s.color ? s : getComputedStyle(el), x, r.top, w, r.height, text.trim()));
  }

  function handleText(node, el, style) {
    const txt = node.nodeValue;
    if (!/\S/.test(txt) || words > MAX_WORDS) return;
    const range = document.createRange();
    range.selectNodeContents(node);
    if (!intersects(range.getBoundingClientRect())) return;     // whole node is off screen: skip the per-word work
    const re = /\S+/g; let m, frags = [], cur = null;
    const tt = style.textTransform;
    while ((m = re.exec(txt)) !== null) {
      range.setStart(node, m.index); range.setEnd(node, m.index + m[0].length);
      const rs = range.getClientRects(); if (!rs.length) continue;
      const r = rs[0]; if (r.width <= 0 || r.height <= 0) continue;
      if (r.bottom <= 0 || r.top >= VH || r.right <= 0 || r.left >= VW) { cur = null; continue; }
      let w = m[0];
      if (tt === 'uppercase') w = w.toUpperCase(); else if (tt === 'lowercase') w = w.toLowerCase();
      else if (tt === 'capitalize') w = w.charAt(0).toUpperCase() + w.slice(1);
      words++;
      if (cur && Math.abs(r.top - cur.y) < r.height * 0.6 && r.left >= cur.right - 2) {
        const gap = Math.max(1, Math.round((r.left - cur.right) / CW));
        cur.s += ' '.repeat(gap) + w; cur.right = r.right; cur.w = r.right - cur.x;
      } else {
        cur = { x: r.left, y: r.top, w: r.width, h: r.height, right: r.right, s: w }; frags.push(cur);
      }
    }
    if (!frags.length) return;
    for (const f of frags) {
      if (!inside(clipInside(el), f.x + f.w / 2, f.y + f.h / 2)) continue;
      if (!shown(el, f.x + Math.min(f.w, 24) / 2, f.y + f.h / 2)) continue;
      const item = textItem(el, style, f.x, f.y, f.w, f.h, f.s);
      item.sp = gapBefore(f.x, f.y, f.h);
      items.push(item);
      lastLine = { cy: f.y + f.h / 2, right: f.x + f.w };
    }
  }

  function control(el, tag, r, style) {
    const it = { t: 'ctl', x: r.left, y: r.top, w: r.width, h: r.height, foc: el === document.activeElement,
                 c: (col(style.color) || {}).hex || null };
    if (tag === 'input') {
      const type = (el.type || 'text').toLowerCase();
      if (type === 'hidden') return;
      if (type === 'checkbox' || type === 'radio') { it.k = type; it.checked = el.checked; }
      else if (['submit', 'button', 'reset', 'image'].includes(type)) { it.k = 'button'; it.label = el.value || el.alt || type; }
      else if (type === 'range') { it.k = 'range'; const mn = parseFloat(el.min || 0), mx = parseFloat(el.max || 100); it.ratio = (parseFloat(el.value) - mn) / ((mx - mn) || 1); }
      else if (type === 'file') { it.k = 'button'; it.label = 'Choose file'; }
      else if (['color', 'date', 'time', 'datetime-local', 'month', 'week'].includes(type)) { it.k = 'button'; it.label = el.value || type; }
      else { it.k = type === 'password' ? 'password' : 'text'; it.value = el.value; it.ph = el.placeholder || ''; }
    } else if (tag === 'textarea') { it.k = 'textarea'; it.value = el.value; it.ph = el.placeholder || ''; }
    else if (tag === 'select') {
      it.k = 'select'; it.opts = Array.from(el.options).slice(0, 60).map(o => clean(o.text));
      it.sel = el.selectedIndex; it.label = it.sel >= 0 ? it.opts[it.sel] || '' : '';
    } else if (tag === 'button') { it.k = 'button'; it.label = clean(el.innerText || el.value || el.getAttribute('aria-label') || ''); }
    else if (tag === 'progress' || tag === 'meter') {
      it.k = 'progress'; const mx = el.max || 1; it.ratio = el.hasAttribute('value') || tag === 'meter' ? (el.value / mx) : null;
    }
    if (!it.k || !inside(clipAround(el), r.left + r.width / 2, r.top + r.height / 2)) return;
    if (!shown(el, r.left + r.width / 2, r.top + r.height / 2)) return;
    it.sp = gapBefore(r.left, r.top, r.height);
    items.push(it);
    lastLine = { cy: r.top + r.height / 2, right: r.left + r.width };
  }

  function walk(el) {
    const tag = el.tagName.toLowerCase();
    if (SKIP.has(tag) || !isVis(el)) return;
    const style = getComputedStyle(el);
    const r = el.getBoundingClientRect();
    const hasBox = r.width > 0 && r.height > 0;
    if (hasBox && style.position !== 'fixed' && style.position !== 'sticky' && !intersects(r)) {
      // Children can overflow their parent's box (e.g. body { height: 100% } on a long page), so an off-screen
      // element is not drawn but is still searched, unless it clips its content.
      const clips = tag !== 'body' && style.overflowX !== 'visible' && style.overflowY !== 'visible';
      if (!clips && !VISUAL.has(tag) && tag !== 'select') {
        for (const n of kids(el)) {
          if (n.nodeType === 3) handleText(n, el, style);
          else if (n.nodeType === 1) walk(n);
        }
      }
      return;
    }

    if (tag === 'hr') { if (hasBox) items.push({ t: 'hr', x: r.left, y: r.top, w: r.width }); return; }
    // A tiny button with no text, such as a carousel's dot: a dot in its colour, not its accessibility label spelt out.
    if (tag === 'button' && hasBox && r.width <= CW * 4 && !el.innerText.trim()) {
      const x = r.left + r.width / 2, y = r.top + r.height / 2;
      if (inside(clipAround(el), x, y) && hit(el, x, y)) {
        const fill = fillOf(style);
        items.push({ t: 'text', x: x - CW / 2, y: r.top, w: CW, h: r.height, s: '\u25cf',
                     c: fill ? surface(el) : (col(style.color) || {}).hex || null, rg: { k: 'button' } });
      }
      return;
    }
    if (['input', 'textarea', 'select', 'button', 'progress', 'meter'].includes(tag)) {
      if (hasBox && !['checkbox', 'radio', 'range'].includes(el.type) && tag !== 'progress' && tag !== 'meter') { const box = clipRect(r, clipAround(el)); if (box) addBg(el, style, box, 0.5); }
      control(el, tag, r, style); return;
    }

    if (VISUAL.has(tag)) {
      const box = hasBox && r.width >= 24 && r.height >= 24 && nvis < 40 ? clipRect(r, clipAround(el)) : null;
      const part = box ? seenSlice(el, box) : null;
      if (part) {
        nvis++;
        const cut = box.width < r.width - 1 || part[0] > Math.max(r.top, 0) || part[1] < Math.min(r.bottom, VH);
        items.push({ t: 'vis', tag, x: box.left, y: cut ? part[0] : r.top, w: box.width, h: cut ? part[1] - part[0] : r.height, cut,
                     src: tag === 'img' ? (el.currentSrc || el.src || '') : '', alt: tag === 'img' ? (el.alt || '') : (el.getAttribute('aria-label') || el.title || ''),
                     loaded: tag === 'img' ? (el.complete && el.naturalWidth > 0) : true });
      }
      return;
    }

    if (hasBox && tag !== 'html' && tag !== 'body') {
      // An empty, faint layer is most likely an overlay; drawing it would wipe out the text underneath.
      const box = clipRect(r, clipAround(el));
      // (Whitespace between the tags does not make a layer less empty.)
      if (box) addBg(el, style, box, el.firstElementChild || el.textContent.trim() ? 0.04 : 0.5);
      if (style.backgroundImage && style.backgroundImage.startsWith('url(') && box && box.width >= 64 && box.height >= 64 && nvis < 40 && !el.innerText?.trim()) {
        nvis++; items.push({ t: 'vis', tag: 'bg', x: box.left, y: box.top, w: box.width, h: box.height, src: '', alt: '', loaded: true });
      }
      const isCell = tag === 'td' || tag === 'th', isTable = tag === 'table';
      if (!NOBORDER.has(tag) && nbox < 400 && box && box.width >= CW * 2 && box.height >= 4) {
        const side = (n) => { const w = parseFloat(style['border' + n + 'Width']), s = style['border' + n + 'Style'], c = col(style['border' + n + 'Color']); return w > 0 && s !== 'none' && s !== 'hidden' && c && c.a >= 0.3; };
        let sides = { t: side('Top'), r: side('Right'), b: side('Bottom'), l: side('Left') };
        const tbl = isTable ? el : (isCell ? el.closest('table') : null);
        const force = tbl && forceGrid(tbl);
        if ((isTable || isCell) && force) sides = { t: true, r: true, b: true, l: true };
        // An edge that has been clipped away is not drawn.
        sides = { t: sides.t && box.top <= r.top + 1, r: sides.r && box.right >= r.right - 1,
                  b: sides.b && box.bottom >= r.bottom - 1, l: sides.l && box.left <= r.left + 1 };
        if ((sides.t || sides.r || sides.b || sides.l) && hit(el, box.left + box.width / 2, box.top + box.height / 2)) {
          nbox++;
          const bc = col(style.borderTopColor) || col(style.borderBottomColor) || col(style.borderLeftColor) || col(style.borderRightColor);
          items.push({ t: 'box', x: box.left, y: box.top, w: box.width, h: box.height, sd: sides, tbl: isTable || isCell, c: bc ? bc.hex : null });
        }
      }
      if (style.display === 'list-item' && style.listStyleType !== 'none' && tag === 'li' && inside(clipAround(el), r.left + 2, r.top + 2) && hit(el, r.left + 2, r.top + 2)) {
        let mark = '*';
        const p = el.parentElement;
        if (p && p.tagName.toLowerCase() === 'ol') {
          const start = parseInt(p.getAttribute('start') || '1', 10);
          mark = (start + Array.prototype.indexOf.call(p.children, el)) + '.';
        }
        items.push({ t: 'text', x: r.left - (mark.length + 1) * CW, y: r.top, w: mark.length * CW, h: Math.min(r.height, CH * 1.2), s: mark, c: ink(el, style), b: false, u: false, hd: 0, rg: null });
      }
    }

    if (hasBox) generated(el, '::before');
    for (const n of kids(el)) {
      if (n.nodeType === 3) handleText(n, el, style);
      else if (n.nodeType === 1) walk(n);
    }
    if (hasBox) generated(el, '::after');
  }

  // ---- centring --------------------------------------------------------------------------------------------------------
  // A character cell has one size, so text in a larger (or smaller) font takes a different width here than on the page.
  // Started at the page's left edge, a centred heading would end up off centre: give such text the column that keeps its
  // middle where it was. Only the drawing moves; clicks still use the real position.
  function centreText() {
    const lines = new Map();
    for (const it of items) {
      if (!textOwner.has(it)) continue;
      const row = Math.floor((it.y + it.h / 2) / CH);
      if (!lines.has(row)) lines.set(row, []);
      lines.get(row).push(it);
    }
    for (const line of lines.values()) {
      line.sort((a, b) => a.x - b.x);
      let phrase = [];
      line.forEach((it, i) => {
        phrase.push(it);
        const next = line[i + 1];
        if (!next || next.x - (it.x + it.w) > Math.max(it.h * 0.6, CW * 1.5)) { placePhrase(phrase); phrase = []; }
      });
    }
  }
  // A phrase (text with no more than word spaces in it) is written as one piece, so that words touching on the page do
  // not drift apart, and is anchored where CSS put it: by its left edge, its right edge or its middle.
  function placePhrase(phrase) {
    const left = phrase[0].x, right = Math.max(...phrase.map(it => it.x + it.w));
    // The box the phrase is placed in: the nearest ancestor of all of it that leaves it some room.
    let box = textOwner.get(phrase[0]);
    while (box && !phrase.every(it => box.contains(textOwner.get(it)))) box = box.parentElement;
    while (box && box.getBoundingClientRect().width < right - left + CW * 2) box = box.parentElement;
    let anchor = 'left';
    if (box) {
    const r = box.getBoundingClientRect(), s = getComputedStyle(box);
    const from = r.left + parseFloat(s.borderLeftWidth) + parseFloat(s.paddingLeft);
    const to = r.right - parseFloat(s.borderRightWidth) - parseFloat(s.paddingRight);
    const middle = (left + right) / 2;
    if (Math.abs(middle - (from + to) / 2) <= 4 && left - from >= CW) anchor = 'middle';
    // Ending at the box's edge is not enough to mean right-aligned: text after an icon in a snug button does too.
    else if (Math.abs(to - right) <= 2 && left - from >= CW * 2 &&
             (/right|end/.test(s.textAlign + ' ' + s.justifyContent) || left - from > (to - from) / 2)) anchor = 'right';
    }
    if (anchor === 'left' && phrase.length === 1) return;      // already where it belongs

    if (anchor !== 'left') for (const it of phrase) it.s = it.s.replace(/ {2,}/g, ' ');
    const gap = i => i > 0 && phrase[i].x - (phrase[i - 1].x + phrase[i - 1].w) >= 1.5 ? Math.round(phrase[i].sc || 1) : 0;
    const cells = it => Math.ceil(it.s.length * (it.sc || 1) - 0.01);
    const length = phrase.reduce((n, it, i) => n + gap(i) + cells(it), 0);
    const start = anchor === 'middle' ? (left + right) / 2 / CW - length / 2 : anchor === 'right' ? right / CW - length : left / CW;
    let col = Math.max(0, Math.round(start));
    phrase.forEach((it, i) => { it.col = col += gap(i); col += cells(it); });
  }

  const body = document.body;
  if (body) {
    const r = body.getBoundingClientRect();
    if (rootFill && bodyFill) items.push({ t: 'bg', x: r.left, y: r.top, w: r.width, h: r.height, c: surface(body) });
    walk(body);
    centreText();
  }

  const ae = document.activeElement;
  const editable = !!ae && (ae.isContentEditable || ae.tagName === 'TEXTAREA' ||
    (ae.tagName === 'INPUT' && !NONEDIT.includes((ae.type || 'text').toLowerCase())));
  const de = document.documentElement;
  return JSON.stringify({ items, pageBg, title: document.title || '', url: location.href,
           scrollY: Math.round(window.scrollY), scrollMax: Math.max(0, de.scrollHeight - VH),
           editable, vw: VW, vh: VH });
}
