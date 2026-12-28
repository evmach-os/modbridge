//! Protocolo 1.12: o estado do jogo em memória compartilhada (CONTRACTS §8.3), para o SDK ler sem passar pelo jogo.
//!
//! O publicador junta os `TickSnapshot` (como o `StateStore` do bridge) e grava o resultado inteiro num de três espaços.
//! Quem lê confere a sequência antes e depois de copiar; o jogo nunca espera por ninguém. Eventos não passam por aqui.

use std::collections::BTreeMap;
use std::sync::atomic::{AtomicI64, AtomicU32, AtomicU64, Ordering, fence};
use std::sync::{Arc, Mutex};

use prost::Message;
use tracing::warn;

use crate::v1::{EntityState, TickSnapshot, VrFrame, WorldState};

pub const MAPPING_PREFIX: &str = "Local\\ModBridge.State.";

const MAGIC: u32 = 0x5453_424D; // "MBST"
const LAYOUT: u32 = 1;
const HEADER: usize = 64;
const SLOT_HEADER: usize = 64;
const SLOTS: usize = 3;
/// Cabe com folga: 200 entidades ocupam perto de 100 KB.
const SLOT_SIZE: usize = 1 << 20;
/// Protocolo 1.13: depois do estado vem outra área igual, com espaços menores, para o quadro de VR.
const VR_SLOT_SIZE: usize = 4096;
const TOTAL: usize = STATE.size() + VR.size();

const OFF_MAGIC: usize = 0;
const OFF_LAYOUT: usize = 4;
const OFF_SLOTS: usize = 8;
const OFF_SLOT_SIZE: usize = 12;
const OFF_WRITE_SEQ: usize = 16;
const OFF_LATEST: usize = 24;
const OFF_PID: usize = 28;
const OFF_VALID_US: usize = 32;
/// Onde começa a área do VR (só no cabeçalho do estado). 0 = o jogo não tem VR.
const OFF_VR: usize = 40;

const SLOT_SEQ: usize = 0;
const SLOT_CAPTURED_US: usize = 8;
const SLOT_PUBLISHED_US: usize = 16;
const SLOT_LEN: usize = 24;
const SLOT_COST_US: usize = 28;

/// Um cabeçalho com os três espaços dele.
#[derive(Clone, Copy)]
struct Area {
    base: usize,
    slot_size: usize,
}

const STATE: Area = Area {
    base: 0,
    slot_size: SLOT_SIZE,
};
const VR: Area = Area {
    base: STATE.size(),
    slot_size: VR_SLOT_SIZE,
};

impl Area {
    const fn size(self) -> usize {
        HEADER + SLOTS * (SLOT_HEADER + self.slot_size)
    }

    fn slot_header(self, i: usize) -> usize {
        self.base + HEADER + i * SLOT_HEADER
    }

    fn slot_data(self, i: usize) -> usize {
        self.base + HEADER + SLOTS * SLOT_HEADER + i * self.slot_size
    }
}

/// Memória onde o layout é gravado: a compartilhada ou, nos testes, uma comum.
struct Region {
    ptr: *mut u8,
    #[cfg(windows)]
    mapping: *mut core::ffi::c_void,
}

// SAFETY: a região é do processo inteiro; cada área só é escrita por quem tem `&mut` do publicador dela, e o resto do
// acesso é atômico.
unsafe impl Send for Region {}
// SAFETY: idem.
unsafe impl Sync for Region {}

impl Region {
    fn u32(&self, off: usize) -> &AtomicU32 {
        assert!(off.is_multiple_of(4) && off + 4 <= TOTAL);
        // SAFETY: dentro dos limites e alinhado (a base é alinhada a 64 KiB).
        unsafe { AtomicU32::from_ptr(self.ptr.add(off).cast()) }
    }

    fn u64(&self, off: usize) -> &AtomicU64 {
        assert!(off.is_multiple_of(8) && off + 8 <= TOTAL);
        // SAFETY: idem.
        unsafe { AtomicU64::from_ptr(self.ptr.add(off).cast()) }
    }

