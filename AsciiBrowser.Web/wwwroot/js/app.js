"use strict";
const $ = id => document.getElementById(id);
const term = $("term"), screenEl = $("screen"), probe = $("probe"), dd = $("dropdown");
const BASE = $("app").dataset.base || "/";
const state = { id: -1, regions: {}, cols: 120, rows: 40, editable: false, busy: 0, scrollY: 0, scrollMax: 0, cw: 8, lh: 16, connected: false };

// A random id identifies this browsing session on the server (kept per tab, so a reload resumes the same page).
function sessionId() {
  let sid = sessionStorage.getItem("asciiSid");
  if (!sid) {
    const bytes = new Uint8Array(16);
    crypto.getRandomValues(bytes);
    sid = Array.from(bytes, b => b.toString(16).padStart(2, "0")).join("");
    sessionStorage.setItem("asciiSid", sid);
  }
  return sid;
}
const SID = sessionId();

// The remote browser is sized to fit this window or screen. Phones and tablets send pixels, desktops send a grid size.
const pointer = matchMedia("(pointer: coarse)");
const TOUCH = pointer.matches;
pointer.addEventListener("change", () => location.reload());   // e.g. DevTools device mode switched on or off
document.body.classList.toggle("touch", TOUCH);
const deviceSize = () => [Math.floor($("screen").clientWidth - 12), Math.floor($("screen").clientHeight - 8)];
let sentSize = deviceSize();
const deviceQuery = TOUCH ? `&touch=1&w=${sentSize[0]}&h=${sentSize[1]}&tablet=${Math.min(screen.width, screen.height) >= 600 ? 1 : 0}` : "";
const clamp = (n, lo, hi) => Math.max(lo, Math.min(hi, n));
function gridSize() {   // one cell per 7x14px, so the remote page gets this area's size and its CSS behaves as usual
  const w = $("screen").clientWidth - 14, h = $("screen").clientHeight - 8;
  const cols = clamp(Math.floor(w / 7), 40, 400);
  probe.style.fontSize = "100px";
  const maxWidth = 18 * probe.getBoundingClientRect().width / 1000;             // character width at the largest font size
  return [cols, clamp(Math.floor(h / (2 * Math.min(w / cols, maxWidth))), 12, 200)];
}
const hello = () => { sentSize = TOUCH ? deviceSize() : gridSize(); return cmd(TOUCH ? "Viewport" : "Hello", ...sentSize); };

// ---------- transport (SignalR) ----------
const conn = new signalR.HubConnectionBuilder()
  .withUrl(BASE + "hub?sid=" + SID + deviceQuery)
  .withAutomaticReconnect([0, 1000, 3000, 5000, 10000])
  .build();

async function cmd(name, ...args) {
  if (!state.connected) return;
  state.busy++; $("loading").hidden = false;
  try { await conn.invoke(name, ...args); }
  catch (e) { showError("Error: " + (e && e.message ? e.message : e)); }
  finally { if (--state.busy === 0) $("loading").hidden = true; }
}

conn.on("frame", apply);
conn.on("fatal", msg => { showError(msg); $("st-left").textContent = "Status: Error"; });
conn.onreconnecting(() => { state.connected = false; $("st-left").textContent = "Status: Reconnecting..."; });
conn.onreconnected(() => { state.connected = true; hello(); });
conn.onclose(() => { state.connected = false; showError("Connection lost. Reload the page to reconnect."); });

async function start() {
  try {
    await conn.start();
    state.connected = true;
    $("st-left").textContent = "Status: Starting browser...";
    await hello();
    if (!TOUCH) term.focus();
  } catch (e) {
    showError("Could not connect to the server: " + (e && e.message ? e.message : e));
  }
}

