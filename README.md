# Grapple

**Run your own JavaScript inside desktop apps — without editing or patching them.**

Grapple is a small Windows tool for apps that embed Chromium. Set up an app once,
add a `.js` file, and your script loads every time you start that app normally.

Works with:

- **Electron** — Discord, VS Code, Slack, Obsidian, Signal, …
- **WebView2 / Tauri** — Modrinth App and many modern desktop apps
- **CEF / NW.js** — apps built on Chromium Embedded Framework
- **Qt WebEngine** — experimental, but detected automatically

Think of it as a userscript manager for desktop apps.

---

## Tested software

The following desktop apps have been tested with Grapple:

| App | Runtime | Notes |
| --- | --- | --- |
| **Discord** | Electron | Page injection and DevTools |
| **Epic Games Launcher** | WebView2 / Tauri | Page injection and DevTools |
| **GOG Galaxy** | Qt WebEngine | Page injection and DevTools |
| **Modrinth App** | WebView2 / Tauri | Page injection and DevTools |
| **NVIDIA App** | CEF | Page injection and DevTools |
| **Steam** | CEF | Page injection, DevTools, and normal startup |
| **Ubisoft Connect** | CEF | Page injection and DevTools |
| **Visual Studio Code** | Electron | Page injection and DevTools |

Other apps that use the same runtimes should work too. If an app has a separate
launcher and browser/UI executable, add the executable that contains the web page.

---

## What you get

- **No launcher** — keep using desktop shortcuts, the Start menu, the taskbar, or the updater.
- **No app patching** — app binaries stay untouched.
- **Scripts run at the right time** — before page scripts, after the DOM is ready, after load, and on SPA route changes.
- **React and Vue access** — inspect components, props, state, event listeners, and patch methods, including production builds.
- **Hot reload** — save a script and it is applied to the running app.
- **DevTools** — press **F12** inside the app, or use the app card.
- **No Node.js, daemon, or extra console window.** One hidden host per running app.
- **Script manager** - enable or disable each script, read its metadata, and see the last error without leaving the app.
- **Pages and logs** - see every live page, open the right DevTools target, reload one page, reload everything, and read the app log.
- **Safe mode** - temporarily run the runtime with no user scripts, so a bad script cannot keep an app broken.
- **Shared state** - `grapple.storage` survives reloads and is shared by every page in the app; `grapple.bus` sends events between pages.
- **Backups** - export/import apps, scripts, and shared storage as one zip; removing an app keeps a timestamped backup.

---

## Quick start

1. Run **`Grapple.exe`**.
2. Click **+ Add app** and choose the app's `.exe`:
   - Discord: `%LOCALAPPDATA%\Discord\Discord.exe`
   - VS Code: `%LOCALAPPDATA%\Programs\Microsoft VS Code\Code.exe`
   - Modrinth: `%LOCALAPPDATA%\Modrinth App\Modrinth App.exe`
   - Steam: `...\Steam\bin\cef\cef.win64\steamwebhelper.exe`
   - Ubisoft Connect: `...\Ubisoft\Ubisoft Game Launcher\upc.exe`

   If an app has a small launcher plus a separate browser/UI executable, choose the
   browser/UI executable. The launcher usually does not contain the web page.
3. Pick an attachment method. Grapple recommends one and explains the trade-off.
4. Open the app card menu, choose **Open scripts folder**, and add a `.js` file.
5. If the app is already running, restart it once. After that, start it normally.
6. Press **F12** inside the app to check that injection is working.

The app card shows whether Grapple is connected and how many pages are injected.

---

## How it works

Most modern desktop apps embed Chromium. Chromium already contains a local DevTools
endpoint; Grapple turns it on and connects to it.

```
App starts
   ↓
Grapple enables Chromium's local DevTools port
   ↓
A hidden Grapple host connects to 127.0.0.1
   ↓
Your scripts are injected into every matching page
```

The Grapple window does **not** need to stay open. The hidden host starts with the
app, handles injection, hot reload, and F12, and exits when the app exits.

To enable the port, Grapple uses one of two attachment methods.

### Launch hook — recommended

Windows runs a tiny Grapple hook before the app starts. The hook enables the
DevTools port, starts the hidden host, and then gets out of the way.

- Works for every launch route: shortcuts, taskbar, file association, updater.
- Survives app updates.
- Needs **one administrator prompt** when installing or removing it.
- Uses the Windows `Image File Execution Options` registry key.

### DLL shim — no administrator permission

A small proxy DLL (for example `version.dll`) is placed next to the app's real
executable. Windows loads it automatically, and it enables the DevTools port.

