# Grapple

**Run your own JavaScript inside compiled desktop apps — without editing the app.**

Works with:

- **Electron apps** — Discord, VS Code, Slack, Obsidian, Signal, …
- **Tauri / WebView2 apps** — Modrinth App and many modern desktop apps
- **CEF / NW.js apps** — apps built on Chromium Embedded Framework
- **Qt WebEngine apps** — experimental; uses Qt's own debugging environment variables

Grapple detects the engine from the app folder and chooses the matching launch
flags automatically.

Set up an app once. After that, start it normally from the desktop, Start menu,
taskbar, or its updater. Your scripts load every time. The Grapple window does
not need to stay open.

---

## What you get

- **Persistent injection** — no launcher, no special shortcut.
- **Your code at the right moment** — document-start, DOM ready, load, and SPA route changes.
- **React and Vue access** — components, props, state, renders, including production builds.
- **Hot reload** — save a script and it is applied to the running app.
- **DevTools** — press **F12** inside the app, or use the app card.
- **Two attachment methods** — pick the one that fits the app.
- **No Node.js, daemon, console window, or app-file patching.**

---

## Quick start

1. Run **`Grapple.exe`**.
2. Click **+ Add app** and choose the app's `.exe`:
   - Discord: `%LOCALAPPDATA%\Discord\Discord.exe`
   - Modrinth: `%LOCALAPPDATA%\Modrinth App\Modrinth App.exe`
3. Choose an attachment method. Grapple recommends one and explains the trade-off.
4. Open the app card's menu and choose **Open scripts folder**, then add your `.js` files.
5. Close the app if it was already open, then start it normally.
6. Press **F12** inside the app to check that injection is working.

The **Status** line on the app card shows when the app is connected and how many
pages are injected. The hidden Grapple host starts with the app and exits with it.

---

## The two attachment methods

### DLL shim — no administrator permission

A small proxy DLL (for example `version.dll`) is placed next to the app's real
executable. Windows loads it automatically. It forwards
all original DLL exports, adds the DevTools port, and starts the hidden host.

- **No administrator permission.**
- **No app files are patched** — one extra DLL plus a small `.ini`.
- **Also works with Electron helper processes**, without adding a copy of the app exe.
- A large app update can replace the version folder and remove the shim.
  Start Grapple once after the update; it detects the new folder and repairs
  the shim automatically.
- The app folder must be writable by your user.

### Windows launch hook — recommended

Windows starts a tiny hook before the app. The hook adds the DevTools port,
starts the hidden host, and stays as a tiny waiting parent so Chromium keeps its
inherited handles.

- **Works for every launch route** — shortcuts, taskbar, file association, updater.
- **Survives app updates.** The hook uses a tiny same-folder hardlink named
  `<app>.Grapple.exe` (the same file on disk, recreated after updates). Electron
  keeps its real exe name and only starts helpers from the link. CEF starts the
  browser from the link itself so its sandboxed helpers inherit the same path
  and bypass the hook. The real app file is never patched.
- **One administrator prompt** when installing or removing (Windows registry).
- Uses the `Image File Execution Options` registry key. If another debugger is
  already configured for that exe, Grapple keeps it and restores it on removal.
- Some Electron apps launch helper copies of their own exe. Those helpers are
  sent through the hardlink as well, so they stay out of the hook. CEF's sandbox
  rejects helpers that were wrapped by the hook, which is why a CEF browser
  runs from the hardlink from the start. If the app folder is read-only (for
  example under `Program Files`), CEF uses a per-user hardlink mirror in
  `%LOCALAPPDATA%\Grapple\links\<app>` instead; no administrator rights are
  needed. If an app still misbehaves, switch to the DLL shim from the app menu.

You can switch methods at any time from the app card. Your scripts are never
touched.

---

## Where your scripts live

The default for a new app is next to the app:

```
<app folder>\grapple\scripts
```

If that folder is not writable (for example `C:\Program Files\...`), Grapple
uses:

```
%LOCALAPPDATA%\Grapple\apps\<app-name>\scripts
```

Choose another folder per app in **App settings → Scripts folder**, or use
**Use default (next to app)** to return to the default. Every `.js`, `.cjs`, and
`.mjs` file in the folder is loaded. Saving a file hot-reloads it.

---

## Writing scripts

Each page gets a global helper called **`grapple`**.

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

`grapple.early` runs before the page body may exist. Use `grapple.domReady`
when you need `document.body`, and `grapple.css` when the element is rendered
later or replaced by the framework.

### DOM helpers

| Helper | What it does |
| --- | --- |
| `grapple.q(selector, root?)` | Returns the **first** matching element, or `null`. |
| `grapple.qa(selector, root?)` | Returns **all** matches as a real array. |
| `grapple.when(target, fn, options?)` | Waits for the **first** match and calls `fn(element)` once. |
| `grapple.css(text)` | Adds a `<style>` tag. It stays active across re-renders. |
| `grapple.injectScript(url)` | Adds a `<script src="...">` to the page. |

`q` and `qa` are immediate: they do not wait. If the element is rendered later,
use `when`. Both query helpers accept an optional `root` element.

