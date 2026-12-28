//! Os objetos únicos do jogo, achados pelo nome da classe. O jogo os cria aos poucos, enquanto abre.

use std::sync::Mutex;
use std::sync::PoisonError;
use std::sync::atomic::{AtomicU64, Ordering::*};
use std::time::Duration;

use mb_loader::classes::Image;
use mb_loader::filelog::FileLog;
use mb_loader::memory::{Memory, ProcessMemory, module_base};

const EVERY: Duration = Duration::from_secs(1);
/// Quanto do executável copiar de uma vez.
const PIECE: usize = 1 << 20;

/// Os que procuramos: quem está no mundo, o progresso da pessoa, o jogo em si, a área, os textos e a mira.
const CLASSES: [&str; 6] = [
    "WorldChrManImp@NS_SPRJ@@",
    "GameDataMan@NS_SPRJ@@",
    "GameMan@NS_SPRJ@@",
    "FieldArea@NS_SPRJ@@",
    "MsgRepositoryImp@NS_SPRJ@@",
    "LockTgtManImp@NS_SPRJ@@",
];

pub const WORLD: usize = 0;
pub const GAME_DATA: usize = 1;
pub const FIELD: usize = 3;
pub const TEXTS: usize = 4;

/// Onde está a variável com o endereço de cada um; 0 = ainda não achada.
static HOLDERS: [AtomicU64; CLASSES.len()] = [const { AtomicU64::new(0) }; CLASSES.len()];
static TABLES: Mutex<Vec<Vec<u32>>> = Mutex::new(Vec::new());

/// O endereço do objeto agora, ou `None` se o jogo não o tem.
pub fn get(which: usize) -> Option<u64> {
    let holder = HOLDERS.get(which)?.load(Acquire);
    ProcessMemory.ptr((holder != 0).then_some(holder)?)
}

fn image() -> Option<Image> {
    let base = module_base();
    let header = ProcessMemory.u32(base + 0x3C)?;
    let size = ProcessMemory.u32(base + u64::from(header) + 24 + 56)? as usize;
    let mut bytes = vec![0; size];
    for (i, piece) in bytes.chunks_mut(PIECE).enumerate() {
        // Um pedaço que não dá para ler fica zerado.
        ProcessMemory.read(base + (i * PIECE) as u64, piece);
    }
    Some(Image { base, bytes })
}

/// Procura até achar todos, numa thread própria.
pub fn watch(log: FileLog) -> Result<(), String> {
    let work = move || {
        loop {
            if look(&log) {
                return;
            }
            std::thread::sleep(EVERY);
        }
    };
    std::thread::Builder::new()
        .name("modbridge-objetos".into())
        .spawn(work)
        .map(drop)
        .map_err(|e| e.to_string())
}

/// Verdadeiro = nada mais a procurar.
fn look(log: &FileLog) -> bool {
    let Some(image) = image() else { return false };
    let mut tables = TABLES.lock().unwrap_or_else(PoisonError::into_inner);
    if tables.is_empty() {
        *tables = CLASSES.iter().map(|c| image.tables(c)).collect();
        for (class, found) in CLASSES.iter().zip(&*tables) {
            if found.is_empty() {
                log.line(format!("o jogo não tem a classe {class}"));
            }
        }
    }
    let mut all = true;
    for ((class, tables), holder) in CLASSES.iter().zip(&*tables).zip(&HOLDERS) {
        if holder.load(Acquire) != 0 || tables.is_empty() {
            continue;
        }
        let found = image.holders(tables, |at| ProcessMemory.u64(at));
        match found.first() {
            Some(at) => {
                holder.store(image.base + u64::from(*at), Release);
                log.line(format!("{class}: em {at:#x} ({} lugares)", found.len()));
            }
            None => all = false,
        }
    }
    all
}