- No administrator permission.
- No app files are patched: one extra DLL plus a small `.ini`.
- The app folder must be writable by your user.
- A large app update can replace the app folder and remove the shim. Open Grapple
  once after the update and it repairs the shim automatically.

You can switch methods at any time from the app card. Your scripts are never touched.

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

Choose another folder per app in **App settings → Scripts folder**. Every `.js`, `.cjs`, `.mjs`, and `.css` file in the folder and its subfolders is
loaded. JavaScript runs in order (`@order`), can be limited to URLs (`@match` /
`@exclude`), and can choose when it starts (`@run-at`). CSS is injected as a style
element with the same URL filtering. Saving a file hot-reloads the app.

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

Each injected page gets a global helper called **`grapple`**.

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

### React

```js
const stop = grapple.react.onCommit((root) => {
  // after every React render commit; returns an unsubscribe function
});

const roots = grapple.react.roots();                    // all live roots
const [sidebar] = grapple.react.find("Sidebar");        // substring match
const first = grapple.react.findOne("Sidebar");         // first or null
const same = grapple.react.find((fiber) => fiber.key === "sidebar");

console.log(grapple.react.propsOf(sidebar));
console.log(grapple.react.stateOf(sidebar));            // readable hook values
console.log(grapple.react.hooks(sidebar));              // index, type, value, dispatch
console.log(grapple.react.children(sidebar));           // direct child fibers
console.log(grapple.react.path(sidebar));               // "App > Layout > Sidebar"
console.log(grapple.react.describe(sidebar));

// The component behind a DOM node, including a child element inside it.
const fiber = grapple.react.fiberOf(document.querySelector("button"));
console.log(grapple.react.componentName(fiber));
```

`fiberOf` walks up the DOM until it finds a React fiber, so passing an inner
element works. `find` matches a case-insensitive substring of the component name;
use a function for exact or production-safe predicates. `stateOf` returns the
hooks as readable `{ index, type, value }` records instead of React's internal
linked list; `hooks` also exposes a `dispatch` function for state hooks.

### Vue 3

`grapple.vue` is a live view into every Vue 3 app on the page. It reads Vue’s
component instances and vnodes directly, so it does not need Vue DevTools and
does not depend on component names. That makes it usable in production builds,
where `__name` and `__file` are often stripped.

```js
const vm = grapple.vue.componentOf(document.querySelector("#app"));
const root = grapple.vue.root();
```

A **component instance** (`vm`) is the object Vue keeps for a mounted component.
A **vnode** is Vue’s virtual DOM node. Helpers that take a node also accept a CSS
selector string.

#### Matchers

`find`, `findOne`, `closest`, and `up` accept a matcher.

| Matcher | Matches |
| --- | --- |
| `undefined`, `null`, or `""` | Every component. |
| String | Case-insensitive substring of `name(vm)` or `vm.type.__file`. |
| Function | `(vm) => boolean`; any truthy value matches. |

With no matcher, `find()` returns every component and `findOne()` returns the
first one found (usually the root). With no matcher, `closest(node)` returns the
component that owns `node`, and `up(vm)` returns the immediate parent.

#### Apps and roots

| Helper | Returns |
| --- | --- |
| `grapple.vue.apps()` | Every discovered Vue app object (`__vue_app__` / `__vue`). |
| `grapple.vue.app()` | The first app object, or `null`. |
| `grapple.vue.roots()` | Root component instances for every app. |
| `grapple.vue.root()` | The first root component, or `null`. |
| `grapple.vue.componentOf(node)` | The innermost component that owns a DOM node, or `null`. |
| `grapple.vue.closest(node, matcher?)` | The component at `node`, or its nearest matching ancestor. |
| `grapple.vue.up(vm, matcher?)` | The nearest matching parent; with no matcher, the immediate parent. |
| `grapple.vue.chain(vm)` | `[vm, parent, grandparent, ...]`, nearest first. |
| `grapple.vue.path(vm)` | `"Root > Parent > Current"`, root first. |
| `grapple.vue.name(vm)` | Display name, file name, scope name, or `Anonymous#uid`. |

`app()` returns Vue’s application object. `root()` returns the **component
instance** mounted as that app’s root. Use `root()` for component helpers.

`componentOf` first checks `__vueParentComponent` / `__vue` on the node and its
ancestors, then walks each app’s component tree. It accepts an element or a
selector. It returns `null` when the node is not inside a Vue app.

`name(vm)` uses `type.__name`, `type.name`, or `type.displayName`; then the
basename of `type.__file`; then a `data-v-*` scope ID as `Scope ...`; and finally
`Anonymous#<uid>`. In production, `Anonymous#...` is common.