    fn i64(&self, off: usize) -> &AtomicI64 {
        assert!(off.is_multiple_of(8) && off + 8 <= TOTAL);
        // SAFETY: idem.
        unsafe { AtomicI64::from_ptr(self.ptr.add(off).cast()) }
    }

    fn write(&self, off: usize, data: &[u8]) {
        assert!(off + data.len() <= TOTAL);
        // SAFETY: destino dentro da região; `data` é memória comum, sem sobreposição.
        unsafe { std::ptr::copy_nonoverlapping(data.as_ptr(), self.ptr.add(off), data.len()) };
    }
}

#[cfg(windows)]
mod win {
    use core::ffi::c_void;

    #[link(name = "kernel32")]
    unsafe extern "system" {
        pub fn CreateFileMappingW(
            file: *mut c_void,
            attrs: *const c_void,
            protect: u32,
            high: u32,
            low: u32,
            name: *const u16,
        ) -> *mut c_void;
        pub fn MapViewOfFile(
            mapping: *mut c_void,
            access: u32,
            high: u32,
            low: u32,
            bytes: usize,
        ) -> *mut c_void;
        pub fn UnmapViewOfFile(view: *const c_void) -> i32;
        pub fn CloseHandle(handle: *mut c_void) -> i32;
        pub fn GetLastError() -> u32;
    }

    pub const PAGE_READWRITE: u32 = 4;
    pub const FILE_MAP_WRITE: u32 = 2;
    pub const ERROR_ALREADY_EXISTS: u32 = 183;
}

#[cfg(windows)]
impl Region {
    /// Só quem é do usuário atual abre: é a permissão padrão de um objeto em `Local\`.
    fn create(name: &str) -> Result<Region, String> {
        let wide: Vec<u16> = name.encode_utf16().chain([0]).collect();
        // SAFETY: nome terminado em zero e vivo durante a chamada; o handle é fechado abaixo ou no Drop.
        unsafe {
            let mapping = win::CreateFileMappingW(
                -1isize as *mut _,
                std::ptr::null(),
                win::PAGE_READWRITE,
                0,
                TOTAL as u32,
                wide.as_ptr(),
            );
            if mapping.is_null() {
                return Err(format!("CreateFileMapping: erro {}", win::GetLastError()));
            }
            if win::GetLastError() == win::ERROR_ALREADY_EXISTS {
                win::CloseHandle(mapping);
                return Err("já existe outro com este nome".into());
            }
            let view = win::MapViewOfFile(mapping, win::FILE_MAP_WRITE, 0, 0, TOTAL);
            if view.is_null() {
                let code = win::GetLastError();
                win::CloseHandle(mapping);
                return Err(format!("MapViewOfFile: erro {code}"));
            }
            Ok(Region {
                ptr: view.cast(),
                mapping,
            })
        }
    }
}

#[cfg(windows)]
impl Drop for Region {
    fn drop(&mut self) {
        // Quem ainda segura o mapeamento vê que ninguém mais escreve.
        self.i64(OFF_VALID_US).store(0, Ordering::Release);
        self.i64(VR.base + OFF_VALID_US).store(0, Ordering::Release);
        // SAFETY: obtidos em `create`, liberados só aqui.
        unsafe {
            win::UnmapViewOfFile(self.ptr.cast());
            win::CloseHandle(self.mapping);
        }
    }
}

#[cfg(not(windows))]
impl Region {
    fn create(_name: &str) -> Result<Region, String> {
        Err("só no Windows".into())
    }
}

/// O mapeamento da instância: um só para o estado e o VR, criado por quem publicar primeiro.
struct Mapping {
    name: String,
    opened: Mutex<Option<Result<Arc<Region>, ()>>>,
}

impl Mapping {
    fn get(&self) -> Option<Arc<Region>> {
        let mut opened = self.opened.lock().unwrap_or_else(|e| e.into_inner());
        opened
            .get_or_insert_with(|| match Region::create(&self.name) {
                Ok(r) => {
                    init(&r, STATE);
                    Ok(Arc::new(r))
                }
                Err(e) => {
                    warn!(
                        "memória compartilhada do estado indisponível ({e}); segue só pelo bridge"
                    );
                    Err(())
                }
            })
            .clone()
            .ok()
    }
}

