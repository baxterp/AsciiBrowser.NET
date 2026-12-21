// Stands in for the SignalR client (lib/signalr.min.js) in the desktop app. app.js talks to it exactly as it would to a hub
// connection, but the commands go to the host application through WebView2 messages, and frames come back the same way.
//   page -> host: { t: "connect", sid, device } | { t: "invoke", id, method, args }
//   host -> page: { t: "frame", p } | { t: "fatal", p } | { t: "result", id, error }
"use strict";
(() => {
  const wv = window.chrome && window.chrome.webview;
  const handlers = {};
  const pending = new Map();
  let nextId = 1;
  let closeHandler = null;

  if (wv) {
    wv.addEventListener("message", e => {
      const m = e.data;
      if (!m) return;
      if (m.t === "result") {
        const call = pending.get(m.id);
        if (!call) return;
        pending.delete(m.id);
        if (m.error) call.reject(new Error(m.error)); else call.resolve();
      } else if (handlers[m.t]) {
        handlers[m.t](m.p);
      }
    });
  }

  class HubConnectionBuilder {
    withUrl(url) { this.url = new URL(url, location.href); return this; }
    withAutomaticReconnect() { return this; }
    build() {
      const q = this.url.searchParams;
      const device = q.get("touch") === "1" ? { w: +q.get("w"), h: +q.get("h"), tablet: q.get("tablet") === "1" } : null;
      return {
        on(name, fn) { handlers[name] = fn; },
        onreconnecting() {},
        onreconnected() {},
        onclose(fn) { closeHandler = fn; },
        async start() {
          if (!wv) throw new Error("This page must be opened in the ASCII Browser desktop app.");
          wv.postMessage({ t: "connect", sid: q.get("sid"), device });
        },
        invoke(method, ...args) {
          return new Promise((resolve, reject) => {
            const id = nextId++;
            pending.set(id, { resolve, reject });
            wv.postMessage({ t: "invoke", id, method, args });
          });
        },
      };
    }
  }

  window.signalR = { HubConnectionBuilder };
})();