// ---------- rendering ----------
function fitFont() {
  const avail = screenEl.clientWidth - 14;
  probe.style.fontSize = "100px";
  const ratio = probe.getBoundingClientRect().width / 10 / 100;          // character width per px of font-size
  const fs = Math.max(5, Math.min(18, Math.floor((avail / (state.cols * ratio)) * 10) / 10));
  term.style.fontSize = fs + "px";
  probe.style.fontSize = fs + "px";
  const cw = probe.getBoundingClientRect().width / 10;
  term.style.setProperty("--lh", (cw * 2) + "px");
  term.style.lineHeight = (cw * 2) + "px";
  state.cw = cw; state.lh = cw * 2;
  for (const { el, m } of placed) placeImg(el, m);
}

// Pictures drawn in a smaller font (the "Detail" option) are laid over the cells they cover. The server sends each picture's
// lines once; later frames only name it by key.
let placed = [];
const imgCache = new Map();
const imgLayer = $("imgs");
function placeImg(el, m) {
  const k = m.k, fs = parseFloat(term.style.fontSize) / k, lh = state.lh / k;
  el.style.left = (6 + m.c * state.cw) + "px"; el.style.top = (4 + m.r * state.lh) + "px";
  el.style.fontSize = fs + "px"; el.style.lineHeight = lh + "px"; el.style.setProperty("--lh", lh + "px");
}
function applyImgs(list) {
  const next = new Map(), now = [];
  for (const m of list || []) {
    let el = (next.get(m.key) || imgCache.get(m.key));
    if (!el) {
      if (!m.lines) { cmd("Resync"); return; }                 // a picture this page never received
      el = document.createElement("pre"); el.className = "img";
      el.replaceChildren(...m.lines.map(rowEl));
    } else if (next.has(m.key)) {
      el = el.cloneNode(true);                                  // the same picture twice on the page
    }
    if (!next.has(m.key)) next.set(m.key, el);
    now.push({ el, m });
  }
  imgCache.clear();
  for (const [k, el] of next) imgCache.set(k, el);
  placed = now;
  for (const { el, m } of now) placeImg(el, m);
  imgLayer.replaceChildren(...now.map(x => x.el));
}

function rowEl(runs) {
  const div = document.createElement("div"); div.className = "row";
  for (const [text, fg, bg, fl, rid, scale, cells] of runs) {
    const sp = document.createElement("span"); sp.textContent = text;        // textContent: always safely encoded
    if (fl & 1) sp.classList.add("b"); if (fl & 2) sp.classList.add("u"); if (fl & 4) sp.classList.add("i"); if (fl & 8) sp.classList.add("em"); if (fl & 16) sp.classList.add("st");
    if (fg) sp.style.color = fg; if (bg) sp.style.backgroundColor = bg;
    if (fg && bg && text[0] === "\u2580") {       // HD pixels: painted by CSS, as font glyphs leave stripes between rows
      sp.classList.add("px"); sp.style.color = "transparent"; sp.style.background = `linear-gradient(${fg} 50%, ${bg} 50%)`;
    }
    if (rid) { sp.dataset.r = rid; const rg = state.regions[rid]; if (rg && rg.href) sp.title = rg.href; }
    if (scale) {       // large text: keeps its cells in the row, and spills evenly above and below it
      const big = document.createElement("span"); big.textContent = text; big.style.fontSize = scale + "em";
      sp.textContent = ""; sp.classList.add("big"); sp.style.width = cells + "ch"; sp.appendChild(big);
      if (bg) sp.style.boxShadow = `0 -2px 0 0 ${bg}, 0 2px 0 0 ${bg}`;       // as plain text does, cover the seam between rows
    }
    div.appendChild(sp);
  }
  return div;
}

function apply(p) {
  if (p.status) updateStatus(p.status);
  if (p.unchanged) return;
  if (!p.full && p.id !== state.id + 1) { cmd("Resync"); return; }      // missed an update: ask for a complete frame
  state.regions = p.regions || {};
  if (p.full || term.children.length !== p.nRows) {
    state.cols = p.cols; fitFont();
    term.replaceChildren(...Array.from({ length: p.nRows }, (_, i) => rowEl((p.rows || {})[i] || [])));
  } else {
    for (const [i, runs] of Object.entries(p.rows || {})) term.replaceChild(rowEl(runs), term.children[i]);
  }
  state.id = p.id;
  state.rows = p.nRows;
  applyImgs(p.imgs);
}

