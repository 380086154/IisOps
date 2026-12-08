const rows = document.querySelector("#rows");
const notice = document.querySelector("#notice");
const editor = document.querySelector("#editor");
let users = [];

function t(key, vars) {
  return window.Iis ? Iis.t(key, vars) : key;
}

function when(value) {
  if (!value) return "—";
  const node = document.createElement("td");
  node.textContent = window.Iis ? Iis.formatRelative(value) : value;
  if (window.Iis) node.title = Iis.formatAbsolute(value);
  return node;
}

function role(user) {
  if (user.builtIn) return t("users.roleSystem");
  return user.admin ? t("users.roleAdmin") : t("users.roleUser");
}

function render() {
  const me = window.Iis && Iis.me;
  rows.replaceChildren(...users.map((user) => {
    const row = document.createElement("tr");
    const name = document.createElement("td");
    name.textContent = user.email;
    const state = document.createElement("td");
    state.textContent = `${role(user)} · ${user.disabled ? t("users.disabled") : t("users.enabled")}`;
    const by = document.createElement("td");
    by.textContent = user.builtIn && !user.createdBy ? t("users.system") : (user.createdBy || "—");
    const edited = document.createElement("td");
    edited.textContent = user.modifiedBy || "—";
    row.append(name, state, by, when(user.createdAt), edited, when(user.modifiedAt));
    const ops = document.createElement("td");
    ops.className = "ops";
    const self = me && me.email === user.email;
    const locked = user.builtIn && !self;
    if (!locked && me?.admin) {
      const caret = document.createElement("a");
      caret.href = "#";
      caret.textContent = "▾";
      const menu = document.createElement("div");
      menu.className = "menu";
      const add = (label, run) => {
        const link = document.createElement("button");
        link.type = "button";
        link.textContent = label;
        link.addEventListener("click", async () => {
          menu.classList.remove("open");
          await run();
          load();
        });
        menu.append(link);
      };
      add(t("users.passwordTitle"), async () => {
        const password = window.prompt(t("users.password"));
        if (!password) return;
        await send(`/api/users/${user.id}/password`, { password });
      });
      if (!user.builtIn) {
        add(user.admin ? t("users.revokeAdmin") : t("users.makeAdmin"), () => send(`/api/users/${user.id}`, { admin: !user.admin }));
        add(user.disabled ? t("users.enable") : t("users.disable"), () => send(`/api/users/${user.id}`, { disabled: !user.disabled }));
        if (!self) add(t("common.delete"), () => sendDelete(user));
      }
      caret.addEventListener("click", (event) => {
        event.preventDefault();
        menu.classList.toggle("open");
      });
      ops.append(caret, menu);
    }
    row.append(ops);
    return row;
  }));
}

async function send(url, body) {
  const response = await fetch(url, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  if (!response.ok) {
    const payload = await response.json().catch(() => ({}));
    notice.hidden = false;
    notice.textContent = payload.code && window.Iis ? Iis.t(payload.code) : (payload.message || "");
  } else {
    notice.hidden = true;
  }
}

async function sendDelete(user) {
  if (!window.confirm(t("users.deleteConfirm", { email: user.email }))) return;
  const response = await fetch(`/api/users/${user.id}`, { method: "DELETE" });
  if (!response.ok) {
    const payload = await response.json().catch(() => ({}));
    notice.hidden = false;
    notice.textContent = payload.code && window.Iis ? Iis.t(payload.code) : (payload.message || "");
  }
}

async function load() {
  const response = await fetch("/api/users");
  if (response.status === 403) {
    notice.hidden = false;
    notice.textContent = t("common.adminOnly");
    document.querySelector("#create").hidden = true;
    return;
  }
  users = await response.json();
  render();
}

document.querySelector("#create").addEventListener("click", () => {
  editor.hidden = false;
  document.querySelector("#editor-title").textContent = t("users.create");
});
document.querySelector("#editor-x").addEventListener("click", () => { editor.hidden = true; });
document.querySelector("#editor-cancel").addEventListener("click", () => { editor.hidden = true; });
document.querySelector("#editor-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  const data = new FormData(event.target);
  const response = await fetch("/api/users", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email: data.get("email"), password: data.get("password"), admin: data.get("admin") === "on" }),
  });
  if (!response.ok) {
    const payload = await response.json();
    const error = document.querySelector("#editor-error");
    error.hidden = false;
    error.textContent = payload.code && window.Iis ? Iis.t(payload.code) : (payload.message || "");
    return;
  }
  editor.hidden = true;
  event.target.reset();
  load();
});
document.addEventListener("iis-lang", render);
document.addEventListener("click", (event) => {
  if (event.target.closest(".ops")) return;
  document.querySelectorAll(".menu").forEach((node) => node.classList.remove("open"));
});
load();
