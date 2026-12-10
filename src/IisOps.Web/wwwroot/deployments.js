const rows = document.querySelector("#rows");
const notice = document.querySelector("#notice");
const empty = document.querySelector("#empty");
const log = document.querySelector("#log");
const viewer = document.querySelector("#viewer");
const pageLabel = document.querySelector("#page-label");
const pageSize = document.querySelector("#page-size");
let page = 0;
let result = "";
let items = [];

function t(key, vars) {
  return window.Iis ? Iis.t(key, vars) : key;
}

document.querySelector("#viewer-close").addEventListener("click", () => { viewer.hidden = true; });
document.addEventListener("keydown", (event) => {
  if (!document.querySelector("#confirm").hidden) return;
  if (event.key === "Escape") viewer.hidden = true;
});
document.querySelector("#search").addEventListener("input", () => { page = 0; render(); });
document.querySelector("#result").addEventListener("click", (event) => {
  const button = event.target.closest("button");
  if (!button) return;
  result = button.dataset.result;
  document.querySelectorAll("#result button").forEach((node) => node.setAttribute("aria-pressed", String(node === button)));
  page = 0;
  render();
});
document.querySelector("#prev").addEventListener("click", () => { if (page) { page -= 1; load(); } });
document.querySelector("#next").addEventListener("click", () => { page += 1; load(); });
pageSize.addEventListener("change", () => { page = 0; load(); });
document.addEventListener("iis-lang", () => render());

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

function filtered() {
  const query = document.querySelector("#search").value.trim().toLowerCase();
  return items.filter((item) => {
    if (result === "ok" && !item.succeeded) return false;
    if (result === "bad" && item.succeeded) return false;
    if (!query) return true;
    return `${item.siteName} ${item.actor || ""} ${item.target || ""}`.toLowerCase().includes(query);
  });
}

function render() {
  const shown = filtered();
  empty.hidden = shown.length > 0;
  empty.textContent = t("deployments.empty");
  rows.replaceChildren(...shown.map((item) => {
    const row = document.createElement("tr");
    const when = document.createElement("td");
    when.textContent = window.Iis ? Iis.formatRelative(item.createdAt) : item.createdAt;
    if (window.Iis) when.title = Iis.formatAbsolute(item.createdAt);
    const cells = [item.siteName, item.target, "", item.fileCount, Number(item.seconds).toFixed(1) + "s", item.actor || "-"];
    row.append(when);
    cells.forEach((value, index) => {
      const cell = document.createElement("td");
      if (index === 2) {
        cell.textContent = item.succeeded ? t("deployments.ok") : t("deployments.fail");
        cell.className = item.succeeded ? "ok" : "bad";
      } else {
        cell.textContent = value;
      }
      row.append(cell);
    });
    const action = document.createElement("td");
    action.className = "ops";
    const view = document.createElement("a");
    view.href = "#";
    view.textContent = t("deployments.view");
    view.addEventListener("click", async (event) => {
      event.preventDefault();
      const text = await fetch(`/api/deployments/${item.id}/log`);
      const archive = item.archive ? `\n\n${item.archive}` : "";
      const raw = (text.ok ? await text.text() : t("deployments.noLog")) + archive;
      log.textContent = window.Iis ? Iis.formatLogText(raw) : raw;
      viewer.hidden = false;
    });
    const caret = document.createElement("a");
    caret.href = "#";
    caret.textContent = "▾";
    const menu = document.createElement("div");
    menu.className = "menu";
    const again = document.createElement("a");
    again.href = "#";
    again.textContent = t("deployments.redeploy");
    again.addEventListener("click", async (event) => {
      event.preventDefault();
      menu.classList.remove("open");
      if (!await confirmBox(t("deployments.redeployConfirm", { site: item.siteName, target: item.target }))) return;
      const resultBody = await fetch(`/api/deployments/${item.id}/redeploy`, { method: "POST", headers: { "X-IisOps-Terminal": "Web" } });
      const body = await resultBody.json().catch(() => ({}));
      const raw = (body.lines || [body.message || resultBody.statusText]).join("\n");
      log.textContent = window.Iis ? Iis.formatLogText(raw) : raw;
      viewer.hidden = false;
      load();
    });
    const download = document.createElement("a");
    download.href = item.package === "ready" ? `/api/deployments/${item.id}/package` : "#";
    download.textContent = t("package." + (item.package || "cleaned"));
    if (item.package !== "ready") download.className = "disabled";
    if (item.retainUntil && window.Iis) download.title = t("deployments.retain", { time: Iis.formatAbsolute(item.retainUntil) });
    caret.addEventListener("click", (event) => {
      event.preventDefault();
      event.stopPropagation();
      const open = !menu.classList.contains("open");
      document.querySelectorAll(".menu").forEach((node) => node.classList.remove("open"));
      menu.classList.toggle("open", open);
      if (open && window.Iis) Iis.placeMenu(menu, caret);
    });
    menu.append(again, download);
    action.append(view, caret, menu);
    row.append(action);
    return row;
  }));
}

async function load() {
  const take = Number(pageSize.value) || 20;
  const response = await fetch(`/api/deployments?skip=${page * take}&take=${take}`);
  const payload = await response.json().catch(() => null);
  const list = payload && Array.isArray(payload.items) ? payload.items : null;
  if (!response.ok || !list) {
    notice.hidden = false;
    notice.textContent = (payload && payload.message) || t("deployments.failedLoad");
    rows.replaceChildren();
    pageLabel.textContent = "";
    return;
  }
  const total = Number(payload.total) || 0;
  const pages = Math.max(1, Math.ceil(total / take));
  if (page > pages - 1) {
    page = pages - 1;
    return load();
  }
  notice.hidden = true;
  items = list;
  pageLabel.textContent = t("deployments.page", { page: page + 1, pages, total });
  document.querySelector("#prev").disabled = page === 0;
  document.querySelector("#next").disabled = page >= pages - 1;
  render();
}

document.addEventListener("click", (event) => {
  if (event.target.closest(".ops")) return;
  document.querySelectorAll(".menu").forEach((node) => node.classList.remove("open"));
});
document.querySelector(".table-wrap").addEventListener("scroll", () => {
  document.querySelectorAll(".menu").forEach((node) => node.classList.remove("open"));
});
window.addEventListener("resize", () => {
  document.querySelectorAll(".menu").forEach((node) => node.classList.remove("open"));
});
load();
