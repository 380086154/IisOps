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
  clockMs: null,
  stale: false,
  errorText: "",
};

const deploy = {
  site: null,
  targets: [],
  selected: 0,
  files: [],
  fromFolder: false,
  lines: [],
  editingIndex: -1,
  versionItems: [],
};

const rows = document.querySelector("#rows");
const sitePins = window.Iis.pinList("iisops.pins.sites");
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
document.addEventListener("iis-lang", () => {
  paintMeta();
  if (!state.ready) return;
  renderCounts();
  render();
  if (!document.querySelector("#deploy-dialog").hidden) {
    renderTargets();
    showFiles();
  }
});

function formatStarted(value) {
  if (!value || value === "-") return "-";
  return String(value).split(", ").map((part) => formatTime(part.trim())).join(", ");
}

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
  const drawer = document.querySelector("#log-drawer");
  if (drawer && !drawer.hidden) {
    drawer.hidden = true;
    return;
  }
  const targetEditor = document.querySelector("#target-editor");
  if (targetEditor && !targetEditor.hidden) {
    targetEditor.hidden = true;
    return;
  }
  const dialog = document.querySelector("#deploy-dialog");
  if (!dialog.hidden && !state.deploying) dialog.hidden = true;
});
document.querySelector("#viewer-close").addEventListener("click", () => { document.querySelector("#viewer").hidden = true; });
document.querySelector("#log-drawer-close").addEventListener("click", () => { document.querySelector("#log-drawer").hidden = true; });
document.querySelector("#pending-close").addEventListener("click", () => { document.querySelector("#pending").hidden = true; });
document.querySelector("#deploy-close").addEventListener("click", closeDeploy);
document.querySelector("#deploy-cancel").addEventListener("click", closeDeploy);
document.querySelector("#target-add").addEventListener("click", addTarget);
document.querySelector("#target-editor-close").addEventListener("click", closeTargetEditor);
document.querySelector("#target-editor-cancel").addEventListener("click", closeTargetEditor);
document.querySelector("#target-editor-save").addEventListener("click", saveTargetEditor);
document.querySelector("#target-edit-version-add").addEventListener("click", () => {
  deploy.versionItems.push({ target: "", always: true });
  renderVersionItems();
});
document.querySelector("#target-edit-version-file").addEventListener("input", (event) => {
  if (event.target.value.trim() && deploy.versionItems.length === 0) {
    deploy.versionItems = [
      { target: ".css", always: false },
      { target: ".js", always: false },
    ];
    renderVersionItems();
  }
});
document.querySelector("#deploy-go").addEventListener("click", confirmDeploy);
document.querySelector("#pick-files").addEventListener("click", () => {
  if (state.deploying) return;
  document.querySelector("#file-input").click();
});
document.querySelector("#pick-folder").addEventListener("click", () => {
  if (state.deploying) return;
  document.querySelector("#folder-input").click();
});
document.querySelector("#file-input").addEventListener("change", (event) => takeInput(event.target.files, false));
document.querySelector("#folder-input").addEventListener("change", (event) => takeInput(event.target.files, true));
document.querySelector("#drop-zone").addEventListener("click", (event) => {
  if (state.deploying || event.target.closest(".file-list") || event.target.closest(".upload-total")) return;
  document.querySelector("#file-input").click();
});
document.querySelector("#drop-zone").addEventListener("dragover", (event) => { event.preventDefault(); });
document.querySelector("#drop-zone").addEventListener("drop", async (event) => {
  event.preventDefault();
  if (state.deploying) return;
  const dropped = await filesFromDrop(event.dataTransfer);
  addFiles(dropped.files, dropped.fromFolder);
});
document.addEventListener("click", async (event) => {
  if (event.target?.id !== "logout") return;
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
      fail(body.message || body.code || t("sites.collectFailed"));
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
    state.stale = !!body.stale;
    const error = body.stale && body.error ? body.error.message : "";
    state.errorText = error && !state.busy ? error : "";
    if (window.Iis && body.serverNow) Iis.noteServer(body.serverNow);
    if (body.serverNow) {
      const parsed = new Date(body.serverNow).getTime();
      if (!Number.isNaN(parsed)) state.clockMs = parsed;
    }
    paintMeta();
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
  state.errorText = state.failures > 1 ? t("sites.disconnected", { message }) : message;
  if (!state.collectedAt && state.clockMs == null) meta.textContent = state.errorText || t("sites.noSnapshot");
  else paintMeta();
}

function paintMeta() {
  if (selectionInside(meta)) return;
  const time = state.clockMs != null ? formatTime(new Date(state.clockMs).toISOString()) : formatTime(state.collectedAt);
  const extra = [state.stale ? t("sites.stale") : "", state.errorText || ""].filter(Boolean).join(" · ");
  const head = [state.serverName, time].filter((part) => part && part !== "-").join(" · ");
  const next = head ? (extra ? `${head} · ${extra}` : head) : (state.errorText || t("sites.noSnapshot"));
  if (meta.textContent !== next) meta.textContent = next;
}

function tickClock() {
  if (state.clockMs == null) return;
  state.clockMs += 500;
  paintMeta();
}

function renderCounts() {
  const names = ["Sites", "Running", "Idle", "Stopped", "Mixed", "Starting", "Stopping", "Unknown"];
  counts.replaceChildren(...names.map((name) => {
    const value = name === "Sites" ? state.sites.length : state.sites.filter((site) => site.status === name).length;
    const node = document.createElement("button");
    node.type = "button";
    node.textContent = `${t("count." + name)} ${value}`;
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
  return sitePins.order(sites, (site) => String(site.id));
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
      cell.dataset.field = key;
      cell.textContent = key === "startedAt" ? formatStarted(site[key]) : key === "uptime" ? liveUptime(site) : key === "status" ? t("count." + site.status, {}) || site.status : (site[key] ?? "-");
      if (key === "status") cell.className = site.status;
      if (key === "startedAt" && site[key] && window.Iis) cell.title = formatStarted(site[key]);
      return cell;
    });
    const ops = document.createElement("td");
    ops.className = "ops";
    ops.addEventListener("click", (event) => event.stopPropagation());
    const pressed = sitePins.pinned(id);
    ops.append(restartControl(site), ...deployControls(site), window.Iis.pinButton(pressed, t(pressed ? "pin.remove" : "pin.add"), () => {
      closeMenus(false);
      sitePins.toggle(id, site.name || "", (key) => state.sites.find((item) => String(item.id) === key)?.name || key);
      render();
    }));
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
  const id = String(site.id);
  const items = [];
  if (sitePins.pinned(id)) {
    items.push(
      { label: t("pin.up"), action: () => { sitePins.move(id, -1); render(); } },
      { label: t("pin.down"), action: () => { sitePins.move(id, 1); render(); } },
    );
  }
  items.push(
    { label: t("act.start"), disabled: !stopped, action: () => act(site, "start") },
    { label: t("act.stop"), disabled: stopped, action: () => act(site, "stop") },
    { label: t("act.logs"), action: () => showLatestLog(site) },
    { label: t("act.details"), action: () => showInspect(site) },
  );
  return splitButton(t("act.restart"), () => act(site, "restart"), items);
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
  const apps = (site.applications || []).map((app) => `  ${app.path}  ${app.poolName}  ${t("count." + app.status) || app.status}`).join("\n");
  const bindings = site.bindings ? site.bindings.map((binding) => `  ${binding.protocol}  ${binding.information}`).join("\n") : `  ${t("deploy.bindingsUnread")}`;
  const workers = (site.workers || []).map((worker) => `  PID ${worker.processId}  ${worker.uptime}  ${worker.memory}  ${t("deploy.private")} ${worker.privateMemory}`).join("\n");
  const matches = state.paths.filter((item) => item.siteId === site.id).sort((left, right) => left.sort - right.sort);
  const paths = matches.length === 0
    ? `  ${t("deploy.unset")}`
    : matches.map((target) => `  ${displayName(target.name)}  ${target.path || t("deploy.unset")}${target.restart ? "  " + t("deploy.restartAfter") : ""}`).join("\n");
  return `${t("deploy.apps")}\n${apps || "  -"}\n\n${t("deploy.bindings")}\n${bindings}\n\n${t("deploy.workers")}\n${workers || "  -"}\n\n${t("deploy.paths")}\n${paths}`;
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

function t(key, vars) {
  return window.Iis ? Iis.t(key, vars) : key;
}

function formatTime(value) {
  if (!value) return "-";
  return window.Iis ? Iis.formatAbsolute(value) : value;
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
    ? t("sites.selfPending", { label })
    : t("sites.pending", { label, site: site.name }));
  try {
    return await work();
  } catch (error) {
    if (!self || !isDisconnect(error)) throw error;
    showPending(t("sites.selfWait"), true);
    const row = await waitForRecord(site.name, marker);
    if (!row) throw new Error(t("sites.waitTimeout"));
    const log = await api(`/api/deployments/${row.id}/log`);
    return { text: log.ok ? await log.text() : `${row.target} ${row.succeeded ? t("deployments.ok") : t("deployments.fail")}` };
  } finally {
    state.busy = false;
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

function formatLog(text) {
  if (!text) return text;
  return window.Iis ? Iis.formatLogText(text) : text;
}

function showActionResult(title, text) {
  document.querySelector("#pending-text").textContent = title;
  const log = document.querySelector("#action-log");
  log.textContent = formatLog(text) || "";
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
  const labels = { restart: t("act.restart"), start: t("act.start"), stop: t("act.stop") };
  if (action === "restart" && !await confirmBox(t("act.confirmRestart", { site: site.name }))) return;
  try {
    const outcome = await runGuarded(site, labels[action] || t("col.ops"), async () => {
      const response = await api(`/api/sites/${encodeURIComponent(site.name)}/${action}`, { method: "POST" });
      const payload = await response.json().catch(() => ({}));
      if (!response.ok && !payload.lines) throw new Error(payload.message || response.statusText);
      return { text: (payload.lines || [payload.message || response.statusText]).join("\n") };
    }, action === "restart" || action === "stop");
    showActionResult(`${labels[action] || t("col.ops")} ${site.name}`, outcome.text);
  } catch (error) {
    showActionResult(`${labels[action] || t("col.ops")} ${site.name}`, error.message);
  }
}

async function showInspect(site) {
  const response = await api(`/api/sites/${encodeURIComponent(site.name)}/inspect`);
  const body = await response.json().catch(() => ({}));
  openViewer(t("act.details"), (body.lines || [body.message || response.statusText]).join("\n"));
}

async function showLatestLog(site) {
  const drawer = document.querySelector("#log-drawer");
  const pre = document.querySelector("#log-drawer-text");
  drawer.hidden = false;
  pre.textContent = "";
  const found = await api(`/api/deployments/latest?siteId=${encodeURIComponent(site.id)}`);
  if (!found.ok) {
    pre.textContent = t("deployments.noLog");
    return;
  }
  const item = await found.json().catch(() => ({}));
  const text = await api(`/api/deployments/${item.id}/log`);
  const archive = item.archive ? `\n\n${item.archive}` : "";
  pre.textContent = formatLog((text.ok ? await text.text() : t("deployments.noLog")) + archive);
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
  resetUploadProgress();
  document.querySelector("#deploy-site").textContent = site.name;
  document.querySelector("#deploy-url").value = "";
  const hint = document.querySelector("#deploy-note");
  hint.hidden = true;
  hint.textContent = "";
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

function parseVersionRule(raw) {
  if (!raw) return null;
  try {
    const parsed = typeof raw === "string" ? JSON.parse(raw) : raw;
    if (!parsed || !parsed.file || !String(parsed.file).trim()) return null;
    const items = Array.isArray(parsed.items)
      ? parsed.items
          .filter((item) => item && String(item.target || "").trim())
          .map((item) => ({ target: String(item.target).trim(), always: !!item.always }))
      : [];
    return { file: String(parsed.file).trim(), items };
  } catch {
    return null;
  }
}

function renderTargets() {
  const host = document.querySelector("#deploy-targets");
  host.replaceChildren(...deploy.targets.map((target, index) => {
    const card = document.createElement("div");
    card.className = `target-card${index === deploy.selected ? " selected" : ""}`;
    card.addEventListener("click", () => { deploy.selected = index; renderTargets(); });

    const name = document.createElement("div");
    name.className = "target-name";
    name.textContent = displayName(target.name);
    name.title = target.name;

    const path = document.createElement("div");
    path.className = "target-path";
    path.textContent = target.path || t("deploy.unset");

    const tags = document.createElement("div");
    tags.className = "target-tags";
    if (target.restart === true) {
      const tag = document.createElement("span");
      tag.className = "target-tag";
      tag.textContent = t("deploy.restartAfter");
      tags.append(tag);
    }
    const rule = parseVersionRule(target.versionRule);
    if (rule) {
      const tag = document.createElement("span");
      tag.className = "target-tag";
      tag.textContent = t("deploy.versionBump");
      tag.title = rule.file;
      tags.append(tag);
    }

    const tools = document.createElement("div");
    tools.className = "target-tools";
    tools.addEventListener("click", (event) => event.stopPropagation());
    const menuItems = [
      { label: t("deploy.moveLeft"), disabled: index === 0, action: () => moveTarget(index, -1) },
      { label: t("deploy.moveRight"), disabled: index === deploy.targets.length - 1, action: () => moveTarget(index, 1) },
      { label: t("deploy.delete"), disabled: deploy.targets.length <= 1, action: () => removeTarget(index) },
    ];
    tools.append(splitButton(t("deploy.edit"), () => openTargetEditor(index), menuItems));

    card.append(name, path);
    if (tags.childElementCount > 0) card.append(tags);
    card.append(tools);
    return card;
  }));
}

function openTargetEditor(index) {
  deploy.editingIndex = index;
  const creating = index < 0;
  let target;
  if (creating) {
    let name = "_Item";
    let suffix = 2;
    while (deploy.targets.some((item) => displayName(item.name).toLowerCase() === displayName(name).toLowerCase())) {
      name = `_Item${suffix}`;
      suffix += 1;
    }
    const sort = deploy.targets.reduce((max, item) => Math.max(max, item.sort || 0), -1) + 1;
    target = { id: 0, name, path: "", restart: false, sort, versionRule: null, stored: false };
  } else {
    target = deploy.targets[index];
  }

  document.querySelector("#target-editor-title").textContent = creating ? t("deploy.addTitle") : t("deploy.editTitle");
  document.querySelector("#target-edit-name").value = target.name || "";
  document.querySelector("#target-edit-path").value = target.path || "";
  document.querySelector("#target-edit-restart").checked = target.restart === true;
  const rule = parseVersionRule(target.versionRule);
  document.querySelector("#target-edit-version-file").value = rule ? rule.file : "";
  deploy.versionItems = rule ? rule.items.map((item) => ({ ...item })) : [];
  renderVersionItems();
  const error = document.querySelector("#target-editor-error");
  error.hidden = true;
  error.textContent = "";
  document.querySelector("#target-editor").hidden = false;
  document.querySelector("#target-edit-name").focus();
}

function closeTargetEditor() {
  document.querySelector("#target-editor").hidden = true;
}

function renderVersionItems() {
  const host = document.querySelector("#target-edit-version-items");
  host.replaceChildren(...deploy.versionItems.map((item, index) => {
    const row = document.createElement("div");
    row.className = "version-row";
    const input = document.createElement("input");
    input.type = "text";
    input.value = item.target || "";
    input.placeholder = t("deploy.versionTargetPlaceholder");
    input.addEventListener("input", () => {
      item.target = input.value;
    });
    const alwaysLabel = document.createElement("label");
    alwaysLabel.className = "check";
    const box = document.createElement("input");
    box.type = "checkbox";
    box.checked = !!item.always;
    box.addEventListener("change", () => {
      item.always = box.checked;
    });
    alwaysLabel.append(box, document.createTextNode(" " + t("deploy.versionAlways")));
    const remove = document.createElement("button");
    remove.type = "button";
    remove.className = "ghost";
    remove.textContent = t("common.delete");
    remove.addEventListener("click", () => {
      deploy.versionItems.splice(index, 1);
      renderVersionItems();
    });
    row.append(input, alwaysLabel, remove);
    return row;
  }));
}

async function saveTargetEditor() {
  const errorNode = document.querySelector("#target-editor-error");
  errorNode.hidden = true;
  errorNode.textContent = "";

  const name = document.querySelector("#target-edit-name").value.trim();
  const path = document.querySelector("#target-edit-path").value.trim();
  const restart = document.querySelector("#target-edit-restart").checked;
  const versionFile = document.querySelector("#target-edit-version-file").value.trim();
  let versionRule = null;
  if (versionFile) {
    const cleanedItems = [];
    const seen = new Set();
    for (const item of deploy.versionItems) {
      const targetName = String(item.target || "").trim();
      if (!targetName || seen.has(targetName.toLowerCase())) continue;
      seen.add(targetName.toLowerCase());
      cleanedItems.push({ target: targetName, always: !!item.always });
    }
    versionRule = JSON.stringify({ file: versionFile, items: cleanedItems });
  }

  const creating = deploy.editingIndex < 0;
  const sort = creating
    ? deploy.targets.reduce((max, item) => Math.max(max, item.sort || 0), -1) + 1
    : (deploy.targets[deploy.editingIndex].sort || 0);
  const candidate = creating
    ? { id: 0, name, path, restart, sort, versionRule, stored: false }
    : { ...deploy.targets[deploy.editingIndex], name, path, restart, versionRule };

  const result = await persistOne(candidate);
  if (!result.ok) {
    errorNode.hidden = false;
    errorNode.textContent = result.error || "";
    return;
  }

  if (creating) {
    deploy.targets.push(candidate);
    deploy.selected = deploy.targets.length - 1;
  } else {
    deploy.targets[deploy.editingIndex] = candidate;
  }
  closeTargetEditor();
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
    note(t("deploy.keepOne"));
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
  openTargetEditor(-1);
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
      versionRule: target.versionRule || null,
    }),
  });
  const body = await response.json().catch(() => ({}));
  if (!response.ok) {
    const error = body.message || response.statusText;
    note(error);
    return { ok: false, error };
  }
  if (body.id) target.id = body.id;
  target.stored = true;
  await refreshPaths();
  render();
  return { ok: true };
}

async function refreshPaths() {
  const paths = await api("/api/deploy-paths?full=true");
  if (paths.ok) applyPaths(await paths.json());
}

function takeInput(fileList, directory) {
  if (state.deploying) return;
  addFiles([...fileList].map((file) => ({
    file,
    path: file.webkitRelativePath || file.name,
    fromFolder: directory,
  })), directory);
}

function safeUploadPath(path) {
  if (!path || /[\\:]/.test(path)) return null;
  const parts = path.split("/");
  if (!parts.length || parts.some((part) => !part || part === "." || part === "..")) return null;
  return parts.join("/");
}

function addFiles(incoming, fromFolder) {
  if (state.deploying) return;
  for (const item of incoming) {
    const path = safeUploadPath(item.path);
    if (!path || deploy.files.some((existing) => existing.path === path)) continue;
    deploy.files.push({ ...item, path, fromFolder: item.fromFolder || fromFolder });
  }
  deploy.fromFolder = deploy.files.some((item) => item.fromFolder);
  showFiles();
}

async function filesFromDrop(dataTransfer) {
  const entries = [...dataTransfer.items].map((item) => item.webkitGetAsEntry?.()).filter(Boolean);
  if (!entries.length) {
    return { files: [...dataTransfer.files].map((file) => ({ file, path: file.name })), fromFolder: false };
  }
  const files = [];
  for (const entry of entries) {
    files.push(...await collectEntry(entry, entry.name));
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
    if (!child.name || child.name === "." || child.name === ".." || /[\\/:]/.test(child.name)) continue;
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
    const bar = document.createElement("span");
    bar.className = "bar";
    const name = document.createElement("span");
    name.textContent = item.path;
    name.title = item.path;
    const size = document.createElement("span");
    size.className = "size";
    size.textContent = formatSize(item.file.size);
    const pct = document.createElement("span");
    pct.className = "pct";
    const remove = document.createElement("a");
    remove.href = "#";
    remove.textContent = t("deploy.remove");
    remove.addEventListener("click", (event) => {
      event.preventDefault();
      event.stopPropagation();
      deploy.files.splice(index, 1);
      deploy.fromFolder = deploy.files.some((file) => file.fromFolder);
      showFiles();
    });
    row.append(bar, name, size, pct, remove);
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
  const formatted = formatLog(line);
  if (replace && deploy.lines.length) deploy.lines[deploy.lines.length - 1] = formatted;
  else deploy.lines.push(formatted);
  const text = deploy.lines.join("\n");
  const pending = document.querySelector("#pending");
  if (!pending.hidden) {
    const action = document.querySelector("#action-log");
    action.hidden = false;
    action.textContent = text;
    action.scrollTop = action.scrollHeight;
    return;
  }
  const hint = document.querySelector("#deploy-note");
  hint.hidden = false;
  hint.textContent = deploy.lines[deploy.lines.length - 1] || "";
}

async function confirmDeploy() {
  const site = deploy.site;
  const target = deploy.targets[deploy.selected];
  if (!target) return;
  const url = document.querySelector("#deploy-url").value.trim();
  const hasFiles = deploy.files.length > 0;
  if (hasFiles === (url.length > 0)) {
    deploy.lines = [];
    note(hasFiles ? t("deploy.oneSource") : t("deploy.needSource"));
    return;
  }
  if (!target.path) {
    deploy.lines = [];
    note(t("deploy.needPath"));
    return;
  }
  const mode = url || archiveMode() ? "archive" : "files";
  if (mode === "files" && !target.restart && deploy.files.some((item) => item.path.toLowerCase().endsWith(".dll"))) {
    const other = deploy.targets.find((item) => item.restart && item.path && item.path !== target.path);
    if (other && !await confirmBox(t("deploy.dll"))) return;
  }
  state.deploying = true;
  document.querySelector("#deploy-go").disabled = true;
  document.querySelector("#deploy-note").hidden = true;
  deploy.lines = [];
  try {
    const body = { target: target.name };
    if (url) body.archive = url;
    else {
      const batch = await api("/api/uploads/batch", { method: "POST" });
      const created = await batch.json();
      if (!batch.ok) throw new Error(created.message || batch.statusText);
      body.deploymentId = created.id;
      const ids = await uploadAll(deploy.files, created.id);
      if (mode === "archive") body.uploadId = ids[0];
      else body.files = deploy.files.map((item, index) => ({ uploadId: ids[index], path: item.path }));
    }
    const outcome = await runGuarded(site, t("deploy.go"), async () => {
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
    state.deploying = false;
    document.querySelector("#deploy-go").disabled = false;
    document.querySelector("#deploy-dialog").hidden = true;
    showActionResult(`${t("deploy.go")} ${site.name}`, outcome.text || deploy.lines.join("\n"));
  } catch (error) {
    state.deploying = false;
    document.querySelector("#deploy-go").disabled = false;
    const message = error.message || "";
    const text = deploy.lines.join("\n");
    showActionResult(`${t("deploy.go")} ${site.name}`, text.includes(message) ? text : [text, message].filter(Boolean).join("\n"));
  }
}

function resetUploadProgress() {
  document.querySelector("#drop-zone").classList.remove("uploading");
  const total = document.querySelector("#upload-total");
  total.hidden = true;
  document.querySelector("#upload-total-fill").style.width = "0";
  document.querySelector("#upload-total-pct").textContent = "0%";
}

function paintUpload(slots) {
  const fileRows = document.querySelectorAll("#deploy-files .file-row");
  let loaded = 0;
  let total = 0;
  slots.forEach((slot, index) => {
    let partial = 0;
    slot.partial.forEach((value) => { partial += value; });
    const bytes = Math.min(slot.size, slot.committed + partial);
    loaded += bytes;
    total += slot.size;
    const row = fileRows[index];
    if (!row) return;
    row.classList.add("uploading");
    const pct = slot.size === 0 ? 100 : Math.floor((bytes * 100) / slot.size);
    row.querySelector(".bar").style.width = `${pct}%`;
    row.querySelector(".pct").textContent = `${pct}%`;
  });
  const overall = total === 0 ? 100 : Math.floor((loaded * 100) / total);
  document.querySelector("#upload-total").hidden = false;
  document.querySelector("#upload-total-fill").style.width = `${overall}%`;
  document.querySelector("#upload-total-pct").textContent = `${overall}%`;
}

function putChunk(id, index, blob, signal, onProgress) {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open("PUT", `/api/uploads/${id}/chunks/${index}`);
    xhr.setRequestHeader("Content-Type", "application/octet-stream");
    xhr.setRequestHeader("X-IisOps-Terminal", "Web");
    xhr.upload.onprogress = (event) => {
      if (event.lengthComputable) onProgress(event.loaded);
    };
    xhr.onload = () => resolve(xhr);
    xhr.onerror = () => reject(new Error(""));
    xhr.onabort = () => reject(new DOMException("Aborted", "AbortError"));
    signal.addEventListener("abort", () => xhr.abort(), { once: true });
    xhr.send(blob);
  });
}

function xhrMessage(xhr) {
  try {
    const body = JSON.parse(xhr.responseText || "{}");
    return body.message || "";
  } catch (error) {
    return "";
  }
}

async function uploadAll(items, batchId) {
  const slots = [];
  for (const item of items) {
    const created = await api("/api/uploads", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ fileName: item.file.name, size: item.file.size, batchId, path: item.path }),
    });
    const ticket = await created.json();
    if (!created.ok) throw new Error(ticket.message || created.statusText);
    slots.push({
      file: item.file,
      id: ticket.id,
      size: item.file.size,
      chunkBytes: ticket.chunkBytes,
      chunks: ticket.chunks,
      scheduled: 0,
      done: 0,
      inflight: 0,
      committed: 0,
      partial: new Map(),
    });
  }
  document.querySelector("#drop-zone").classList.add("uploading");
  paintUpload(slots);
  const abort = new AbortController();
  const running = new Set();

  function pick() {
    let best = null;
    for (const slot of slots) {
      if (slot.scheduled >= slot.chunks) continue;
      if (!best) {
        best = slot;
        continue;
      }
      const left = slot.done * best.chunks;
      const right = best.done * slot.chunks;
      if (left < right || (left === right && slot.inflight < best.inflight)) best = slot;
    }
    return best;
  }

  async function sendChunk(slot, index) {
    const start = index * slot.chunkBytes;
    const size = Math.min(slot.chunkBytes, slot.size - start);
    const blob = slot.file.slice(start, start + size);
    let attempt = 0;
    for (;;) {
      if (abort.signal.aborted) throw new Error(t("deploy.chunkFail", { n: index + 1 }));
      slot.partial.set(index, 0);
      try {
        const xhr = await putChunk(slot.id, index, blob, abort.signal, (loaded) => {
          slot.partial.set(index, Math.min(loaded, size));
          paintUpload(slots);
        });
        if (xhr.status < 200 || xhr.status >= 300) {
          throw new Error(xhrMessage(xhr) || t("deploy.chunkFail", { n: index + 1 }));
        }
        slot.partial.delete(index);
        return size;
      } catch (error) {
        slot.partial.delete(index);
        paintUpload(slots);
        if (abort.signal.aborted || error?.name === "AbortError") {
          throw new Error(t("deploy.chunkFail", { n: index + 1 }));
        }
        attempt += 1;
        if (attempt >= 3) throw new Error(error.message || t("deploy.chunkFail", { n: index + 1 }));
        await delay(1000 * attempt);
      }
    }
  }

  try {
    while (slots.some((slot) => slot.done < slot.chunks)) {
      while (running.size < 4) {
        const slot = pick();
        if (!slot) break;
        const index = slot.scheduled;
        slot.scheduled += 1;
        slot.inflight += 1;
        const task = sendChunk(slot, index).then((size) => {
          slot.inflight -= 1;
          slot.done += 1;
          slot.committed += size;
          paintUpload(slots);
        });
        const tracked = task.finally(() => running.delete(tracked));
        running.add(tracked);
      }
      if (running.size === 0) break;
      await Promise.race(running);
    }
  } catch (error) {
    abort.abort();
    await Promise.allSettled(running);
    throw error;
  }
  for (const slot of slots) {
    const done = await api(`/api/uploads/${slot.id}/complete`, { method: "POST" });
    if (!done.ok) {
      const payload = await done.json().catch(() => ({}));
      throw new Error(payload.message || done.statusText);
    }
  }
  paintUpload(slots);
  return slots.map((slot) => slot.id);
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

