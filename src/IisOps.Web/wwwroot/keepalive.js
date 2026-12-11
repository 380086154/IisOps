const rows = document.querySelector("#rows");
const paths = document.querySelector("#paths");
const empty = document.querySelector("#empty");
const pathsDialog = document.querySelector("#paths-dialog");
let board = null;
let admin = false;
let statuses = new Set();
let pendingPaint = false;
let revision = 0;
let ready = false;

function t(key, vars) {
  return window.Iis ? Iis.t(key, vars) : key;
}

function minutes(seconds) {
  const n = Math.max(1, Math.round(Number(seconds) / 60));
  return t("keepalive.minutes", { n });
}

function rowKey(row) {
  return `${row.siteId}\n${row.appPath || ""}`;
}

const keepPins = window.Iis.pinList("iisops.pins.keepalive");

function pinName(row) {
  return row.appPath && row.appPath !== "/" ? `${row.siteName} ${row.appPath}` : (row.siteName || "");
}

function menuOpen() {
  return !!document.querySelector(".menu.open");
}

function selectionInside(root) {
  const sel = window.getSelection();
  if (!sel || sel.isCollapsed || !sel.anchorNode || !root) return false;
  const node = sel.anchorNode.nodeType === 1 ? sel.anchorNode : sel.anchorNode.parentNode;
  return !!(node && root.contains(node));
}

function blocked() {
  return menuOpen() || selectionInside(rows);
}

function pathsEditing() {
  return pathsDialog && !pathsDialog.hidden && pathsDialog.contains(document.activeElement);
}

function renderPaths() {
  const list = board?.paths || [];
  paths.replaceChildren();
  list.forEach((path, index) => {
    const row = document.createElement("div");
    row.className = "path-row";
    const input = document.createElement("input");
    input.value = path;
    input.disabled = !admin;
    input.addEventListener("change", () => savePath(index, input.value));
    row.append(input);
    if (admin) {
      const remove = document.createElement("button");
      remove.type = "button";
      remove.className = "ghost";
      remove.textContent = t("common.delete");
      remove.addEventListener("click", () => savePaths(list.filter((_, at) => at !== index)));
      row.append(remove);
    }
    paths.append(row);
  });
  if (admin) {
    const row = document.createElement("div");
    row.className = "path-row";
    const input = document.createElement("input");
    input.placeholder = t("keepalive.pathPlaceholder");
    input.addEventListener("change", () => {
      if (input.value.trim()) savePaths([...list, input.value.trim()]);
    });
    paths.append(row);
  }
}

async function savePath(index, value) {
  const next = [...(board.paths || [])];
  next[index] = value;
  await savePaths(next);
}

async function savePaths(next) {
  const response = await fetch("/api/keepalive/paths", { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ paths: next }) });
  if (!response.ok) return;
  load({ paths: true });
}

function lastKey(row) {
  if (!row.last) return row.phase === "sending" ? "sending" : "none";
  if (row.last.status == null) return "error";
  return String(row.last.status);
}

function lastLabel(key) {
  if (key === "none") return t("keepalive.statusNone");
  if (key === "error") return t("keepalive.statusError");
  if (key === "sending") return t("time.sending");
  return key;
}

function lastChipClass(key) {
  if (key === "none" || key === "sending") return "";
  if (key === "error") return "bad";
  const status = Number(key);
  return status >= 200 && status < 300 ? "ok" : "bad";
}

