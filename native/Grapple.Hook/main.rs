#![windows_subsystem = "windows"]

// Tiny launch hook. Windows starts it through Image File Execution Options,
// then it starts the real app with the DevTools port and a hidden Grapple
// host. The hook stays alive as the parent so Chromium keeps inherited handles.

use std::collections::HashMap;
use std::ffi::{OsStr, OsString};
use std::fs::{self, OpenOptions};
use std::io::Write;
use std::net::TcpListener;
use std::os::windows::ffi::{OsStrExt, OsStringExt};
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};

const CREATE_NOWINDOW: u32 = 0x0800_0000;
const DEBUG_ONLY_THIS_PROCESS: u32 = 0x0000_0002;
const INFINITE: u32 = 0xFFFF_FFFF;
const MIRROR_READY: &str = ".grapple-ready";

#[link(name = "kernel32")]
extern "system" {
    fn GetCommandLineW() -> *const u16;
    fn DebugActiveProcessStop(pid: u32) -> i32;
    fn DebugSetProcessKillOnExit(kill: i32) -> i32;
    fn CreateProcessW(
        application: *const u16,
        command_line: *mut u16,
        process_attributes: *mut core::ffi::c_void,
        thread_attributes: *mut core::ffi::c_void,
        inherit_handles: i32,
        creation_flags: u32,
        environment: *mut core::ffi::c_void,
        current_directory: *const u16,
        startup_info: *const StartupInfoW,
        process_info: *mut ProcessInformation,
    ) -> i32;
    fn WaitForSingleObject(handle: isize, milliseconds: u32) -> u32;
    fn GetExitCodeProcess(handle: isize, code: *mut u32) -> i32;
    fn CloseHandle(handle: isize) -> i32;
    fn SetEnvironmentVariableW(name: *const u16, value: *const u16) -> i32;
    fn CreateHardLinkW(file_name: *const u16, existing_file_name: *const u16,
                       security_attributes: *mut core::ffi::c_void) -> i32;
    fn CopyFileW(existing_file_name: *const u16, new_file_name: *const u16,
                 fail_if_exists: i32) -> i32;
}

#[repr(C)]
struct StartupInfoW {
    cb: u32,
    reserved: *mut u16,
    desktop: *mut u16,
    title: *mut u16,
    x: u32,
    y: u32,
    x_size: u32,
    y_size: u32,
    x_count_chars: u32,
    y_count_chars: u32,
    fill_attribute: u32,
    flags: u32,
    show_window: u16,
    reserved2: u16,
    reserved2_ptr: *mut u8,
    std_input: isize,
    std_output: isize,
    std_error: isize,
}

#[repr(C)]
struct ProcessInformation {
    process: isize,
    thread: isize,
    process_id: u32,
    thread_id: u32,
}

#[link(name = "user32")]
extern "system" {
    fn MessageBoxW(hwnd: *mut core::ffi::c_void, text: *const u16, caption: *const u16, flags: u32) -> i32;
}

fn main() {
    let result = std::panic::catch_unwind(run);
    if result.is_err() {
        show_error("Grapple could not start this app. It will be started without injection.");
    }
}

fn run() {
    let raw = command_line();
    let (slug, rest) = match parse_app(&raw) {
        Some(value) => value,
        None => {
            let (image, args) = split_image(rest_from_raw(&raw), "");
            launch_plain(image, Some(args));
            return;
        }
    };

    let config = match Config::load(&slug) {
        Some(value) => value,
        None => {
            // The profile may have been removed; still start the app normally.
            let (image, args) = split_image(rest, "");
            launch_plain(image, Some(args));
            return;
        }
    };

    let (image, args) = split_image(rest, &config.target);
    if image.is_empty() || !Path::new(&image).is_file() {
        return;
    }

    if !config.enabled || !Path::new(&config.target).is_file()
    {
        launch_disabled(image, args, &config);
        return;
    }
    if !Path::new(&config.host).is_file()
    {
        launch_disabled(image, args, &config);
        return;
    }

    if !same_app(&image, &config) {
        // Another program with the same file name; leave it alone.
        launch_plain(image, Some(args));
        return;
    }

    let active = std::env::var("GRAPPLE_ACTIVE").ok().unwrap_or_default();
    let inherited_port = std::env::var("GRAPPLE_PORT").ok().and_then(|v| v.parse::<u16>().ok());
    let child = is_child_process(&args);

    if !active.is_empty() {
        // Discord's outer stub starts the real Electron process. It inherits
        // our environment; it must get the same port but no second host.
        //
        // Some Electron and CEF apps use helper processes with the same exe
        // name. An IFEO launch hook would wrap those helpers too, which breaks
        // Chromium's inherited IPC handles. Start the real process from a
        // hardlink with a different name so its own children bypass the IFEO
        // entry.
        let port = existing_port(&args).or(inherited_port);
        match port {
            Some(port) => {
                let image = redirect_inner(&image, &config);
                launch(image, args, &config, port, false)
            }
            None => launch_disabled(image, args, &config),
        }
        return;
    }

    if child {
        // CEF sandboxed helpers can lose our environment block. The browser
        // process already runs the host and opened the debugging port, so only
        // start this helper (through the hardlink) without spawning a second
        // host.
        let image = redirect_inner(&image, &config);
        launch(image, args, &config, inherited_port.unwrap_or(0), false);
        return;
    }

    let port = existing_port(&args).or_else(free_port).unwrap_or(0);
    if port == 0 {
        launch_disabled(image, args, &config);
        return;
    }

    let image = redirect_inner(&image, &config);
    launch(image, args, &config, port, true);
}

