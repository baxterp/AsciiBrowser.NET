// Injected by the desktop app into the ASCII Browser page ("shell mode"): the banner (title, toolbar, options) collapses to a
// thin strip that opens it again. It relies on the element ids in Views/Home/Index.cshtml and the "state" object in app.js.
"use strict";
document.addEventListener("DOMContentLoaded", () => {
  const $ = id => document.getElementById(id);
  const app = $("app");
  if (!app) return;

  const style = document.createElement("style");
  style.textContent = `
    #shellbar { display:flex; gap:10px; align-items:center; padding:1px 10px; font-size:12px; border-bottom:1px solid var(--dim); cursor:pointer; user-select:none; }
    #shellbar:hover { background:rgba(255,255,255,.1); }
    label:has(> #cols) { display:none !important; }    /* the window decides the width */
    body:not(.shell-open) #titlebar, body:not(.shell-open) #toolbar, body:not(.shell-open) #options { display:none !important; }`;
  document.head.appendChild(style);

  const bar = document.createElement("div");
  bar.id = "shellbar";
  const label = document.createElement("span");
  const show = open => {
    document.body.classList.toggle("shell-open", open);
    label.textContent = (open ? "\u25B2 Hide" : "\u25BC Show") + " toolbar & options";
    window.dispatchEvent(new Event("resize"));
  };
  bar.onclick = () => show(!document.body.classList.contains("shell-open"));
  bar.append(label);
  const loading = $("loading");
  if (loading) bar.append(loading);       // the loading indicator stays visible while the title bar is hidden
  app.prepend(bar);
  show(false);

  // app.js sets the address box from code, which raises no event, so check it for changes.
  let last = null;
  setInterval(() => {
    const box = $("url");
    if (!box || document.activeElement === box || box.value === last) return;
    last = box.value;
    window.chrome.webview.postMessage(last);
  }, 300);

  // Full RGB unless the user picks otherwise. Checked continually, because the server goes back to its own default whenever
  // it starts a new session (after a site restart, for example).
  let colour = "rgb", asked = 0;
  $("color").addEventListener("change", e => { if (e.isTrusted) colour = e.target.value; });
  setInterval(() => {
    const el = $("color");
    if (typeof state === "undefined" || !state.connected || state.id < 0) return;
    if (el.value === colour || document.activeElement === el || Date.now() - asked < 3000) return;
    asked = Date.now();
    el.value = colour;
    el.dispatchEvent(new Event("change"));
  }, 300);

  window.asciiShell = {
    navigate(url) {
      if (typeof state === "undefined" || !state.connected) return false;
      $("url").value = url;
      $("go").click();
      return true;
    },
  };
});