// The tab (and the desktop app's window) shows the icon of the page being viewed.
let iconFor = null;
function setIcon(url) {
  if (url === iconFor) return;
  iconFor = url;
  let link = document.querySelector("link[rel=icon]");
  if (!link) { link = document.createElement("link"); link.rel = "icon"; document.head.appendChild(link); }
  link.href = url.startsWith("http") ? `${BASE}api/favicon?sid=${SID}&u=${encodeURIComponent(url)}` : "data:,";
}

function updateStatus(s) {
  if (s.url) setIcon(s.url);
  if (s.cfg) syncControls(s.cfg);
  const err = $("error");
  err.hidden = !s.error; err.textContent = s.error ? "ERROR: " + s.error : "";
  if (s.url && document.activeElement !== $("url")) $("url").value = s.url === "about:blank" || s.url.startsWith("data:") ? "" : s.url;
  if (s.title !== undefined && s.title !== null) document.title = (s.title ? s.title + " - " : "") + "ASCII Browser";
  state.editable = !!s.editable; state.scrollY = s.scrollY || 0; state.scrollMax = s.scrollMax || 0;
  const pct = state.scrollMax ? Math.round(100 * state.scrollY / state.scrollMax) : 100;
  const t = s.timing || {};
  $("st-left").textContent = `Status: ${s.error ? "Error" : "Ready"} | HTTP: ${s.http ?? "-"} | Render: ${(t.extract || 0) + (t.compose || 0) + (t.art || 0)}ms | Nav: ${s.navMs || 0}ms`;
  $("st-right").textContent = `${(s.mode || "").toUpperCase()} ${s.cols || ""}col | Scroll ${pct}%${state.editable ? " | TYPING" : ""}`;
  document.body.classList.toggle("rgb", !!s.bg);
  if (s.bg) {                                   // pick a readable default text colour for the page's own background
    const n = parseInt(s.bg.slice(1), 16), lum = (0.299 * (n >> 16) + 0.587 * ((n >> 8) & 255) + 0.114 * (n & 255)) / 255;
    document.body.style.setProperty("--pagebg", s.bg);
    document.body.style.setProperty("--pagefg", lum > 0.5 ? "#111" : "#eee");
  }
}

function showError(msg) { const e = $("error"); e.hidden = false; e.textContent = msg; }

// ---------- controls ----------
function syncControls(cfg) {
  for (const k of ["mode", "color", "charset", "palette", "brightness", "contrast", "detail"]) {
    const el = $(k); if (el && document.activeElement !== el && String(el.value) !== String(cfg[k])) el.value = cfg[k];
  }
  $("invert").checked = !!cfg.invert;
}
const nav = a => cmd("Nav", a);
$("back").onclick = () => nav("back"); $("fwd").onclick = () => nav("forward"); $("reload").onclick = () => nav("reload");
$("stop").onclick = () => fetch(BASE + "api/stop?sid=" + SID, { method: "POST" });
const go = () => { const u = $("url").value.trim(); if (u) { cmd("Navigate", u); if (TOUCH) $("url").blur(); else term.focus(); } };
$("go").onclick = go; $("url").onkeydown = e => { if (e.key === "Enter") go(); };
$("full").onclick = () => document.fullscreenElement ? document.exitFullscreen() : $("app").requestFullscreen();
for (const k of ["mode", "color", "charset", "palette"]) $(k).onchange = e => cmd("Settings", { [k]: e.target.value });
$("detail").onchange = e => cmd("Settings", { detail: parseInt(e.target.value, 10) });
for (const k of ["brightness", "contrast"]) $(k).onchange = e => cmd("Settings", { [k]: parseFloat(e.target.value) });
$("invert").onchange = e => cmd("Settings", { invert: e.target.checked });
$("theme").onchange = e => { document.body.className = document.body.className.replace(/theme-\w+/, "theme-" + e.target.value); };
$("crt").onchange = e => document.body.classList.toggle("crt", e.target.checked);
document.body.classList.add("crt");
let resizeTimer = null;
window.addEventListener("resize", () => {
  fitFont();
  if (!TOUCH) return;
  clearTimeout(resizeTimer);
  resizeTimer = setTimeout(() => {
    const [w, h] = deviceSize();
    const typing = document.activeElement === $("kbd") || document.activeElement === $("url");
    if (w === sentSize[0] && (typing || h === sentSize[1])) return;     // an on-screen keyboard must not reflow the page
    sentSize = [w, h]; cmd("Viewport", w, h);
  }, 300);
});
// Desktop: follow every change to the terminal area (window resized, options shown or hidden, error bar).
if (!TOUCH) new ResizeObserver(() => {
  clearTimeout(resizeTimer);
  resizeTimer = setTimeout(() => {
    fitFont();
    const size = gridSize();
    if (!state.connected || String(size) === String(sentSize)) return;
    sentSize = size; cmd("Size", ...size);
  }, 300);
}).observe(screenEl);
$("about-link").onclick = e => { e.preventDefault(); $("about").showModal(); };
$("menu").onclick = () => { document.body.classList.toggle("menu"); window.dispatchEvent(new Event("resize")); };

