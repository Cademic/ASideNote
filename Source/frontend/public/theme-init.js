// Keep in sync with STORAGE_KEY in src/context/ThemeContext.tsx. Loaded as a blocking classic
// script from index.html so it runs before any CSS loads: the browser's default canvas
// color-scheme (and Tailwind's .dark class) are correct on first paint instead of flashing
// white/light. It lives in its own file (not inline) so the CSP can keep script-src 'self'.
(function () {
  try {
    var stored = localStorage.getItem("asidenote.theme");
    var isDark =
      stored === "dark" ||
      (stored !== "light" && window.matchMedia("(prefers-color-scheme: dark)").matches);
    document.documentElement.classList.toggle("dark", isDark);
    document.documentElement.style.colorScheme = isDark ? "dark" : "light";
    var themeMeta = document.querySelector('meta[name="theme-color"]');
    if (themeMeta) themeMeta.setAttribute("content", isDark ? "#0d0d0d" : "#f7f2e9");
  } catch (e) {}
})();
