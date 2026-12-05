const state = {
  sites: [],
  paths: [],
  serverName: "",
  collectedAt: "",
  sort: "name",
  direction: 1,
  expanded: new Set(),
  failures: 0,
  timer: 0,
};

const deploy = {
  site: null,
  targets: [],
  selected: 0,
  files: [],
  fromFolder: false,
  lines: [],
};

const rows = document.querySelector("#rows");
const banner = document.querySelector("#banner");
const meta = document.querySelector("#meta");
const counts = document.querySelector("#counts");

document.querySelector("#refresh").addEventListener("click", (event) => {
  event.preventDefault();
  load(true);
});
document.querySelector("#search").addEventListener("input", render);
document.querySelector("#status").addEventListener("change", render);
document.querySelector("#auto").addEventListener("change", schedule);
document.querySelectorAll("th[data-sort]").forEach((header) => {
  header.addEventListener("click", () => {
    const key = header.dataset.sort;
    state.direction = state.sort === key ? -state.direction : 1;
    state.sort = key;
    render();
  });
});
document.addEventListener("visibilitychange", schedule);
document.addEventListener("click", (event) => {
  if (event.target.closest(".split")) return;
  closeMenus(true);
});
document.querySelector(".table-wrap").addEventListener("scroll", () => closeMenus(true));
window.addEventListener("resize", () => closeMenus(true));
document.addEventListener("keydown", (event) => {
  if (!document.querySelector("#confirm").hidden) return;
  if (event.key !== "Escape") return;
  const pending = document.querySelector("#pending");
  if (!pending.hidden && !document.querySelector("#pending-footer").hidden) {
    pending.hidden = true;
    return;
  }
  const viewer = document.querySelector("#viewer");
  if (!viewer.hidden) {
    viewer.hidden = true;
    return;
  }
  const dialog = document.querySelector("#deploy-dialog");
  if (!dialog.hidden && !state.deploying) dialog.hidden = true;
});
document.querySelector("#viewer-close").addEventListener("click", () => { document.querySelector("#viewer").hidden = true; });
document.querySelector("#pending-close").addEventListener("click", () => { document.querySelector("#pending").hidden = true; });
document.querySelector("#deploy-close").addEventListener("click", closeDeploy);
document.querySelector("#deploy-cancel").addEventListener("click", closeDeploy);
document.querySelector("#target-add").addEventListener("click", addTarget);
document.querySelector("#deploy-go").addEventListener("click", confirmDeploy);
document.querySelector("#pick-files").addEventListener("click", () => document.querySelector("#file-input").click());
document.querySelector("#pick-folder").addEventListener("click", () => document.querySelector("#folder-input").click());
document.querySelector("#file-input").addEventListener("change", (event) => takeInput(event.target.files, false));
document.querySelector("#folder-input").addEventListener("change", (event) => takeInput(event.target.files, true));
document.querySelector("#drop-zone").addEventListener("click", (event) => {
  if (event.target.closest(".file-list")) return;
  document.querySelector("#file-input").click();
});
document.querySelector("#drop-zone").addEventListener("dragover", (event) => { event.preventDefault(); });
document.querySelector("#drop-zone").addEventListener("drop", async (event) => {
  event.preventDefault();
  const dropped = await filesFromDrop(event.dataTransfer);
  addFiles(dropped.files, dropped.fromFolder);
});
document.querySelector("#logout").addEventListener("click", async (event) => {
  event.preventDefault();
  await api("/api/logout", { method: "POST" });
  location.href = "/login";
});

function schedule() {
  clearInterval(state.timer);
  if (document.querySelector("#auto").checked && !document.hidden) {
    state.timer = setInterval(() => load(false), 5000);
  }
}

async function load(force) {
  try {
    const response = await fetch(force ? "/api/status?force=true" : "/api/status");
    const body = await response.json();
    if (!response.ok) {
      fail(body.message || body.code || "采集失败");
      return;
    }

    state.failures = 0;
    state.sites = body.sites || [];
    const pathResponse = await fetch("/api/deploy-paths", { cache: "no-store" });
    state.paths = pathResponse.ok ? await pathResponse.json() : [];
    state.serverName = body.serverName || "";
    state.collectedAt = body.collectedAt || "";
    const error = body.stale && body.error ? body.error.message : "";
    banner.hidden = !error;
    banner.textContent = error;
    meta.textContent = `${state.serverName} · ${formatTime(state.collectedAt)}${body.stale ? " · 沿用上一份" : ""}`;
    renderCounts();
    render();
  } catch (error) {
    fail(error.message);
  }
}