/// Junta e publica o estado. Sem o mapeamento, não faz nada: o SDK segue pelo caminho de sempre.
pub struct StatePublisher {
    mapping: Arc<Mapping>,
    region: Option<Arc<Region>>,
    failed: bool,
    seq: u64,
    synced: bool,
    entities: BTreeMap<String, EntityState>,
    world: Option<WorldState>,
    buffer: Vec<u8>,
}

impl StatePublisher {
    /// O mapeamento só nasce no primeiro estado completo.
    pub fn new(instance_id: &str) -> Self {
        StatePublisher {
            mapping: Arc::new(Mapping {
                name: format!("{MAPPING_PREFIX}{instance_id}"),
                opened: Mutex::new(None),
            }),
            region: None,
            failed: instance_id.is_empty(),
            seq: 0,
            synced: false,
            entities: BTreeMap::new(),
            world: None,
            buffer: Vec::new(),
        }
    }

    /// Protocolo 1.13: quem publica o quadro de VR no mesmo mapeamento.
    pub fn vr(&self) -> VrPublisher {
        VrPublisher {
            mapping: self.mapping.clone(),
            region: None,
            failed: self.failed,
            seq: 0,
            buffer: Vec::new(),
        }
    }

    /// Junta um snapshot e publica o resultado.
    pub fn apply(&mut self, snap: &TickSnapshot) {
        if self.failed {
            return;
        }
        if snap.full {
            self.entities.clear();
            self.world = None;
            self.synced = true;
        }
        if !self.synced {
            return; // delta antes do completo: o jogo ainda vai mandar o completo
        }
        for e in &snap.entities {
            let Some(id) = e
                .r#ref
                .as_ref()
                .map(|r| r.id.clone())
                .filter(|id| !id.is_empty())
            else {
                continue;
            };
            let mut e = e.clone();
            if let Some(old) = self.entities.get(&id) {
                if e.goals.is_empty() {
                    e.goals = old.goals.clone();
                }
                if !old.parameters.is_empty() {
                    let mut all = old.parameters.clone();
                    all.extend(std::mem::take(&mut e.parameters));
                    e.parameters = all;
                }
            }
            self.entities.insert(id, e);
        }
        for id in &snap.removed {
            self.entities.remove(id);
        }
        if snap.world.is_some() {
            self.world = snap.world.clone();
        }
        self.publish(snap);
    }

    /// [`Self::apply`] a partir dos bytes do protobuf (o jogo simulado usa os tipos do bridge, não os daqui).
    pub fn apply_encoded(&mut self, snapshot: &[u8]) {
        if let Ok(snap) = TickSnapshot::decode(snapshot) {
            self.apply(&snap);
        }
    }

    /// O jogo olhou de novo e nada mudou.
    pub fn confirm(&self, captured_us: i64) {
        if let (Some(r), true) = (&self.region, self.synced) {
            r.i64(OFF_VALID_US).store(captured_us, Ordering::Release);
        }
    }

    /// Conexão caiu: o estado deixa de valer até o próximo completo.
    pub fn close(&mut self) {
        self.synced = false;
        if let Some(r) = &self.region {
            r.i64(OFF_VALID_US).store(0, Ordering::Release);
        }
    }

    fn publish(&mut self, snap: &TickSnapshot) {
        let frame = TickSnapshot {
            seq: snap.seq,
            game_time_ms: snap.game_time_ms,
            full: true,
            entities: self.entities.values().cloned().collect(),
            world: self.world.clone(),
            side: snap.side,
            captured_us: snap.captured_us,
            capture_cost_us: snap.capture_cost_us,
            ..Default::default()
        };
        self.buffer.clear();
        if frame.encoded_len() > SLOT_SIZE {
            self.close();
            self.failed = true;
            warn!(
                "estado grande demais para a memória compartilhada ({} entidades); segue só pelo bridge",
                self.entities.len()
            );
            return;
        }
        if frame.encode(&mut self.buffer).is_err() {
            return;
        }
        if self.region.is_none() {
            self.region = self.mapping.get();
            self.failed = self.region.is_none();
        }
        let Some(r) = &self.region else { return };
        self.seq += 1;
        write_slot(
            r,
            STATE,
            self.seq,
            &self.buffer,
            snap.captured_us,
            snap.capture_cost_us,
        );
    }
}

