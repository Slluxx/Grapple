# Scripts and the page API

Where scripts live, how they are discovered, and the `grapple` object available
inside every injected page. See [App usage](usage.md) for settings, data, and
troubleshooting, and [React and Vue helpers](frameworks.md) for framework access.

- [Where scripts live](#where-scripts-live)
- [Writing scripts](#writing-scripts)
- [Shared storage and cross-page events](#shared-storage-and-cross-page-events)
- [DevTools and logging](#devtools-and-logging)
- [Hot reload](#hot-reload)

---

## Where scripts live


```
%LOCALAPPDATA%\Grapple\scripts\<app-name>
```

That keeps the app folder untouched and makes every app follow the same layout.
Existing scripts in an old app-local folder (for example
`<app folder>\grapple\scripts`) are copied there automatically on first run. The
old folder is removed when Windows permits. A custom folder chosen in settings is
left alone.

Choose another folder per app in **App settings → Scripts folder** (see
[App settings](usage.md#app-settings)). Every `.js`, `.cjs`, `.mjs`, and `.css`
file in the folder and its subfolders is loaded. JavaScript runs in order
(`@order`), can be limited to URLs (`@match` / `@exclude`), and can choose when it
starts (`@run-at`). CSS is injected as a style element with the same URL filtering.
Saving a file hot-reloads the app.

A script does not need metadata. Dropping a plain `.js` file into the folder still
works and runs on every matching page. Add a header when needed:

```js
// ==Grapple==
// @name       Compact Discord
// @match      https://discord.com/*
// @exclude    https://discord.com/login
// @run-at     document-start
// @order      100
// @enabled    true
// ==/Grapple==
```

| Header | Meaning |
| --- | --- |
| `@name` | Display name in the manager. Defaults to the file name. |
| `@description` | Optional note shown by tooling. |
| `@match` | URL glob. Repeatable, or comma-separate values. Empty means every page. |
| `@exclude` | URL glob to skip. Repeatable. |
| `@run-at` | `document-start`, `document-end`, `document-idle`, or `load`. |
| `@order` | Sort order; lower runs first. Defaults to `100`. |
| `@enabled` | `false` starts disabled. Can be overridden in the manager. |
| `@module` | `true` marks the file as a module: it is available to `require` but is not auto-run. |
| `@require` | Module to load before this script. Relative paths work. Repeatable. |

The same `/* ==Grapple== ... ==/Grapple== */` header works in `.css` files; the
URL headers apply to the stylesheet.

Settings also include a **Group** label for filtering the app list. Use the app
card menu's **Scripts & pages** entry to enable or disable scripts without editing
files.

---

## Writing scripts

Each injected page gets a global helper called **`grapple`**. This page covers the
core helpers; framework-specific APIs are in [React and Vue helpers](frameworks.md).

Scripts are normal page scripts and can use `require` (or `grapple.require`) for
small CommonJS-style modules. Put shared code in a subfolder and mark it
`@module true`, or simply require it; the export is cached per page.

```js
// lib/format.js
module.exports = {
  title(value) {
    return String(value).trim().toUpperCase();
  },
};

// main.js
const format = require("./lib/format.js");
console.log(format.title("hello"));
```

`@require ./lib/format.js` in the header loads a dependency before the script
starts. Native ES module `import` syntax is not used inside injected scripts; use
`require` or a small wrapper so relative paths keep working in the page.

### Lifecycle

```js
grapple.early(() => {
  // before the app's own page scripts run (document-start)
});

grapple.domReady(() => {
  // the page HTML is parsed; the app may still be booting
});

grapple.load(() => {
  // everything has loaded
});

grapple.onNavigate(({ from, to }) => {
  // SPA route change (React Router, Vue Router, Discord's router, …)
});
```

`grapple.early` runs before the page body may exist. Use `grapple.domReady` when
you need `document.body`. Use `grapple.css` for elements that appear later or are
replaced by the framework.

### DOM helpers

| Helper | What it does |
| --- | --- |
| `grapple.q(selector, root?)` | Returns the **first** matching element, or `null`. |
| `grapple.qa(selector, root?)` | Returns **all** matches as a real array. |
| `grapple.when(target, fn, options?)` | Waits for the **first** match and calls `fn(element)` once. |
| `grapple.css(text)` | Adds a `<style>` tag. It stays active across re-renders. |
| `grapple.injectScript(url)` | Adds a `<script src="...">` to the page. |

`q` and `qa` do not wait. If the element is rendered later, use `when`.

```js
const button = grapple.q("button[aria-label='Settings']");
const items = grapple.qa(".item");

grapple.qa(".item").forEach((el) => (el.style.opacity = "0.9"));

grapple.when(".settings-panel", (panel) => {
  panel.dataset.ready = "1";
}, { timeout: 15000 });
```

`when` is **one-shot**. It disconnects after the first match. For persistent
styling or hiding, use `css`:

```js
grapple.css(`
  .nag-banner { display: none !important; }
`);
```

`when` also accepts a function:

```js
grapple.when(
  () => document.querySelector(".ready"),
  (element) => grapple.log("ready", element)
);
```

Supported options:

| Option | Meaning |
| --- | --- |
| `timeout` | Milliseconds before giving up. `0` means wait indefinitely. |
| `onTimeout` | Function called when `timeout` expires without a match. |

### Shared storage and cross-page events

`grapple.storage` is a per-app key/value store. It is available in every page,
survives reloads and app restarts, and is not tied to a page origin. Values are
JSON-serializable.

```js
await grapple.storage.set("compact-sidebar", true);
const compact = await grapple.storage.get("compact-sidebar");
await grapple.storage.remove("compact-sidebar");

const keys = await grapple.storage.keys();
await grapple.storage.clear();
```

`grapple.bus` sends a named event to every page of the same app. This is useful
when a settings window should update the main window.

```js
const off = grapple.bus.on("refresh", (value) => {
  console.log("another page asked for a refresh", value);
});

grapple.bus.emit("refresh", { reason: "settings" });
off(); // unsubscribe
```

Both APIs fall back to `localStorage` when the host bridge is unavailable (for
example in tests). In a real app the host-backed store is used.

---

## DevTools and logging

```js
grapple.devtools();   // opens DevTools for the current page
grapple.log("hello"); // writes to the page console
const errors = grapple.errors(); // errors captured in this page
```

`grapple.log` calls `console.log`. It appears in the Grapple per-app log only
when **Log page console messages** is enabled in App settings.

Scripts are plain page scripts - use `require`/`grapple.require` for modules. They
run in the page's own JavaScript world, so the app's globals, React fibers, and Vue
instances are reachable. The framework helpers are documented in
[React and Vue helpers](frameworks.md). Errors thrown by scripts are collected per
page, written to the app log, and shown in **Scripts & pages** next to the file.

## Hot reload

Saving a script reloads it in every injected page. `grapple.onCleanup(fn)` registers
work that runs before the old script generation is replaced:

```js
grapple.onCleanup(() => {
  // remove listeners, observers, intervals, ...
});
```

`grapple.css` styles are intentionally left in place during hot reload so
persistent hiding does not flicker.