// ---------- interaction: mouse ----------
term.addEventListener("click", e => {
  dd.hidden = true;
  if (!TOUCH) term.focus();
  const r = term.getBoundingClientRect();
  const col = Math.floor((e.clientX - r.left - 6) / state.cw), row = Math.floor((e.clientY - r.top - 4) / state.lh);
  const span = e.target.closest("span[data-r]"), rid = span ? span.dataset.r : null;
  const reg = rid && state.regions[rid];
  if (reg && reg.k === "select") return openDropdown(e, rid, reg);
  if (TOUCH) {                       // the keyboard can only be opened during the tap itself, not after the server replies
    if (reg && reg.k === "text") openKeyboard(); else kbd.blur();
  }
  cmd("Click", rid, row, col);
});
function openDropdown(e, rid, reg) {
  dd.replaceChildren(...reg.opts.map((o, i) => { const op = document.createElement("option"); op.value = i; op.textContent = o; return op; }));
  dd.size = TOUCH ? 0 : Math.min(10, reg.opts.length);          // touch devices have their own picker dd.selectedIndex = reg.sel;
  dd.style.left = e.clientX + "px"; dd.style.top = Math.min(e.clientY, innerHeight - 220) + "px"; dd.hidden = false; dd.focus();
  dd.onchange = () => { dd.hidden = true; cmd("SelectOption", rid, parseInt(dd.value, 10)); if (!TOUCH) term.focus(); };
  dd.onkeydown = ev => { if (ev.key === "Escape") { dd.hidden = true; term.focus(); } };
}
screenEl.addEventListener("wheel", e => {
  e.preventDefault();
  cmd("Scroll", Math.round(Math.sign(e.deltaY) * Math.max(48, Math.min(480, Math.abs(e.deltaY)))));
}, { passive: false });

