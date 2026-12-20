// Runs inside Chromium. Walks the live DOM and returns a flat, paint-ordered list of
// drawable items in viewport pixel coordinates. All layout comes from Chromium itself.
(args) => {
  const CW = args.cw, CH = args.ch, MAX_WORDS = args.maxWords || 9000;
  const VW = window.innerWidth, VH = window.innerHeight;
  const items = [];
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
  const visCache = new Map();
  function isVis(el) {
    let v = visCache.get(el);
    if (v === undefined) {
      v = el.checkVisibility ? el.checkVisibility({ checkOpacity: true, checkVisibilityCSS: true }) : true;
      visCache.set(el, v);
    }
    return v;
  }
  function hit(el, x, y) {                  // is this element actually painted at (x,y)? (handles overlays)
    x = Math.min(Math.max(x, 0), VW - 1); y = Math.min(Math.max(y, 0), VH - 1);
    const t = document.elementFromPoint(x, y);
    return !!t && (t === el || el.contains(t) || t.contains(el));
  }
  // Like hit(), for pictures: sites often lay transparent elements over them (e.g. a link stretched over a whole story card),
  // so look down the stack and only give up at something that really paints over the picture.
  function seen(el, x, y) {
    x = Math.min(Math.max(x, 0), VW - 1); y = Math.min(Math.max(y, 0), VH - 1);
    for (const t of document.elementsFromPoint(x, y)) {
      if (t === el || el.contains(t) || t.contains(el)) return true;
      const s = getComputedStyle(t), bg = col(s.backgroundColor);
      if (isVis(t) && (VISUAL.has(t.tagName.toLowerCase()) || s.backgroundImage !== 'none' || (bg && bg.a >= 0.5))) return false;
    }
    return false;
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
    const fg = col(style.color);
    const bold = parseInt(style.fontWeight, 10) >= 600 || style.fontWeight === 'bold';
    const ul = (style.textDecorationLine || '').includes('underline');
    const hm = el.closest('h1,h2,h3,h4,h5,h6');
    const hd = hm ? parseInt(hm.tagName[1], 10) : 0;
    const region = regionFor(el);
    for (const f of frags) {
      if (!hit(el, f.x + Math.min(f.w, 24) / 2, f.y + f.h / 2)) continue;
      items.push({ t: 'text', x: f.x, y: f.y, w: f.w, h: f.h, s: f.s, c: fg ? fg.hex : null,
                   b: bold, u: ul, hd, rg: region, sp: gapBefore(f.x, f.y, f.h) });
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
    if (!it.k) return;
    if (!hit(el, r.left + r.width / 2, r.top + r.height / 2)) return;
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
        for (const n of el.childNodes) {
          if (n.nodeType === 3) handleText(n, el, style);
          else if (n.nodeType === 1) walk(n);
        }
      }
      return;
    }

    if (tag === 'hr') { if (hasBox) items.push({ t: 'hr', x: r.left, y: r.top, w: r.width }); return; }
    if (['input', 'textarea', 'select', 'button', 'progress', 'meter'].includes(tag)) { control(el, tag, r, style); return; }

    if (VISUAL.has(tag)) {
      const part = hasBox && r.width >= 24 && r.height >= 24 && nvis < 40 ? seenSlice(el, r) : null;
      if (part) {
        nvis++;
        const cut = part[0] > Math.max(r.top, 0) || part[1] < Math.min(r.bottom, VH);
        items.push({ t: 'vis', tag, x: r.left, y: cut ? part[0] : r.top, w: r.width, h: cut ? part[1] - part[0] : r.height, cut,
                     src: tag === 'img' ? (el.currentSrc || el.src || '') : '', alt: tag === 'img' ? (el.alt || '') : (el.getAttribute('aria-label') || el.title || ''),
                     loaded: tag === 'img' ? (el.complete && el.naturalWidth > 0) : true });
      }
      return;
    }

    if (hasBox && tag !== 'html' && tag !== 'body') {
      const painted = () => hit(el, r.left + r.width / 2, r.top + r.height / 2);
      const bg = col(style.backgroundColor);
      if (bg && bg.a >= 0.1 && nbg < 700 && painted()) { nbg++; items.push({ t: 'bg', x: r.left, y: r.top, w: r.width, h: r.height, c: bg.hex }); }
      if (style.backgroundImage && style.backgroundImage.startsWith('url(') && r.width >= 64 && r.height >= 64 && nvis < 40 && !el.innerText?.trim()) {
        nvis++; items.push({ t: 'vis', tag: 'bg', x: r.left, y: r.top, w: r.width, h: r.height, src: '', alt: '', loaded: true });
      }
      const isCell = tag === 'td' || tag === 'th', isTable = tag === 'table';
      if (!NOBORDER.has(tag) && nbox < 400 && r.width >= CW * 2 && r.height >= 4) {
        const side = (n) => { const w = parseFloat(style['border' + n + 'Width']), s = style['border' + n + 'Style'], c = col(style['border' + n + 'Color']); return w > 0 && s !== 'none' && s !== 'hidden' && c && c.a >= 0.3; };
        let sides = { t: side('Top'), r: side('Right'), b: side('Bottom'), l: side('Left') };
        const tbl = isTable ? el : (isCell ? el.closest('table') : null);
        const force = tbl && forceGrid(tbl);
        if ((isTable || isCell) && force) sides = { t: true, r: true, b: true, l: true };
        if ((sides.t || sides.r || sides.b || sides.l) && painted()) {
          nbox++;
          const bc = col(style.borderTopColor) || col(style.borderBottomColor) || col(style.borderLeftColor) || col(style.borderRightColor);
          items.push({ t: 'box', x: r.left, y: r.top, w: r.width, h: r.height, sd: sides, tbl: isTable || isCell, c: bc ? bc.hex : null });
        }
      }
      if (style.display === 'list-item' && style.listStyleType !== 'none' && tag === 'li' && hit(el, r.left + 2, r.top + 2)) {
        let mark = '*';
        const p = el.parentElement;
        if (p && p.tagName.toLowerCase() === 'ol') {
          const start = parseInt(p.getAttribute('start') || '1', 10);
          mark = (start + Array.prototype.indexOf.call(p.children, el)) + '.';
        }
        const fg = col(style.color);
        items.push({ t: 'text', x: r.left - (mark.length + 1) * CW, y: r.top, w: mark.length * CW, h: Math.min(r.height, CH * 1.2), s: mark, c: fg ? fg.hex : null, b: false, u: false, hd: 0, rg: null });
      }
    }

    for (const n of el.childNodes) {
      if (n.nodeType === 3) handleText(n, el, style);
      else if (n.nodeType === 1) walk(n);
    }
  }

  const body = document.body;
  let pageBg = null;
  for (const e of [body, document.documentElement]) {
    if (!e) continue; const c = col(getComputedStyle(e).backgroundColor); if (c && c.a > 0.5) { pageBg = c.hex; break; }
  }
  if (body) walk(body);

  const ae = document.activeElement;
  const editable = !!ae && (ae.isContentEditable || ae.tagName === 'TEXTAREA' ||
    (ae.tagName === 'INPUT' && !NONEDIT.includes((ae.type || 'text').toLowerCase())));
  const de = document.documentElement;
  return JSON.stringify({ items, pageBg: pageBg || '#ffffff', title: document.title || '', url: location.href,
           scrollY: Math.round(window.scrollY), scrollMax: Math.max(0, de.scrollHeight - VH),
           editable, vw: VW, vh: VH });
}