fn launch_disabled(image: String, args: String, config: &Config) {
    // Pause mode must still let Electron helper processes bypass the IFEO
    // wrapper; otherwise Chromium loses inherited IPC handles. The hardlink
    // copy achieves that without adding the DevTools port or a host.
    set_env("GRAPPLE_ACTIVE", "1");
    set_env("GRAPPLE_DISABLED", "1");
    set_env("GRAPPLE_PORT", "");
    set_env("GRAPPLE_SLUG", &config.slug);

    let image = redirect_inner(&image, config);
    match create_process(&image, &args, &[]) {
        Ok(started) => {
            detach(started.pid);
            wait_and_exit(started.handle, None);
        }
        Err(ex) => {
            log(&format!("could not start {image}: {ex}"));
            launch_plain(image, Some(args));
        }
    }
}

fn launch(image: String, mut args: String, config: &Config, port: u16, spawn_host: bool) {
    // If the app already carries a debugging port, attach to that one instead
    // of starting a host for a port the app never opens.
    let mut port = existing_port(&args).unwrap_or(port);
    set_env("GRAPPLE_ACTIVE", "1");
    set_env("GRAPPLE_PORT", &port.to_string());
    set_env("GRAPPLE_SLUG", &config.slug);

    let child_process = is_child_process(&args);
    let lower_args = args.to_lowercase();
    let mut extra: Vec<String> = Vec::new();

    if config.kind.eq_ignore_ascii_case("webview2") {
        let existing = std::env::var("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS").unwrap_or_default();
        if let Some(existing_port) = existing_port(&existing) {
            port = existing_port;
            set_env("GRAPPLE_PORT", &port.to_string());
        }
        let mut merged = existing;
        if !merged.to_lowercase().contains("--remote-debugging-port") {
            if !merged.is_empty() {
                merged.push(' ');
            }
            merged.push_str(&format!("--remote-debugging-port={port}"));
        }
        if !merged.to_lowercase().contains("--remote-allow-origins") {
            if !merged.is_empty() {
                merged.push(' ');
            }
            merged.push_str("--remote-allow-origins=*");
        }
        set_env("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", &merged);

        // Some WebView2 apps overwrite AdditionalBrowserArguments when they
        // create their environment. Edge also reads this launcher switch, so
        // pass the same values there. It survives apps that ignore the env var.
        let ours = format!("--remote-debugging-port={port} --remote-allow-origins=*");
        match find_edge_switch(&args) {
            Some((start, end, value)) => {
                let existing_value = value.trim();
                if !existing_value.to_lowercase().contains("--remote-debugging-port") {
                    let replacement = format!(
                        "--edge-webview-switches=\"{} {}\"",
                        existing_value, ours
                    );
                    let mut updated = String::with_capacity(args.len() + replacement.len());
                    updated.push_str(&args[..start]);
                    updated.push_str(&replacement);
                    updated.push_str(&args[end..]);
                    args = updated;
                }
            }
            None => extra.push(format!("--edge-webview-switches=\"{}\"", ours)),
        }
    } else if config.kind.eq_ignore_ascii_case("qtwebengine") {
        set_qt_remote_debugging(port);
    } else if !child_process {
        if !lower_args.contains("--remote-debugging-port") {
            extra.push(format!("--remote-debugging-port={port}"));
        }
        if !lower_args.contains("--remote-allow-origins") {
            extra.push("--remote-allow-origins=*".to_string());
        }
        // Most CEF apps forward Chromium switches to CefMainArgs, but a few
        // build their own switch list and only enable DevTools through a
        // vendor flag. Ubisoft Connect uses this flag and opens its fixed
        // default port (9222); unknown switches are ignored by other apps.
        if config.kind.eq_ignore_ascii_case("cef")
            && config.vendor_flag.as_deref() == Some("upc")
            && !lower_args.contains("-upc_enable_dev_ui_tools")
        {
            extra.push("-upc_enable_dev_ui_tools".to_string());
        }
    }

    let override_backup = if !child_process {
        config
            .overrides
            .as_deref()
            .and_then(|path| apply_launch_override(path, port))
    } else {
        None
    };

    // Some CEF apps only open the default 9222 port. Use it as a host fallback
    // only when it was free before launch, so we never attach to another app
    // that already owns that port.
    let fallback_port = if spawn_host
        && config.kind.eq_ignore_ascii_case("cef")
        && port != 9222
        && port_is_free(9222)
    {
        Some(9222u16)
    } else {
        None
    };

    match create_process(&image, &args, &extra) {
        Ok(started) => {
            detach(started.pid);
            log(&format!("started {} (pid {}, port {port})", image, started.pid));
            if spawn_host {
                spawn_host_process(&config.host, &config.slug, port, fallback_port);
            }
            wait_and_exit(started.handle, override_backup);
        }
        Err(ex) => {
            restore_launch_override(override_backup);
            log(&format!("could not start {image}: {ex}"));
            launch_plain(image, Some(args));
        }
    }
}

