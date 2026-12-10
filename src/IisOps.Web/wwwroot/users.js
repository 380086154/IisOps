const rows = document.querySelector("#rows");
const notice = document.querySelector("#notice");
const editor = document.querySelector("#editor");
const passwordDialog = document.querySelector("#password-dialog");
let users = [];
let passwordUser = null;

function t(key, vars) {
  return window.Iis ? Iis.t(key, vars) : key;
}

function when(value) {
  const node = document.createElement("td");
  if (!value) {
    node.textContent = "-";
    return node;
  }
  node.textContent = window.Iis ? Iis.formatRelative(value) : value;
  if (window.Iis) node.title = Iis.formatAbsolute(value);
  return node;
}

function role(user) {
  if (user.builtIn) return t("users.roleSystem");
  return user.admin ? t("users.roleAdmin") : t("users.roleUser");
}

function filteredUsers() {
  const query = (document.querySelector("#search")?.value || "").trim().toLowerCase();
  if (!query) return users;
  return users.filter((user) => `${user.email || ""} ${role(user)} ${user.createdBy || ""} ${user.modifiedBy || ""}`.toLowerCase().includes(query));
}

function render() {
  const me = window.Iis && Iis.me;
  rows.replaceChildren(...filteredUsers().map((user) => {
    const row = document.createElement("tr");
    const name = document.createElement("td");
    name.textContent = user.email;
    const state = document.createElement("td");
    state.textContent = `${role(user)} · ${user.disabled ? t("users.disabled") : t("users.enabled")}`;
    const by = document.createElement("td");
    by.textContent = user.builtIn && !user.createdBy ? t("users.system") : (user.createdBy || "-");
    const edited = document.createElement("td");
    edited.textContent = user.modifiedBy || "-";
    row.append(name, state, by, when(user.createdAt), edited, when(user.modifiedAt));
    const ops = document.createElement("td");
    ops.className = "ops";
    const self = me && me.email === user.email;
    const locked = user.builtIn && !self;
    if (!locked && me?.admin) {
      const changePassword = document.createElement("a");
      changePassword.href = "#";
      changePassword.textContent = t("users.passwordTitle");
      changePassword.addEventListener("click", (event) => {
        event.preventDefault();
        openPassword(user);
      });
      ops.append(changePassword);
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
      if (!user.builtIn) {
        add(user.admin ? t("users.revokeAdmin") : t("users.makeAdmin"), () => send(`/api/users/${user.id}`, { admin: !user.admin }));
        add(user.disabled ? t("users.enable") : t("users.disable"), () => send(`/api/users/${user.id}`, { disabled: !user.disabled }));
        if (!self) add(t("common.delete"), () => sendDelete(user));
      }
      if (menu.childElementCount > 0) {
        caret.addEventListener("click", (event) => {
          event.preventDefault();
          event.stopPropagation();
          const open = !menu.classList.contains("open");
          document.querySelectorAll(".menu").forEach((node) => node.classList.remove("open"));
          menu.classList.toggle("open", open);
          if (open && window.Iis) Iis.placeMenu(menu, caret);
        });
        ops.append(caret, menu);
      }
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
function resetSecret(scope) {
  scope.querySelectorAll("[data-toggle-secret]").forEach((button) => {
    const input = button.parentElement.querySelector("input");
    input.type = "password";
    button.setAttribute("data-i18n", "users.passwordShow");
    button.textContent = t("users.passwordShow");
  });
}

function bindSecrets(scope) {
  scope.querySelectorAll("[data-toggle-secret]").forEach((button) => {
    button.addEventListener("click", () => {
      const input = button.parentElement.querySelector("input");
      const show = input.type === "password";
      input.type = show ? "text" : "password";
      const key = show ? "users.passwordHide" : "users.passwordShow";
      button.setAttribute("data-i18n", key);
      button.textContent = t(key);
    });
  });
}

function closePassword() {
  passwordDialog.hidden = true;
  passwordUser = null;
  document.querySelector("#password-form").reset();
  resetSecret(passwordDialog);
}

function openPassword(user) {
  passwordUser = user;
  document.querySelector("#password-user").textContent = user.email;
  const error = document.querySelector("#password-error");
  error.hidden = true;
  error.textContent = "";
  document.querySelector("#password-form").reset();
  resetSecret(passwordDialog);
  passwordDialog.hidden = false;
  document.querySelector("#password-form").elements.password.focus();
}

document.querySelector("#password-x").addEventListener("click", closePassword);
document.querySelector("#password-cancel").addEventListener("click", closePassword);
document.querySelector("#password-form").addEventListener("submit", async (event) => {
  event.preventDefault();
  if (!passwordUser) return;
  const data = new FormData(event.target);
  const response = await fetch(`/api/users/${passwordUser.id}/password`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ password: data.get("password") }),
  });
  if (!response.ok) {
    const payload = await response.json().catch(() => ({}));
    const error = document.querySelector("#password-error");
    error.hidden = false;
    error.textContent = payload.code && window.Iis ? Iis.t(payload.code) : (payload.message || "");
    return;
  }
  closePassword();
  notice.hidden = true;
  load();
});
document.addEventListener("keydown", (event) => {
  if (event.key === "Escape" && passwordDialog && !passwordDialog.hidden) closePassword();
});
bindSecrets(document);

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
  resetSecret(editor);
  load();
});
document.querySelector("#search")?.addEventListener("input", render);
document.addEventListener("iis-lang", render);
document.addEventListener("iis-me", render);
document.addEventListener("click", (event) => {
  if (event.target.closest(".ops")) return;
  document.querySelectorAll(".menu").forEach((node) => node.classList.remove("open"));
});
document.querySelector(".table-wrap")?.addEventListener("scroll", () => {
  document.querySelectorAll(".menu").forEach((node) => node.classList.remove("open"));
});
window.addEventListener("resize", () => {
  document.querySelectorAll(".menu").forEach((node) => node.classList.remove("open"));
});
load();
