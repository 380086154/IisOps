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

const rows = document.querySelector("#rows");
const banner = document.querySelector("#banner");
const meta = document.querySelector("#meta");
const counts = document.querySelector("#counts");

document.querySelector("#refresh").addEventListener("click", () => load(true));
document.querySelector("#search").addEventListener("input", render);
document.querySelector("#status").addEventListener("change", render);
document.querySelector("#auto").addEventListener("change", schedule);
document.querySelectorAll("th").forEach((header) => {
  header.addEventListener("click", () => {
    const key = header.dataset.sort;
    state.direction = state.sort === key ? -state.direction : 1;
    state.sort = key;
    render();
  });
});
document.addEventListener("visibilitychange", schedule);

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

async function act(name, action) {
  const response = await fetch(`/api/sites/${encodeURIComponent(name)}/${action}`, { method: "POST" });
  const payload = await response.json();
  banner.hidden = false;
  banner.textContent = (payload.lines || [payload.message || response.statusText]).join("\n");
  load(false);
}

async function deploy(name, target) {
  const archive = prompt("压缩包路径或 URL");
  if (!archive) return;
  const response = await fetch(`/api/sites/${encodeURIComponent(name)}/deploy`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ archive, target }),
  });
  const payload = await response.json();
  banner.hidden = false;
  banner.textContent = (payload.lines || [payload.message || response.statusText]).join("\n");
}

document.querySelector("#logout").addEventListener("click", async () => {
  await fetch("/api/logout", { method: "POST" });
  location.href = "/login";
});

load(false);
schedule();