function renderCounts() {
  const counts = document.querySelector("#counts");
  const source = board?.rows || [];
  const keys = [];
  source.forEach((row) => {
    const key = lastKey(row);
    if (!keys.includes(key)) keys.push(key);
  });
  keys.sort((left, right) => {
    const a = Number(left);
    const b = Number(right);
    if (!Number.isNaN(a) && !Number.isNaN(b)) return a - b;
    if (!Number.isNaN(a)) return -1;
    if (!Number.isNaN(b)) return 1;
    return left.localeCompare(right);
  });
  const entries = [["all", source.length], ...keys.map((key) => [key, source.filter((row) => lastKey(row) === key).length])];
  counts.replaceChildren(...entries.map(([key, value]) => {
    const node = document.createElement("button");
    node.type = "button";
    node.textContent = `${key === "all" ? t("count.Sites") : lastLabel(key)} ${value}`;
    const tone = key === "all" ? "" : lastChipClass(key);
    if (tone) node.classList.add(tone);
    const picked = key === "all" ? statuses.size === 0 : statuses.has(key);
    if (picked) node.classList.add("picked");
    node.addEventListener("click", () => {
      if (key === "all") statuses.clear();
      else if (statuses.has(key)) statuses.delete(key);
      else statuses.add(key);
      render({ paths: false });
    });
    return node;
  }));
}

function filteredRows() {
  const query = document.querySelector("#search").value.trim().toLowerCase();
  const list = (board?.rows || []).filter((row) => {
    if (statuses.size && !statuses.has(lastKey(row))) return false;
    return !query || `${row.siteName || ""} ${row.appPath || ""} ${row.url || ""} ${row.host || ""}`.toLowerCase().includes(query);
  });
  return keepPins.order(list, rowKey);
}

function nextText(row) {
  if (!board.enabled) return t("keepalive.paused");
  if (row.phase === "sending") return t("time.sending");
  if (row.nextDue) return window.Iis ? Iis.formatRelative(row.nextDue) : row.nextDue;
  return t("keepalive.soon");
}

function paintStatus() {
  const state = document.querySelector("#state");
  const dot = document.querySelector("#dot");
  const enabled = document.querySelector("#enabled");
  state.textContent = board.enabled ? t("keepalive.running") : t("keepalive.paused");
  dot.classList.toggle("on", !!board.enabled);
  enabled.checked = !!board.enabled;
  enabled.disabled = !admin;
}

