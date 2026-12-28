//! Detecção do processo `VRChat.exe` (Windows: ToolHelp32). Fora do Windows não há detecção:
//! a sessão depende só do tráfego OSC.

/// PID do primeiro processo com este nome de executável (sem diferenciar maiúsculas).
#[cfg(windows)]
pub(crate) fn find_process(exe_name: &str) -> Option<u32> {
    use windows::Win32::Foundation::CloseHandle;
    use windows::Win32::System::Diagnostics::ToolHelp::{
        CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW,
        TH32CS_SNAPPROCESS,
    };

    // SAFETY: o snapshot é um handle válido enquanto não for fechado (fechado no fim, em todos
    // os caminhos); `entry` é uma estrutura local com `dwSize` preenchido, como a API exige.
    unsafe {
        let snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0).ok()?;
        let mut entry = PROCESSENTRY32W {
            dwSize: std::mem::size_of::<PROCESSENTRY32W>() as u32,
            ..Default::default()
        };
        let mut found = None;
        if Process32FirstW(snapshot, &mut entry).is_ok() {
            loop {
                let len = entry
                    .szExeFile
                    .iter()
                    .position(|&c| c == 0)
                    .unwrap_or(entry.szExeFile.len());
                let exe = String::from_utf16_lossy(&entry.szExeFile[..len]);
                if exe.eq_ignore_ascii_case(exe_name) {
                    found = Some(entry.th32ProcessID);
                    break;
                }
                if Process32NextW(snapshot, &mut entry).is_err() {
                    break;
                }
            }
        }
        let _ = CloseHandle(snapshot);
        found
    }
}

/// Fora do Windows não há detecção de processo.
#[cfg(not(windows))]
pub(crate) fn find_process(_exe_name: &str) -> Option<u32> {
    None
}

/// Procura o `VRChat.exe` numa thread de bloqueio (não segura o runtime).
pub(crate) async fn find_vrchat() -> Option<u32> {
    tokio::task::spawn_blocking(|| find_process(crate::PROCESS_NAME))
        .await
        .ok()
        .flatten()
}

#[cfg(all(test, windows))]
mod tests {
    use super::*;

    #[test]
    fn finds_own_process_and_not_a_missing_one() {
        let exe = std::env::current_exe().expect("exe atual");
        let name = exe
            .file_name()
            .and_then(|n| n.to_str())
            .expect("nome do exe")
            .to_string();
        assert!(
            find_process(&name).is_some(),
            "o próprio processo de teste ({name})"
        );
        assert!(find_process("modbridge-processo-que-nao-existe.exe").is_none());
    }
}