function fail(message) {
  state.failures += 1;
  banner.hidden = false;
  banner.textContent = state.failures > 1 ? `Disconnected。${message}` : message;
  if (!state.collectedAt) {
    meta.textContent = "没有可显示的快照";
  }
}

function renderCounts() {
  const names = ["Sites", "Running", "Idle", "Stopped", "Mixed", "Starting", "Stopping", "Unknown"];
  counts.replaceChildren(...names.map((name) => {
    const value = name === "Sites"
      ? state.sites.length
      : state.sites.filter((site) => site.status === name).length;
    const node = document.createElement("span");
    node.textContent = `${name} ${value}`;
    return node;
  }));
}

function visibleSites() {
  const query = document.querySelector("#search").value.trim().toLowerCase();
  const status = document.querySelector("#status").value;
  const sites = state.sites.filter((site) => {
    if (status && site.status !== status) return false;
    return !query || String(site.name).toLowerCase().includes(query);
  });
  const key = state.sort;
  sites.sort((left, right) => {
    const a = String(left[key] ?? "");
    const b = String(right[key] ?? "");
    return a.localeCompare(b, undefined, { numeric: true }) * state.direction;
  });
  return sites;
}

function render() {
  const sites = visibleSites();
  const existing = new Map([...rows.querySelectorAll("tr.main")].map((row) => [row.dataset.id, row]));
  const seen = new Set();
  sites.forEach((site) => {
    const id = String(site.id);
    seen.add(id);
    let row = existing.get(id);
    if (!row) {
      row = document.createElement("tr");
      row.className = "main";
      row.dataset.id = id;
      row.addEventListener("click", () => {
        if (state.expanded.has(id)) state.expanded.delete(id);
        else state.expanded.add(id);
        render();
      });
      rows.append(row);
    }
    row.replaceChildren(...["name", "status", "uptime", "appPool", "pid", "memory"].map((key) => {
      const cell = document.createElement("td");
      cell.textContent = site[key] ?? "—";
      if (key === "status") cell.className = site.status;
      return cell;
    }));
    let detail = row.nextElementSibling;
    if (detail?.classList.contains("detail") && detail.dataset.id !== id) detail = null;
    if (state.expanded.has(id)) {
      if (!detail || !detail.classList.contains("detail")) {
        detail = document.createElement("tr");
        detail.className = "detail";
        detail.dataset.id = id;
        row.after(detail);
      }
      const cell = document.createElement("td");
      cell.colSpan = 6;
      cell.textContent = detailText(site);
      const actions = document.createElement("div");
      actions.className = "actions";
      const restart = document.createElement("button");
      restart.type = "button";
      restart.textContent = "重启";
      restart.addEventListener("click", (event) => { event.stopPropagation(); act(site.name, "restart"); });
      const frontend = document.createElement("button");
      frontend.type = "button";
      frontend.textContent = "部署前端";
      frontend.addEventListener("click", (event) => { event.stopPropagation(); deploy(site.name, "frontend"); });
      const backend = document.createElement("button");
      backend.type = "button";
      backend.textContent = "部署后端";
      backend.addEventListener("click", (event) => { event.stopPropagation(); deploy(site.name, "backend"); });
      actions.append(restart, frontend, backend);
      cell.append(actions);
      detail.replaceChildren(cell);
    } else if (detail?.classList.contains("detail")) {
      detail.remove();
    }
  });
  [...rows.querySelectorAll("tr")].forEach((row) => {
    if (!seen.has(row.dataset.id)) row.remove();
  });
}