fn set_qt_remote_debugging(port: u16) {
    // Qt WebEngine reads its DevTools port from the environment instead of the
    // command line. Extra Chromium switches go through the flags variable.
    set_env("QTWEBENGINE_REMOTE_DEBUGGING", &port.to_string());

    let mut flags = std::env::var("QTWEBENGINE_CHROMIUM_FLAGS").unwrap_or_default();
    if !flags.to_lowercase().contains("--remote-allow-origins") {
        if !flags.is_empty() {
            flags.push(' ');
        }
        flags.push_str("--remote-allow-origins=*");
    }
    set_env("QTWEBENGINE_CHROMIUM_FLAGS", &flags);
}

fn launch_plain(image: String, args: Option<String>) {
    if image.is_empty() || !Path::new(&image).is_file() {
        return;
    }

    let args = args.unwrap_or_default();
    match create_process(&image, &args, &[]) {
        Ok(started) => {
            detach(started.pid);
            wait_and_exit(started.handle, None);
        }
        Err(ex) => {
            log(&format!("could not start {image}: {ex}"));
            show_error(&format!("Could not start:\n{image}\n\n{ex}"));
        }
    }
}

struct Started {
    handle: isize,
    pid: u32,
}

/// The application root for mirrored CEF trees, otherwise the folder that
/// contains the executable. Some CEF wrappers use the working directory for
/// their web assets, so the mirror keeps the original app-root layout and
/// starts the mirrored executable from that root.
fn process_directory(image: &str) -> PathBuf {
    let exe_dir = Path::new(image).parent().unwrap_or_else(|| Path::new("."));
    if let Some(app_root) = exe_dir.parent() {
        if app_root.join(MIRROR_READY).is_file() {
            return app_root.to_path_buf();
        }
    }
    exe_dir.to_path_buf()
}

fn create_process(image: &str, args: &str, extra: &[String]) -> Result<Started, String> {
    let app = wide_z(image);
    let mut command_line = build_command_line(image, args, extra);

    let dir = wide_z(&process_directory(image).to_string_lossy());

    let startup = StartupInfoW {
        cb: std::mem::size_of::<StartupInfoW>() as u32,
        reserved: std::ptr::null_mut(),
        desktop: std::ptr::null_mut(),
        title: std::ptr::null_mut(),
        x: 0,
        y: 0,
        x_size: 0,
        y_size: 0,
        x_count_chars: 0,
        y_count_chars: 0,
        fill_attribute: 0,
        flags: 0,
        show_window: 0,
        reserved2: 0,
        reserved2_ptr: std::ptr::null_mut(),
        std_input: 0,
        std_output: 0,
        std_error: 0,
    };

    let mut info = ProcessInformation {
        process: 0,
        thread: 0,
        process_id: 0,
        thread_id: 0,
    };

    // bInheritHandles must be TRUE: Chromium passes renderer IPC pipes to its
    // children as inheritable handles. The hook is the process Windows reports
    // to the parent, so it also has to stay alive until the real child exits.
    let ok = unsafe {
        CreateProcessW(
            app.as_ptr(),
            command_line.as_mut_ptr(),
            std::ptr::null_mut(),
            std::ptr::null_mut(),
            1,
            DEBUG_ONLY_THIS_PROCESS,
            std::ptr::null_mut(),
            dir.as_ptr(),
            &startup,
            &mut info,
        )
    };

    if ok == 0 {
        return Err(std::io::Error::last_os_error().to_string());
    }

    unsafe {
        let _ = CloseHandle(info.thread);
    }

    Ok(Started {
        handle: info.process,
        pid: info.process_id,
    })
}

fn build_command_line(image: &str, args: &str, extra: &[String]) -> Vec<u16> {
    let mut line = String::new();
    line.push('"');
    line.push_str(&image.replace('"', "\\\""));
    line.push('"');

    let args = args.trim();
    if !args.is_empty() {
        line.push(' ');
        line.push_str(args);
    }

    for value in extra {
        line.push(' ');
        line.push_str(value);
    }

    wide_z(&line)
}

struct OverrideBackup {
    path: PathBuf,
    original: Option<String>,
}

/// Adds the current DevTools port to an app's own JSON switch list. Custom CEF
/// wrappers often expose remote debugging this way instead of forwarding the
/// standard Chromium switch. The switch prefix is inferred from existing
/// entries (`nv-foo` -> `nv-remote-debugging-port`), so this is not tied to one
/// application.
fn apply_launch_override(path: &str, port: u16) -> Option<OverrideBackup> {
    let path = PathBuf::from(path);
    let original = fs::read_to_string(&path).ok();
    let text = original.clone().unwrap_or_default();
    let mut switches = parse_switches(&text);
    // Some wrappers already have a normal profile next to the Grapple one.
    // Carry its switches over so app settings survive the renamed executable
    // and so the wrapper's switch prefix can be inferred.
    for item in source_switches(&path) {
        if !switches.iter().any(|existing| existing.eq_ignore_ascii_case(&item)) {
            switches.push(item);
        }
    }
    let prefix = switch_prefix(&switches);
    let managed = ["remote-debugging-port", "remote-allow-origins"];
    switches.retain(|item| {
        let key = item.split('=').next().unwrap_or("").trim().to_lowercase();
        !managed.iter().any(|name| {
            key == *name || (key.len() > name.len() && key.ends_with(&format!("-{name}")))
        })
    });

    let mut wanted = vec![
        format!("remote-debugging-port={port}"),
        "remote-allow-origins=*".to_string(),
    ];
    if !prefix.is_empty() {
        wanted.push(format!("{prefix}remote-debugging-port={port}"));
        wanted.push(format!("{prefix}remote-allow-origins=*"));
    }
    for item in wanted {
        if !switches.iter().any(|existing| existing.eq_ignore_ascii_case(&item)) {
            switches.push(item);
        }
    }

    let updated = write_switches(&text, &switches);
    if let Some(parent) = path.parent() {
        let _ = fs::create_dir_all(parent);
    }
    if fs::write(&path, updated).is_err() {
        return None;
    }
    Some(OverrideBackup { path, original })
}

