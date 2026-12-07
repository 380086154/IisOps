const state = {
  sites: [],
  paths: [],
  defaults: [],
  serverName: "",
  collectedAt: "",
  sort: "name",
  direction: 1,
  statuses: new Set(),
  expanded: new Set(),
  failures: 0,
  revision: 0,
  ready: false,
  pathsRevision: 0,
  pathsReady: false,
  timer: 0,
  busy: false,
  deploying: false,
  menuOpen: false,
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
const columns = ["name", "id", "status", "uptime", "appPool", "pid", "ports", "startedAt", "memory"];

document.querySelector("#refresh").addEventListener("click", (event) => {
  event.preventDefault();
  load(true);
});
document.querySelector("#search").addEventListener("input", render);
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

function api(url, options = {}) {
  const headers = new Headers(options.headers || {});
  headers.set("X-IisOps-Terminal", "Web");
  return fetch(url, { ...options, headers });
}

function schedule() {
  clearInterval(state.timer);
  if (document.querySelector("#auto").checked && !document.hidden && !state.busy) {
    state.timer = setInterval(() => load(false), 5000);
  }
}

async function load(full) {
  try {
    const complete = full || !state.ready;
    const response = await api(complete ? "/api/status?full=true" : `/api/status?since=${state.revision}`);
    const body = await response.json();
    if (!response.ok) {
      fail(body.message || body.code || "采集失败");
      return;
    }

    state.failures = 0;
    const sites = body.sites || [];
    if (body.full || !state.ready) {
      state.sites = sites;
      state.ready = true;
    } else if (sites.length) {
      mergeSites(sites);
    }
    if (body.revision != null) state.revision = body.revision;
    const pathComplete = full || !state.pathsReady;
    const pathResponse = await api(pathComplete ? "/api/deploy-paths?full=true" : `/api/deploy-paths?since=${state.pathsRevision}`);
    let pathsChanged = false;
    if (pathResponse.ok) {
      const payload = await pathResponse.json();
      pathsChanged = !!payload.full || (payload.sites || []).length > 0;
      applyPaths(payload);
    }
    state.serverName = body.serverName || state.serverName;
    state.collectedAt = body.collectedAt || state.collectedAt;
    const error = body.stale && body.error ? body.error.message : "";
    if (error && !state.busy) banner.textContent = error;
    meta.textContent = `${state.serverName} · ${formatTime(state.collectedAt)}${body.stale ? " · 沿用上一份" : ""}`;
    if (body.full || sites.length || pathsChanged) {
      renderCounts();
      render();
    }
  } catch (error) {
    fail(error.message);
  }
}

function mergeSites(changes) {
  const map = new Map(state.sites.map((site) => [String(site.id), site]));
  for (const site of changes) {
    const id = String(site.id);
    if (site.change === "deleted") {
      map.delete(id);
      state.expanded.delete(id);
    } else {
      map.set(id, site);
    }
  }
  state.sites = [...map.values()];
}

function fail(message) {
  state.failures += 1;
  if (state.busy) return;
  banner.textContent = state.failures > 1 ? `Disconnected。${message}` : message;
  if (!state.collectedAt) meta.textContent = "没有可显示的快照";
}

function renderCounts() {
  const names = ["Sites", "Running", "Idle", "Stopped", "Mixed", "Starting", "Stopping", "Unknown"];
  counts.replaceChildren(...names.map((name) => {
    const value = name === "Sites" ? state.sites.length : state.sites.filter((site) => site.status === name).length;
    const node = document.createElement("button");
    node.type = "button";
    node.textContent = `${name} ${value}`;
    if (name !== "Sites") node.classList.add(name);
    const picked = name === "Sites" ? state.statuses.size === 0 : state.statuses.has(name);
    if (picked) node.classList.add("picked");
    node.addEventListener("click", () => {
      if (name === "Sites") state.statuses.clear();
      else if (state.statuses.has(name)) state.statuses.delete(name);
      else state.statuses.add(name);
      renderCounts();
      render();
    });
    return node;
  }));
}

function visibleSites() {
  const query = document.querySelector("#search").value.trim().toLowerCase();
  const sites = state.sites.filter((site) => {
    if (state.statuses.size && !state.statuses.has(site.status)) return false;
    return !query || String(site.name).toLowerCase().includes(query);
  });
  const key = state.sort;
  sites.sort((left, right) => String(left[key] ?? "").localeCompare(String(right[key] ?? ""), undefined, { numeric: true }) * state.direction);
  return sites;
}

function render() {
  if (state.menuOpen) return;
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
      row.addEventListener("dblclick", (event) => {
        const cell = event.target.closest("td");
        if (!cell || cell.classList.contains("ops") || hitsText(cell, event)) return;
        if (state.expanded.has(id)) state.expanded.delete(id);
        else state.expanded.add(id);
        render();
      });
      rows.append(row);
    }
    const cells = columns.map((key) => {
      const cell = document.createElement("td");
      cell.textContent = site[key] ?? "—";
      if (key === "status") cell.className = site.status;
      return cell;
    });
    const ops = document.createElement("td");
    ops.className = "ops";
    ops.addEventListener("click", (event) => event.stopPropagation());
    ops.append(restartControl(site), ...deployControls(site));
    row.replaceChildren(...cells, ops);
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
      cell.colSpan = columns.length + 1;
      cell.textContent = detailText(site);
      detail.replaceChildren(cell);
    } else if (detail?.classList.contains("detail")) {
      detail.remove();
    }
  });
  [...rows.querySelectorAll("tr")].forEach((row) => {
    if (!seen.has(row.dataset.id)) row.remove();
  });
}

