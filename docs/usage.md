# App usage

Everything around the scripts: app settings, separate WebView2 windows, data and
command-line options, and troubleshooting. See [Scripts and the page API](scripts.md)
for the scripting side and [Technical details](technical.md) for internals.

- [App settings](#app-settings)
- [WebView2 apps with separate windows](#webview2-apps-with-separate-windows)
- [Data and command line](#data-and-command-line)
- [Troubleshooting](#troubleshooting)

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
