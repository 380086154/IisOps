(function () {
  const langKey = "iisops-lang";
  const fallback = {};
  let current = {};
  let code = "zh";
  let zone = "";
  let skew = 0;
  let me = null;

  function t(key, vars) {
    let text = current[key] || fallback[key] || key;
    if (vars) {
      Object.keys(vars).forEach((name) => {
        text = text.replaceAll("{" + name + "}", vars[name]);
      });
    }
    return text;
  }

  function has(key) {
    return Object.prototype.hasOwnProperty.call(current, key) || Object.prototype.hasOwnProperty.call(fallback, key);
  }

  function browserZone() {
    try {
      return Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC";
    } catch (error) {
      return "UTC";
    }
  }

  function activeZone() {
    return zone || browserZone();
  }

  function now() {
    return Date.now() + skew;
  }

  function noteServer(value) {
    const server = new Date(value).getTime();
    if (!Number.isNaN(server)) skew = server - Date.now();
  }

  function parts(date) {
    const fmt = new Intl.DateTimeFormat("en-GB", {
      timeZone: activeZone(),
      year: "numeric",
      month: "2-digit",
      day: "2-digit",
      hour: "2-digit",
      minute: "2-digit",
      second: "2-digit",
      hourCycle: "h23",
    });
    const map = {};
    fmt.formatToParts(date).forEach((part) => {
      map[part.type] = part.value;
    });
    return map;
  }

  function formatAbsolute(value) {
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return value ? String(value) : "-";
    const map = parts(date);
    return `${map.year}-${map.month}-${map.day} ${map.hour}:${map.minute}:${map.second}`;
  }

  function formatLogText(text) {
    if (!text) return text;
    return String(text).replace(/\b(\d{4}-\d{2}-\d{2})[ T](\d{2}:\d{2}:\d{2}(?:\.\d+)?)Z\b/g, (match, day, clock) => {
      const formatted = formatAbsolute(`${day}T${clock}Z`);
      return formatted === "-" ? match : formatted;
    });
  }

  function placeMenu(menu, anchor) {
    const rect = anchor.getBoundingClientRect();
    const height = menu.offsetHeight || 120;
    const below = rect.bottom + 4;
    menu.style.right = `${Math.max(8, window.innerWidth - rect.right)}px`;
    menu.style.left = "auto";
    menu.style.top = `${below + height > window.innerHeight - 8 ? Math.max(8, rect.top - height - 4) : below}px`;
  }

  function formatClock(value) {
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return "-";
    const map = parts(date);
    return `${map.hour}:${map.minute}`;
  }

  function formatRelative(value) {
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return "-";
    const delta = date.getTime() - now();
    const abs = Math.abs(delta);
    const seconds = Math.round(abs / 1000);
    if (delta >= 0) {
      if (seconds < 60) return t("time.inSeconds", { n: Math.max(0, seconds) });
      if (seconds < 3600) return t("time.inMinutes", { n: Math.round(seconds / 60) });
      if (seconds < 86400) return t("time.inHours", { n: Math.round(seconds / 3600) });
      return formatAbsolute(value);
    }
    if (seconds < 45) return t("time.justNow");
    if (seconds < 3600) return t("time.minutesAgo", { n: Math.round(seconds / 60) });
    const today = parts(new Date(now()));
    const then = parts(date);
    const clock = `${then.hour}:${then.minute}`;
    if (today.year === then.year && today.month === then.month && today.day === then.day) return clock;
    const yesterday = parts(new Date(now() - 86400000));
    if (yesterday.year === then.year && yesterday.month === then.month && yesterday.day === then.day) {
      return t("time.yesterday", { time: clock });
    }
    return `${then.year}-${then.month}-${then.day} ${clock}`;
  }

  function stamp(node, value) {
    if (!node) return;
    node.dateTime = value || "";
    node.title = value ? formatAbsolute(value) : "";
  }

  function apply(root) {
    (root || document).querySelectorAll("[data-i18n]").forEach((node) => {
      node.textContent = t(node.getAttribute("data-i18n"));
    });
    (root || document).querySelectorAll("[data-i18n-placeholder]").forEach((node) => {
      node.placeholder = t(node.getAttribute("data-i18n-placeholder"));
    });
    document.documentElement.lang = code === "zh" ? "zh-CN" : code;
    const theme = document.querySelector("[data-theme]");
    if (theme) {
      const light = document.documentElement.classList.contains("light");
      theme.textContent = light ? t("theme.dark") : t("theme.light");
    }
  }

  async function loadLanguage(next) {
    const target = next || "zh";
    const response = await fetch(target === "zh" || target === "en" ? `/locales/${target}.json` : `/api/languages/${encodeURIComponent(target)}`);
    if (!response.ok) return;
    const body = await response.json();
    current = body.strings || body;
    code = target;
    try {
      localStorage.setItem(langKey, code);
    } catch (error) {
    }
    apply(document);
    document.dispatchEvent(new CustomEvent("iis-lang"));
  }

  function savedLanguage() {
    try {
      return localStorage.getItem(langKey) || "zh";
    } catch (error) {
      return "zh";
    }
  }

  async function boot() {
    const english = await fetch("/locales/en.json");
    if (english.ok) {
      const body = await english.json();
      Object.assign(fallback, body.strings || {});
    }
    await loadLanguage(savedLanguage());
    if (location.pathname.endsWith("/login") || location.pathname === "/login") {
      paintTools(false);
      return;
    }
    const meResponse = await fetch("/api/me");
    if (meResponse.status === 401) {
      await fetch("/api/logout", { method: "POST" });
      location.href = "/login";
      return;
    }
    if (meResponse.ok) {
      me = await meResponse.json();
      zone = me.timeZone || "";
      if (me.language && me.language !== code) await loadLanguage(me.language);
      document.dispatchEvent(new CustomEvent("iis-me", { detail: me }));
    }
    paintTools(true);
    apply(document);
  }

  function paintTools(signedIn) {
    const slot = document.querySelector("#shell-tools");
    if (!slot || slot.dataset.ready) return;
    slot.dataset.ready = "1";
    const lang = document.createElement("button");
    lang.type = "button";
    lang.className = "ghost";
    lang.id = "lang-button";
    lang.textContent = code === "zh" ? "中文" : code === "en" ? "English" : code;
    const theme = document.createElement("button");
    theme.type = "button";
    theme.className = "ghost";
    theme.setAttribute("data-theme", "");
    theme.textContent = document.documentElement.classList.contains("light") ? t("theme.dark") : t("theme.light");
    slot.append(lang, theme);
    lang.addEventListener("click", (event) => openLang(event.currentTarget));
    if (!signedIn) return;
    const account = document.createElement("button");
    account.type = "button";
    account.className = "ghost account";
    account.textContent = me?.email || "";
    account.addEventListener("click", () => openAccount(account));
    const logout = document.createElement("button");
    logout.type = "button";
    logout.id = "logout";
    logout.hidden = true;
    slot.append(account, logout);
  }

  function menu() {
    let node = document.querySelector("#shell-menu");
    if (!node) {
      node = document.createElement("div");
      node.id = "shell-menu";
      node.className = "menu";
      document.body.append(node);
    }
    node.replaceChildren();
    node.hidden = false;
    return node;
  }

  function place(node, anchor) {
    const rect = anchor.getBoundingClientRect();
    node.style.position = "fixed";
    node.style.top = `${rect.bottom + 6}px`;
    node.style.right = `${Math.max(8, window.innerWidth - rect.right)}px`;
    node.style.left = "auto";
  }

  async function openLang(anchor) {
    const node = menu();
    place(node, anchor);
    const add = (label, value) => {
      const button = document.createElement("button");
      button.type = "button";
      button.textContent = label;
      button.addEventListener("click", async () => {
        node.hidden = true;
        await loadLanguage(value);
        langButton();
        if (me) await fetch("/api/me", { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ language: value, timeZone: zone || null }) });
      });
      node.append(button);
    };
    add("中文", "zh");
    add("English", "en");
    if (me) {
      const installed = await fetch("/api/languages");
      if (installed.ok) {
        (await installed.json()).forEach((item) => add(item.name || item.code, item.code));
      }
      if (me.admin) {
        const manage = document.createElement("button");
        manage.type = "button";
        manage.textContent = t("lang.manage");
        manage.addEventListener("click", () => {
          node.hidden = true;
          openLanguages();
        });
        node.append(manage);
      }
    }
  }

  function langButton() {
    const button = document.querySelector("#lang-button");
    if (!button) return;
    button.textContent = code === "zh" ? "中文" : code === "en" ? "English" : code;
  }

  function openAccount(anchor) {
    const node = menu();
    place(node, anchor);
    const zoneLabel = document.createElement("label");
    zoneLabel.className = "menu-field";
    zoneLabel.textContent = t("account.zone");
    const select = document.createElement("select");
    const auto = document.createElement("option");
    auto.value = "";
    auto.textContent = t("account.zoneAuto");
    select.append(auto);
    const zones = Intl.supportedValuesOf ? Intl.supportedValuesOf("timeZone") : [browserZone()];
    zones.forEach((name) => {
      const option = document.createElement("option");
      option.value = name;
      option.textContent = name;
      select.append(option);
    });
    select.value = zone;
    select.addEventListener("change", async () => {
      zone = select.value;
      await fetch("/api/me", { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ language: code, timeZone: zone || null }) });
      document.dispatchEvent(new CustomEvent("iis-lang"));
    });
    zoneLabel.append(select);
    node.append(zoneLabel);
    const password = document.createElement("button");
    password.type = "button";
    password.textContent = t("account.password");
    password.addEventListener("click", () => {
      node.hidden = true;
      const dialog = document.createElement("div");
      dialog.className = "modal";
      dialog.innerHTML = `<div class="dialog confirm" role="dialog"><div class="body"><p class="site-title"></p><label><input type="password" minlength="8" style="width: 100%;" /></label><p class="warn" hidden></p></div><footer><button type="button" class="ghost" data-cancel></button><button type="button" class="primary" data-ok></button></footer></div>`;
      dialog.querySelector(".site-title").textContent = t("users.passwordTitle");
      dialog.querySelector("[data-cancel]").textContent = t("common.cancel");
      dialog.querySelector("[data-ok]").textContent = t("common.confirm");
      const input = dialog.querySelector("input");
      const warn = dialog.querySelector(".warn");
      dialog.querySelector("[data-cancel]").addEventListener("click", () => dialog.remove());
      dialog.querySelector("[data-ok]").addEventListener("click", async () => {
        const response = await fetch(`/api/users/${me.id}/password`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ password: input.value }) });
        if (response.ok) {
          dialog.remove();
          return;
        }
        const payload = await response.json().catch(() => ({}));
        warn.hidden = false;
        warn.textContent = payload.code && has(payload.code) ? t(payload.code) : (payload.message || "");
      });
      document.body.append(dialog);
      input.focus();
    });
    const logout = document.createElement("button");
    logout.type = "button";
    logout.textContent = t("account.logout");
    logout.addEventListener("click", async () => {
      await fetch("/api/logout", { method: "POST" });
      location.href = "/login";
    });
    node.append(password, logout);
  }

  function openLanguages() {
    const dialog = document.createElement("div");
    dialog.className = "modal";
    dialog.innerHTML = `<div class="dialog" role="dialog"><header><strong></strong><button type="button" class="ghost" data-close></button></header><div class="body"></div></div>`;
    dialog.querySelector("strong").textContent = t("lang.manage");
    dialog.querySelector("[data-close]").textContent = t("common.close");
    dialog.querySelector("[data-close]").addEventListener("click", () => dialog.remove());
    const body = dialog.querySelector(".body");
    const builtins = document.createElement("p");
    builtins.className = "muted";
    builtins.textContent = `${t("lang.builtin")}：中文、English · ${t("lang.complete")}`;
    const actions = document.createElement("div");
    actions.className = "tools";
    const download = document.createElement("a");
    download.href = "/api/languages/template";
    download.textContent = t("lang.download");
    const upload = document.createElement("button");
    upload.type = "button";
    upload.textContent = t("lang.upload");
    const input = document.createElement("input");
    input.type = "file";
    input.accept = "application/json,.json";
    input.hidden = true;
    upload.addEventListener("click", () => input.click());
    input.addEventListener("change", async () => {
      const file = input.files && input.files[0];
      if (!file) return;
      const text = await file.text();
      let parsed;
      try {
        parsed = JSON.parse(text);
      } catch (error) {
        return;
      }
      const strings = parsed.strings || {};
      const translated = Object.values(strings).filter((item) => (typeof item === "string" ? item : item.text)).length;
      const total = Object.keys(fallback).length;
      const preview = document.createElement("div");
      preview.className = "notice";
      const name = parsed.name || parsed.code || "";
      preview.textContent = `${t("lang.preview")} ${name} · ${translated}/${total}. ${t("lang.missing", { n: Math.max(0, total - translated) })} ${t("lang.navPreview")}: ${pick(strings, "nav.sites")} ${pick(strings, "nav.deployments")} ${pick(strings, "nav.keepalive")} ${pick(strings, "nav.users")}`;
      const enable = document.createElement("button");
      enable.type = "button";
      enable.className = "primary";
      enable.textContent = t("lang.enable");
      enable.addEventListener("click", async () => {
        const response = await fetch("/api/languages", { method: "POST", headers: { "Content-Type": "application/json" }, body: text });
        if (response.ok) {
          dialog.remove();
          openLanguages();
        }
      });
      body.append(preview, enable);
    });
    actions.append(download, upload, input);
    const list = document.createElement("div");
    list.className = "stack";
    body.append(builtins, actions, list);
    document.body.append(dialog);
    fetch("/api/languages").then((response) => response.json()).then((items) => {
      items.forEach((item) => {
        const row = document.createElement("div");
        row.className = "line";
        const label = document.createElement("span");
        label.textContent = `${item.name} · ${item.code}`;
        const remove = document.createElement("button");
        remove.type = "button";
        remove.className = "ghost";
        remove.textContent = t("lang.delete");
        remove.addEventListener("click", async () => {
          await fetch(`/api/languages/${encodeURIComponent(item.code)}`, { method: "DELETE" });
          if (code === item.code) await loadLanguage("zh");
          row.remove();
        });
        row.append(label, remove);
        list.append(row);
      });
    });
  }

  function pick(strings, key) {
    const value = strings[key];
    if (!value) return fallback[key] || key;
    return typeof value === "string" ? value : value.text || fallback[key] || key;
  }

  document.addEventListener("click", (event) => {
    const menuNode = document.querySelector("#shell-menu");
    if (!menuNode || menuNode.hidden) return;
    if (event.target.closest("#shell-menu") || event.target.closest("#lang-button") || event.target.closest(".account")) return;
    menuNode.hidden = true;
  });

  function pinList(storageKey) {
    function read() {
      try {
        const parsed = JSON.parse(localStorage.getItem(storageKey) || "[]");
        if (!Array.isArray(parsed)) return [];
        return parsed.filter((item) => typeof item === "string" && item.length > 0);
      } catch (error) {
        return [];
      }
    }

    function save(list) {
      try {
        localStorage.setItem(storageKey, JSON.stringify(list));
      } catch (error) {
        // 浏览器拒绝写入时，这次置顶只在当前页面里丢掉。
      }
    }

    function pinned(key) {
      return read().includes(key);
    }

    function toggle(key, name, nameOf) {
      const current = read();
      if (current.includes(key)) {
        save(current.filter((item) => item !== key));
        return;
      }
      const list = current.slice();
      const label = name || "";
      const at = list.findIndex((item) => (nameOf(item) || "").localeCompare(label, undefined, { numeric: true, sensitivity: "base" }) > 0);
      list.splice(at < 0 ? list.length : at, 0, key);
      save(list);
    }

    function move(key, delta) {
      const list = read();
      const index = list.indexOf(key);
      if (index < 0 || list.length < 2) return;
      const next = list.slice();
      next.splice(index, 1);
      const dest = delta < 0
        ? (index === 0 ? next.length : index - 1)
        : (index === list.length - 1 ? 0 : index + 1);
      next.splice(dest, 0, key);
      save(next);
    }

    function order(items, keyOf) {
      const rank = new Map(read().map((key, index) => [key, index]));
      const top = [];
      const rest = [];
      items.forEach((item) => {
        (rank.has(keyOf(item)) ? top : rest).push(item);
      });
      top.sort((left, right) => rank.get(keyOf(left)) - rank.get(keyOf(right)));
      return top.concat(rest);
    }

    return { pinned, toggle, move, order };
  }

  const pinOutline = '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path fill="none" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round" d="M6.2 1.6h3.6v3.1l2.1 2v1.4H4.1V6.7l2.1-2V1.6z"/><path stroke="currentColor" stroke-width="1.4" stroke-linecap="round" d="M8 8.1v6"/></svg>';
  const pinFilled = '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path fill="currentColor" d="M5.7 1.3h4.6v3.2l2.2 2.1v1.7H3.5V6.6l2.2-2.1V1.3z"/><path stroke="currentColor" stroke-width="1.6" stroke-linecap="round" d="M8 8.3v6"/></svg>';

  function pinButton(pressed, label, onClick) {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "pin";
    button.setAttribute("aria-pressed", pressed ? "true" : "false");
    button.setAttribute("aria-label", label);
    button.title = label;
    button.innerHTML = pressed ? pinFilled : pinOutline;
    button.addEventListener("click", (event) => {
      event.preventDefault();
      event.stopPropagation();
      onClick();
    });
    return button;
  }

  window.Iis = {
    t, has, apply, formatAbsolute, formatRelative, formatClock, formatLogText, placeMenu, stamp, noteServer, now, activeZone, pinList, pinButton,
    get code() { return code; },
    get me() { return me; },
  };
  boot();
})();
