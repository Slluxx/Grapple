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
- **React and Vue access** — inspect components, props, state, event listeners, and patch methods, including production builds. See [React and Vue helpers](docs/frameworks.md).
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
For script headers, modules, shared state, and the `grapple` API, continue with
[Scripts and the page API](docs/scripts.md).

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
The implementation of both methods is in [Technical details](docs/technical.md).

---

## Documentation

Most users only need **Quick start** above and [Scripts and the page API](docs/scripts.md).
The other guides are reference material.

| Guide | Contents |
| --- | --- |
| [Scripts and the page API](docs/scripts.md) | Script folders and metadata, modules, lifecycle and DOM helpers, shared storage and events, DevTools, hot reload |
| [App usage](docs/usage.md) | App settings, separate WebView2 windows, data and command-line options, troubleshooting |
| [React and Vue helpers](docs/frameworks.md) | React fiber and hook access; production-safe Vue 3 component, state, listener, and vnode helpers |
| [Technical details](docs/technical.md) | Engine detection, DevTools flags, the hidden host, launch hook and DLL shim internals, security, known limits, building from source |
