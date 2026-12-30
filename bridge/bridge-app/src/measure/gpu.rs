//! Quanto cada processo usa da placa de vídeo, pelos contadores do Windows: os mesmos do Gerenciador de Tarefas. O jogo não é tocado.

use std::collections::HashMap;

use windows::Win32::System::Performance::*;
use windows::core::{PCWSTR, w};

/// O que os contadores disseram.
#[derive(Default)]
pub struct Seen {
    /// Processo, motor da placa (3D, cópia, vídeo) e % dele.
    engines: Vec<(u32, String, f64)>,
    memory: Vec<(u32, u64)>,
}

impl Seen {
    /// O motor mais ocupado por estes processos, como no Gerenciador de Tarefas.
    pub fn busy(&self, mine: impl Fn(u32) -> bool) -> f64 {
        let mut all: HashMap<&str, f64> = HashMap::new();
        for (_, engine, busy) in self.engines.iter().filter(|(id, ..)| mine(*id)) {
            *all.entry(engine).or_default() += busy;
        }
        all.into_values().fold(0.0, f64::max).min(100.0)
    }

    pub fn memory(&self, mine: impl Fn(u32) -> bool) -> u64 {
        let all = self.memory.iter().filter(|(id, _)| mine(*id));
        all.map(|(_, bytes)| bytes).sum()
    }
}

pub struct Gpu {
    query: PDH_HQUERY,
    busy: PDH_HCOUNTER,
    memory: PDH_HCOUNTER,
}

// SAFETY: a consulta é usada por uma thread de cada vez.
unsafe impl Send for Gpu {}

impl Drop for Gpu {
    fn drop(&mut self) {
        // SAFETY: é nossa, e só é fechada aqui.
        unsafe { PdhCloseQuery(self.query) };
    }
}

impl Gpu {
    /// `None` = este Windows não tem os contadores.
    pub fn open() -> Option<Self> {
        let mut gpu = Self {
            query: PDH_HQUERY::default(),
            busy: PDH_HCOUNTER::default(),
            memory: PDH_HCOUNTER::default(),
        };
        let busy = w!(r"\GPU Engine(*)\Utilization Percentage");
        let memory = w!(r"\GPU Process Memory(*)\Dedicated Usage");
        // SAFETY: escreve nos nossos três campos.
        let done = unsafe {
            PdhOpenQueryW(PCWSTR::null(), 0, &mut gpu.query) == 0
                && PdhAddEnglishCounterW(gpu.query, busy, 0, &mut gpu.busy) == 0
                && PdhAddEnglishCounterW(gpu.query, memory, 0, &mut gpu.memory) == 0
        };
        done.then_some(gpu)
    }

    /// A primeira leitura ainda não tem com o que comparar, e dá `None`.
    pub fn read(&mut self) -> Option<Seen> {
        // SAFETY: a consulta está aberta.
        if unsafe { PdhCollectQueryData(self.query) } != 0 {
            return None;
        }
        let engines = values(self.busy)?.into_iter();
        let memory = values(self.memory)?.into_iter();
        Some(Seen {
            engines: engines
                .filter(|(_, busy)| *busy > 0.0)
                .filter_map(|(name, busy)| {
                    let (id, engine) = split(&name)?;
                    Some((id, engine.to_string(), busy))
                })
                .collect(),
            memory: memory
                .filter_map(|(name, bytes)| Some((split(&name)?.0, bytes as u64)))
                .collect(),
        })
    }
}

/// `pid_123_luid_0x0_0x1_phys_0_eng_3_engtype_3D`: o processo e o resto.
fn split(name: &str) -> Option<(u32, &str)> {
    let (id, rest) = name.strip_prefix("pid_")?.split_once('_')?;
    Some((id.parse().ok()?, rest))
}

fn values(of: PDH_HCOUNTER) -> Option<Vec<(String, f64)>> {
    const MORE: u32 = 0x8000_07D2;
    let (mut size, mut count) = (0, 0);
    // SAFETY: a primeira chamada só pergunta o tamanho; a segunda escreve no máximo `size` bytes, com os nomes dentro do mesmo espaço.
    unsafe {
        let format = PDH_FMT_DOUBLE;
        let asked = PdhGetFormattedCounterArrayW(of, format, &mut size, &mut count, None);
        if asked != MORE {
            return (asked == 0).then(Vec::new);
        }
        let mut room = vec![0u64; size as usize / 8 + 1];
        let items = room.as_mut_ptr().cast::<PDH_FMT_COUNTERVALUE_ITEM_W>();
        if PdhGetFormattedCounterArrayW(of, format, &mut size, &mut count, Some(items)) != 0 {
            return None;
        }
        let items = std::slice::from_raw_parts(items, count as usize);
        let good = items.iter().filter(|i| i.FmtValue.CStatus <= 1);
        Some(
            good.map(|i| {
                (
                    i.szName.to_string().unwrap_or_default(),
                    i.FmtValue.Anonymous.doubleValue,
                )
            })
            .collect(),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_busiest_engine_counts_and_not_the_sum() {
        let name = "pid_123_luid_0x00000000_0x0000C1A2_phys_0_eng_0_engtype_3D";
        let (id, engine) = split(name).unwrap();
        assert_eq!(id, 123);
        assert_eq!(split("total"), None);
        let one = |id, engine: &str, busy| (id, engine.to_string(), busy);
        let seen = Seen {
            engines: vec![
                one(1, engine, 30.0),
                one(2, engine, 20.0),
                one(1, "copy", 40.0),
                one(9, engine, 90.0),
            ],
            memory: vec![(1, 100), (2, 50), (9, 7)],
        };
        assert_eq!(seen.busy(|id| id < 3), 50.0);
        assert_eq!(seen.memory(|id| id < 3), 150);
        assert_eq!(seen.busy(|_| false), 0.0);
    }
}