/// Publica o quadro de VR. Anda sozinho: o quadro não espera a gravação do estado.
pub struct VrPublisher {
    mapping: Arc<Mapping>,
    region: Option<Arc<Region>>,
    failed: bool,
    seq: u64,
    buffer: Vec<u8>,
}

impl VrPublisher {
    pub fn publish(&mut self, frame: &VrFrame) {
        self.buffer.clear();
        if self.failed
            || frame.encoded_len() > VR_SLOT_SIZE
            || frame.encode(&mut self.buffer).is_err()
        {
            return; // um quadro grande demais (texto de falha enorme) segue só pelo bridge
        }
        self.publish_buffer(frame.captured_us);
    }

    /// [`Self::publish`] a partir dos bytes do protobuf (ver [`StatePublisher::apply_encoded`]).
    pub fn publish_encoded(&mut self, frame: &[u8]) {
        if let Ok(frame) = VrFrame::decode(frame) {
            self.publish(&frame);
        }
    }

    /// Conexão caiu: o quadro deixa de valer.
    pub fn close(&mut self) {
        if let Some(r) = &self.region {
            r.i64(VR.base + OFF_VALID_US).store(0, Ordering::Release);
        }
    }

    fn publish_buffer(&mut self, captured_us: i64) {
        if self.region.is_none() {
            self.region = self.mapping.get();
            self.failed = self.region.is_none();
            if let Some(r) = &self.region {
                init(r, VR);
                r.u32(OFF_VR).store(VR.base as u32, Ordering::Release);
            }
        }
        let Some(r) = &self.region else { return };
        self.seq += 1;
        write_slot(r, VR, self.seq, &self.buffer, captured_us, 0);
    }
}

fn init(r: &Region, a: Area) {
    r.u32(a.base + OFF_SLOTS)
        .store(SLOTS as u32, Ordering::Relaxed);
    r.u32(a.base + OFF_SLOT_SIZE)
        .store(a.slot_size as u32, Ordering::Relaxed);
    r.u32(a.base + OFF_PID)
        .store(std::process::id(), Ordering::Relaxed);
    r.u32(a.base + OFF_LAYOUT).store(LAYOUT, Ordering::Relaxed);
    r.u32(a.base + OFF_MAGIC).store(MAGIC, Ordering::Release); // por último: antes disso ninguém confia no resto
}

fn write_slot(r: &Region, a: Area, seq: u64, data: &[u8], captured_us: i64, cost_us: u32) {
    let i = seq as usize % SLOTS;
    let h = a.slot_header(i);
    r.u64(h + SLOT_SEQ).store(0, Ordering::Relaxed);
    fence(Ordering::SeqCst); // o 0 aparece antes de qualquer byte novo
    r.write(a.slot_data(i), data);
    r.u32(h + SLOT_LEN)
        .store(data.len() as u32, Ordering::Relaxed);
    r.u32(h + SLOT_COST_US).store(cost_us, Ordering::Relaxed);
    r.i64(h + SLOT_CAPTURED_US)
        .store(captured_us, Ordering::Relaxed);
    r.i64(h + SLOT_PUBLISHED_US)
        .store(crate::link::unix_us(), Ordering::Relaxed);
    r.u64(h + SLOT_SEQ).store(seq, Ordering::Release);
    r.u32(a.base + OFF_LATEST)
        .store(i as u32, Ordering::Release);
    r.i64(a.base + OFF_VALID_US)
        .store(captured_us, Ordering::Release);
    r.u64(a.base + OFF_WRITE_SEQ).store(seq, Ordering::Release);
}