```js
const button = grapple.q("button[aria-label='Settings']");
const items = grapple.qa(".item");

grapple.qa(".item").forEach((el) => (el.style.opacity = "0.9"));

grapple.when(".settings-panel", (panel) => {
  panel.dataset.ready = "1";
}, { timeout: 15000 });
```

`when` is **one-shot**. It disconnects after the first match. If the framework
removes and recreates the element, the callback does not run again. For persistent
hiding or styling, use `css` instead:

```js
grapple.css(`
  .nag-banner { display: none !important; }
`);
```

`when` also accepts a function as its target:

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

### React

```js
grapple.react.onCommit((root) => {
  // after every React render commit
});

const roots = grapple.react.roots();              // all React roots
const [sidebar] = grapple.react.find("Sidebar");  // find by component name

console.log(grapple.react.propsOf(sidebar));
console.log(grapple.react.stateOf(sidebar));

// the component behind a DOM node
const fiber = grapple.react.fiberOf(document.querySelector("button"));
console.log(grapple.react.componentName(fiber));
```

### Vue 3

```js
const app = grapple.vue.app();          // Vue app instance
const root = grapple.vue.root();        // root component
const comp = grapple.vue.componentOf(el);
```

### DevTools and logging

```js
grapple.devtools();   // opens DevTools for the current page
grapple.log("hello"); // writes to the page console
```

`grapple.log` calls `console.log`. It appears in the Grapple per-app log only
when **Log page console messages** is enabled in App settings.

Scripts are plain page scripts — no `import`/`require`. They run in the page's
own JavaScript world, so the app's globals, React fibers, and Vue instances are
reachable.

### Hot reload

Saving a script reloads it in every injected page. `grapple.onCleanup(fn)`
registers work that runs before the old script generation is replaced:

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
| Scripts folder | Where this app's `.js` files live |
| Run on these pages | URL patterns (one per line, `*` matches anything) |
| Skip these pages | URL patterns to ignore (ads, updater windows, …) |
| F12 opens DevTools | Bind F12 inside the page |
| Log page console messages | Copy `console.*` from the page into the app log |
| Reload the page when a script file changes | Hot reload by reloading when needed |
| Reload the page once after attaching | Guarantees document-start at the cost of one reload |

Changes apply the next time the app starts. **Open config file** shows the raw JSON.

The app card menu also has:

- **Pause injection** — keep the method installed, but launch the app untouched next time.
- **Uninstall injection** — remove the shim or launch hook; scripts stay.
- **Remove app** — remove the app from Grapple, optionally deleting its scripts.
- **Change attachment method** — switch between DLL shim and launch hook.

---

## WebView2 apps with separate windows

Some WebView2 apps use more than one webview. Modrinth App, for example, shows
its main UI in one webview and an ad in a separate native child window. The ad
page is a separate DevTools target with a URL such as:

```
https://modrinth.com/wrapper/app-ads
```

Hiding or clearing the ad page's DOM is not enough: the native `WebView2`
window still sits above the app and can keep capturing clicks. Close the webview
from inside that page instead:

```js
if (location.pathname.startsWith("/wrapper/")) {
  window.close();
}
```

New WebView2 profiles run on all `http(s)` pages, so the wrapper URL is covered
automatically. If you narrowed **Run on these pages**, add the wrapper pattern
so the runtime is injected there too:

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

## Where data lives

```
%LOCALAPPDATA%\Grapple\
  grapple.log                 global log
  apps\
    discord\
      config.json                detection result, method, filters, options
      state.json                 current port, pages, injection state
      grapple.log                per-app log
      hook.ini                   launch-hook settings (launch-hook method)
      scripts\                   fallback scripts folder
```

For the **launch hook**, the hook exe is shared here:

```
%ProgramData%\Grapple\Grapple.Hook.exe
```

For the **DLL shim**, the small files live next to the app:

```
<app folder>\version.dll        (or dwmapi.dll / winmm.dll)
<app folder>\version_orig.dll   (original Windows DLL)
<app folder>\grapple.shim.ini
```

For Electron and CEF apps using the **launch hook**, a hardlink named
`<app>.Grapple.exe` sits beside the real exe. It is the same file on disk (no
extra copy) and is removed when injection is uninstalled. Electron keeps its
real exe name and starts only helper processes from the link. CEF starts the
browser itself from the link, so all of its helpers naturally use the same
path. The link is refreshed when the app replaces its exe.

If the app folder is read-only, CEF gets a per-user mirror instead:

```
%LOCALAPPDATA%\Grapple\links\<app>\<version>\<exe>.Grapple.exe
```

The mirror uses hardlinks for the app files (copies only when a hardlink is not
possible), is refreshed when the exe changes, and is removed with the hook.

The Grapple exe itself is not copied into the app folder.

---

## Command line

The window is all you need, but the exe can also be used from scripts:

| Command | Meaning |
| --- | --- |
| `Grapple.exe` | Open the main window |
| `Grapple.exe --devtools <app>` | Open DevTools for a running app |
| `Grapple.exe --add <path-to-exe>` | Register an app |
| `Grapple.exe --remove <app>` | Uninstall injection and remove the app |
| `Grapple.exe --install-shim <app>` | Install/repair the DLL shim |
| `Grapple.exe --uninstall-shim <app>` | Remove the DLL shim |
| `Grapple.exe --install-hook <app>` | Install the launch hook (UAC) |
| `Grapple.exe --uninstall-hook <app>` | Remove the launch hook (UAC) |
| `Grapple.exe --help` | Show this list |

`<app>` is the short name shown in the data folder, for example `discord` or
`modrinth-app`.

`--host <app> --port <port>` is used internally by the shim and hook; you
normally do not call it yourself.

---

## How it works

Electron, WebView2, CEF, and Qt WebEngine all run Chromium underneath, so they
can expose a local DevTools endpoint. At launch, the shim or launch hook adds
the equivalent of:

```
--remote-debugging-port=<free port>
--remote-allow-origins=*
```

Each engine receives them its own way:

- **Electron and CEF / NW.js** — appended to the app's command line.
- **WebView2** — placed in `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`.
- **Qt WebEngine** — `QTWEBENGINE_REMOTE_DEBUGGING` plus
  `QTWEBENGINE_CHROMIUM_FLAGS`.

A small hidden host connects to the endpoint and asks Chromium to run your
scripts in every page and iframe. The host also handles hot reload, F12, page
filters, and reconnects if the app replaces its window. It exits when the app
exits.

- No app file is patched or replaced. The shim adds proxy DLLs; the launch hook
  may add one `<app>.Grapple.exe` hardlink. Electron runs its real main exe and
  only helpers use the link; CEF runs the browser from the link.
- The debugging port listens on `127.0.0.1` only, and only while the app runs.
- The app is never started twice by Grapple.

---

## Troubleshooting

**The app starts but nothing is injected.**

Start it once after installing injection. If it was already running, use
**Restart** on the app card (or close and reopen it). Check the app card status and
the per-app log.

**After an app update, injection stopped (DLL shim).**

Open `Grapple.exe` once. It detects the new app version folder and repairs the
shim. You can also use **Repair injection** if it is shown.

**Discord still misbehaves with the launch hook.**

The hook normally handles Discord's helper processes by starting the real exe
through a same-folder hardlink. If a future Discord update breaks that layout,
switch Discord to the DLL shim: **Change attachment method → DLL shim**.

**The first page misses `grapple.early`.**

Chromium can create its first window almost as fast as the debugging port opens.
Turn on **Reload the page once after attaching** for a guaranteed document-start
(one reload).

**DevTools is empty or F12 does nothing.**

Check that **F12 opens DevTools** is enabled in App settings. The DevTools window
is a separate Edge window; it reconnects when you reopen it.

**A WebView2 app does not inject.**

Make sure it really uses WebView2 (Tauri v2, not an older WebView1 app). Try the
launch hook method, and check the per-app log. Do not run the app as administrator.

**A CEF or NW.js app does not inject.**

Some CEF apps disable command-line configuration internally
(`command_line_args_disabled`) or override the switch list. Try the DLL shim,
and check the per-app log. NW.js apps normally accept the standard Chromium
switch.

**A Qt WebEngine app does not inject.**

Qt support is experimental. Qt 5.6+ reads `QTWEBENGINE_REMOTE_DEBUGGING`, but an
app can set the variable itself or replace Qt's environment handling. Try the
DLL shim; if the app still does not open a DevTools port, its engine needs a
different attachment strategy.

**A separate WebView2 ad or popup does not close.**

Add its URL to **Run on these pages**. If hiding its contents leaves a native
window over the app, call `window.close()` inside the page instead of only
clearing the DOM. See the Modrinth example above.

**Windows shows a UAC prompt when installing/removing the launch hook.**

That is expected: the hook lives in a machine-wide registry key. Cancel the
prompt to leave the current method unchanged.

**Windows SmartScreen warns about the exe.**

The exe is not code-signed. Choose **More info → Run anyway**.

Logs are in `%LOCALAPPDATA%\Grapple\grapple.log` and in each app's folder.
The app card menu has **Open log file**.

---

## Known limits

- Only the **page/renderer** side is injected, not the app's native main process.
- CEF apps must allow the standard `remote-debugging-port` switch. Apps that
  hard-code their CefSettings or disable command-line arguments need a shim or
  may not be injectable.
- With the launch hook, a CEF browser runs as `<app>.Grapple.exe`. An app that
  derives its user-data folder or single-instance name from its executable file
  name can therefore use a separate profile or allow a second instance. Use the
  DLL shim when that matters.
- Qt WebEngine support is experimental.
- Sciter, Flutter, Unity/Unreal, and other non-Chromium UI engines are not
  supported.
- Scripts are plain page scripts; there is no `import`/`require` resolution.
- The debugging port is local, but any local process can connect while the app
  runs. This is how CDP works.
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

The result is one self-contained exe (no .NET runtime needed on the target
machine). The page runtime is embedded from `Runtime\page-runtime.js`.