fn restore_launch_override(backup: Option<OverrideBackup>) {
    let Some(backup) = backup else { return };
    match backup.original {
        Some(text) => {
            let _ = fs::write(&backup.path, text);
        }
        None => {
            let _ = fs::remove_file(&backup.path);
        }
    }
}

fn source_switches(path: &Path) -> Vec<String> {
    let Some(parent) = path.parent() else {
        return Vec::new();
    };
    let Some(name) = parent.file_name().map(|value| value.to_string_lossy().to_string()) else {
        return Vec::new();
    };
    if name.len() <= ".Grapple".len() || !name.to_lowercase().ends_with(".grapple") {
        return Vec::new();
    }
    let source_name = &name[..name.len() - ".Grapple".len()];
    let source = parent.with_file_name(source_name).join("overrides.json");
    fs::read_to_string(source)
        .map(|text| parse_switches(&text))
        .unwrap_or_default()
}

fn switch_prefix(switches: &[String]) -> String {
    for item in switches {
        let key = item.split('=').next().unwrap_or("").trim().to_lowercase();
        if let Some(index) = key.find("remote-debugging-port") {
            if index > 0 && key[..index].ends_with('-') {
                return key[..index].to_string();
            }
        }
    }
    for item in switches {
        let key = item.split('=').next().unwrap_or("").trim().to_lowercase();
        if let Some(index) = key.find('-') {
            let prefix = &key[..index + 1];
            if prefix.len() <= 8 && prefix != "remote-" {
                return prefix.to_string();
            }
        }
    }
    String::new()
}

fn parse_switches(text: &str) -> Vec<String> {
    let Some((start, end)) = switches_array_range(text) else {
        return Vec::new();
    };
    parse_json_strings(&text[start..end])
}

fn switches_array_range(text: &str) -> Option<(usize, usize)> {
    let key = text.find("\"switches\"")?;
    let after_key = key + "\"switches\"".len();
    let colon = text[after_key..].find(':')? + after_key;
    let open = text[colon..].find('[')? + colon;
    let bytes = text.as_bytes();
    let mut index = open + 1;
    let mut in_string = false;
    let mut escaped = false;
    while index < bytes.len() {
        let byte = bytes[index];
        if in_string {
            if escaped {
                escaped = false;
            } else if byte == b'\\' {
                escaped = true;
            } else if byte == b'"' {
                in_string = false;
            }
        } else if byte == b'"' {
            in_string = true;
        } else if byte == b']' {
            return Some((open + 1, index));
        }
        index += 1;
    }
    None
}

fn parse_json_strings(text: &str) -> Vec<String> {
    let bytes = text.as_bytes();
    let mut values = Vec::new();
    let mut index = 0;
    while index < bytes.len() {
        if bytes[index] != b'"' {
            index += 1;
            continue;
        }
        index += 1;
        let mut value = String::new();
        let mut escaped = false;
        while index < bytes.len() {
            let byte = bytes[index];
            index += 1;
            if escaped {
                match byte {
                    b'n' => value.push('\n'),
                    b'r' => value.push('\r'),
                    b't' => value.push('\t'),
                    b'"' => value.push('"'),
                    b'\\' => value.push('\\'),
                    b'/' => value.push('/'),
                    _ => value.push(byte as char),
                }
                escaped = false;
            } else if byte == b'\\' {
                escaped = true;
            } else if byte == b'"' {
                break;
            } else {
                value.push(byte as char);
            }
        }
        values.push(value);
    }
    values
}

fn write_switches(text: &str, switches: &[String]) -> String {
    let values = switches
        .iter()
        .map(|value| json_quote(value))
        .collect::<Vec<_>>()
        .join(",");
    let array = format!("[{values}]");
    if let Some((start, end)) = switches_array_range(text) {
        let mut result = String::with_capacity(text.len() + array.len());
        result.push_str(&text[..start]);
        result.push_str(&array[1..array.len() - 1]);
        result.push_str(&text[end..]);
        return result;
    }

    let trimmed = text.trim();
    if trimmed.is_empty() || trimmed == "{}" {
        return format!("{{\"switches\":{array}}}");
    }
    if trimmed.ends_with('}') {
        let prefix = trimmed[..trimmed.len() - 1].trim_end();
        if prefix == "{" {
            return format!("{{\"switches\":{array}}}");
        }
        return format!("{prefix},\"switches\":{array}}}");
    }
    format!("{{\"switches\":{array}}}")
}

