use serde_json::{json, Value};
use std::{
    io::{BufRead, BufReader, Write},
    process::{Child, ChildStdin, ChildStdout, Command, Stdio},
    sync::{Arc, Mutex},
};
use tauri::{Emitter, Manager, State};

struct WorkerBridge {
    child: Child,
    input: ChildStdin,
    output: BufReader<ChildStdout>,
    next_id: u64,
}

impl WorkerBridge {
    fn spawn(app: &tauri::AppHandle) -> Result<Self, String> {
        let resource_dir = app
            .path()
            .resource_dir()
            .map_err(|_| "WORKER_PATH_UNAVAILABLE".to_string())?;
        let current = std::env::current_dir().unwrap_or_default();
        let candidates = [
            resource_dir.join("binaries").join("Deadsmile.Worker.exe"),
            resource_dir.join("Deadsmile.Worker.exe"),
            current
                .join("src-tauri")
                .join("binaries")
                .join("Deadsmile.Worker.exe"),
            current.join("binaries").join("Deadsmile.Worker.exe"),
        ];
        let executable = candidates
            .iter()
            .find(|path| path.is_file())
            .ok_or_else(|| "WORKER_NOT_FOUND".to_string())?;

        let mut command = Command::new(executable);
        command
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null());
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            command.creation_flags(0x08000000);
        }

        let mut child = command
            .spawn()
            .map_err(|_| "WORKER_START_FAILED".to_string())?;
        let input = child
            .stdin
            .take()
            .ok_or_else(|| "WORKER_PIPE_UNAVAILABLE".to_string())?;
        let output = child
            .stdout
            .take()
            .ok_or_else(|| "WORKER_PIPE_UNAVAILABLE".to_string())?;
        Ok(Self {
            child,
            input,
            output: BufReader::new(output),
            next_id: 1,
        })
    }

    fn request(&mut self, command: &str, payload: Value) -> Result<Value, String> {
        if self
            .child
            .try_wait()
            .map_err(|_| "WORKER_UNAVAILABLE".to_string())?
            .is_some()
        {
            return Err("WORKER_STOPPED".to_string());
        }
        let id = self.next_id;
        self.next_id = self.next_id.saturating_add(1);
        let request = json!({ "id": id, "command": command, "payload": payload });
        serde_json::to_writer(&mut self.input, &request)
            .map_err(|_| "WORKER_WRITE_FAILED".to_string())?;
        self.input
            .write_all(b"\n")
            .map_err(|_| "WORKER_WRITE_FAILED".to_string())?;
        self.input
            .flush()
            .map_err(|_| "WORKER_WRITE_FAILED".to_string())?;

        let mut line = String::new();
        let read = self
            .output
            .read_line(&mut line)
            .map_err(|_| "WORKER_READ_FAILED".to_string())?;
        if read == 0 {
            return Err("WORKER_STOPPED".to_string());
        }
        let response: Value =
            serde_json::from_str(&line).map_err(|_| "WORKER_INVALID_RESPONSE".to_string())?;
        if response.get("id").and_then(Value::as_u64) != Some(id) {
            return Err("WORKER_RESPONSE_MISMATCH".to_string());
        }
        if response.get("ok").and_then(Value::as_bool) != Some(true) {
            return Err(response
                .get("error")
                .and_then(Value::as_str)
                .unwrap_or("WORKER_COMMAND_FAILED")
                .to_string());
        }
        Ok(response.get("data").cloned().unwrap_or(Value::Null))
    }
}

impl Drop for WorkerBridge {
    fn drop(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}

#[tauri::command]
async fn core_call(
    command: String,
    payload: Value,
    bridge: State<'_, Arc<Mutex<WorkerBridge>>>,
) -> Result<Value, String> {
    const ALLOWED: &[&str] = &[
        "get_public_state",
        "get_runtime_state",
        "get_game_details",
        "get_news_item",
        "get_achievements",
        "check_game_update",
        "verify_purchase",
        "get_library",
        "get_wishlist",
        "toggle_wishlist",
        "start_sign_in",
        "complete_browser_sign_in",
        "logout",
        "get_account",
        "update_account",
        "get_privacy",
        "update_privacy",
        "get_account_sessions",
        "revoke_session",
        "get_totp_status",
        "setup_totp",
        "enable_totp",
        "disable_totp",
        "check_update",
        "sync_library",
        "get_preorder_status",
        "request_email_change",
        "get_itch",
        "disconnect_itch",
        "register_preorder",
        "cancel_preorder",
        "enqueue_download",
        "pause_download",
        "resume_download",
        "cancel_download",
        "launch_game",
        "stop_game",
        "uninstall_game",
        "get_settings",
        "save_settings",
        "refresh",
    ];
    if !ALLOWED.contains(&command.as_str()) {
        return Err("COMMAND_NOT_ALLOWED".to_string());
    }
    let bridge = bridge.inner().clone();
    tauri::async_runtime::spawn_blocking(move || {
        bridge
            .lock()
            .map_err(|_| "WORKER_LOCK_FAILED".to_string())?
            .request(&command, payload)
    })
    .await
    .map_err(|_| "WORKER_TASK_FAILED".to_string())?
}

pub fn run() {
    tauri::Builder::default()
        .plugin(tauri_plugin_single_instance::init(|app, argv, _cwd| {
            if let Some(url) = argv
                .iter()
                .find(|argument| argument.starts_with("deadsmile://"))
            {
                let _ = app.emit("deadsmile-deep-link", url.clone());
            }
        }))
        .plugin(tauri_plugin_deep_link::init())
        .plugin(tauri_plugin_opener::init())
        .plugin(tauri_plugin_notification::init())
        .setup(|app| {
            let bridge = WorkerBridge::spawn(&app.handle())?;
            app.manage(Arc::new(Mutex::new(bridge)));
            #[cfg(any(windows, target_os = "linux"))]
            {
                use tauri_plugin_deep_link::DeepLinkExt;
                let _ = app.deep_link().register_all();
            }
            Ok(())
        })
        .invoke_handler(tauri::generate_handler![core_call])
        .run(tauri::generate_context!())
        .expect("failed to run Deadsmile Games Launcher");
}