function paintRows() {
  const list = filteredRows();
  const source = board.rows || [];
  if (source.length === 0) {
    empty.hidden = false;
    empty.textContent = t("keepalive.none");
  } else if (list.length === 0) {
    empty.hidden = false;
    empty.textContent = t("common.empty");
  } else {
    empty.hidden = true;
  }
  rows.replaceChildren(...list.map((row) => {
    const tr = document.createElement("tr");
    tr.dataset.key = rowKey(row);
    const name = document.createElement("td");
    name.textContent = pinName(row);
    const state = document.createElement("td");
    const statusKey = "count." + row.siteStatus;
    state.textContent = row.siteStatus && window.Iis && Iis.has(statusKey) ? t(statusKey) : (row.siteStatus || "-");
    if (row.siteStatus) state.className = row.siteStatus;
    const address = document.createElement("td");
    if (row.url) {
      address.textContent = row.url;
    } else if (row.last && row.last.url) {
      address.textContent = row.last.url;
      address.className = "muted";
    } else {
      address.textContent = t("keepalive.identifying");
      address.className = "muted";
    }
    const interval = document.createElement("td");
    interval.textContent = minutes(row.effectiveSeconds);
    if (row.shortened && row.idleSeconds) {
      const note = document.createElement("div");
      note.className = "muted";
      note.textContent = t("keepalive.shortened", { idle: minutes(row.idleSeconds), every: minutes(row.effectiveSeconds) });
      interval.append(note);
    }
    const last = document.createElement("td");
    if (row.phase === "sending") {
      last.textContent = t("time.sending");
    } else if (row.last) {
      const mark = row.last.ok ? (row.last.status ?? "") : (row.last.error || "");
      last.textContent = `${mark} · ${row.last.milliseconds} ms`;
      last.className = row.last.ok && row.last.status >= 200 && row.last.status < 300 ? "ok" : "bad";
      if (row.last.body) last.title = row.last.body;
    } else {
      last.textContent = "-";
    }
    const next = document.createElement("td");
    next.className = "countdown";
    next.textContent = nextText(row);
    if (row.nextDue && window.Iis) next.title = Iis.formatAbsolute(row.nextDue);
    const ops = document.createElement("td");
    ops.className = "ops";
    if (admin) {
      const probe = document.createElement("a");
      probe.href = "#";
      probe.textContent = t("keepalive.probe");
      probe.addEventListener("click", (event) => {
        event.preventDefault();
        act("/api/keepalive/probe", row);
      });
      const caret = document.createElement("a");
      caret.href = "#";
      caret.textContent = "▾";
      const menu = document.createElement("div");
      menu.className = "menu";
      const again = document.createElement("button");
      again.type = "button";
      again.textContent = t("keepalive.reidentify");
      again.addEventListener("click", () => act("/api/keepalive/reidentify", row));
      const field = document.createElement("label");
      field.className = "menu-field";
      field.textContent = t("keepalive.interval");
      const input = document.createElement("input");
      input.type = "number";
      input.min = "1";
      input.max = "1440";
      input.value = String(Math.round(row.intervalSeconds / 60));
      input.addEventListener("change", async () => {
        await fetch("/api/keepalive/interval", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ siteId: row.siteId, appPath: row.appPath, seconds: Number(input.value) * 60 }),
        });
        load();
      });
      field.append(input);
      if (keepPins.pinned(rowKey(row))) menu.append(...pinMoves(row));
      menu.append(again, field);
      caret.addEventListener("click", (event) => {
        event.preventDefault();
        event.stopPropagation();
        const open = !menu.classList.contains("open");
        document.querySelectorAll(".menu.open").forEach((node) => node.classList.remove("open"));
        menu.classList.toggle("open", open);
        if (open) placeMenu(menu, caret);
      });
      ops.append(probe, caret, menu);
    } else if (keepPins.pinned(rowKey(row))) {
      const caret = document.createElement("a");
      caret.href = "#";
      caret.textContent = "▾";
      const menu = document.createElement("div");
      menu.className = "menu";
      menu.append(...pinMoves(row));
      caret.addEventListener("click", (event) => {
        event.preventDefault();
        event.stopPropagation();
        const open = !menu.classList.contains("open");
        document.querySelectorAll(".menu.open").forEach((node) => node.classList.remove("open"));
        menu.classList.toggle("open", open);
        if (open) placeMenu(menu, caret);
      });
      ops.append(caret, menu);
    }
    const pressed = keepPins.pinned(rowKey(row));
    ops.append(window.Iis.pinButton(pressed, t(pressed ? "pin.remove" : "pin.add"), () => {
      document.querySelectorAll(".menu.open").forEach((node) => node.classList.remove("open"));
      const key = rowKey(row);
      keepPins.toggle(key, pinName(row), (item) => {
        const found = (board?.rows || []).find((candidate) => rowKey(candidate) === item);
        return found ? pinName(found) : item;
      });
      render({ paths: false });
    }));
    tr.append(name, state, address, interval, last, next, ops);
    return tr;
  }));
}

function pinMoves(row) {
  const key = rowKey(row);
  return [-1, 1].map((delta) => {
    const button = document.createElement("button");
    button.type = "button";
    button.textContent = t(delta < 0 ? "pin.up" : "pin.down");
    button.addEventListener("click", () => {
      document.querySelectorAll(".menu.open").forEach((node) => node.classList.remove("open"));
      keepPins.move(key, delta);
      render({ paths: false });
    });
    return button;
  });
}

function placeMenu(menu, anchor) {
  const rect = anchor.getBoundingClientRect();
  const height = menu.offsetHeight || 160;
  const below = rect.bottom + 4;
  menu.style.right = `${Math.max(8, window.innerWidth - rect.right)}px`;
  menu.style.left = "auto";
  menu.style.top = `${below + height > window.innerHeight - 8 ? Math.max(8, rect.top - height - 4) : below}px`;
}

function tickCountdowns() {
  if (!board) return;
  const map = new Map((board.rows || []).map((row) => [rowKey(row), row]));
  rows.querySelectorAll("tr").forEach((tr) => {
    const row = map.get(tr.dataset.key);
    const cell = tr.querySelector("td.countdown");
    if (!row || !cell || selectionInside(cell)) return;
    const text = nextText(row);
    const title = row.nextDue && window.Iis ? Iis.formatAbsolute(row.nextDue) : "";
    if (cell.textContent !== text) cell.textContent = text;
    if (cell.title !== title) cell.title = title;
  });
}