#### Traversal and search

| Helper | Returns |
| --- | --- |
| `grapple.vue.components(vm?)` | All components under `vm`, or under every root when omitted. Includes `vm` itself. |
| `grapple.vue.children(vm)` | Direct child components of `vm`. |
| `grapple.vue.find(matcher?)` | Every matching component under every root, as an array. |
| `grapple.vue.findOne(matcher?)` | The first match, or `null`. |

`children` follows fragments and Suspense branches and returns component
instances only, not every DOM node. `find` scans the component tree, not the DOM,
so it can be expensive in large apps. Cache the result if you call it often.

```js
const buttons = grapple.vue.find((vm) => {
  const props = vm.vnode && vm.vnode.props;
  return props && typeof props["onUpdate:modelValue"] === "function";
});
```

#### Props, state, methods, and listeners

| Helper | Returns |
| --- | --- |
| `grapple.vue.props(vm)` | The component’s current props object. |
| `grapple.vue.state(vm)` | Setup state plus `data`, excluding `_` keys and functions. |
| `grapple.vue.methods(vm)` | A map of methods from `setupState`, `ctx`, `exposed`, and `type.methods`. |
| `grapple.vue.listeners(target)` | A map of event name to an array of listener functions. |

`state` merges `vm.setupState` and `vm.data`; `data` wins if both define the same
key. Values are current values, so refs are already unwrapped. The returned
object is a new plain object: changing `state.theme` does not change the
component. Nested objects and arrays are still live reactive values.

`methods` checks `setupState`, `ctx`, `exposed`, and `type.methods`, in that
order, and keeps the first function for each name. Keys starting with `_` or `$`
are skipped.

`listeners` accepts a DOM node, selector, component instance, or vnode. It
combines Vue’s DOM invoker map (`_vei`) with vnode event props and returns names
such as `"click"` and `"update:modelValue"`. Values are arrays, and the same
function is not added twice. Native listeners added with `addEventListener` are
not included.

```js
const listeners = grapple.vue.listeners(button);
// { click: [fn], "update:modelValue": [fn] }
```

#### Reading and changing values

| Helper | Behavior |
| --- | --- |
| `grapple.vue.get(vm, path)` | Reads a dot path; returns `undefined` when missing. |
| `grapple.vue.set(vm, path, value)` | Writes a dot path and returns `value`. |
| `grapple.vue.watch(vm, source, callback, options?)` | Watches a dot path or getter; returns Vue’s stop handle. |
| `grapple.vue.nextTick(vm)` | Returns a Promise for the next Vue update. |

`get` checks the component proxy first, then `setupState`, `data`, `props`, and
`ctx`. A nested path uses normal property access after the first segment:

```js
grapple.vue.get(vm, "theme");          // setupState.theme or data.theme
grapple.vue.get(vm, "user.profile");   // nested property
```

`set` writes the final property for a nested path. For a direct key it checks
`setupState`, `data`, the proxy, `ctx`, then `props`. Writing through a reactive
target updates the component. Prefer changing component state over writing props
directly; Vue may warn when a parent owns the prop.

`watch` accepts a dot path or a getter and forwards `options` to `$watch`
(`deep`, `immediate`, and so on). It requires the component proxy (or `ctx`) to
expose `$watch`, and throws if it does not.

```js
const stop = grapple.vue.watch(vm, "theme", (value, oldValue) => {
  grapple.log("theme changed", oldValue, "->", value);
});

grapple.onCleanup(stop);
```

`nextTick` uses `vm.proxy.$nextTick()` when available and otherwise resolves a
Promise. It always returns a Promise, so await it:

```js
grapple.vue.set(vm, "theme", "dark");
await grapple.vue.nextTick(vm);
```

#### Hooking functions and listeners

`hook` wraps a function in place, like a prefix/postfix patch:

```js
const undo = grapple.vue.hook(vm.setupState, "setTheme", {
  before(args) {
    grapple.log("before setTheme", args[0]);
    // mutate args, or return false to skip the original
  },
  after(result, args) {
    grapple.log("after setTheme", result);
    // return a value to replace the original result
  },
  error(error, args) {
    grapple.log("setTheme threw", error);
  },
});
```

The hook object supports:

| Hook | Called as | Meaning |
| --- | --- | --- |
| `before` | `before(args)` | Runs before the original; `this` is the call receiver. Return `false` to skip it. |
| `after` | `after(result, args)` | Runs after the original; `this` is the call receiver. A non-`undefined` return replaces the result. |
| `error` | `error(error, args)` | Runs when the original throws; `this` is the call receiver. The error is re-thrown. |