function selectionInside(root) {
  const sel = window.getSelection();
  if (!sel || sel.isCollapsed || !sel.anchorNode || !root) return false;
  const node = sel.anchorNode.nodeType === 1 ? sel.anchorNode : sel.anchorNode.parentNode;
  return !!(node && root.contains(node));
}

function formatElapsed(ms) {
  const totalSeconds = Math.max(0, Math.floor(ms / 1000));
  const days = Math.floor(totalSeconds / 86400);
  const hours = Math.floor((totalSeconds % 86400) / 3600);
  const minutes = Math.floor((totalSeconds % 3600) / 60);
  const seconds = totalSeconds % 60;
  const unit = (value, suffix) => (value ? `${value}${suffix}` : "");
  let parts;
  if (days >= 1) parts = [unit(days, "d"), unit(hours, "h"), unit(minutes, "m")];
  else if (totalSeconds >= 3600) parts = [unit(Math.floor(totalSeconds / 3600), "h"), unit(minutes, "m")];
  else if (totalSeconds >= 60) parts = [unit(Math.floor(totalSeconds / 60), "m"), unit(seconds, "s")];
  else parts = [`${totalSeconds}s`];
  return parts.filter(Boolean).join(" ") || "0s";
}

function liveUptime(site) {
  if (site.status !== "Running") return site.uptime || "-";
  const starts = String(site.startedAt || "").split(", ").map((part) => part.trim()).filter(Boolean);
  if (!starts.length || starts.every((part) => part === "-")) return site.uptime || "-";
  const nowMs = window.Iis ? Iis.now() : Date.now();
  return starts.map((part) => {
    if (part === "-") return "-";
    const parsed = Date.parse(part.includes("T") ? part : part.replace(" ", "T"));
    if (Number.isNaN(parsed)) return "-";
    return formatElapsed(nowMs - parsed);
  }).join(", ");
}

function tickUptime() {
  rows.querySelectorAll("tr.main").forEach((row) => {
    const site = state.sites.find((item) => String(item.id) === row.dataset.id);
    if (!site) return;
    const cell = row.querySelector("[data-field='uptime']");
    if (!cell || selectionInside(cell)) return;
    const text = liveUptime(site);
    if (cell.textContent !== text) cell.textContent = text;
  });
}

load(false);
schedule();
setInterval(tickClock, 500);
setInterval(tickUptime, 1000);