fn json_quote(value: &str) -> String {
    let mut result = String::with_capacity(value.len() + 2);
    result.push('"');
    for character in value.chars() {
        match character {
            '"' => result.push_str("\\\""),
            '\\' => result.push_str("\\\\"),
            '\n' => result.push_str("\\n"),
            '\r' => result.push_str("\\r"),
            '\t' => result.push_str("\\t"),
            c if (c as u32) < 0x20 => result.push_str(&format!("\\u{:04x}", c as u32)),
            c => result.push(c),
        }
    }
    result.push('"');
    result
}

fn wait_and_exit(handle: isize, restore: Option<OverrideBackup>) {
    unsafe {
        let _ = WaitForSingleObject(handle, INFINITE);
        let mut code = 0u32;
        let _ = GetExitCodeProcess(handle, &mut code);
        let _ = CloseHandle(handle);
        restore_launch_override(restore);
        std::process::exit(code as i32);
    }
}

fn set_env(name: &str, value: &str) {
    let name = wide_z(name);
    let value = wide_z(value);
    unsafe {
        let _ = SetEnvironmentVariableW(name.as_ptr(), value.as_ptr());
    }
}

fn wide_z(value: &str) -> Vec<u16> {
    OsStr::new(value).encode_wide().chain(Some(0)).collect()
}

fn spawn_host_process(host: &str, slug: &str, port: u16, fallback_port: Option<u16>) {
    let mut command = Command::new(host);
    if let Some(dir) = Path::new(host).parent() {
        command.current_dir(dir);
    }
    command
        .arg("--host")
        .arg(slug)
        .arg("--port")
        .arg(port.to_string());
    if let Some(fallback) = fallback_port {
        command.arg("--fallback-port").arg(fallback.to_string());
    }
    command
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .creation_flags(CREATE_NOWINDOW);

    if let Err(ex) = command.spawn() {
        log(&format!("could not start host: {ex}"));
    }
}

fn detach(pid: u32) {
    // We do not want to debug the app; the debug flag is only used so Windows
    // does not re-apply the same IFEO entry to the image we are starting.
    unsafe {
        DebugSetProcessKillOnExit(0);
        let _ = DebugActiveProcessStop(pid);
    }
}

fn same_app(image: &str, config: &Config) -> bool {
    let image = normalize(image);
    let target = normalize(&config.target);
    if image.eq_ignore_ascii_case(&target) {
        return true;
    }

    let same_name = Path::new(&image)
        .file_name()
        .and_then(|v| v.to_str())
        .map(|v| v.eq_ignore_ascii_case(Path::new(&target).file_name().and_then(|x| x.to_str()).unwrap_or("")))
        .unwrap_or(false);
    if !same_name {
        return false;
    }

    let install = normalize(&config.install);
    !install.is_empty() && image.to_lowercase().starts_with(&(install.to_lowercase() + "\\"))
}

fn redirect_inner(image: &str, config: &Config) -> String {
    // Electron and CEF start helper processes from the same executable and
    // need the hardlink so those helpers bypass the IFEO entry. Newer Electron
    // versions also validate that every process in a sandboxed renderer tree
    // was started from the same executable path: VS Code fails with
    // "launch failed, code 57" if the main process keeps the real name while
    // only its helpers use the hardlink. CEF's sandbox has the same constraint.
    // WebView2 and Qt WebEngine use separate subprocess executables.
    let electron = config.kind.eq_ignore_ascii_case("electron");
    let cef = config.kind.eq_ignore_ascii_case("cef");
    if !electron && !cef {
        return image.to_string();
    }

    let path = Path::new(image);
    let stem = match path.file_stem().and_then(|value| value.to_str()) {
        Some(value) => value,
        None => return image.to_string(),
    };
    if stem.to_lowercase().ends_with(".grapple") {
        return image.to_string();
    }

    // CEF apps sometimes keep their web assets outside the executable folder
    // (for example appDir\CEF\App.exe with appDir\www\index.html). The mirror
    // is the only path we control completely, so use it when those sibling
    // roots exist. Apps whose web root is inside the exe folder keep the
    // existing hardlink behavior.
    let external_roots = if cef { external_web_roots(image) } else { Vec::new() };
    if !external_roots.is_empty() {
        if let Some(mirrored) = mirror_inner(image, config) {
            log(&format!("mirrored {} (external web roots)", mirrored));
            return mirrored;
        }
    }

    let copy = match path.parent() {
        Some(parent) => parent.join(format!("{stem}.Grapple.exe")),
        None => return image.to_string(),
    };
    if copy.is_file() {
        // A replacing updater breaks the hardlink. Recreate it when the real
        // exe is newer than the linked copy.
        let fresh = match (fs::metadata(&copy), fs::metadata(image)) {
            (Ok(linked), Ok(real)) => match (linked.modified(), real.modified()) {
                (Ok(linked_time), Ok(real_time)) => linked_time >= real_time,
                _ => true,
            },
            _ => true,
        };
        if fresh {
            return copy.to_string_lossy().to_string();
        }
        if fs::remove_file(&copy).is_err() {
            if cef {
                if let Some(mirrored) = mirror_inner(image, config) {
                    log(&format!("mirrored {}", mirrored));
                    return mirrored;
                }
            }
            return copy.to_string_lossy().to_string();
        }
    }

    let existing = wide_z(image);
    let target = wide_z(&copy.to_string_lossy());
    let linked = unsafe {
        CreateHardLinkW(target.as_ptr(), existing.as_ptr(), std::ptr::null_mut())
    };
    if linked == 0 {
        let copied = unsafe { CopyFileW(existing.as_ptr(), target.as_ptr(), 0) };
        if copied == 0 {
            // Program Files and other read-only folders do not allow the
            // hardlink beside the exe. CEF also needs its resources next to the
            // executable, so build a per-user mirror of the folder instead.
            if cef {
                if let Some(mirrored) = mirror_inner(image, config) {
                    log(&format!("mirrored {}", mirrored));
                    return mirrored;
                }
            }
            log(&format!("could not create inner copy for {image}"));
            return image.to_string();
        }
        log(&format!("copied {}", copy.display()));
    } else {
        log(&format!("hardlinked {}", copy.display()));
    }

    copy.to_string_lossy().to_string()
}