function detailText(site) {
  const apps = (site.applications || []).map((app) => `${app.path} ${app.poolName} ${app.status}`).join("\n");
  const bindings = site.bindings ? site.bindings.map((binding) => `${binding.protocol} ${binding.information}`).join("\n") : "绑定未读";
  const workers = (site.workers || []).map((worker) => `PID ${worker.processId} ${worker.uptime} ${worker.memory} 私有 ${worker.privateMemory}`).join("\n");
  const matches = state.paths.filter((item) => item.site === site.name);
  const paths = matches.length === 0
    ? "未设置"
    : matches.map((item) => `${item.path || "未记录目录"}\n前端 ${item.frontend || "未设置"}\n后端 ${item.backend || "未设置"}`).join("\n");
  return `应用程序\n${apps || "—"}\n\n绑定\n${bindings}\n\n进程\n${workers || "—"}\n\n部署路径\n${paths}`;
}

function formatTime(value) {
  if (!value) return "—";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : date.toLocaleString();
}

function hitsText(cell, event) {
  for (const node of cell.childNodes) {
    if (node.nodeType !== Node.TEXT_NODE || !node.textContent.trim()) continue;
    const range = document.createRange();
    range.selectNodeContents(node);
    for (const rect of range.getClientRects()) {
      if (event.clientX >= rect.left && event.clientX <= rect.right && event.clientY >= rect.top && event.clientY <= rect.bottom) return true;
    }
  }
  return false;
}

function isDisconnect(error) {
  return error instanceof TypeError || /failed to fetch|network|econnreset|aborted/i.test(String(error?.message || ""));
}

async function runGuarded(site, label, work, interrupt) {
  const self = !!(interrupt && site.self);
  const marker = self ? await latestMarker() : null;
  state.busy = true;
  schedule();
  showPending(self
    ? `正在${label}本站点。页面会短暂打不开，完成后会自动恢复。请不要刷新。`
    : `正在${label} ${site.name}，请稍候。`);
  try {
    return await work();
  } catch (error) {
    if (!self || !isDisconnect(error)) throw error;
    showPending("本站点暂时无法访问。正在等待它恢复，请不要刷新页面。", true);
    const row = await waitForRecord(site.name, marker);
    if (!row) throw new Error("等了三分钟，站点还没有恢复，也没有新的部署记录。");
    const log = await api(`/api/deployments/${row.id}/log`);
    return { text: log.ok ? await log.text() : `${row.target} ${row.succeeded ? "成功" : "失败"}` };
  } finally {
    state.busy = false;
    hidePending();
    schedule();
    load(true);
  }
}

function newerThan(id, marker) {
  try { return BigInt(id) > BigInt(marker || "0"); } catch { return false; }
}

function showPending(text, keepLog) {
  document.querySelector("#pending-text").textContent = text;
  const log = document.querySelector("#action-log");
  if (!keepLog) {
    log.hidden = true;
    log.textContent = "";
  }
  document.querySelector("#pending-footer").hidden = true;
  document.querySelector("#pending").hidden = false;
}

function hidePending() {
  document.querySelector("#pending").hidden = true;
}

function showActionResult(title, text) {
  document.querySelector("#pending-text").textContent = title;
  const log = document.querySelector("#action-log");
  log.textContent = text || "";
  log.hidden = !text;
  document.querySelector("#pending-footer").hidden = false;
  document.querySelector("#pending").hidden = false;
  log.scrollTop = log.scrollHeight;
}

function confirmBox(text) {
  const modal = document.querySelector("#confirm");
  document.querySelector("#confirm-text").textContent = text;
  modal.hidden = false;
  const ok = document.querySelector("#confirm-ok");
  const cancel = document.querySelector("#confirm-cancel");
  ok.focus();
  return new Promise((resolve) => {
    let settled = false;
    function finish(value) {
      if (settled) return;
      settled = true;
      modal.hidden = true;
      ok.removeEventListener("click", onOk);
      cancel.removeEventListener("click", onCancel);
      document.removeEventListener("keydown", onKey, true);
      resolve(value);
    }
    function onOk() { finish(true); }
    function onCancel() { finish(false); }
    function onKey(event) {
      if (event.key === "Escape") { event.preventDefault(); finish(false); }
      else if (event.key === "Enter" || event.key === " ") { event.preventDefault(); finish(true); }
    }
    ok.addEventListener("click", onOk);
    cancel.addEventListener("click", onCancel);
    document.addEventListener("keydown", onKey, true);
  });
}

async function latestMarker() {
  try {
    const response = await api("/api/deployments?take=1");
    if (!response.ok) return { id: "0" };
    const body = await response.json();
    return { id: body.maxId || "0" };
  } catch {
    return { id: "0" };
  }
}

