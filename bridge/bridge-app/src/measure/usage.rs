//! Processador, memória e placa de vídeo de cada parte: o ModBridge (programa, bridge e tela), a IA, o jogo e quem está medindo.

use std::collections::{BTreeMap, HashMap, HashSet};

/// De quem é um processo.
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Hash)]
pub enum Part {
    /// O programa, o bridge e as páginas da tela: é o que tem limite.
    ModBridge,
    /// O motor da IA, que só roda se a pessoa ligar.
    Ai,
    /// O que o programa abriu e não é dele: um compilador, um editor.
    Others,
    Game,
    /// Este comando.
    Meter,
}

/// Um processo do computador.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Process {
    pub id: u32,
    pub parent: u32,
    pub name: String,
}

const OURS: [&str; 3] = [
    "modbridge.exe",
    "modbridge.studio.exe",
    "modbridge-bridge.exe",
];
/// O que desenha a tela do programa.
const PAGES: &str = "msedgewebview2.exe";

/// De quem é cada processo que interessa. `roots` = só estes (e os filhos deles) são o ModBridge; vazio = os que têm o nome dele.
pub fn sort(all: &[Process], me: u32, games: &[u32], roots: &[u32]) -> HashMap<u32, Part> {
    let mut children: HashMap<u32, Vec<&Process>> = HashMap::new();
    for p in all.iter().filter(|p| p.id != p.parent) {
        children.entry(p.parent).or_default().push(p);
    }
    let is_root = |p: &&Process| match roots {
        [] => OURS.contains(&p.name.to_lowercase().as_str()),
        some => some.contains(&p.id),
    };
    let mut found = HashMap::new();
    let mut seen = HashSet::new();
    let mut next: Vec<(&Process, Part)> = (all.iter().filter(is_root))
        .map(|p| (p, Part::ModBridge))
        .collect();
    next.extend(all.iter().filter(|p| p.id == me).map(|p| (p, Part::Meter)));
    next.extend((all.iter().filter(|p| games.contains(&p.id))).map(|p| (p, Part::Game)));
    // Do fim para o começo: o jogo e quem mede ganham do programa que os abriu.
    while let Some((p, part)) = next.pop() {
        if !seen.insert(p.id) {
            continue;
        }
        found.insert(p.id, part);
        for child in children.get(&p.id).into_iter().flatten() {
            let name = child.name.to_lowercase();
            let part = match part {
                Part::ModBridge if name.starts_with("motor") || name.starts_with("llama") => {
                    Part::Ai
                }
                Part::ModBridge if name == PAGES || name == "conhost.exe" => Part::ModBridge,
                Part::ModBridge if OURS.contains(&name.as_str()) => Part::ModBridge,
                Part::ModBridge => Part::Others,
                other => other,
            };
            next.push((child, part));
        }
    }
    found
}

/// O gasto num intervalo.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Use {
    /// Núcleos ocupados: 0,5 = meio.
    pub cores: f64,
    /// Bytes que só ele usa.
    pub private: u64,
    /// % da placa de vídeo e bytes da memória dela. `None` = não medido.
    pub gpu: Option<f64>,
    pub video: Option<u64>,
    pub processes: usize,
}

impl Use {
    fn add(&mut self, other: &Self) {
        self.cores += other.cores;
        self.private += other.private;
        self.processes += other.processes;
    }
}

/// O que se viu num segundo.
#[derive(Debug, Clone, Default)]
pub struct Sample {
    pub parts: BTreeMap<Part, Use>,
    /// Do ModBridge, por nome de processo.
    pub names: BTreeMap<String, Use>,
}

#[cfg(windows)]
pub use real::Watch;

/// Fora do Windows, nada disto é medido.
#[cfg(not(windows))]
pub struct Watch;

#[cfg(not(windows))]
impl Watch {
    pub fn new(_roots: Vec<u32>, _gpu: bool) -> Self {
        Self
    }

