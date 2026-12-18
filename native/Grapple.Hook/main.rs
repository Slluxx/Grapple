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

    if !active.is_empty() {
        // Discord's outer stub starts the real Electron process. It inherits
        // our environment; it must get the same port but no second host.
        //
        // Some Electron apps use helper processes with the same exe name. An
        // IFEO launch hook would wrap those helpers too, which breaks Chromium's
        // inherited IPC handles. Start the real Electron process from a hardlink
        // with a different name so its own children bypass the IFEO entry.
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

    let port = existing_port(&args).or_else(free_port).unwrap_or(0);
    if port == 0 {
        launch_disabled(image, args, &config);
        return;
    }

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
            wait_and_exit(started.handle);
        }
        Err(ex) => {
            log(&format!("could not start {image}: {ex}"));
            launch_plain(image, Some(args));
        }
    }
}

fn launch(image: String, args: String, config: &Config, port: u16, spawn_host: bool) {
    set_env("GRAPPLE_ACTIVE", "1");
    set_env("GRAPPLE_PORT", &port.to_string());
    set_env("GRAPPLE_SLUG", &config.slug);

    let lower_args = args.to_lowercase();
    let child_process = lower_args.contains("--type=");
    let mut extra: Vec<String> = Vec::new();

    if config.kind.eq_ignore_ascii_case("webview2") {
        let existing = std::env::var("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS").unwrap_or_default();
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
    } else if !child_process {
        if !lower_args.contains("--remote-debugging-port") {
            extra.push(format!("--remote-debugging-port={port}"));
        }
        if !lower_args.contains("--remote-allow-origins") {
            extra.push("--remote-allow-origins=*".to_string());
        }
    }

    match create_process(&image, &args, &extra) {
        Ok(started) => {
            detach(started.pid);
            log(&format!("started {} (pid {}, port {port})", image, started.pid));
            if spawn_host {
                spawn_host_process(&config.host, &config.slug, port);
            }
            wait_and_exit(started.handle);
        }
        Err(ex) => {
            log(&format!("could not start {image}: {ex}"));
            launch_plain(image, Some(args));
        }
    }
}

fn launch_plain(image: String, args: Option<String>) {
    if image.is_empty() || !Path::new(&image).is_file() {
        return;
    }

    let args = args.unwrap_or_default();
    match create_process(&image, &args, &[]) {
        Ok(started) => {
            detach(started.pid);
            wait_and_exit(started.handle);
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

fn create_process(image: &str, args: &str, extra: &[String]) -> Result<Started, String> {
    let app = wide_z(image);
    let mut command_line = build_command_line(image, args, extra);

    let dir = Path::new(image)
        .parent()
        .map(|value| wide_z(&value.to_string_lossy()))
        .unwrap_or_else(|| vec![0]);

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

fn wait_and_exit(handle: isize) {
    unsafe {
        let _ = WaitForSingleObject(handle, INFINITE);
        let mut code = 0u32;
        let _ = GetExitCodeProcess(handle, &mut code);
        let _ = CloseHandle(handle);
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

fn spawn_host_process(host: &str, slug: &str, port: u16) {
    let mut command = Command::new(host);
    if let Some(dir) = Path::new(host).parent() {
        command.current_dir(dir);
    }
    command
        .arg("--host")
        .arg(slug)
        .arg("--port")
        .arg(port.to_string())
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
    if !config.kind.eq_ignore_ascii_case("electron") {
        return image.to_string();
    }
    if normalize(image).eq_ignore_ascii_case(&normalize(&config.target)) {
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

    let copy = match path.parent() {
        Some(parent) => parent.join(format!("{stem}.Grapple.exe")),
        None => return image.to_string(),
    };
    if copy.is_file() {
        return copy.to_string_lossy().to_string();
    }

    let existing = wide_z(image);
    let target = wide_z(&copy.to_string_lossy());
    let linked = unsafe {
        CreateHardLinkW(target.as_ptr(), existing.as_ptr(), std::ptr::null_mut())
    };
    if linked == 0 {
        let copied = unsafe { CopyFileW(existing.as_ptr(), target.as_ptr(), 0) };
        if copied == 0 {
            log(&format!("could not create inner copy for {image}"));
            return image.to_string();
        }
        log(&format!("copied {}", copy.display()));
    } else {
        log(&format!("hardlinked {}", copy.display()));
    }

    copy.to_string_lossy().to_string()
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

fn existing_port(args: &str) -> Option<u16> {
    let lower = args.to_lowercase();
    let marker = "--remote-debugging-port=";
    let index = lower.find(marker)?;
    let digits = &args[index + marker.len()..];
    let end = digits.find(|c: char| !c.is_ascii_digit()).unwrap_or(digits.len());
    digits[..end].parse::<u16>().ok()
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