/// Builds a writable per-user mirror of a read-only CEF folder. Files are
/// hardlinked where possible (no extra disk space) and copied otherwise.
fn mirror_inner(image: &str, config: &Config) -> Option<String> {
    let source_dir = Path::new(image).parent()?;
    let stem = Path::new(image).file_stem()?.to_string_lossy().to_string();
    let local = std::env::var("LOCALAPPDATA").ok()?;
    let base = Path::new(&local).join("Grapple").join("links").join(&config.slug);
    let external_roots = external_web_roots(image);

    let metadata = fs::metadata(image).ok()?;
    let mut stamp = format!(
        "{}-{}",
        metadata.modified().ok()?.duration_since(std::time::UNIX_EPOCH).ok()?.as_secs(),
        metadata.len()
    );
    for root in &external_roots {
        stamp.push('_');
        stamp.push_str(&asset_stamp(root));
    }
    let mirror = base.join(&stamp);
    let marker = mirror.join(MIRROR_READY);

    // Web assets beside the executable folder mean the app root, not the exe
    // folder, is the layout that matters. Mirror the whole app root so native
    // siblings (DLLs, plugins, config, data) keep their original relative
    // paths. Apps whose assets live inside the exe folder keep the smaller
    // existing mirror.
    let app_root = if external_roots.is_empty() { None } else { source_dir.parent() };
    let (layout_root, target_exe_dir) = match app_root {
        Some(root) => (root, mirror.join(source_dir.file_name()?)),
        None => (source_dir, mirror.clone()),
    };

    // The mirror exe needs a different file name. IFEO is keyed by file name,
    // not by folder, so helpers must use the Grapple name to bypass the hook.
    let mirrored_exe = target_exe_dir.join(format!("{stem}.Grapple.exe"));
    let roots_ready = external_roots.iter().all(|root| {
        root.file_name()
            .map(|name| mirror.join(name).is_dir())
            .unwrap_or(false)
    });
    if marker.is_file() && mirrored_exe.is_file() && roots_ready {
        alias_executable_config(source_dir, &target_exe_dir, &stem);
        return Some(mirrored_exe.to_string_lossy().to_string());
    }

    let _ = fs::remove_dir_all(&mirror);
    fs::create_dir_all(&mirror).ok()?;
    copy_tree(layout_root, &mirror, 0)?;
    if app_root.is_none() {
        for root in &external_roots {
            let Some(name) = root.file_name() else { continue };
            let target = mirror.join(name);
            if !target.exists() {
                copy_tree(root, &target, 0)?;
            }
        }
    }
    fs::create_dir_all(&target_exe_dir).ok()?;
    if fs::hard_link(image, &mirrored_exe).is_err() && fs::copy(image, &mirrored_exe).is_err() {
        return None;
    }
    alias_executable_config(source_dir, &target_exe_dir, &stem);
    let _ = fs::write(&marker, b"1");

    // Remove older mirrors best-effort. A running app may still hold one.
    if let Ok(entries) = fs::read_dir(&base) {
        for entry in entries.flatten() {
            if entry.file_name() != OsStr::new(&stamp) {
                let _ = fs::remove_dir_all(entry.path());
            }
        }
    }

    Some(mirrored_exe.to_string_lossy().to_string())
}

/// The renamed executable no longer matches a product config named after the
/// original exe (for example Resources\NVIDIA App.json). Expose the same config
/// under the Grapple name so the app keeps its URL, plugin, and dependency
/// configuration.
fn alias_executable_config(source_exe_dir: &Path, target_exe_dir: &Path, stem: &str) {
    let alias_stem = format!("{stem}.Grapple");
    let candidates = [source_exe_dir.join("Resources"), source_exe_dir.to_path_buf()];
    for source_dir in candidates {
        let Ok(entries) = fs::read_dir(&source_dir) else { continue };
        for entry in entries.flatten() {
            let path = entry.path();
            if !path.is_file() {
                continue;
            }
            let Some(file_stem) = path.file_stem().and_then(|value| value.to_str()) else { continue };
            if !file_stem.eq_ignore_ascii_case(stem) || file_stem.to_lowercase().ends_with(".grapple") {
                continue;
            }
            let Some(extension) = path.extension().and_then(|value| value.to_str()) else { continue };
            let relative = source_dir.strip_prefix(source_exe_dir).unwrap_or_else(|_| Path::new(""));
            let target_dir = if relative.as_os_str().is_empty() {
                target_exe_dir.to_path_buf()
            } else {
                target_exe_dir.join(relative)
            };
            let _ = fs::create_dir_all(&target_dir);
            let target = target_dir.join(format!("{alias_stem}.{extension}"));
            if target.exists() {
                continue;
            }
            // Use a real copy: the app may rewrite its config, and a hardlink
            // would then change the installed file too.
            if fs::copy(&path, &target).is_err() {
                let _ = fs::hard_link(&path, &target);
            }
        }
    }
}