function restartControl(site) {
  const stopped = site.status === "Stopped";
  return splitButton("Restart", () => act(site, "restart"), [
    { label: "Start", disabled: !stopped, action: () => act(site, "start") },
    { label: "Stop", disabled: stopped, action: () => act(site, "stop") },
    { label: "Details", action: () => showInspect(site) },
  ]);
}

function deployControls(site) {
  const targets = targetsFor(site);
  const shown = targets.slice(0, 2);
  const extra = targets.slice(2);
  return shown.map((target, index) => {
    const run = () => openDeploy(site, target.name);
    if (index === 1 && extra.length) {
      return splitButton(displayName(target.name), run, extra.map((item) => ({
        label: displayName(item.name),
        action: () => openDeploy(site, item.name),
      })));
    }
    return actionLink(displayName(target.name), run);
  });
}

function actionLink(label, action) {
  const link = document.createElement("a");
  link.href = "#";
  link.textContent = label;
  link.addEventListener("click", (event) => {
    event.preventDefault();
    action();
  });
  return link;
}

function closeMenus(refresh) {
  const was = state.menuOpen;
  state.menuOpen = false;
  document.querySelectorAll(".split.open").forEach((node) => node.classList.remove("open"));
  if (was && refresh) render();
}

function placeMenu(menu, anchor) {
  const rect = anchor.getBoundingClientRect();
  const height = menu.offsetHeight || 120;
  const below = rect.bottom + 4;
  menu.style.right = `${Math.max(8, window.innerWidth - rect.right)}px`;
  menu.style.left = "auto";
  menu.style.top = `${below + height > window.innerHeight - 8 ? Math.max(8, rect.top - height - 4) : below}px`;
}

function splitButton(label, action, items) {
  const wrap = document.createElement("div");
  wrap.className = "split";
  const main = actionLink(label, action);
  const caret = document.createElement("a");
  caret.href = "#";
  caret.className = "caret";
  caret.textContent = "▾";
  caret.addEventListener("click", (event) => {
    event.preventDefault();
    event.stopPropagation();
    const open = !wrap.classList.contains("open");
    document.querySelectorAll(".split.open").forEach((node) => node.classList.remove("open"));
    wrap.classList.toggle("open", open);
    state.menuOpen = open;
    if (open) placeMenu(menu, caret);
  });
  const menu = document.createElement("div");
  menu.className = "menu";
  items.forEach((item) => {
    const link = document.createElement("a");
    link.href = "#";
    link.textContent = item.label;
    if (item.disabled) link.className = "disabled";
    link.addEventListener("click", (event) => {
      event.preventDefault();
      if (link.classList.contains("disabled")) return;
      closeMenus(false);
      item.action();
    });
    menu.append(link);
  });
  wrap.append(main, caret, menu);
  return wrap;
}

function detailText(site) {
  const apps = (site.applications || []).map((app) => `${app.path} ${app.poolName} ${app.status}`).join("\n");
  const bindings = site.bindings ? site.bindings.map((binding) => `${binding.protocol} ${binding.information}`).join("\n") : "绑定未读";
  const workers = (site.workers || []).map((worker) => `PID ${worker.processId} ${worker.uptime} ${worker.memory} 私有 ${worker.privateMemory}`).join("\n");
  const matches = state.paths.filter((item) => item.siteId === site.id).sort((left, right) => left.sort - right.sort);
  const paths = matches.length === 0
    ? "未设置"
    : matches.map((target) => `${displayName(target.name)} ${target.path || "未设置"}${target.restart ? " 部署后重启" : ""}`).join("\n");
  return `应用程序\n${apps || "—"}\n\n绑定\n${bindings}\n\n进程\n${workers || "—"}\n\n部署路径\n${paths}`;
}