    pub fn sample(&mut self, _games: &[u32]) -> Sample {
        Sample::default()
    }
}

#[cfg(windows)]
mod real {
    use std::time::Instant;

    use windows::Win32::Foundation::{CloseHandle, FILETIME, HANDLE};
    use windows::Win32::System::Diagnostics::ToolHelp::*;
    use windows::Win32::System::ProcessStatus::{GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS_EX};
    use windows::Win32::System::Threading::{
        GetProcessTimes, OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION,
    };

    use super::super::gpu::Gpu;
    use super::*;

    struct Handle(HANDLE);
    // SAFETY: um handle de processo vale em qualquer thread.
    unsafe impl Send for Handle {}

    impl Drop for Handle {
        fn drop(&mut self) {
            // SAFETY: é nosso, e só é fechado aqui.
            _ = unsafe { CloseHandle(self.0) };
        }
    }

    struct Known {
        handle: Handle,
        name: String,
        /// Tempo de processador, em unidades de 100 ns, na última vez.
        spent: u64,
    }

    /// Acompanha os processos, de uma leitura para a outra.
    pub struct Watch {
        roots: Vec<u32>,
        known: HashMap<u32, Known>,
        last: Instant,
        gpu: Option<Gpu>,
    }

    impl Watch {
        /// A placa de vídeo só entra se `gpu`: perguntar por ela gasta mais que o resto.
        pub fn new(roots: Vec<u32>, gpu: bool) -> Self {
            let mut watch = Self {
                roots,
                known: HashMap::new(),
                last: Instant::now(),
                gpu: gpu.then(Gpu::open).flatten(),
            };
            _ = watch.sample(&[]);
            watch
        }

        /// O gasto desde a última vez. `games`: os números dos processos dos jogos.
        pub fn sample(&mut self, games: &[u32]) -> Sample {
            let all = processes();
            let parts = sort(&all, std::process::id(), games, &self.roots);
            let seconds = self.last.elapsed().as_secs_f64().max(1e-3);
            self.last = Instant::now();
            // Um número de processo pode ser de outro agora.
            self.known.retain(|id, known| {
                parts.contains_key(id) && all.iter().any(|p| p.id == *id && p.name == known.name)
            });
            let mut out = Sample::default();
            for p in &all {
                let Some(part) = parts.get(&p.id) else {
                    continue;
                };
                let new = !self.known.contains_key(&p.id);
                if new && let Some(handle) = open(p.id) {
                    let (name, spent) = (p.name.clone(), 0);
                    let known = Known {
                        handle,
                        name,
                        spent,
                    };
                    self.known.insert(p.id, known);
                }
                let Some(known) = self.known.get_mut(&p.id) else {
                    continue;
                };
                let spent = spent(&known.handle).unwrap_or(known.spent);
                let before = std::mem::replace(&mut known.spent, spent);
                // Quem acabou de aparecer aqui pode ter anos de vida.
                let ticks = if new { 0 } else { spent.saturating_sub(before) };
                let one = Use {
                    cores: ticks as f64 / 1e7 / seconds,
                    private: private(&known.handle).unwrap_or(0),
                    processes: 1,
                    ..Use::default()
                };
                out.parts.entry(*part).or_default().add(&one);
                if *part == Part::ModBridge {
                    out.names.entry(p.name.clone()).or_default().add(&one);
                }
            }
            if let Some(gpu) = &mut self.gpu
                && let Some(seen) = gpu.read()
            {
                for (part, one) in &mut out.parts {
                    let mine = |id: u32| parts.get(&id) == Some(part);
                    (one.gpu, one.video) = (Some(seen.busy(mine)), Some(seen.memory(mine)));
                }
            }
            out
        }
    }

