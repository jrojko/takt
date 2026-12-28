// Browser side of the host boundary. A VS Code webview would implement the
// same methods over postMessage; the Designer core does not change.

import { language, tr } from "../i18n.js";

export const offlineMessage = tr("The Designer server is not running. Start it with start-designer.bat and repeat the action; unsaved changes stay in this window.");

async function request(method, url, body, raw = false) {
  let response;
  try {
    response = await fetch(url, {
      method,
      headers: { "X-Takt-Language": language(), ...(body === undefined || raw ? {} : { "Content-Type": "application/json" }) },
      body: body === undefined ? undefined : raw ? body : JSON.stringify(body)
    });
  } catch {
    throw new Error(offlineMessage);
  }
  const value = await response.json().catch(() => ({}));
  if (response.status === 409) return value;
  if (!response.ok) throw new Error(value.error ?? tr("The request failed (HTTP {0}).", response.status));
  return value;
}

export class HttpHost {
  state() { return request("GET", "/api/state"); }
  openDialog() { return request("POST", "/api/open-dialog", {}); }
  open(path) { return request("POST", "/api/open", { path }); }
  close() { return request("POST", "/api/close", {}); }
  catalogStatus() { return request("GET", "/api/catalog-status"); }
  catalog() { return request("GET", "/api/catalog"); }
  build() { return request("POST", "/api/build", {}); }
  pack() { return request("POST", "/api/pack", {}); }
  plcAddress() { return request("GET", "/api/plc-address"); }
  plcPlan(address) { return request("POST", "/api/plc-plan", { address }); }
  plcUpload(id) { return request("POST", "/api/plc-upload", { id }); }
  web() { return request("GET", "/api/web"); }
  setSharedFolder(folder) { return request("POST", "/api/shared-folder", folder ? { folder } : {}); }
  copySampleLibrary(namespace) { return request("POST", "/api/shared-sample", { namespace }); }
  setWebFolder(folder) { return request("POST", "/api/web-folder", { folder }); }
  createWeb(title) { return request("POST", "/api/web", { title }); }
  shared() { return request("GET", "/api/shared"); }
  read(path) { return request("GET", "/api/file?path=" + encodeURIComponent(path)); }
  write(path, text, base) { return request("PUT", "/api/file?path=" + encodeURIComponent(path), { text, base }); }
  remove(path, base) { return request("DELETE", "/api/file?path=" + encodeURIComponent(path) + "&base=" + encodeURIComponent(base)); }
  asset(path, bytes) { return request("PUT", "/api/asset?path=" + encodeURIComponent(path), bytes, true); }
  events(listener) {
    const source = new EventSource("/api/events");
    source.addEventListener("message", event => listener(JSON.parse(event.data)));
    // EventSource reconnects by itself; report the server going away and back.
    let offline = false;
    source.addEventListener("error", () => {
      if (!offline) listener({ kind: "server", online: false });
      offline = true;
    });
    source.addEventListener("open", () => {
      if (offline) listener({ kind: "server", online: true });
      offline = false;
    });
    return () => source.close();
  }
}