A bare function is treated as `{ after: fn }`. `args` is a real array, so you can
change it before the original runs. Async results are supported: `after` runs
after the Promise resolves and can replace the resolved value.

`hook` returns an undo function. It restores the original only if the method is
still the wrapped version. `hookMethod` finds the function for you:

```js
const undo = grapple.vue.hookMethod(vm, "setTheme", {
  before(args) {
    grapple.log("theme", args[0]);
  },
});

grapple.onCleanup(undo);
```

| Helper | Use |
| --- | --- |
| `grapple.vue.hook(target, name, hooks)` | Wrap `target[name]` directly. |
| `grapple.vue.hookMethod(vm, name, hooks)` | Find a named method on the component first. |
| `grapple.vue.hookProp(target, prop, hooks)` | Wrap an exact vnode prop such as `onUpdate:modelValue`. |
| `grapple.vue.hookEvent(target, event, hooks)` | Normalize an event name, then wrap its Vue listener. |
| `grapple.vue.ownerOf(node, event)` | Find the component that receives a listener for `event`. |

`hookMethod` searches `setupState`, `ctx`, `exposed`, `data`, `type.methods`, and
finally the component proxy. It throws if the name is not a function.

`hookProp` expects the exact vnode prop name. It searches the target vnode, then
the vnode path from the node upward. It accepts a component instance, vnode, DOM
node, or selector. It throws when no function or function array exists for that
prop.

`hookEvent` accepts either `"click"` or `"onClick"`, and either
`"update:modelValue"` or `"onUpdate:modelValue"`. It first checks Vue’s DOM
invoker map (`_vei`), then falls back to `hookProp`. A native DOM listener that
Vue did not install will not be found; use `addEventListener` for those.

All hook helpers return an undo function. Vnode hooks (`hookProp` / `hookEvent`)
apply to the current vnode and may be replaced when Vue re-renders. Method hooks
are more durable; they remain until the component is replaced or the undo runs.
Grapple does not automatically undo hooks on hot reload, so register the undo:

```js
grapple.onCleanup(() => {
  undo();
  stop();
});
```

For a theme button that emits `update:modelValue`, this is usually enough:

```js
const button = document.querySelector("button.preview-radio");
const owner = grapple.vue.ownerOf(button, "update:modelValue");

if (owner) {
  const undo = grapple.vue.hookProp(owner, "onUpdate:modelValue", {
    before(args) {
      grapple.log("theme requested:", args[0]);
    },
  });

  grapple.onCleanup(undo);
}
```

#### Vnodes and inspection

| Helper | Returns |
| --- | --- |
| `grapple.vue.vnodeOf(node)` | The deepest vnode for a DOM node, or `null`. |
| `grapple.vue.vnodePath(node)` | The vnode path from the root component’s subtree to the node, or `[]`. |
| `grapple.vue.describe(vm)` | A plain summary object for one component. |
| `grapple.vue.inspect(target)` | Logs the component chain with `console.table` and returns the component. |

`vnodeOf` / `vnodePath` accept a DOM node or selector. The path includes
component wrapper vnodes and element vnodes. `vnodeOf` is the last entry.

`describe(vm)` returns:

```js
{
  uid, name, path,
  props: ["..."],      // keys only
  state: ["..."],      // keys only
  methods: ["..."],    // keys only
  listeners: ["..."],  // keys only
  parent: "Name" | null
}
```

`inspect(target)` accepts a component instance or a DOM node/selector. It prints
the chain from root to component, then logs the component itself. It returns the
component. If nothing is found it logs `[vue] no component found` and returns
`null`.

```js
grapple.vue.inspect(document.querySelector("button.preview-radio"));
grapple.vue.inspect(grapple.vue.findOne("App"));
```

#### Router, stores, globals, and provide/inject

| Helper | Returns |
| --- | --- |
| `grapple.vue.router(vm)` | `$router` from global properties or the component proxy, or `null`. |
| `grapple.vue.store(vm)` | Vuex `$store`, or `null`. |
| `grapple.vue.pinia(vm)` | `$pinia`, or `null`. |
| `grapple.vue.global(vm)` | `app.config.globalProperties`, or `{}`. |
| `grapple.vue.provides(vm)` | The component’s provide map, falling back to the app context’s map. |
| `grapple.vue.inject(vm, key)` | Resolves a provided value by key or symbol description. |

`provides` returns the component’s map, which inherits from its parents. String
lookups in `inject` therefore resolve through that chain. For symbols, `inject`
also accepts a string that matches the `description` of an own symbol.

```js
const router = grapple.vue.router(grapple.vue.root());
if (router) router.push("/settings/appearance");

const theme = grapple.vue.inject(vm, "theme");
```