function render(options = {}) {
  if (!board) return;
  paintStatus();
  renderCounts();
  if (!pathsDialog.hidden && (options.paths || (options.paths !== false && !pathsEditing()))) renderPaths();
  if (blocked()) {
    pendingPaint = true;
    tickCountdowns();
    return;
  }
  pendingPaint = false;
  paintRows();
}

async function act(url, row) {
  document.querySelectorAll(".menu.open").forEach((node) => node.classList.remove("open"));
  await fetch(url, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ siteId: row.siteId, appPath: row.appPath }) });
  load();
}

function mergeRows(changes) {
  const map = new Map((board.rows || []).map((row) => [rowKey(row), row]));
  for (const item of changes) {
    const row = item.row;
    if (!row) continue;
    const key = rowKey(row);
    if (item.change === "deleted") map.delete(key);
    else map.set(key, row);
  }
  board.rows = [...map.values()].sort((left, right) => {
    const byName = String(left.siteName || "").localeCompare(String(right.siteName || ""), undefined, { sensitivity: "base" });
    return byName !== 0 ? byName : String(left.appPath || "").localeCompare(String(right.appPath || ""), undefined, { sensitivity: "base" });
  });
}

async function load(options = {}) {
  const complete = !!options.full || !ready;
  const response = await fetch(complete ? "/api/keepalive?full=true" : `/api/keepalive?since=${revision}`);
  if (!response.ok) return;
  const data = await response.json();
  if (window.Iis && data.serverNow) Iis.noteServer(data.serverNow);
  const changes = data.rows || [];
  const enabledChanged = !board || board.enabled !== data.enabled;
  const pathsChanged = Array.isArray(data.paths);
  if (data.full || !ready) {
    board = {
      enabled: !!data.enabled,
      defaultIntervalSeconds: data.defaultIntervalSeconds,
      serverNow: data.serverNow,
      paths: data.paths || [],
      rows: changes.filter((item) => item.change !== "deleted").map((item) => item.row),
    };
    ready = true;
  } else {
    board.enabled = !!data.enabled;
    board.defaultIntervalSeconds = data.defaultIntervalSeconds;
    board.serverNow = data.serverNow;
    if (pathsChanged) board.paths = data.paths;
    if (changes.length) mergeRows(changes);
  }
  if (data.revision != null) revision = data.revision;
  if (data.full || enabledChanged || pathsChanged || changes.length) {
    render(options);
  }
}

document.querySelector("#enabled").addEventListener("change", async (event) => {
  await fetch("/api/keepalive/enabled", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: event.target.checked }) });
  load();
});
document.querySelector("#search").addEventListener("input", () => render({ paths: false }));
document.querySelector("#paths-open").addEventListener("click", () => {
  pathsDialog.hidden = false;
  renderPaths();
});
document.querySelector("#paths-close").addEventListener("click", () => { pathsDialog.hidden = true; });
document.addEventListener("keydown", (event) => {
  if (event.key === "Escape" && !pathsDialog.hidden) pathsDialog.hidden = true;
});
document.addEventListener("iis-lang", () => render());
document.addEventListener("click", (event) => {
  if (event.target.closest(".ops") || event.target.closest(".menu")) return;
  document.querySelectorAll(".menu").forEach((node) => node.classList.remove("open"));
  if (pendingPaint && !blocked()) {
    pendingPaint = false;
    paintRows();
  }
});
document.addEventListener("selectionchange", () => {
  if (pendingPaint && !blocked()) {
    pendingPaint = false;
    paintRows();
  }
});
setInterval(() => {
  if (!board) return;
  tickCountdowns();
  if (pendingPaint && !blocked()) {
    pendingPaint = false;
    paintRows();
  }
}, 1000);
fetch("/api/me").then((response) => response.ok ? response.json() : null).then((me) => { admin = !!(me && me.admin); if (board) render(); });
load();
setInterval(() => load({ paths: false }), 5000);