fn copy_tree(source: &Path, target: &Path, depth: u32) -> Option<()> {
    if depth > 16 {
        return Some(());
    }
    let entries = fs::read_dir(source).ok()?;
    for entry in entries.flatten() {
        let name = entry.file_name();
        if name.to_string_lossy().to_lowercase().ends_with(".grapple.exe") {
            continue;
        }
        let from = entry.path();
        let to = target.join(&name);
        let file_type = match entry.file_type() {
            Ok(value) => value,
            Err(_) => continue,
        };
        if file_type.is_dir() {
            if fs::create_dir_all(&to).is_ok() {
                copy_tree(&from, &to, depth + 1);
            }
        } else if file_type.is_file() {
            if fs::hard_link(&from, &to).is_err() {
                let _ = fs::copy(&from, &to);
            }
        }
    }
    Some(())
}

/// Sibling folders that look like web roots. An app whose exe folder already
/// contains an index page is treated as self-contained and keeps the normal
/// hardlink path. Names are not hardcoded: any sibling with an index page is a
/// candidate.
fn external_web_roots(image: &str) -> Vec<PathBuf> {
    let Some(exe_dir) = Path::new(image).parent() else {
        return Vec::new();
    };
    if has_index_page(exe_dir) {
        return Vec::new();
    }
    let Some(parent) = exe_dir.parent() else {
        return Vec::new();
    };

    let mut roots = Vec::new();
    if let Ok(entries) = fs::read_dir(parent) {
        for entry in entries.flatten() {
            let path = entry.path();
            let is_dir = entry.file_type().map(|kind| kind.is_dir()).unwrap_or(false);
            if !is_dir || path == exe_dir || !has_index_page(&path) {
                continue;
            }
            roots.push(path);
        }
    }
    roots.sort_by(|left, right| {
        left.file_name()
            .unwrap_or_default()
            .to_string_lossy()
            .to_lowercase()
            .cmp(&right.file_name().unwrap_or_default().to_string_lossy().to_lowercase())
    });
    roots
}

fn has_index_page(dir: &Path) -> bool {
    dir.join("index.html").is_file() || dir.join("index.htm").is_file()
}

fn asset_stamp(root: &Path) -> String {
    let asset = ["index.html", "index.htm"]
        .iter()
        .map(|name| root.join(name))
        .find(|path| path.is_file())
        .unwrap_or_else(|| root.to_path_buf());
    match fs::metadata(asset) {
        Ok(metadata) => format!(
            "{}-{}",
            metadata
                .modified()
                .ok()
                .and_then(|time| time.duration_since(std::time::UNIX_EPOCH).ok())
                .map(|time| time.as_secs())
                .unwrap_or(0),
            metadata.len()
        ),
        Err(_) => "0-0".to_string(),
    }
}

fn normalize(path: &str) -> String {
    let path = path.trim().trim_matches('"');
    match fs::canonicalize(path) {
        Ok(value) => value.to_string_lossy().to_string(),
        Err(_) => path.to_string(),
    }
}

fn split_image(rest: String, configured: &str) -> (String, String) {
    let rest = rest.trim_start().to_string();
    if rest.is_empty() {
        return (configured.to_string(), String::new());
    }

    if let Some((token, consumed)) = take_token(&rest) {
        let is_exe = token.to_lowercase().ends_with(".exe");
        if is_exe && Path::new(&token).is_file() {
            let args = rest[consumed..].trim_start().to_string();
            return (token, args);
        }
    }

    (configured.to_string(), rest)
}

fn parse_app(raw: &str) -> Option<(String, String)> {
    let lower = raw.to_lowercase();
    let index = lower.find("--app")?;
    let after = &raw[index + "--app".len()..];
    let after = after.trim_start();
    let (slug, consumed) = take_token(after)?;
    if slug.is_empty() {
        return None;
    }
    Some((slug, after[consumed..].trim_start().to_string()))
}

fn rest_from_raw(raw: &str) -> String {
    match parse_app(raw) {
        Some((_, rest)) => rest,
        None => String::new(),
    }
}

fn take_token(text: &str) -> Option<(String, usize)> {
    let trimmed = text.trim_start();
    let start = text.len() - trimmed.len();
    if trimmed.is_empty() {
        return None;
    }
    if let Some(stripped) = trimmed.strip_prefix('"') {
        let end = stripped.find('"')?;
        return Some((stripped[..end].to_string(), start + 1 + end + 1));
    }
    let end = trimmed.find(char::is_whitespace).unwrap_or(trimmed.len());
    Some((trimmed[..end].to_string(), start + end))
}