#### Production builds and limitations

- Component names are often removed. Prefer predicates that inspect `vnode`,
  `props`, `state`, or `listeners` rather than `find("ComponentName")`.
- `find` string matching checks `name(vm)` and `vm.type.__file`. If both are
  stripped, use a function matcher.
- `state` and `methods` are key/value views, not reactive wrappers. Use `get` /
  `set` or the original component state for writes.
- `listeners` shows Vue-managed listeners and vnode event props, not every native
  listener.
- `hookProp` / `hookEvent` are tied to the current vnode and can disappear after a
  re-render. `hookMethod` is the durable choice for named functions.
- Hooks are not removed automatically on hot reload. Keep the returned undo
  function and call it from `grapple.onCleanup`.
- Discovery depends on Vue’s normal app markers. Components inside iframes need
  Grapple scripts in that iframe; shadow roots are not traversed by the app scan.
- `find` walks the full component tree. Cache results when polling or running on
  every render.

### DevTools and logging

```js
grapple.devtools();   // opens DevTools for the current page
grapple.log("hello"); // writes to the page console
const errors = grapple.errors(); // errors captured in this page
```

`grapple.log` calls `console.log`. It appears in the Grapple per-app log only
when **Log page console messages** is enabled in App settings.

Scripts are plain page scripts - use `require`/`grapple.require` for modules. They
run in the page's own JavaScript world, so the app's globals, React fibers, and Vue
instances are reachable. Errors thrown by scripts are collected per page, written to
the app log, and shown in **Scripts & pages** next to the file.

### Hot reload

Saving a script reloads it in every injected page. `grapple.onCleanup(fn)` registers
work that runs before the old script generation is replaced:

```js
grapple.onCleanup(() => {
  // remove listeners, observers, intervals, ...
});
```

`grapple.css` styles are intentionally left in place during hot reload so
persistent hiding does not flicker.

---

## App settings

Open the menu on an app card and choose **App settings**.

| Setting | Meaning |
| --- | --- |
| Scripts folder | Where this app's scripts and styles live. Defaults to LocalAppData. |
| Group | Optional label for filtering and grouping the app list. |
| Run on these pages | URL patterns (one per line, `*` matches anything) |
| Skip these pages | URL patterns to ignore (ads, updater windows, …) |
| F12 opens DevTools | Bind F12 inside the page |
| Log page console messages | Copy `console.*` from the page into the app log |
| Reload the page when a script file changes | Hot reload by reloading when needed |
| Reload the page once after attaching | Guarantees document-start at the cost of one reload |

Script toggles and safe mode apply to an already running app. URL filters are read
by the page bootstrap, so they apply on the next reload or app launch. **Open config
file** shows the raw JSON.

The app card menu also has:

- **Scripts & pages** - script checkboxes, metadata, last errors, live pages, DevTools target selection, per-page reload, and the log viewer.
- **Safe mode** - run the runtime but skip every user script.
- **View log in Grapple** - open the per-app log viewer; **Open log file** opens it in the default editor.
- **Pause injection** - keep the method installed, but launch the app untouched next time.
- **Uninstall injection** - remove the shim or launch hook; scripts stay.
- **Remove app** - remove the app from Grapple, optionally deleting its scripts. A timestamped backup is written first.
- **Change attachment method** - switch between DLL shim and launch hook.
- **Locate app executable** - appears when the configured `.exe` no longer exists.

The main window also has a search box, a group filter, **Import**, and **Export**.
Export writes one `.grapple.zip` with profiles, scripts, and shared storage. Import
merges it back and keeps existing profiles when names or paths already exist.

---

## WebView2 apps with separate windows

Some WebView2 apps use more than one webview. Modrinth App, for example, shows its
main UI in one webview and an ad in a separate native child window. The ad page is
a separate DevTools target with a URL such as:

```
https://modrinth.com/wrapper/app-ads
```

Hiding or clearing the ad page's DOM is not enough: the native WebView2 window still
sits above the app and can keep capturing clicks. Close the webview from inside that
page instead:

```js
if (location.pathname.startsWith("/wrapper/")) {
  window.close();
}
```

New profiles match every URL scheme and `about:blank?*` helper pages, so the
wrapper URL is covered automatically. If you narrowed **Run on these pages**, add
the wrapper pattern:

```json
"match": [
  "http://tauri.localhost/*",
  "https://tauri.localhost/*",
  "https://modrinth.com/wrapper/*"
]
```

A complete Modrinth example:

```js
const nagSelector = "a[href='https://modrinth.plus?app']";

grapple.css(`${nagSelector} { display: none !important; }`);

grapple.when(nagSelector, (element) => {
  element.remove();
});

// The ad webview is a separate native window; closing the page removes it.
if (location.pathname.startsWith("/wrapper/")) {
  window.close();
}
```

Do not launch Modrinth as administrator. WebView2 ignores
`WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS` when its host process runs elevated.

---

## Data and command line

Grapple stores its data here:

```
%LOCALAPPDATA%\Grapple\
  grapple.log                 global log
  apps\
    discord\
      config.json                detection result, method, filters, options
      state.json                 current port, pages, injection state, script errors
      grapple.log                per-app log
      storage.json               shared grapple.storage values
      command.json               temporary UI -> host commands
      hook.ini                   launch-hook settings
  scripts\
    discord\                   this app's scripts (default)
  templates\                   optional defaults for new scripts/README
  backups\                     timestamped backups made before removal
```

The whole tree can be moved with `--data-dir <folder>` or kept next to the exe with
`--portable`. Portable mode writes to `GrappleData\` beside `Grapple.exe`; it is
useful on a USB drive or a machine where LocalAppData is managed. A tiny
`Grapple.data` marker beside the exe remembers the folder so the hidden host uses
the same data; delete the marker to return to the default folder.

The exe can also be used from scripts:

| Command | Meaning |
| --- | --- |
| `Grapple.exe` | Open the main window |
| `Grapple.exe --devtools <app>` | Open DevTools for a running app |
| `Grapple.exe --add <path-to-exe>` | Register an app |
| `Grapple.exe --remove <app>` | Uninstall injection, back up, and remove the app (scripts stay) |
| `Grapple.exe --install-shim <app>` | Install/repair the DLL shim |
| `Grapple.exe --uninstall-shim <app>` | Remove the DLL shim |
| `Grapple.exe --install-hook <app>` | Install the launch hook (UAC) |
| `Grapple.exe --uninstall-hook <app>` | Remove the launch hook (UAC) |
| `Grapple.exe --version` | Show the Grapple version |
| `Grapple.exe --diagnose` | Write a diagnostics report and select it in Explorer |
| `Grapple.exe --portable` | Store data in `GrappleData\` next to the exe |
| `Grapple.exe --data-dir <folder>` | Use a custom data folder |
| `Grapple.exe --help` | Show this list |

`<app>` is the short name shown in the data folder, for example `discord` or
`modrinth-app`.

`--host <app> --port <port>` is used internally by the shim and hook; you normally
do not call it yourself.

---

## Troubleshooting

**The app starts but nothing is injected.**

Start it once after installing injection. If it was already running, use **Restart**
on the app card (or close and reopen it). Check the app card status and the per-app log.

**After an app update, injection stopped (DLL shim).**

Open `Grapple.exe` once. It detects the new app version folder and repairs the shim.
You can also use **Repair injection** if it is shown.

**A bad script broke the app UI.**

Open the app card menu and enable **Safe mode**, or choose **Scripts & pages** and
disable the script. Safe mode reloads the runtime without running any user script;
you can then fix the file and turn safe mode off. The manager shows the last error
for each script and the app log records it.

**The first page misses `grapple.early`.**

Chromium can create its first window almost as fast as the debugging port opens.
Turn on **Reload the page once after attaching** for a guaranteed document-start
(one reload).

**DevTools is empty or F12 does nothing.**

Check that **F12 opens DevTools** is enabled in App settings. The DevTools window is
a separate Edge window; it reconnects when you reopen it.

**A WebView2 app does not inject.**

Make sure it really uses WebView2 (Tauri v2, not an older WebView1 app). Try the
launch hook method, and check the per-app log. Do not run the app as administrator.

**A CEF or NW.js app does not inject.**

First make sure the selected `.exe` is the browser/UI process, not a small launcher.
Some CEF apps disable command-line configuration internally
(`command_line_args_disabled`) or build their own switch list. Grapple also passes
the Ubisoft dev-UI switch and checks CEF's default port (9222) as a fallback, which
covers apps such as Ubisoft Connect that ignore `--remote-debugging-port`. Try the
DLL shim, and check the per-app log. NW.js apps normally accept the standard
Chromium switch.

**A Qt WebEngine app does not inject.**

Qt support is experimental. Qt 5.6+ reads `QTWEBENGINE_REMOTE_DEBUGGING`, but an app
can set the variable itself or replace Qt's environment handling. Try the DLL shim;
if the app still does not open a DevTools port, its engine needs a different
attachment strategy.

**A separate WebView2 ad or popup does not close.**

Add its URL to **Run on these pages**. If hiding its contents leaves a native window
over the app, call `window.close()` inside the page instead of only clearing the DOM.

**Windows shows a UAC prompt when installing/removing the launch hook.**

That is expected: the hook lives in a machine-wide registry key. Cancel the prompt
to leave the current method unchanged.

**Windows SmartScreen warns about the exe.**

The exe is not code-signed. Choose **More info → Run anyway**.

Logs are in `%LOCALAPPDATA%\Grapple\grapple.log` and in each app's folder. The app
card menu has **Open log file**.

---

## Technical details

### Engine detection

Grapple inspects the app folder and picks the engine automatically:

- **Electron** — an `app.asar` or Electron resources folder. The runtime folder may
  use any name, so every direct child folder is checked.
- **CEF / NW.js** — `libcef.dll`, `nw.dll`, or `package.nw`.
- **Qt WebEngine** — `Qt5WebEngineCore.dll` or `Qt6WebEngineCore.dll`.
- **WebView2** — `WebView2Loader.dll`, the managed WebView2 assembly, a filename
  containing `webview2`, or WebView2 names embedded in a single-file executable.
- Unknown apps fall back to WebView2 with an unverified warning.

Some folders contain both CEF and Qt WebEngine. GOG Galaxy, for example, uses Qt
WebEngine for its main window and CEF only for a separate notification renderer.
When both runtimes are present, Grapple reads the selected executable's PE import
table and uses the runtime that executable actually loads. Folder markers remain the
fallback for packed or unusual executables.

### DevTools flags

Every supported engine uses a local Chromium DevTools endpoint, but the switch is
passed differently:

| Engine | How the port is enabled |
| --- | --- |
| Electron, NW.js | `--remote-debugging-port=<port>` on the command line |
| CEF | `--remote-debugging-port=<port>`, `-upc_enable_dev_ui_tools`, with port 9222 as fallback |
| WebView2 | `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS` and `--edge-webview-switches` |
| Qt WebEngine | `QTWEBENGINE_REMOTE_DEBUGGING` + `QTWEBENGINE_CHROMIUM_FLAGS` |

`--remote-allow-origins=*` is added where needed. If the app already specifies a
debugging port, Grapple reuses it instead of starting a host on the wrong port.

CEF normally accepts `--remote-debugging-port`. Grapple passes the Ubisoft dev-UI
switch too, and the host checks CEF's default port 9222 as a fallback, because a few
CEF apps build their own switch list and only open that fixed port. The fallback is
enabled only when 9222 was free before launch, so it cannot attach to another app.
Unknown switches are ignored by other CEF apps.

Some CEF wrappers (for example, NVIDIA App) store their switches in a per-user
JSON file instead of forwarding the command line. Grapple looks for the usual
`%LOCALAPPDATA%\<vendor>\<product>\overrides.json` layout, writes the `.Grapple`
sibling file for the renamed executable, and restores it when the app exits. The
switch prefix is inferred from existing entries (`nv-foo` becomes
`nv-remote-debugging-port`), so the same mechanism applies to other wrappers with
the same layout.

WebView2 normally reads `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`, but some hosts set
`AdditionalBrowserArguments` themselves and ignore the environment. Grapple also
appends an `--edge-webview-switches` value containing
`--remote-debugging-port=<port> --remote-allow-origins=*` to the launcher command
line. Existing switch values are preserved and extended, so both kinds of WebView2
hosts are covered.

### The hidden host

The host is a second mode of `Grapple.exe`:

```
Grapple.exe --host <app> --port <port> [--fallback-port <port>]
```

For Electron, WebView2, and Qt WebEngine it connects to
`http://127.0.0.1:<port>/json/version`, enables target discovery and auto-attach,
and injects the page runtime into every matching page and iframe.