async function waitForRecord(siteName, marker) {
  for (let attempt = 0; attempt < 90; attempt += 1) {
    await delay(2000);
    try {
      const health = await api("/api/health");
      if (!health.ok) continue;
      const response = await api("/api/deployments?take=20");
      if (!response.ok) continue;
      const body = await response.json();
      const found = (body.items || []).find((item) => item.siteName === siteName && newerThan(item.id, marker?.id));
      if (found) return found;
    } catch {
      /* 站点还在起来 */
    }
  }
  return null;
}

async function act(site, action) {
  const labels = { restart: "Restart", start: "Start", stop: "Stop" };
  if (action === "restart" && !await confirmBox(`确认重启 ${site.name}？`)) return;
  try {
    const outcome = await runGuarded(site, labels[action] || "操作", async () => {
      const response = await api(`/api/sites/${encodeURIComponent(site.name)}/${action}`, { method: "POST" });
      const payload = await response.json().catch(() => ({}));
      if (!response.ok && !payload.lines) throw new Error(payload.message || response.statusText);
      return { text: (payload.lines || [payload.message || response.statusText]).join("\n") };
    }, action === "restart" || action === "stop");
    showActionResult(`${labels[action] || "操作"} ${site.name}`, outcome.text);
  } catch (error) {
    showActionResult(`${labels[action] || "操作"} ${site.name}`, error.message);
  }
}

async function showInspect(site) {
  const response = await api(`/api/sites/${encodeURIComponent(site.name)}/inspect`);
  const body = await response.json().catch(() => ({}));
  openViewer("Details", (body.lines || [body.message || response.statusText]).join("\n"));
}

function openViewer(title, text) {
  document.querySelector("#viewer-title").textContent = title;
  document.querySelector("#viewer-text").textContent = text;
  document.querySelector("#viewer").hidden = false;
}

async function act(name, action) {
  const response = await fetch(`/api/sites/${encodeURIComponent(name)}/${action}`, { method: "POST" });
  const payload = await response.json();
  banner.hidden = false;
  banner.textContent = (payload.lines || [payload.message || response.statusText]).join("\n");
  load(false);
}

async function upload(file, relative, batchId, show) {
  const created = await api("/api/uploads", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ fileName: file.name, size: file.size, batchId, path: relative }),
  });
  const ticket = await created.json();
  if (!created.ok) throw new Error(ticket.message || created.statusText);
  show(`正在上传 ${file.name}，共 ${ticket.chunks} 片。`, false);
  show("已上传 0%", false);
  for (let index = 0; index < ticket.chunks; index += 1) {
    const chunk = file.slice(index * ticket.chunkBytes, Math.min(file.size, (index + 1) * ticket.chunkBytes));
    let attempt = 0;
    for (;;) {
      const response = await api(`/api/uploads/${ticket.id}/chunks/${index}`, {
        method: "PUT",
        headers: { "Content-Type": "application/octet-stream" },
        body: chunk,
      }).catch(() => null);
      if (response?.ok) break;
      attempt += 1;
      if (attempt >= 3) {
        const payload = response ? await response.json().catch(() => ({})) : {};
        throw new Error(payload.message || `第 ${index + 1} 片上传失败。`);
      }
      await delay(1000 * attempt);
    }
    show(`已上传 ${Math.floor(((index + 1) * 100) / ticket.chunks)}%`, true);
  }
  const done = await api(`/api/uploads/${ticket.id}/complete`, { method: "POST" });
  if (!done.ok) {
    const payload = await done.json().catch(() => ({}));
    throw new Error(payload.message || done.statusText);
  }
  return ticket.id;
}

async function readLines(response, each) {
  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  for (;;) {
    const { value, done } = await reader.read();
    if (done) break;
    buffer += decoder.decode(value, { stream: true });
    let at;
    while ((at = buffer.indexOf("\n")) >= 0) {
      const text = buffer.slice(0, at).trim();
      buffer = buffer.slice(at + 1);
      if (text) each(JSON.parse(text));
    }
  }
  if (buffer.trim()) each(JSON.parse(buffer));
}

document.querySelector("#logout").addEventListener("click", async () => {
  await fetch("/api/logout", { method: "POST" });
  location.href = "/login";
});

load(false);
schedule();