fn is_child_process(args: &str) -> bool {
    args.to_lowercase().contains("--type=")
}

fn existing_port(args: &str) -> Option<u16> {
    let lower = args.to_lowercase();
    let marker = "--remote-debugging-port=";
    let index = lower.find(marker)?;
    let digits = &args[index + marker.len()..];
    let end = digits.find(|c: char| !c.is_ascii_digit()).unwrap_or(digits.len());
    digits[..end].parse::<u16>().ok()
}

/// Locate an existing `--edge-webview-switches` argument and return the span
/// covering the value. WebView2 accepts a quoted list of Chromium switches.
fn find_edge_switch(args: &str) -> Option<(usize, usize, String)> {
    let lower = args.to_lowercase();
    let marker = "--edge-webview-switches=";
    let start = lower.find(marker)?;
    let value_pos = start + marker.len();
    if value_pos >= args.len() {
        return Some((start, value_pos, String::new()));
    }

    if args.as_bytes()[value_pos] == b'"' {
        let value_start = value_pos + 1;
        let value_end = value_start + args[value_start..].find('"')?;
        Some((start, value_end + 1, args[value_start..value_end].to_string()))
    } else {
        let rest = &args[value_pos..];
        let value_end = value_pos + rest.find(|c: char| c.is_whitespace()).unwrap_or(rest.len());
        Some((start, value_end, args[value_pos..value_end].to_string()))
    }
}

fn port_is_free(port: u16) -> bool {
    TcpListener::bind(("127.0.0.1", port)).is_ok()
}

fn free_port() -> Option<u16> {
    let listener = TcpListener::bind("127.0.0.1:0").ok()?;
    let port = listener.local_addr().ok()?.port();
    drop(listener);
    Some(port)
}

fn command_line() -> String {
    unsafe {
        let ptr = GetCommandLineW();
        if ptr.is_null() {
            return String::new();
        }
        let mut len = 0usize;
        while *ptr.add(len) != 0 {
            len += 1;
            if len > 32767 {
                break;
            }
        }
        let wide = std::slice::from_raw_parts(ptr, len);
        OsString::from_wide(wide).to_string_lossy().to_string()
    }
}

fn show_error(text: &str) {
    let text: Vec<u16> = OsStr::new(text).encode_wide().chain(Some(0)).collect();
    let caption: Vec<u16> = OsStr::new("Grapple").encode_wide().chain(Some(0)).collect();
    unsafe {
        MessageBoxW(std::ptr::null_mut(), text.as_ptr(), caption.as_ptr(), 0x10);
    }
}

fn log(message: &str) {
    let Some(base) = local_app_data() else { return };
    let dir = base.join("Grapple");
    let _ = fs::create_dir_all(&dir);
    if let Ok(mut file) = OpenOptions::new().create(true).append(true).open(dir.join("grapple.log")) {
        let _ = writeln!(file, "hook: {message}");
    }
}

fn local_app_data() -> Option<PathBuf> {
    std::env::var_os("LOCALAPPDATA").map(PathBuf::from).or_else(|| {
        std::env::var_os("USERPROFILE").map(|profile| PathBuf::from(profile).join("AppData").join("Local"))
    })
}

struct Config {
    host: String,
    slug: String,
    target: String,
    install: String,
    kind: String,
    enabled: bool,
    overrides: Option<String>,
    vendor_flag: Option<String>,
}

impl Config {
    fn load(slug: &str) -> Option<Config> {
        let base = local_app_data()?;
        let path = base
            .join("Grapple")
            .join("apps")
            .join(slug)
            .join("hook.ini");
        let text = fs::read_to_string(path).ok()?;
        let values = parse_ini(&text);
        let target = values.get("target")?.trim().to_string();
        let host = values.get("host")?.trim().to_string();
        let install = values
            .get("install")
            .cloned()
            .unwrap_or_else(|| Path::new(&target).parent().map(|v| v.to_string_lossy().to_string()).unwrap_or_default());
        let kind = values
            .get("type")
            .cloned()
            .unwrap_or_else(|| "electron".to_string());
        let enabled = values
            .get("enabled")
            .map(|v| !(v.trim() == "0" || v.eq_ignore_ascii_case("false")))
            .unwrap_or(true);
        let overrides = values
            .get("overrides")
            .map(|value| value.trim().to_string())
            .filter(|value| !value.is_empty());
        let vendor_flag = values
            .get("vendor")
            .map(|value| value.trim().to_lowercase())
            .filter(|value| !value.is_empty());
        Some(Config {
            host,
            slug: if slug.is_empty() {
                values.get("slug").cloned().unwrap_or_default()
            } else {
                slug.to_string()
            },
            target,
            install,
            kind,
            enabled,
            overrides,
            vendor_flag,
        })
    }
}

fn parse_ini(text: &str) -> HashMap<String, String> {
    let mut map = HashMap::new();
    for line in text.trim_start_matches('\u{feff}').lines() {
        let line = line.trim();
        if line.is_empty() || line.starts_with(';') || line.starts_with('#') || line.starts_with('[') {
            continue;
        }
        if let Some((key, value)) = line.split_once('=') {
            map.insert(key.trim().to_lowercase(), value.trim().to_string());
        }
    }
    map
}