CEF is handled differently. The host polls `/json/list` over HTTP and opens one
page WebSocket per matching target. This avoids CEF's startup trap: a browser-level
CDP client connected while the first window is being created can leave Steam or
Ubisoft Connect without a usable frame target. Page WebSockets do not have that
problem, and they avoid the "debugger paused on another tab" infobar Steam can show
when a browser-level target session is held open. Hidden CEF helper pages without a
title and CEF's `SharedJSContext` are skipped.

The host also handles hot reload, F12, page filters, state files, and reconnects if
the app replaces its window. A mutex keyed by app and port prevents duplicate hosts
when a launcher starts more than one browser-like process.

New profiles match `*://*` (any URL scheme, including `uplay://` and custom app
schemes) and `about:blank?*`. The latter is required because Steam's main CEF window
stays at `about:blank?createflags=...` even after its UI has loaded. Older profiles
with only `http://*`, `https://*`, and `file://*` are upgraded automatically.

External DevTools for CEF and Qt WebEngine go through a small local WebSocket relay.
It offers no WebSocket extensions, which makes the Chrome DevTools frontend work
with CEF's `permessage-deflate` negotiation. Electron and WebView2 use the regular
direct DevTools URL.

### Launch hook (IFEO)

The hook is installed under:

```
HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\<app>.exe
```