#[cfg(all(test, windows))]
mod tests {
    use super::*;
    use crate::v1::{EntityRef, Vec3, VrStatus};
    use std::sync::atomic::AtomicBool;

    fn entity(id: &str, x: f64) -> EntityState {
        EntityState {
            r#ref: Some(EntityRef {
                id: id.into(),
                ..Default::default()
            }),
            position: Some(Vec3 { x, y: x, z: x }),
            ..Default::default()
        }
    }

    fn snap(full: bool, entities: Vec<EntityState>, removed: &[&str], at: i64) -> TickSnapshot {
        TickSnapshot {
            full,
            entities,
            removed: removed.iter().map(|s| s.to_string()).collect(),
            captured_us: at,
            ..Default::default()
        }
    }

    /// O que o SDK faz: confere a sequência antes e depois da cópia.
    fn read(r: &Region) -> Option<TickSnapshot> {
        read_area(r, STATE)
    }

    fn read_area<M: Message + Default>(r: &Region, a: Area) -> Option<M> {
        for _ in 0..1000 {
            let seq = r.u64(a.base + OFF_WRITE_SEQ).load(Ordering::Acquire);
            if seq == 0 {
                return None;
            }
            let i = r.u32(a.base + OFF_LATEST).load(Ordering::Acquire) as usize;
            let h = a.slot_header(i);
            let before = r.u64(h + SLOT_SEQ).load(Ordering::Acquire);
            let len = r.u32(h + SLOT_LEN).load(Ordering::Relaxed) as usize;
            if before == 0 || len > a.slot_size {
                continue;
            }
            let mut copy = vec![0u8; len];
            // SAFETY: dentro do espaço i; a cópia só é usada se a sequência não mudou.
            unsafe {
                std::ptr::copy_nonoverlapping(r.ptr.add(a.slot_data(i)), copy.as_mut_ptr(), len)
            };
            fence(Ordering::SeqCst);
            if r.u64(h + SLOT_SEQ).load(Ordering::Relaxed) == before {
                return Some(M::decode(&copy[..]).expect("quadro inteiro"));
            }
        }
        panic!("não conseguiu ler");
    }

    fn unique(what: &str) -> String {
        format!(
            "teste-{what}-{}-{}",
            std::process::id(),
            crate::link::unix_us()
        )
    }

    #[test]
    fn merges_deltas_and_marks_when_it_is_valid() {
        let mut p = StatePublisher::new(&unique("junta"));
        p.apply(&snap(false, vec![entity("a", 1.0)], &[], 5));
        assert!(p.region.is_none(), "delta antes do completo não vale");

        p.apply(&snap(
            true,
            vec![entity("a", 1.0), entity("b", 2.0)],
            &[],
            10,
        ));
        p.apply(&snap(false, vec![entity("a", 3.0)], &["b"], 20));
        let r = p.region.as_ref().unwrap();
        let got = read(r).unwrap();
        assert!(got.full);
        assert_eq!(got.entities.len(), 1);
        assert_eq!(got.entities[0].position.as_ref().unwrap().x, 3.0);
        assert_eq!(r.i64(OFF_VALID_US).load(Ordering::Acquire), 20);

        p.confirm(30);
        assert_eq!(
            p.region
                .as_ref()
                .unwrap()
                .i64(OFF_VALID_US)
                .load(Ordering::Acquire),
            30
        );
        p.close();
        p.confirm(40);
        assert_eq!(
            p.region
                .as_ref()
                .unwrap()
                .i64(OFF_VALID_US)
                .load(Ordering::Acquire),
            0,
            "caiu: não vale até o completo"
        );
    }

    #[test]
    fn a_second_writer_with_the_same_name_gives_up() {
        let name = unique("dois");
        let (mut a, mut b) = (StatePublisher::new(&name), StatePublisher::new(&name));
        a.apply(&snap(true, vec![entity("a", 1.0)], &[], 1));
        b.apply(&snap(true, vec![entity("b", 2.0)], &[], 2));
        assert!(b.failed && b.region.is_none());
        assert_eq!(
            read(a.region.as_ref().unwrap()).unwrap().entities[0]
                .r#ref
                .as_ref()
                .unwrap()
                .id,
            "a"
        );
    }

    #[test]
    fn vr_frames_share_the_mapping_without_touching_the_state() {
        let mut p = StatePublisher::new(&unique("vr"));
        let mut vr = p.vr();
        // O VR pode começar antes do primeiro estado completo.
        vr.publish(&VrFrame {
            captured_us: 7,
            status: Some(VrStatus {
                active: true,
                ..Default::default()
            }),
            ..Default::default()
        });
        let r = vr.region.clone().unwrap();
        assert_eq!(r.u32(OFF_VR).load(Ordering::Acquire) as usize, VR.base);
        assert_eq!(
            r.u64(OFF_WRITE_SEQ).load(Ordering::Acquire),
            0,
            "ainda não há estado"
        );
        assert_eq!(
            r.u32(OFF_LAYOUT).load(Ordering::Acquire),
            1,
            "quem lê o layout 1 continua lendo"
        );

        p.apply(&snap(true, vec![entity("a", 1.0)], &[], 10));
        for i in 0..5 {
            vr.publish(&VrFrame {
                captured_us: 20 + i,
                ..Default::default()
            });
        }
        assert_eq!(read(&r).unwrap().entities.len(), 1);
        assert_eq!(r.i64(OFF_VALID_US).load(Ordering::Acquire), 10);
        assert_eq!(read_area::<VrFrame>(&r, VR).unwrap().captured_us, 24);
        assert_eq!(r.i64(VR.base + OFF_VALID_US).load(Ordering::Acquire), 24);

        vr.close();
        assert_eq!(r.i64(VR.base + OFF_VALID_US).load(Ordering::Acquire), 0);
        assert_eq!(
            r.i64(OFF_VALID_US).load(Ordering::Acquire),
            10,
            "o estado continua valendo"
        );

        let huge = VrStatus {
            failure: "x".repeat(VR_SLOT_SIZE),
            ..Default::default()
        };
        vr.publish(&VrFrame {
            captured_us: 30,
            status: Some(huge),
            ..Default::default()
        });
        assert_eq!(
            read_area::<VrFrame>(&r, VR).unwrap().captured_us,
            24,
            "grande demais: fica de fora"
        );
    }

    #[test]
    fn readers_never_see_a_torn_state() {
        let mut p = StatePublisher::new(&unique("rasgo"));
        let all = |x: f64| {
            (0..60)
                .map(|i| entity(&format!("e{i:02}"), x))
                .collect::<Vec<_>>()
        };
        p.apply(&snap(true, all(0.0), &[], 1));
        let ptr = p.region.as_ref().unwrap().ptr as usize;
        let stop = Arc::new(AtomicBool::new(false));
        let readers: Vec<_> = (0..3)
            .map(|_| {
                let stop = stop.clone();
                std::thread::spawn(move || {
                    // Sem Drop: a região é do publicador, que vive até o fim do teste.
                    let r = std::mem::ManuallyDrop::new(Region {
                        ptr: ptr as *mut u8,
                        mapping: std::ptr::null_mut(),
                    });
                    let (mut reads, mut last) = (0u64, 0.0);
                    while !stop.load(Ordering::Relaxed) {
                        let got = read(&r).unwrap();
                        let x = got.entities[0].position.as_ref().unwrap().x;
                        assert_eq!(got.entities.len(), 60);
                        assert!(
                            got.entities
                                .iter()
                                .all(|e| e.position.as_ref().unwrap().x == x),
                            "estado pela metade"
                        );
                        assert!(x >= last, "voltou no tempo");
                        last = x;
                        reads += 1;
                    }
                    reads
                })
            })
            .collect();
        for n in 1..20_000 {
            p.apply(&snap(false, all(n as f64), &[], n));
        }
        stop.store(true, Ordering::Relaxed);
        for r in readers {
            assert!(r.join().unwrap() > 100);
        }
    }
}