function applyPaths(payload) {
  if (payload?.defaults) state.defaults = payload.defaults;
  const groups = payload?.sites || [];
  if (payload?.full || !state.pathsReady) {
    state.paths = flattenPaths(groups.filter((group) => group.change !== "deleted"));
    state.pathsReady = true;
  } else {
    for (const group of groups) {
      state.paths = state.paths.filter((item) => item.siteId !== group.siteId);
      if (group.change !== "deleted") state.paths.push(...flattenPaths([group]));
    }
  }
  if (payload?.revision != null) state.pathsRevision = payload.revision;
}

function flattenPaths(groups) {
  const rows = [];
  for (const group of groups) {
    for (const item of group.paths || []) {
      rows.push({ ...item, siteId: group.siteId, site: group.site });
    }
  }
  return rows;
}

function targetsFor(site) {
  const saved = state.paths
    .filter((item) => item.siteId === site.id)
    .sort((left, right) => left.sort - right.sort)
    .map((item) => ({ ...item, stored: true }));
  if (saved.length) return saved;
  return state.defaults.map((item) => ({ ...item, stored: false }));
}

function displayName(name) {
  const text = String(name || "");
  const at = text.indexOf("_");
  if (at < 0 || text[at + 1] === "_") return text.replaceAll("__", "_");
  return (text.slice(0, at) + text.slice(at + 1)).replaceAll("__", "_").trim() || text;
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

async function openDeploy(site, targetName) {
  deploy.site = site;
  const listed = await api(`/api/sites/${site.id}/targets`);
  const saved = listed.ok ? await listed.json().catch(() => []) : [];
  deploy.targets = Array.isArray(saved) && saved.length
    ? saved.map((item) => ({ ...item, stored: true }))
    : state.defaults.map((item) => ({ ...item, id: 0, stored: false }));
  deploy.selected = Math.max(0, deploy.targets.findIndex((item) => displayName(item.name).toLowerCase() === displayName(targetName).toLowerCase()));
  deploy.files = [];
  deploy.fromFolder = false;
  deploy.lines = [];
  document.querySelector("#deploy-site").textContent = site.name;
  document.querySelector("#deploy-url").value = "";
  document.querySelector("#deploy-log").textContent = "";
  document.querySelector("#file-input").value = "";
  document.querySelector("#folder-input").value = "";
  showFiles();
  renderTargets();
  document.querySelector("#deploy-dialog").hidden = false;
}

function closeDeploy() {
  if (state.deploying) return;
  document.querySelector("#deploy-dialog").hidden = true;
}

function renderTargets() {
  const host = document.querySelector("#deploy-targets");
  host.replaceChildren(...deploy.targets.map((target, index) => {
    const card = document.createElement("div");
    card.className = `target-card${index === deploy.selected ? " selected" : ""}`;
    card.addEventListener("click", () => { deploy.selected = index; renderTargets(); });
    const name = document.createElement("input");
    name.value = target.name;
    name.addEventListener("click", (event) => event.stopPropagation());
    name.addEventListener("change", () => saveTarget(index, { name: name.value.trim() }));
    const path = document.createElement("input");
    path.value = target.path || "";
    path.placeholder = "服务器上的目录";
    path.addEventListener("click", (event) => event.stopPropagation());
    path.addEventListener("change", () => saveTarget(index, { path: path.value.trim() }));
    const tools = document.createElement("div");
    tools.className = "target-tools";
    const links = document.createElement("span");
    links.className = "links";
    links.append(mini("左移", () => moveTarget(index, -1)), mini("右移", () => moveTarget(index, 1)), mini("删除", () => removeTarget(index)));
    const restart = document.createElement("label");
    restart.className = "restart";
    const box = document.createElement("input");
    box.type = "checkbox";
    box.checked = target.restart === true;
    box.addEventListener("click", (event) => event.stopPropagation());
    box.addEventListener("change", () => saveTarget(index, { restart: box.checked }));
    restart.append(box, document.createTextNode(" 部署后重启"));
    restart.addEventListener("click", (event) => event.stopPropagation());
    tools.append(links, restart);
    card.append(name, path, tools);
    return card;
  }));
}

function mini(label, action) {
  const link = document.createElement("a");
  link.href = "#";
  link.textContent = label;
  link.addEventListener("click", (event) => {
    event.preventDefault();
    event.stopPropagation();
    action();
  });
  return link;
}

async function saveTarget(index, patch) {
  const previous = deploy.targets[index];
  deploy.targets[index] = { ...previous, ...patch };
  const ok = await persistOne(deploy.targets[index]);
  if (!ok) deploy.targets[index] = previous;
  renderTargets();
}

async function moveTarget(index, delta) {
  const next = index + delta;
  if (next < 0 || next >= deploy.targets.length) return;
  const moving = deploy.targets[index];
  const other = deploy.targets[next];
  const previous = [deploy.targets[index], deploy.targets[next]];
  deploy.targets[index] = { ...other, sort: moving.sort };
  deploy.targets[next] = { ...moving, sort: other.sort };
  deploy.selected = next;
  const orders = [deploy.targets[index], deploy.targets[next]]
    .filter((item) => item.id)
    .map((item) => ({ id: item.id, sort: item.sort || 0 }));
  if (orders.length) {
    const response = await api("/api/targets/sort", {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(orders),
    });
    const body = await response.json().catch(() => ({}));
    if (!response.ok) {
      deploy.targets[index] = previous[0];
      deploy.targets[next] = previous[1];
      deploy.selected = index;
      note(body.message || response.statusText);
      renderTargets();
      return;
    }
    await refreshPaths();
    render();
  }
  renderTargets();
}

async function removeTarget(index) {
  if (deploy.targets.length <= 1) {
    note("至少保留一个部署项。");
    return;
  }
  const target = deploy.targets[index];
  if (target.id) {
    const response = await api(`/api/targets/${target.id}`, { method: "DELETE" });
    const body = await response.json().catch(() => ({}));
    if (!response.ok) {
      note(body.message || response.statusText);
      return;
    }
  }
  deploy.targets.splice(index, 1);
  deploy.selected = Math.min(deploy.selected, deploy.targets.length - 1);
  await refreshPaths();
  renderTargets();
  render();
}

async function addTarget() {
  let name = "_Item";
  let suffix = 2;
  while (deploy.targets.some((item) => displayName(item.name).toLowerCase() === displayName(name).toLowerCase())) {
    name = `_Item${suffix}`;
    suffix += 1;
  }
  const sort = deploy.targets.reduce((max, item) => Math.max(max, item.sort || 0), -1) + 1;
  const target = { id: 0, name, path: "", restart: false, sort, stored: false };
  deploy.targets.push(target);
  deploy.selected = deploy.targets.length - 1;
  const ok = await persistOne(target);
  if (!ok) deploy.targets.pop();
  renderTargets();
}

async function persistOne(target) {
  const response = await api(target.id ? `/api/targets/${target.id}` : `/api/sites/${deploy.site.id}/targets`, {
    method: target.id ? "PUT" : "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({
      name: target.name,
      path: target.path || null,
      restart: target.restart === true,
      sort: target.sort || 0,
    }),
  });
  const body = await response.json().catch(() => ({}));
  if (!response.ok) {
    note(body.message || response.statusText);
    return false;
  }
  if (body.id) target.id = body.id;
  target.stored = true;
  await refreshPaths();
  render();
  return true;
}

