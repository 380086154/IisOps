(function () {
  const key = "iisops-theme";

  function saved() {
    try {
      const current = localStorage.getItem(key);
      if (current === "light" || current === "dark") return current === "light";
      return localStorage.getItem("iisps-theme") === "light";
    } catch (error) {
      return false;
    }
  }

  function paint(light) {
    document.documentElement.classList.toggle("light", light);
    document.querySelectorAll("[data-theme]").forEach((button) => {
      const label = window.Iis ? Iis.t(light ? "theme.dark" : "theme.light") : (light ? "深色" : "浅色");
      button.textContent = label;
    });
  }

  function store(light) {
    try {
      localStorage.setItem(key, light ? "light" : "dark");
    } catch (error) {
    }
  }

  paint(saved());
  document.addEventListener("DOMContentLoaded", () => {
    paint(saved());
    document.addEventListener("click", (event) => {
      const button = event.target.closest && event.target.closest("[data-theme]");
      if (!button) return;
      event.preventDefault();
      const light = !document.documentElement.classList.contains("light");
      store(light);
      paint(light);
    });
  });
  window.addEventListener("storage", (event) => {
    if (event.key === key) paint(event.newValue === "light");
  });
})();