    fn processes() -> Vec<Process> {
        let mut all = Vec::new();
        // SAFETY: a lista é nossa, e o tamanho da entrada está preenchido.
        unsafe {
            let Ok(list) = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) else {
                return all;
            };
            let list = Handle(list);
            let mut entry = PROCESSENTRY32W {
                dwSize: size_of::<PROCESSENTRY32W>() as u32,
                ..Default::default()
            };
            let mut more = Process32FirstW(list.0, &mut entry);
            while more.is_ok() {
                let name = &entry.szExeFile;
                let end = name.iter().position(|c| *c == 0).unwrap_or(name.len());
                all.push(Process {
                    id: entry.th32ProcessID,
                    parent: entry.th32ParentProcessID,
                    name: String::from_utf16_lossy(&name[..end]),
                });
                more = Process32NextW(list.0, &mut entry);
            }
        }
        all
    }

    fn open(id: u32) -> Option<Handle> {
        // SAFETY: só leitura; sem permissão, é erro.
        let handle = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, id) };
        handle.ok().map(Handle)
    }

    fn spent(of: &Handle) -> Option<u64> {
        let [mut created, mut ended, mut kernel, mut user] = [FILETIME::default(); 4];
        // SAFETY: escreve nas quatro.
        unsafe { GetProcessTimes(of.0, &mut created, &mut ended, &mut kernel, &mut user) }.ok()?;
        let all = |t: FILETIME| u64::from(t.dwHighDateTime) << 32 | u64::from(t.dwLowDateTime);
        Some(all(kernel) + all(user))
    }

    fn private(of: &Handle) -> Option<u64> {
        let mut memory = PROCESS_MEMORY_COUNTERS_EX::default();
        let size = size_of_val(&memory) as u32;
        // SAFETY: a estrutura maior começa pela menor, e o tamanho diz qual é.
        unsafe { GetProcessMemoryInfo(of.0, (&raw mut memory).cast(), size) }.ok()?;
        Some(memory.PrivateUsage as u64)
    }

    #[cfg(test)]
    mod tests {
        use super::*;

        #[test]
        fn this_process_is_seen_working() {
            let mut watch = Watch::new(Vec::new(), false);
            let begun = Instant::now();
            let mut n = 0u64;
            while begun.elapsed().as_millis() < 300 {
                n = std::hint::black_box(n + 1);
            }
            let me = watch.sample(&[]).parts[&Part::Meter];
            assert!(me.cores > 0.3 && me.cores < 64.0, "{me:?}");
            assert!(me.private > 1 << 18, "{me:?}");
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn each_process_has_an_owner() {
        let p = |id, parent, name: &str| Process {
            id,
            parent,
            name: name.into(),
        };
        let all = [
            p(1, 0, "explorer.exe"),
            p(10, 1, "ModBridge.exe"),
            p(11, 10, "modbridge-bridge.exe"),
            p(12, 10, "msedgewebview2.exe"),
            p(13, 12, "msedgewebview2.exe"),
            p(14, 10, "motor-llm.exe"),
            p(15, 14, "llama-server.exe"),
            p(16, 10, "jogo.exe"),
            p(17, 10, "dotnet.exe"),
            p(18, 10, "modbridge.exe"),
            p(19, 18, "conhost.exe"),
            // O navegador de outro programa.
            p(20, 1, "msedgewebview2.exe"),
        ];
        let found = sort(&all, 18, &[16], &[]);
        let of = |part| {
            let mut ids: Vec<_> = (found.iter().filter(|(_, p)| **p == part))
                .map(|(id, _)| *id)
                .collect();
            ids.sort();
            ids
        };
        assert_eq!(of(Part::ModBridge), [10, 11, 12, 13]);
        assert_eq!(of(Part::Ai), [14, 15]);
        assert_eq!(of(Part::Game), [16]);
        assert_eq!(of(Part::Others), [17]);
        assert_eq!(of(Part::Meter), [18, 19]);
        // Só um deles, entre vários abertos.
        let only = sort(&all, 18, &[], &[11]);
        assert_eq!(only.get(&10), None);
        assert_eq!(only[&11], Part::ModBridge);
    }
}