async function refreshPaths() {
  const paths = await api("/api/deploy-paths?full=true");
  if (paths.ok) applyPaths(await paths.json());
}

function takeInput(fileList, directory) {
  addFiles([...fileList].map((file) => {
    let path = file.webkitRelativePath || file.name;
    if (directory && path.includes("/")) path = path.slice(path.indexOf("/") + 1);
    return { file, path, fromFolder: directory };
  }), directory);
}

function addFiles(incoming, fromFolder) {
  for (const item of incoming) {
    const path = item.path;
    if (deploy.files.some((existing) => existing.path === path)) continue;
    deploy.files.push({ ...item, fromFolder: item.fromFolder || fromFolder });
  }
  deploy.fromFolder = deploy.files.some((item) => item.fromFolder);
  showFiles();
}

async function filesFromDrop(dataTransfer) {
  const entries = [...dataTransfer.items].map((item) => item.webkitGetAsEntry?.()).filter(Boolean);
  if (!entries.length) {
    return { files: [...dataTransfer.files].map((file) => ({ file, path: file.name })), fromFolder: false };
  }
  const many = entries.length > 1;
  const files = [];
  for (const entry of entries) {
    const root = entry.isDirectory && !many ? "" : entry.name;
    files.push(...await collectEntry(entry, root));
  }
  return { files, fromFolder: entries.some((entry) => entry.isDirectory) };
}