The existing `Debugger` value is saved and restored on removal. Windows starts the
tiny `Grapple.Hook.exe` before the app, and the hook starts the real app with the
DevTools flags and the hidden host.

Chromium helper processes can share the app's executable name. Wrapping those
helpers would break inherited IPC handles, so Grapple starts them from a hardlink:

- **Electron** — the main process and all helper processes use `<app>.Grapple.exe`.
  Newer Electron versions reject a renderer whose executable path does not match the
  main process, so redirecting only the helpers is not enough.
- **CEF** — the browser itself runs as `<app>.Grapple.exe`, so all sandboxed helpers
  inherit that name and bypass the hook. This is required because CEF's sandbox
  rejects helpers that were wrapped by the hook.
- **WebView2 / Qt WebEngine** — helper executables have different names and are not
  affected.

Hardlinks are the same file on disk, not copies. They are refreshed when the app
replaces its exe and removed when injection is uninstalled.

If a CEF folder is read-only, the hook creates a per-user mirror instead:

```
%LOCALAPPDATA%\Grapple\links\<app>\<version>\<exe folder>\<exe>.Grapple.exe
```

The mirror uses hardlinks for app files where possible and copies otherwise. It is
refreshed when the exe changes and removed with the hook.

CEF apps sometimes keep their web assets beside the exe folder rather than inside
it. If the exe folder has no index page but a sibling folder does, the mirror keeps
the whole app-root layout: the exe folder, the sibling web roots, and native
siblings such as DLLs, plugins, config, and data. That preserves the relative paths
the installed app already uses. This is a layout rule, not an app-name check: apps
with `www`, `ui`, or another asset folder work the same way.

Renaming the exe can hide a product config named after it (for example
`Resources\NVIDIA App.json`). The mirror exposes the same config as
`Resources\NVIDIA App.Grapple.json`, so URL, plugin, and dependency settings still
load. The renamed exe is started from the mirrored app root, matching the working
directory used by the normal shortcut.

### DLL shim

The shim is a proxy DLL placed beside the app:

```
<app folder>\version.dll        (or dwmapi.dll / winmm.dll)
<app folder>\version_orig.dll   (original Windows DLL)
<app folder>\grapple.shim.ini
```

The proxy forwards every original export. In `DllMain` it patches the command line
or environment, then starts the hidden host. The shim is x64-only; 32-bit apps use
the launch hook. Electron helper processes are skipped because they already inherit
the browser environment.

### Security and scope

- No app file is patched or replaced. The shim adds proxy DLLs; the launch hook may
  add one hardlink or use a per-user mirror.
- The debugging port listens on `127.0.0.1` only, and only while the app runs.
- Only the page/renderer side is injected, not the app's native main process.
- The app is never started twice by Grapple.
- Any local process can connect to the debugging port while the app runs. This is
  how CDP works.

---

## Known limits

- CEF apps must expose a DevTools port. Most accept the standard switch; wrappers
  that store switches in a per-user JSON file are handled when that file follows the
  usual `<vendor>\<product>` layout. Apps with a different configuration format may
  not be injectable.
- With the launch hook, a CEF browser runs as `<app>.Grapple.exe`. An app that derives
  its user-data folder or single-instance name from its executable file name can use
  a separate profile or allow a second instance. Use the DLL shim when that matters.
- Qt WebEngine support is experimental.
- Sciter, Flutter, Unity/Unreal, and other non-Chromium UI engines are not supported.
- Scripts use CommonJS-style `require`; native ES module `import` statements are not
  supported inside the injected script itself.
- The DLL shim is x64-only. On 32-bit apps, use the launch hook.
- Windows 10/11, x64.
- IFEO is machine-wide per executable name. Two apps with the same exe file name
  cannot use different Grapple hook settings at the same time.

---

## Build from source

Requires:

- **.NET 10 SDK**
- **Rust** (`rustc`)
- **MinGW-W64 GCC** (`gcc`)
- **Python 3**

Then run:

```powershell
.\build.ps1
```

The script builds the Rust launch hook, compiles the three proxy DLLs, embeds
everything into the .NET app, and publishes:

```
dist\Grapple.exe
```

The result is one self-contained exe (no .NET runtime needed on the target machine).
The page runtime is embedded from `Runtime\page-runtime.js`.
