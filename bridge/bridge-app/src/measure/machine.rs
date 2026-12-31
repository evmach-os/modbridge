//! O computador em que se mediu, para comparar só medidas iguais: processador, placas de vídeo e memória. Nunca o nome dele.

use serde::Serialize;

#[derive(Debug, Clone, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Machine {
    pub processor: String,
    /// Núcleos lógicos.
    pub cores: usize,
    pub memory_gb: u64,
    /// Cada placa, com a versão do driver.
    pub gpus: Vec<String>,
}

impl Machine {
    pub fn read() -> Self {
        Self {
            processor: processor(),
            cores: std::thread::available_parallelism().map_or(1, |n| n.get()),
            memory_gb: memory_gb(),
            gpus: gpus(),
        }
    }

    /// Numa linha.
    pub fn told(&self) -> String {
        let mut all = Vec::new();
        if !self.processor.is_empty() {
            all.push(format!(
                "processador {} ({} núcleos lógicos)",
                self.processor, self.cores
            ));
        }
        if !self.gpus.is_empty() {
            all.push(format!("placa {}", self.gpus.join(" + ")));
        }
        all.join(", ")
    }
}

#[cfg(windows)]
fn text(key: &str, name: &str) -> Option<String> {
    use windows::Win32::System::Registry::{HKEY_LOCAL_MACHINE, RRF_RT_REG_SZ, RegGetValueW};
    use windows::core::HSTRING;
    let mut buffer = [0u16; 256];
    let mut size = size_of_val(&buffer) as u32;
    // SAFETY: escreve no máximo `size` bytes em `buffer`.
    let done = unsafe {
        RegGetValueW(
            HKEY_LOCAL_MACHINE,
            &HSTRING::from(key),
            &HSTRING::from(name),
            RRF_RT_REG_SZ,
            None,
            Some(buffer.as_mut_ptr().cast()),
            Some(&mut size),
        )
    };
    let text = String::from_utf16_lossy(&buffer[..(size as usize / 2).min(buffer.len())]);
    let text = text.trim_end_matches('\0').split_whitespace();
    let text = text.collect::<Vec<_>>().join(" ");
    (done.is_ok() && !text.is_empty()).then_some(text)
}

#[cfg(windows)]
fn processor() -> String {
    let key = r"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
    text(key, "ProcessorNameString").unwrap_or_default()
}

/// Pelo registro do Windows: perguntar ao DirectX carregaria o driver só para isto.
#[cfg(windows)]
fn gpus() -> Vec<String> {
    let class = r"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    let mut all: Vec<String> = Vec::new();
    for i in 0..16 {
        let key = format!(r"{class}\{i:04}");
        // As de mentira (tela remota, monitor virtual) não são PCI.
        let real =
            text(&key, "MatchingDeviceId").is_some_and(|id| id.to_lowercase().starts_with("pci"));
        if let Some(name) = text(&key, "DriverDesc").filter(|_| real) {
            let driver = text(&key, "DriverVersion").unwrap_or_default();
            all.push(format!("{name} (driver {driver})"));
        }
    }
    all.dedup();
    all
}

#[cfg(windows)]
fn memory_gb() -> u64 {
    use windows::Win32::System::SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX};
    let mut status = MEMORYSTATUSEX {
        dwLength: size_of::<MEMORYSTATUSEX>() as u32,
        ..Default::default()
    };
    // SAFETY: o tamanho está preenchido.
    let done = unsafe { GlobalMemoryStatusEx(&mut status) };
    done.map_or(0, |()| {
        (status.ullTotalPhys as f64 / (1u64 << 30) as f64).round() as u64
    })
}

#[cfg(not(windows))]
fn processor() -> String {
    String::new()
}
#[cfg(not(windows))]
fn gpus() -> Vec<String> {
    Vec::new()
}
#[cfg(not(windows))]
fn memory_gb() -> u64 {
    0
}