async function collectEntry(entry, relative) {
  if (entry.isFile) {
    const file = await new Promise((resolve, reject) => entry.file(resolve, reject));
    return [{ file, path: relative || file.name }];
  }
  const reader = entry.createReader();
  const children = [];
  for (;;) {
    const batch = await new Promise((resolve, reject) => reader.readEntries(resolve, reject));
    if (!batch.length) break;
    children.push(...batch);
  }
  const files = [];
  for (const child of children) {
    const next = relative ? `${relative}/${child.name}` : child.name;
    files.push(...await collectEntry(child, next));
  }
  return files;
}

function showFiles() {
  const list = document.querySelector("#deploy-files");
  list.replaceChildren(...deploy.files.map((item, index) => {
    const row = document.createElement("li");
    row.className = "file-row";
    const name = document.createElement("span");
    name.textContent = item.path;
    name.title = item.path;
    const size = document.createElement("span");
    size.className = "size";
    size.textContent = formatSize(item.file.size);
    const remove = document.createElement("a");
    remove.href = "#";
    remove.textContent = "删除";
    remove.addEventListener("click", (event) => {
      event.preventDefault();
      event.stopPropagation();
      deploy.files.splice(index, 1);
      deploy.fromFolder = deploy.files.some((file) => file.fromFolder);
      showFiles();
    });
    row.append(name, size, remove);
    return row;
  }));
  const packed = deploy.files.some((item) => isArchive(item.path));
  document.querySelector("#deploy-warn").hidden = archiveMode() || !packed;
}

function archiveMode() {
  return deploy.files.length === 1 && !deploy.fromFolder && isArchive(deploy.files[0].path);
}

function isArchive(path) {
  return /\.(zip|7z|rar)$/i.test(path || "");
}

function formatSize(bytes) {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

function note(line, replace) {
  if (replace && deploy.lines.length) deploy.lines[deploy.lines.length - 1] = line;
  else deploy.lines.push(line);
  const text = deploy.lines.join("\n");
  const deployLog = document.querySelector("#deploy-log");
  deployLog.textContent = text;
  deployLog.scrollTop = deployLog.scrollHeight;
  if (!document.querySelector("#pending").hidden) {
    const action = document.querySelector("#action-log");
    action.hidden = false;
    action.textContent = text;
    action.scrollTop = action.scrollHeight;
  }
}

async function confirmDeploy() {
  const site = deploy.site;
  const target = deploy.targets[deploy.selected];
  if (!target) return;
  const url = document.querySelector("#deploy-url").value.trim();
  const hasFiles = deploy.files.length > 0;
  if (hasFiles === (url.length > 0)) {
    note(hasFiles ? "文件和 URL 只能填一个。" : "请拖放文件，或填写 URL。", false);
    return;
  }
  if (!target.path) {
    note("还没有设置目录。", false);
    return;
  }
  const mode = url || archiveMode() ? "archive" : "files";
  if (mode === "files" && !target.restart && deploy.files.some((item) => item.path.toLowerCase().endsWith(".dll"))) {
    const other = deploy.targets.find((item) => item.restart && item.path && item.path !== target.path);
    if (other && !await confirmBox("包含 dll，确认覆盖到这个目录？")) return;
  }
  state.deploying = true;
  document.querySelector("#deploy-go").disabled = true;
  deploy.lines = [];
  try {
    const outcome = await runGuarded(site, "部署", async () => {
      const body = { target: target.name };
      if (url) body.archive = url;
      else {
        const batch = await api("/api/uploads/batch", { method: "POST" });
        const created = await batch.json();
        if (!batch.ok) throw new Error(created.message || batch.statusText);
        body.deploymentId = created.id;
        if (mode === "archive") body.uploadId = await upload(deploy.files[0].file, deploy.files[0].path, created.id, note);
        else {
          body.files = [];
          for (const item of deploy.files) {
            body.files.push({ uploadId: await upload(item.file, item.path, created.id, note), path: item.path });
          }
        }
      }
      const response = await api(`/api/sites/${encodeURIComponent(site.name)}/deploy`, {
        method: "POST",
        headers: { "Content-Type": "application/json", Accept: "application/x-ndjson" },
        body: JSON.stringify(body),
      });
      if (!response.ok) {
        const payload = await response.json().catch(() => ({}));
        throw new Error(payload.message || response.statusText);
      }
      await readLines(response, (item) => note(item.line, item.replace));
      return { text: deploy.lines.join("\n") };
    }, !!target.restart);
    banner.textContent = outcome.text || deploy.lines.join("\n");
    state.deploying = false;
    document.querySelector("#deploy-go").disabled = false;
    document.querySelector("#deploy-dialog").hidden = true;
  } catch (error) {
    note(error.message, false);
    state.deploying = false;
    document.querySelector("#deploy-go").disabled = false;
  }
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

function delay(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

load(false);
schedule();