// ---------- interaction: keyboard ----------
let typed = "", typedTimer = null;
function flushTyped() { if (typed) { const t = typed; typed = ""; cmd("TypeText", t); } }
term.addEventListener("keydown", e => {
  if (e.ctrlKey || e.metaKey || e.altKey) return;
  const k = e.key, page = (state.rows - 2) * 14;
  const send = key => { flushTyped(); cmd("KeyPress", key); };
  if (state.editable) {
    if (k.length === 1) { typed += k; clearTimeout(typedTimer); typedTimer = setTimeout(flushTyped, 60); e.preventDefault(); return; }
    if (["Enter", "Backspace", "Tab", "Delete", "Escape", "Home", "End", "ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "PageUp", "PageDown"].includes(k)) {
      e.preventDefault(); send(k === "Tab" && e.shiftKey ? "Shift+Tab" : k); }
    return;
  }
  const scroll = dy => { e.preventDefault(); flushTyped(); cmd("Scroll", dy); };
  switch (k) {
    case "ArrowDown": return scroll(64); case "ArrowUp": return scroll(-64);
    case "PageDown": return scroll(page); case "PageUp": return scroll(-page);
    case " ": return scroll(e.shiftKey ? -page : page);
    case "Home": return scroll(-100000); case "End": return scroll(100000);
    case "Tab": e.preventDefault(); return send(e.shiftKey ? "Shift+Tab" : "Tab");
    case "Enter": e.preventDefault(); return send("Enter");
  }
});

// ---------- interaction: touch scrolling ----------
let drag = null, pending = 0, scrolling = false;
const zoomed = () => !!window.visualViewport && visualViewport.scale > 1.01;
if (window.visualViewport) visualViewport.addEventListener("resize", () => screenEl.classList.toggle("zoomed", zoomed()));
async function pumpScroll() {       // one request at a time, carrying all the movement since the last one
  if (scrolling) return;
  scrolling = true;
  while (state.connected && Math.abs(pending) >= 8) { const dy = Math.round(pending); pending = 0; await cmd("Scroll", dy); }
  scrolling = false;
}
const toPage = px => px * 14 / state.lh;                          // screen pixels -> remote page pixels (14px per row)
function touchMove(e) {
  if (!drag || e.touches.length !== 1) { drag = null; return; }
  const y = e.touches[0].clientY, dy = drag.y - y;
  drag.v = dy / Math.max(1, e.timeStamp - drag.t); drag.y = y; drag.t = e.timeStamp; drag.moved += Math.abs(dy);
  pending += toPage(dy);
  if (drag.moved > 10) pumpScroll();
}
function touchEnd(e) {
  if (drag && drag.moved > 10) {
    if (e.type === "touchend" && e.timeStamp - drag.t < 80 && Math.abs(drag.v) > 0.4) pending += toPage(drag.v * 250);   // fling
    pumpScroll();
  }
  drag = null;
}
screenEl.addEventListener("touchstart", e => {
  pending = 0;                                                    // a new touch stops a fling
  drag = e.touches.length === 1 && !zoomed() ? { y: e.touches[0].clientY, t: e.timeStamp, v: 0, moved: 0 } : null;
  // Listen on the touched element itself: scrolling redraws its row, and events from a removed element never reach the screen.
  const target = e.target;
  target.addEventListener("touchmove", touchMove, { passive: true });
  target.addEventListener("touchend", touchEnd, { passive: true });
  target.addEventListener("touchcancel", touchEnd, { passive: true });
}, { passive: true });

// ---------- interaction: on-screen keyboard ----------
// Virtual keyboards do not send usable key events (and rewrite words as you type), so compare the hidden field before and after.
const kbd = $("kbd"), PAD = "    ";
let before = PAD;
function resetKeyboard() { kbd.value = before = PAD; kbd.setSelectionRange(PAD.length, PAD.length); }
function openKeyboard() { kbd.focus({ preventScroll: true }); resetKeyboard(); }
$("keys").onpointerdown = e => e.preventDefault();               // keep focus where it is so the button can also close it
$("keys").onclick = () => document.activeElement === kbd ? kbd.blur() : openKeyboard();
kbd.addEventListener("input", () => {
  const old = Array.from(before), now = Array.from(kbd.value);
  let same = 0;
  while (same < old.length && same < now.length && old[same] === now[same]) same++;
  for (let i = same; i < old.length; i++) cmd("KeyPress", "Backspace");
  if (now.length > same) cmd("TypeText", now.slice(same).join(""));
  before = kbd.value;
  if (before.length < 2 || before.length > 200) resetKeyboard();
});
kbd.addEventListener("keydown", e => {
  if (["Enter", "Tab", "Escape"].includes(e.key)) { e.preventDefault(); cmd("KeyPress", e.key); resetKeyboard(); }
});

start();
