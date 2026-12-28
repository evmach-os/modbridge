//! Memória compartilhada com o SDK (CONTRACTS §8).
//!
//! * [`FrameWriter`] publica quadros BGRA8 em `Local\ModBridge.Frames` (§8.1): cabeçalho global de
//!   64 bytes, 3 cabeçalhos de slot de 64 bytes e os dados dos slots; publicação estilo *seqlock*.
//! * [`AudioWriter`] escreve um buffer circular em `Local\ModBridge.Audio` (§8.2) e publica
//!   `write_pos` com ordem *release*.
//!
//! O protocolo (offsets, ordem das escritas) é independente de plataforma e opera sobre uma
//! [`Region`] (ponteiro + tamanho). No Windows a região vem de `CreateFileMappingW` +
//! `MapViewOfFile` ([`SharedMemory`]); nos testes também pode vir de um buffer no heap.
//!
//! Todos os inteiros são little-endian (o alvo é x86_64/arm64, ambos little-endian).

// Acessores e métodos auxiliares usados só em parte das plataformas/testes.
#![allow(dead_code)]

use std::sync::atomic::{AtomicI64, AtomicU16, AtomicU32, AtomicU64, Ordering, fence};

use crate::MediaError;

/// Nome do mapeamento de quadros de tela.
pub const FRAMES_MAPPING: &str = "Local\\ModBridge.Frames";
/// Nome do mapeamento de áudio.
pub const AUDIO_MAPPING: &str = "Local\\ModBridge.Audio";

/// Constantes e offsets dos layouts (CONTRACTS §8).
pub(crate) mod layout {
    // ---- §8.1 Frames ----
    pub const FRAMES_MAGIC: u32 = 0x5246_424D; // "MBFR"
    pub const FRAMES_VERSION: u32 = 1;
    pub const FRAMES_HEADER_SIZE: usize = 64;
    pub const SLOT_HEADER_SIZE: usize = 64;
    pub const SLOT_COUNT: u32 = 3;
    pub const DEFAULT_SLOT_SIZE: u32 = 1280 * 720 * 4;
    pub const FORMAT_BGRA8: u32 = 1;

    pub const OFF_MAGIC: usize = 0;
    pub const OFF_VERSION: usize = 4;
    pub const OFF_SLOT_COUNT: usize = 8;
    pub const OFF_SLOT_SIZE: usize = 12;
    pub const OFF_WRITE_SEQ: usize = 16;
    pub const OFF_LATEST_SLOT: usize = 24;

    pub const SLOT_OFF_SEQ: usize = 0;
    pub const SLOT_OFF_TIMESTAMP_US: usize = 8;
    pub const SLOT_OFF_WIDTH: usize = 16;
    pub const SLOT_OFF_HEIGHT: usize = 20;
    pub const SLOT_OFF_STRIDE: usize = 24;
    pub const SLOT_OFF_FORMAT: usize = 28;
    pub const SLOT_OFF_DATA_LEN: usize = 32;

    /// Tamanho total do mapeamento de quadros.
    pub const fn frames_total_size(slot_count: u32, slot_size: u32) -> usize {
        FRAMES_HEADER_SIZE
            + slot_count as usize * SLOT_HEADER_SIZE
            + slot_count as usize * slot_size as usize
    }

    /// Offset do cabeçalho do slot `i`.
    pub const fn slot_header_offset(i: u32) -> usize {
        FRAMES_HEADER_SIZE + i as usize * SLOT_HEADER_SIZE
    }

    /// Offset dos dados do slot `i`.
    pub const fn slot_data_offset(slot_count: u32, slot_size: u32, i: u32) -> usize {
        FRAMES_HEADER_SIZE
            + slot_count as usize * SLOT_HEADER_SIZE
            + i as usize * slot_size as usize
    }

    // ---- §8.2 Áudio ----
    pub const AUDIO_MAGIC: u32 = 0x5541_424D; // "MBAU"
    pub const AUDIO_VERSION: u32 = 1;
    pub const AUDIO_HEADER_SIZE: usize = 64;
    pub const AUDIO_FORMAT_F32LE: u16 = 1;
    pub const AUDIO_FORMAT_S16LE: u16 = 2;

    pub const AOFF_MAGIC: usize = 0;
    pub const AOFF_VERSION: usize = 4;
    pub const AOFF_SAMPLE_RATE: usize = 8;
    pub const AOFF_CHANNELS: usize = 12;
    pub const AOFF_FORMAT: usize = 14;
    pub const AOFF_CAPACITY: usize = 16;
    pub const AOFF_WRITE_POS: usize = 24;
    pub const AOFF_LAST_WRITE_US: usize = 32;

    /// Bytes por amostra de cada formato de áudio.
    pub const fn audio_bytes_per_sample(format: u16) -> u32 {
        match format {
            AUDIO_FORMAT_S16LE => 2,
            _ => 4,
        }
    }

    /// Capacidade padrão: ~4 s de áudio, arredondada para cima para potência de 2
    /// (mínimo 64 KiB, máximo 256 MiB).
    pub fn audio_capacity_for(sample_rate: u32, channels: u16, format: u16) -> u32 {
        let per_sec =
            sample_rate as u64 * channels.max(1) as u64 * audio_bytes_per_sample(format) as u64;
        let want = (per_sec * 4).clamp(64 * 1024, 256 * 1024 * 1024);
        want.next_power_of_two() as u32
    }
}

use layout::*;

/// Região de memória (mapeada ou de teste) com acessores atômicos por offset.
///
/// Os acessos são feitos com operações atômicas sobre a memória mapeada (`Atomic*::from_ptr`), o
/// que dá a semântica *release/acquire* exigida pelo protocolo também entre processos.
#[derive(Clone, Copy)]
pub(crate) struct Region {
    ptr: *mut u8,
    len: usize,
}

impl Region {
    /// # Safety
    /// `ptr` precisa apontar para `len` bytes válidos (leitura e escrita, exceto se o chamador
    /// só ler), alinhados a 8 bytes, que vivam mais que a `Region`.
    pub(crate) unsafe fn new(ptr: *mut u8, len: usize) -> Self {
        Region { ptr, len }
    }

    pub(crate) fn len(&self) -> usize {
        self.len
    }

    fn check(&self, off: usize, size: usize) {
        assert!(
            off.checked_add(size).is_some_and(|end| end <= self.len),
            "acesso fora da região de memória compartilhada (offset {off}, tamanho {size}, região {})",
            self.len
        );
    }

    fn u16_at(&self, off: usize) -> &AtomicU16 {
        self.check(off, 2);
        assert!(off % 2 == 0);
        // SAFETY: dentro dos limites (check) e alinhado (base alinhada a 8 e offset par).
        unsafe { AtomicU16::from_ptr(self.ptr.add(off).cast::<u16>()) }
    }

    fn u32_at(&self, off: usize) -> &AtomicU32 {
        self.check(off, 4);
        assert!(off % 4 == 0);
        // SAFETY: dentro dos limites e alinhado a 4.
        unsafe { AtomicU32::from_ptr(self.ptr.add(off).cast::<u32>()) }
    }

    fn u64_at(&self, off: usize) -> &AtomicU64 {
        self.check(off, 8);
        assert!(off % 8 == 0);
        // SAFETY: dentro dos limites e alinhado a 8.
        unsafe { AtomicU64::from_ptr(self.ptr.add(off).cast::<u64>()) }
    }

    fn i64_at(&self, off: usize) -> &AtomicI64 {
        self.check(off, 8);
        assert!(off % 8 == 0);
        // SAFETY: dentro dos limites e alinhado a 8.
        unsafe { AtomicI64::from_ptr(self.ptr.add(off).cast::<i64>()) }
    }

    pub(crate) fn load_u16(&self, off: usize, o: Ordering) -> u16 {
        self.u16_at(off).load(o)
    }
    pub(crate) fn store_u16(&self, off: usize, v: u16, o: Ordering) {
        self.u16_at(off).store(v, o)
    }
    pub(crate) fn load_u32(&self, off: usize, o: Ordering) -> u32 {
        self.u32_at(off).load(o)
    }
    pub(crate) fn store_u32(&self, off: usize, v: u32, o: Ordering) {
        self.u32_at(off).store(v, o)
    }
    pub(crate) fn load_u64(&self, off: usize, o: Ordering) -> u64 {
        self.u64_at(off).load(o)
    }
    pub(crate) fn store_u64(&self, off: usize, v: u64, o: Ordering) {
        self.u64_at(off).store(v, o)
    }
    pub(crate) fn load_i64(&self, off: usize, o: Ordering) -> i64 {
        self.i64_at(off).load(o)
    }
    pub(crate) fn store_i64(&self, off: usize, v: i64, o: Ordering) {
        self.i64_at(off).store(v, o)
    }

    /// Copia `data` para `off..off+len`.
    pub(crate) fn write_bytes(&self, off: usize, data: &[u8]) {
        self.check(off, data.len());
        // SAFETY: destino dentro da região (check); origem é um slice válido; não há sobreposição
        // porque `data` nunca aponta para dentro da região mapeada.
        unsafe { std::ptr::copy_nonoverlapping(data.as_ptr(), self.ptr.add(off), data.len()) };
    }

    /// Zera `off..off+len`.
    pub(crate) fn zero_bytes(&self, off: usize, len: usize) {
        self.check(off, len);
        // SAFETY: destino dentro da região (check).
        unsafe { std::ptr::write_bytes(self.ptr.add(off), 0, len) };
    }

    /// Copia `off..off+out.len()` para `out`.
    pub(crate) fn read_bytes(&self, off: usize, out: &mut [u8]) {
        self.check(off, out.len());
        // SAFETY: origem dentro da região (check); `out` é um slice exclusivo fora da região.
        unsafe { std::ptr::copy_nonoverlapping(self.ptr.add(off), out.as_mut_ptr(), out.len()) };
    }
}

/// Mapeamento nomeado do Windows (`CreateFileMappingW(INVALID_HANDLE_VALUE, ...)` + view).
#[cfg(windows)]
pub(crate) struct SharedMemory {
    handle: windows::Win32::Foundation::HANDLE,
    view: *mut u8,
    len: usize,
    existed: bool,
}

// SAFETY: o handle e a view pertencem ao processo e podem ser usados/liberados de qualquer thread;
// o acesso concorrente à memória é coordenado pelo protocolo (atômicos) e pelos `&mut` dos writers.
#[cfg(windows)]
unsafe impl Send for SharedMemory {}
// SAFETY: idem; os métodos com `&self` só expõem leituras/escritas atômicas ou cópias delimitadas.
#[cfg(windows)]
unsafe impl Sync for SharedMemory {}

#[cfg(windows)]
impl SharedMemory {
    /// Cria (ou abre, se já existir) o mapeamento `name` com pelo menos `size` bytes pedidos.
    ///
    /// Se o mapeamento já existia (o SDK ainda segura um handle do anterior), a view cobre o
    /// tamanho real dele, que pode ser menor que `size`: confira [`SharedMemory::len`].
    pub(crate) fn create(name: &str, size: usize) -> Result<Self, MediaError> {
        use windows::Win32::Foundation::{
            CloseHandle, ERROR_ALREADY_EXISTS, GetLastError, INVALID_HANDLE_VALUE,
        };
        use windows::Win32::System::Memory::{
            CreateFileMappingW, FILE_MAP_ALL_ACCESS, MEMORY_BASIC_INFORMATION, MapViewOfFile,
            PAGE_READWRITE, VirtualQuery,
        };
        use windows::core::PCWSTR;

        if size == 0 {
            return Err(MediaError::invalid("tamanho de mapeamento zero"));
        }
        let wide = crate::util::to_wide(name);
        let size64 = size as u64;
        // SAFETY: `wide` é uma string UTF-16 terminada em zero viva durante a chamada; o mapeamento
        // é anônimo (paginação do sistema) e o handle retornado é fechado no Drop.
        let handle = unsafe {
            CreateFileMappingW(
                INVALID_HANDLE_VALUE,
                None,
                PAGE_READWRITE,
                (size64 >> 32) as u32,
                (size64 & 0xFFFF_FFFF) as u32,
                PCWSTR(wide.as_ptr()),
            )
        }
        .map_err(|e| MediaError::failed(format!("CreateFileMappingW({name}) falhou: {e}")))?;
        // SAFETY: lê o último erro da thread logo após o CreateFileMappingW bem-sucedido.
        let existed = unsafe { GetLastError() }.0 == ERROR_ALREADY_EXISTS.0;

        // Mapeamento novo: mapeia exatamente `size`. Existente: mapeia tudo (0) e mede.
        let map_len = if existed { 0 } else { size };
        // SAFETY: handle válido recém-criado; offset 0.
        let view = unsafe { MapViewOfFile(handle, FILE_MAP_ALL_ACCESS, 0, 0, map_len) };
        if view.Value.is_null() {
            let err = windows::core::Error::from_thread();
            // SAFETY: handle válido que não será mais usado.
            unsafe {
                let _ = CloseHandle(handle);
            }
            return Err(MediaError::failed(format!(
                "MapViewOfFile({name}) falhou: {err}"
            )));
        }
        let len = if existed {
            // SAFETY: MEMORY_BASIC_INFORMATION é POD; zero é um valor válido.
            let mut mbi: MEMORY_BASIC_INFORMATION = unsafe { std::mem::zeroed() };
            // SAFETY: consulta a região da view recém-mapeada; buffer do tamanho certo.
            let got = unsafe {
                VirtualQuery(
                    Some(view.Value as *const core::ffi::c_void),
                    &mut mbi,
                    std::mem::size_of::<MEMORY_BASIC_INFORMATION>(),
                )
            };
            if got == 0 { 0 } else { mbi.RegionSize }
        } else {
            size
        };
        Ok(SharedMemory {
            handle,
            view: view.Value.cast::<u8>(),
            len,
            existed,
        })
    }

    /// Tamanho utilizável da view, em bytes.
    pub(crate) fn len(&self) -> usize {
        self.len
    }

    /// `true` se o mapeamento já existia quando foi aberto.
    pub(crate) fn existed(&self) -> bool {
        self.existed
    }

    /// Região que cobre a view inteira.
    pub(crate) fn region(&self) -> Region {
        // SAFETY: a view é válida (leitura/escrita) por `len` bytes enquanto `self` viver e é
        // alinhada à granularidade de alocação (64 KiB).
        unsafe { Region::new(self.view, self.len) }
    }
}

#[cfg(windows)]
impl Drop for SharedMemory {
    fn drop(&mut self) {
        use windows::Win32::Foundation::CloseHandle;
        use windows::Win32::System::Memory::{MEMORY_MAPPED_VIEW_ADDRESS, UnmapViewOfFile};
        // SAFETY: view e handle foram obtidos em `create` e são liberados uma única vez aqui.
        unsafe {
            let _ = UnmapViewOfFile(MEMORY_MAPPED_VIEW_ADDRESS {
                Value: self.view.cast::<core::ffi::c_void>(),
            });
            let _ = CloseHandle(self.handle);
        }
    }
}

/// Armazenamento por trás de um writer.
pub(crate) enum Backing {
    /// Mapeamento nomeado real.
    #[cfg(windows)]
    Shared(SharedMemory),
    /// Buffer no heap (testes do protocolo, em qualquer plataforma).
    #[cfg(test)]
    Heap {
        _buf: Vec<u64>,
        ptr: *mut u8,
        len: usize,
    },
}

// SAFETY: a variante Heap só existe em testes e é usada por uma thread por vez; a Shared é Send.
unsafe impl Send for Backing {}

impl Backing {
    #[cfg(test)]
    pub(crate) fn heap(len: usize) -> Self {
        let mut buf = vec![0u64; len.div_ceil(8)];
        let ptr = buf.as_mut_ptr().cast::<u8>();
        Backing::Heap {
            _buf: buf,
            ptr,
            len,
        }
    }

    pub(crate) fn region(&self) -> Region {
        match self {
            #[cfg(windows)]
            Backing::Shared(m) => m.region(),
            #[cfg(test)]
            // SAFETY: ponteiro derivado de `&mut` do Vec, que fica vivo e intocado dentro do enum.
            Backing::Heap { ptr, len, .. } => unsafe { Region::new(*ptr, *len) },
            #[allow(unreachable_patterns)]
            _ => unreachable!("Backing sem variantes nesta plataforma"),
        }
    }

    fn existed(&self) -> bool {
        match self {
            #[cfg(windows)]
            Backing::Shared(m) => m.existed(),
            #[allow(unreachable_patterns)]
            _ => false,
        }
    }
}

/// Informação de um quadro publicado.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub(crate) struct PublishedFrame {
    pub seq: u64,
    pub width: u32,
    pub height: u32,
    pub timestamp_us: i64,
}

/// Escritor do mapeamento de quadros (§8.1).
pub(crate) struct FrameWriter {
    backing: Backing,
    slot_count: u32,
    slot_size: u32,
    seq: u64,
    latest: u32,
}

impl FrameWriter {
    /// Cria/abre `name` com slots de pelo menos `min_slot_size` bytes (nunca menos que o padrão
    /// 1280*720*4).
    ///
    /// Se já existir um mapeamento com esse nome (o SDK ainda segura o anterior):
    /// * grande o bastante → é reaproveitado e a sequência continua de onde parou;
    /// * pequeno demais → tenta por até ~2 s que o leitor o solte (ele percebe `slot_size = 0`
    ///   e reabre) e, se não der, usa o existente com slots menores (os quadros são reduzidos
    ///   para caber).
    #[cfg(windows)]
    pub(crate) fn create(name: &str, min_slot_size: u32) -> Result<Self, MediaError> {
        let slot_size = min_slot_size.max(DEFAULT_SLOT_SIZE);
        let total = frames_total_size(SLOT_COUNT, slot_size);
        let deadline = std::time::Instant::now() + std::time::Duration::from_secs(2);
        // Sequência herdada de um mapeamento anterior que invalidamos durante a espera.
        let mut carried_seq = 0u64;
        loop {
            let shm = SharedMemory::create(name, total)?;
            if !shm.existed() || shm.len() >= total {
                let backing = Backing::Shared(shm);
                return Ok(Self::init(backing, slot_size, carried_seq));
            }
            // Existente e pequeno demais.
            if std::time::Instant::now() >= deadline {
                let avail = shm.len();
                let fallback = (avail
                    .saturating_sub(FRAMES_HEADER_SIZE + SLOT_COUNT as usize * SLOT_HEADER_SIZE)
                    / SLOT_COUNT as usize) as u32;
                let fallback = fallback & !63; // múltiplo de 64
                if fallback < 64 * 64 * 4 {
                    return Err(MediaError::failed(format!(
                        "o mapeamento {name} já existe com {avail} bytes e não pôde ser recriado"
                    )));
                }
                tracing::warn!(
                    mapping = name,
                    available = avail,
                    wanted = total,
                    "mapeamento de quadros existente é pequeno; usando slots de {fallback} bytes"
                );
                return Ok(Self::init(Backing::Shared(shm), fallback, carried_seq));
            }
            // Avisa o leitor (slot_size = 0, magic = 0) e solta nossa referência.
            let r = shm.region();
            if r.len() >= FRAMES_HEADER_SIZE {
                if r.load_u32(OFF_MAGIC, Ordering::Acquire) == FRAMES_MAGIC {
                    carried_seq = carried_seq.max(r.load_u64(OFF_WRITE_SEQ, Ordering::Acquire));
                }
                r.store_u32(OFF_SLOT_SIZE, 0, Ordering::Release);
                r.store_u32(OFF_MAGIC, 0, Ordering::Release);
            }
            drop(shm);
            std::thread::sleep(std::time::Duration::from_millis(50));
        }
    }

    /// Writer sobre um buffer no heap (testes).
    #[cfg(test)]
    pub(crate) fn heap(slot_size: u32) -> Self {
        Self::init(
            Backing::heap(frames_total_size(SLOT_COUNT, slot_size)),
            slot_size,
            0,
        )
    }

    /// Escreve o cabeçalho. Se o mapeamento já existia com o mesmo layout, continua a sequência
    /// (e o cabeçalho fica como está); com layout diferente, reescreve tudo com `write_seq = 0`
    /// ("nenhum quadro"), mas o próximo quadro ainda recebe um número maior que o anterior.
    fn init(backing: Backing, slot_size: u32, carried_seq: u64) -> Self {
        let r = backing.region();
        let magic_ok =
            backing.existed() && r.load_u32(OFF_MAGIC, Ordering::Acquire) == FRAMES_MAGIC;
        let mut seq = carried_seq;
        let mut latest = SLOT_COUNT - 1; // o primeiro quadro vai para o slot 0
        if magic_ok {
            seq = seq.max(r.load_u64(OFF_WRITE_SEQ, Ordering::Acquire));
        }
        let same_layout = magic_ok
            && r.load_u32(OFF_SLOT_COUNT, Ordering::Acquire) == SLOT_COUNT
            && r.load_u32(OFF_SLOT_SIZE, Ordering::Acquire) == slot_size;
        if same_layout {
            let l = r.load_u32(OFF_LATEST_SLOT, Ordering::Acquire);
            if l < SLOT_COUNT {
                latest = l;
            }
        } else {
            // Invalida primeiro (o leitor confere magic/slot_size), depois escreve o layout.
            r.store_u32(OFF_MAGIC, 0, Ordering::Release);
            r.store_u32(OFF_VERSION, FRAMES_VERSION, Ordering::Relaxed);
            r.store_u32(OFF_SLOT_COUNT, SLOT_COUNT, Ordering::Relaxed);
            r.store_u32(OFF_SLOT_SIZE, slot_size, Ordering::Relaxed);
            r.store_u32(OFF_LATEST_SLOT, latest, Ordering::Relaxed);
            r.store_u32(28, 0, Ordering::Relaxed);
            for i in 0..SLOT_COUNT {
                let h = slot_header_offset(i);
                r.store_u64(h + SLOT_OFF_SEQ, 0, Ordering::Relaxed);
                r.store_u32(h + SLOT_OFF_FORMAT, FORMAT_BGRA8, Ordering::Relaxed);
            }
            r.store_u64(OFF_WRITE_SEQ, 0, Ordering::Relaxed);
            fence(Ordering::Release);
            r.store_u32(OFF_MAGIC, FRAMES_MAGIC, Ordering::Release);
        }
        FrameWriter {
            backing,
            slot_count: SLOT_COUNT,
            slot_size,
            seq,
            latest,
        }
    }

    /// Bytes de dados por slot.
    pub(crate) fn slot_size(&self) -> u32 {
        self.slot_size
    }

    /// Último `write_seq` publicado.
    pub(crate) fn last_seq(&self) -> u64 {
        self.seq
    }

    /// Publica um quadro BGRA8 (`data.len()` = `stride * height`).
    ///
    /// Protocolo §8.1: slot `(latest+1) % slot_count`, `seq = 0`, dados e campos, `seq = N`
    /// (release), `latest_slot = i`, `write_seq = N` (release).
    pub(crate) fn write_frame(
        &mut self,
        width: u32,
        height: u32,
        stride: u32,
        data: &[u8],
        timestamp_us: i64,
    ) -> Result<PublishedFrame, MediaError> {
        let needed = stride as usize * height as usize;
        if data.len() < needed || (stride as usize) < width as usize * 4 {
            return Err(MediaError::invalid(format!(
                "quadro inconsistente: {width}x{height}, stride {stride}, {} bytes",
                data.len()
            )));
        }
        if needed > self.slot_size as usize {
            return Err(MediaError::invalid(format!(
                "quadro de {needed} bytes não cabe no slot de {} bytes",
                self.slot_size
            )));
        }
        let r = self.backing.region();
        let i = (self.latest + 1) % self.slot_count;
        let n = self.seq + 1;
        let h = slot_header_offset(i);

        r.store_u64(h + SLOT_OFF_SEQ, 0, Ordering::Relaxed);
        // Nenhuma escrita de dados pode "subir" antes de seq = 0.
        fence(Ordering::Release);
        r.write_bytes(
            slot_data_offset(self.slot_count, self.slot_size, i),
            &data[..needed],
        );
        r.store_i64(h + SLOT_OFF_TIMESTAMP_US, timestamp_us, Ordering::Relaxed);
        r.store_u32(h + SLOT_OFF_WIDTH, width, Ordering::Relaxed);
        r.store_u32(h + SLOT_OFF_HEIGHT, height, Ordering::Relaxed);
        r.store_u32(h + SLOT_OFF_STRIDE, stride, Ordering::Relaxed);
        r.store_u32(h + SLOT_OFF_FORMAT, FORMAT_BGRA8, Ordering::Relaxed);
        r.store_u32(h + SLOT_OFF_DATA_LEN, needed as u32, Ordering::Relaxed);
        r.store_u64(h + SLOT_OFF_SEQ, n, Ordering::Release);
        r.store_u32(OFF_LATEST_SLOT, i, Ordering::Release);
        r.store_u64(OFF_WRITE_SEQ, n, Ordering::Release);

        self.seq = n;
        self.latest = i;
        Ok(PublishedFrame {
            seq: n,
            width,
            height,
            timestamp_us,
        })
    }
}

/// Escritor do buffer circular de áudio (§8.2).
pub(crate) struct AudioWriter {
    backing: Backing,
    capacity: u32,
    frame_bytes: u32,
    write_pos: u64,
    sample_rate: u32,
    channels: u16,
    format: u16,
}

impl AudioWriter {
    /// Cria/abre `name` para o formato dado (capacidade ≈ 4 s, potência de 2).
    ///
    /// Se já existir um mapeamento menor (o SDK ainda segura o anterior), usa a maior potência de 2
    /// que couber. `write_pos` continua monotônico em relação ao mapeamento existente.
    #[cfg(windows)]
    pub(crate) fn create(
        name: &str,
        sample_rate: u32,
        channels: u16,
        format: u16,
    ) -> Result<Self, MediaError> {
        let capacity = audio_capacity_for(sample_rate, channels, format);
        let total = AUDIO_HEADER_SIZE + capacity as usize;
        let shm = SharedMemory::create(name, total)?;
        let capacity = if shm.len() >= total {
            capacity
        } else {
            let avail = shm.len().saturating_sub(AUDIO_HEADER_SIZE);
            if avail < 4096 {
                return Err(MediaError::failed(format!(
                    "o mapeamento {name} já existe com {} bytes",
                    shm.len()
                )));
            }
            // maior potência de 2 <= avail
            let p = 1u64 << (63 - (avail as u64).leading_zeros());
            tracing::warn!(
                mapping = name,
                capacity = p,
                "mapeamento de áudio existente é menor; capacidade reduzida"
            );
            p as u32
        };
        Ok(Self::init(
            Backing::Shared(shm),
            sample_rate,
            channels,
            format,
            capacity,
        ))
    }

    /// Writer sobre um buffer no heap (testes).
    #[cfg(test)]
    pub(crate) fn heap(sample_rate: u32, channels: u16, format: u16, capacity: u32) -> Self {
        let backing = Backing::heap(AUDIO_HEADER_SIZE + capacity as usize);
        Self::init(backing, sample_rate, channels, format, capacity)
    }

    fn init(backing: Backing, sample_rate: u32, channels: u16, format: u16, capacity: u32) -> Self {
        let r = backing.region();
        let frame_bytes = channels.max(1) as u32 * audio_bytes_per_sample(format);
        let mut write_pos = 0u64;
        if backing.existed() && r.load_u32(AOFF_MAGIC, Ordering::Acquire) == AUDIO_MAGIC {
            // Continua monotônico (o leitor guarda read_pos) e alinhado ao quadro de áudio.
            let prev = r.load_u64(AOFF_WRITE_POS, Ordering::Acquire);
            let fb = frame_bytes as u64;
            write_pos = prev.div_ceil(fb) * fb;
        }
        r.store_u32(AOFF_MAGIC, 0, Ordering::Release);
        r.store_u32(AOFF_VERSION, AUDIO_VERSION, Ordering::Relaxed);
        r.store_u32(AOFF_SAMPLE_RATE, sample_rate, Ordering::Relaxed);
        r.store_u16(AOFF_CHANNELS, channels, Ordering::Relaxed);
        r.store_u16(AOFF_FORMAT, format, Ordering::Relaxed);
        r.store_u32(AOFF_CAPACITY, capacity, Ordering::Relaxed);
        r.store_u32(20, 0, Ordering::Relaxed);
        r.store_i64(
            AOFF_LAST_WRITE_US,
            crate::util::now_unix_us(),
            Ordering::Relaxed,
        );
        r.zero_bytes(AUDIO_HEADER_SIZE, capacity as usize);
        fence(Ordering::Release);
        r.store_u64(AOFF_WRITE_POS, write_pos, Ordering::Release);
        r.store_u32(AOFF_MAGIC, AUDIO_MAGIC, Ordering::Release);
        AudioWriter {
            backing,
            capacity,
            frame_bytes,
            write_pos,
            sample_rate,
            channels,
            format,
        }
    }

    /// Capacidade do buffer circular em bytes.
    pub(crate) fn capacity(&self) -> u32 {
        self.capacity
    }

    /// Tamanho de um quadro de áudio (`channels * bytes_por_amostra`).
    pub(crate) fn frame_bytes(&self) -> u32 {
        self.frame_bytes
    }

    /// Total de bytes já escritos (monotônico).
    pub(crate) fn write_pos(&self) -> u64 {
        self.write_pos
    }

    /// `true` se o formato do writer é o informado.
    pub(crate) fn same_format(&self, sample_rate: u32, channels: u16, format: u16) -> bool {
        self.sample_rate == sample_rate && self.channels == channels && self.format == format
    }

    /// Escreve amostras (`data.len()` deve ser múltiplo de `frame_bytes`; o excesso é descartado).
    pub(crate) fn write(&mut self, data: &[u8], timestamp_us: i64) {
        let len = data.len() - data.len() % self.frame_bytes as usize;
        self.write_impl(Some(&data[..len]), len, timestamp_us);
    }

    /// Escreve `len` bytes de silêncio (zeros), arredondado para baixo ao quadro de áudio.
    pub(crate) fn write_silence(&mut self, len: usize, timestamp_us: i64) {
        let len = len - len % self.frame_bytes as usize;
        self.write_impl(None, len, timestamp_us);
    }

    fn write_impl(&mut self, data: Option<&[u8]>, len: usize, timestamp_us: i64) {
        if len == 0 {
            return;
        }
        let r = self.backing.region();
        let cap = self.capacity as u64;
        let total = len as u64;
        // Só os últimos `cap` bytes podem sobreviver no buffer.
        let skip = total.saturating_sub(cap);
        let mut pos = self.write_pos + skip;
        let mut src_off = skip as usize;
        let mut remaining = (total - skip) as usize;
        while remaining > 0 {
            let ring_off = (pos % cap) as usize;
            let n = remaining.min(cap as usize - ring_off);
            match data {
                Some(d) => r.write_bytes(AUDIO_HEADER_SIZE + ring_off, &d[src_off..src_off + n]),
                None => r.zero_bytes(AUDIO_HEADER_SIZE + ring_off, n),
            }
            pos += n as u64;
            src_off += n;
            remaining -= n;
        }
        self.write_pos += total;
        r.store_i64(AOFF_LAST_WRITE_US, timestamp_us, Ordering::Relaxed);
        r.store_u64(AOFF_WRITE_POS, self.write_pos, Ordering::Release);
    }
}

/// Leitor de teste: implementa o lado do SDK dos protocolos §8.1/§8.2.
#[cfg(test)]
pub(crate) mod reader {
    use super::*;

    #[derive(Debug, Clone, PartialEq, Eq)]
    pub(crate) struct ReadFrame {
        pub seq: u64,
        pub width: u32,
        pub height: u32,
        pub stride: u32,
        pub format: u32,
        pub timestamp_us: i64,
        pub data: Vec<u8>,
    }

    /// Lê o último quadro publicado (None se nenhum).
    pub(crate) fn read_latest_frame(r: &Region) -> Option<ReadFrame> {
        for _ in 0..1000 {
            if r.load_u32(OFF_MAGIC, Ordering::Acquire) != FRAMES_MAGIC {
                return None;
            }
            let slot_count = r.load_u32(OFF_SLOT_COUNT, Ordering::Acquire);
            let slot_size = r.load_u32(OFF_SLOT_SIZE, Ordering::Acquire);
            let n = r.load_u64(OFF_WRITE_SEQ, Ordering::Acquire);
            if n == 0 {
                return None;
            }
            let i = r.load_u32(OFF_LATEST_SLOT, Ordering::Acquire);
            if i >= slot_count {
                continue;
            }
            let h = slot_header_offset(i);
            if r.load_u64(h + SLOT_OFF_SEQ, Ordering::Acquire) != n {
                continue;
            }
            let width = r.load_u32(h + SLOT_OFF_WIDTH, Ordering::Relaxed);
            let height = r.load_u32(h + SLOT_OFF_HEIGHT, Ordering::Relaxed);
            let stride = r.load_u32(h + SLOT_OFF_STRIDE, Ordering::Relaxed);
            let format = r.load_u32(h + SLOT_OFF_FORMAT, Ordering::Relaxed);
            let len = r.load_u32(h + SLOT_OFF_DATA_LEN, Ordering::Relaxed);
            let ts = r.load_i64(h + SLOT_OFF_TIMESTAMP_US, Ordering::Relaxed);
            if len > slot_size {
                continue;
            }
            let mut data = vec![0u8; len as usize];
            r.read_bytes(slot_data_offset(slot_count, slot_size, i), &mut data);
            fence(Ordering::Acquire);
            if r.load_u64(h + SLOT_OFF_SEQ, Ordering::Relaxed) != n {
                continue;
            }
            return Some(ReadFrame {
                seq: n,
                width,
                height,
                stride,
                format,
                timestamp_us: ts,
                data,
            });
        }
        None
    }

    /// Leitor de áudio com `read_pos` próprio.
    pub(crate) struct AudioReader {
        pub read_pos: u64,
        pub overruns: u32,
    }

    impl AudioReader {
        pub(crate) fn new(r: &Region) -> Self {
            AudioReader {
                read_pos: r.load_u64(AOFF_WRITE_POS, Ordering::Acquire),
                overruns: 0,
            }
        }

        /// Lê tudo que estiver disponível.
        pub(crate) fn read(&mut self, r: &Region) -> Vec<u8> {
            let cap = r.load_u32(AOFF_CAPACITY, Ordering::Acquire) as u64;
            let wp = r.load_u64(AOFF_WRITE_POS, Ordering::Acquire);
            if wp - self.read_pos > cap {
                self.overruns += 1;
                self.read_pos = wp - cap;
            }
            let mut out = vec![0u8; (wp - self.read_pos) as usize];
            let mut pos = self.read_pos;
            let mut done = 0usize;
            while done < out.len() {
                let off = (pos % cap) as usize;
                let n = (out.len() - done).min(cap as usize - off);
                r.read_bytes(AUDIO_HEADER_SIZE + off, &mut out[done..done + n]);
                done += n;
                pos += n as u64;
            }
            self.read_pos = wp;
            out
        }
    }

    /// Abre um mapeamento existente só para leitura (como o SDK faz).
    #[cfg(windows)]
    pub(crate) struct OpenedMapping {
        handle: windows::Win32::Foundation::HANDLE,
        view: *mut u8,
        len: usize,
    }

    #[cfg(windows)]
    impl OpenedMapping {
        pub(crate) fn open(name: &str) -> Option<Self> {
            use windows::Win32::System::Memory::{
                FILE_MAP_READ, MEMORY_BASIC_INFORMATION, MapViewOfFile, OpenFileMappingW,
                VirtualQuery,
            };
            use windows::core::PCWSTR;
            let wide = crate::util::to_wide(name);
            // SAFETY: nome UTF-16 válido; handle fechado no Drop.
            let handle =
                unsafe { OpenFileMappingW(FILE_MAP_READ.0, false, PCWSTR(wide.as_ptr())) }.ok()?;
            // SAFETY: handle válido; mapeia a seção inteira só para leitura.
            let view = unsafe { MapViewOfFile(handle, FILE_MAP_READ, 0, 0, 0) };
            if view.Value.is_null() {
                // SAFETY: handle válido.
                unsafe {
                    let _ = windows::Win32::Foundation::CloseHandle(handle);
                }
                return None;
            }
            // SAFETY: POD.
            let mut mbi: MEMORY_BASIC_INFORMATION = unsafe { std::mem::zeroed() };
            // SAFETY: consulta da view recém-mapeada.
            unsafe {
                VirtualQuery(
                    Some(view.Value as *const core::ffi::c_void),
                    &mut mbi,
                    std::mem::size_of::<MEMORY_BASIC_INFORMATION>(),
                )
            };
            Some(OpenedMapping {
                handle,
                view: view.Value.cast::<u8>(),
                len: mbi.RegionSize,
            })
        }

        /// Região só para leitura (não chame métodos de escrita nela).
        pub(crate) fn region(&self) -> Region {
            // SAFETY: view válida enquanto `self` viver; só será lida.
            unsafe { Region::new(self.view, self.len) }
        }
    }

    #[cfg(windows)]
    impl Drop for OpenedMapping {
        fn drop(&mut self) {
            use windows::Win32::System::Memory::{MEMORY_MAPPED_VIEW_ADDRESS, UnmapViewOfFile};
            // SAFETY: liberação única dos recursos obtidos em `open`.
            unsafe {
                let _ = UnmapViewOfFile(MEMORY_MAPPED_VIEW_ADDRESS {
                    Value: self.view.cast::<core::ffi::c_void>(),
                });
                let _ = windows::Win32::Foundation::CloseHandle(self.handle);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::reader::*;
    use super::*;

    fn pattern(width: u32, height: u32, salt: u8) -> Vec<u8> {
        (0..(width * height * 4) as usize)
            .map(|k| (k as u8).wrapping_mul(31).wrapping_add(salt))
            .collect()
    }

    #[test]
    fn layout_offsets_match_contract() {
        assert_eq!(slot_header_offset(0), 64);
        assert_eq!(slot_header_offset(2), 64 + 128);
        assert_eq!(slot_data_offset(3, 100, 0), 64 + 3 * 64);
        assert_eq!(slot_data_offset(3, 100, 2), 64 + 3 * 64 + 200);
        assert_eq!(frames_total_size(3, 100), 64 + 3 * 64 + 300);
        assert_eq!(FRAMES_MAGIC.to_le_bytes(), *b"MBFR");
        assert_eq!(AUDIO_MAGIC.to_le_bytes(), *b"MBAU");
    }

    #[test]
    fn audio_capacity_is_power_of_two_about_4s() {
        let c = audio_capacity_for(48_000, 2, AUDIO_FORMAT_F32LE);
        assert!(c.is_power_of_two());
        assert!(c as u64 >= 48_000 * 2 * 4 * 4);
        assert!((c as u64) < 2 * 48_000 * 2 * 4 * 4);
        let c16 = audio_capacity_for(44_100, 2, AUDIO_FORMAT_S16LE);
        assert!(c16.is_power_of_two());
        assert!(c16 as u64 >= 44_100 * 2 * 2 * 4);
    }

    #[test]
    fn frame_writer_publishes_and_rotates_slots() {
        let mut w = FrameWriter::heap(64 * 64 * 4);
        let r = w.backing.region();
        assert!(read_latest_frame(&r).is_none());
        assert_eq!(r.load_u32(OFF_MAGIC, Ordering::Acquire), FRAMES_MAGIC);
        assert_eq!(r.load_u32(OFF_VERSION, Ordering::Acquire), 1);
        assert_eq!(r.load_u32(OFF_SLOT_COUNT, Ordering::Acquire), 3);
        assert_eq!(r.load_u32(OFF_SLOT_SIZE, Ordering::Acquire), 64 * 64 * 4);

        for k in 1..=5u32 {
            let (wd, ht) = (8 + k, 4 + k);
            let data = pattern(wd, ht, k as u8);
            let p = w
                .write_frame(wd, ht, wd * 4, &data, 1000 + k as i64)
                .unwrap();
            assert_eq!(p.seq, k as u64);
            let f = read_latest_frame(&r).expect("quadro publicado");
            assert_eq!(f.seq, k as u64);
            assert_eq!(
                (f.width, f.height, f.stride, f.format),
                (wd, ht, wd * 4, FORMAT_BGRA8)
            );
            assert_eq!(f.timestamp_us, 1000 + k as i64);
            assert_eq!(f.data, data);
            // slot = (k-1) % 3
            assert_eq!(r.load_u32(OFF_LATEST_SLOT, Ordering::Acquire), (k - 1) % 3);
        }
    }

    #[test]
    fn frame_writer_rejects_oversized_frames() {
        let mut w = FrameWriter::heap(16 * 16 * 4);
        let data = pattern(32, 32, 0);
        assert!(matches!(
            w.write_frame(32, 32, 128, &data, 0),
            Err(MediaError::InvalidArgument(_))
        ));
        let short = vec![0u8; 10];
        assert!(w.write_frame(4, 4, 16, &short, 0).is_err());
    }

    #[test]
    fn audio_writer_ring_wraps_and_reader_follows() {
        // 2 canais f32 → quadro de 8 bytes; capacidade 64 bytes = 8 quadros
        let mut w = AudioWriter::heap(48_000, 2, AUDIO_FORMAT_F32LE, 64);
        let r = w.backing.region();
        assert_eq!(r.load_u32(AOFF_MAGIC, Ordering::Acquire), AUDIO_MAGIC);
        assert_eq!(r.load_u32(AOFF_SAMPLE_RATE, Ordering::Acquire), 48_000);
        assert_eq!(r.load_u16(AOFF_CHANNELS, Ordering::Acquire), 2);
        assert_eq!(
            r.load_u16(AOFF_FORMAT, Ordering::Acquire),
            AUDIO_FORMAT_F32LE
        );
        assert_eq!(r.load_u32(AOFF_CAPACITY, Ordering::Acquire), 64);

        let mut reader = AudioReader::new(&r);
        let a: Vec<u8> = (0..40u8).collect();
        w.write(&a, 1);
        assert_eq!(reader.read(&r), a);
        let b: Vec<u8> = (100..148u8).collect(); // atravessa o fim do anel
        w.write(&b, 2);
        assert_eq!(reader.read(&r), b);
        assert_eq!(w.write_pos(), 88);
        assert_eq!(r.load_i64(AOFF_LAST_WRITE_US, Ordering::Acquire), 2);

        // silêncio
        w.write_silence(16, 3);
        assert_eq!(reader.read(&r), vec![0u8; 16]);

        // overrun: escreve mais que a capacidade sem ler
        let c: Vec<u8> = (0..96u8).collect();
        w.write(&c[..48], 4);
        w.write(&c[48..], 5);
        let got = reader.read(&r);
        assert_eq!(reader.overruns, 1);
        assert_eq!(got, c[32..].to_vec());
    }

    #[test]
    fn audio_writer_single_write_larger_than_capacity_keeps_tail() {
        let mut w = AudioWriter::heap(8_000, 1, AUDIO_FORMAT_S16LE, 32);
        let r = w.backing.region();
        let mut reader = AudioReader::new(&r);
        let big: Vec<u8> = (0..100u8).collect();
        w.write(&big, 1);
        assert_eq!(w.write_pos(), 100);
        let got = reader.read(&r);
        assert_eq!(got, big[68..].to_vec());
    }

    #[test]
    fn audio_writer_drops_partial_frames() {
        let mut w = AudioWriter::heap(48_000, 2, AUDIO_FORMAT_S16LE, 64);
        assert_eq!(w.frame_bytes(), 4);
        w.write(&[1, 2, 3, 4, 5, 6], 0);
        assert_eq!(w.write_pos(), 4);
    }

    #[cfg(windows)]
    fn unique_name(tag: &str) -> String {
        use std::sync::atomic::AtomicU32;
        static COUNTER: AtomicU32 = AtomicU32::new(0);
        format!(
            "Local\\ModBridge.Test.{tag}.{}.{}.{}",
            std::process::id(),
            COUNTER.fetch_add(1, Ordering::Relaxed),
            crate::util::now_unix_us()
        )
    }

    #[cfg(windows)]
    #[test]
    fn real_frames_mapping_roundtrip() {
        let name = unique_name("Frames");
        let mut w = FrameWriter::create(&name, 0).expect("cria mapeamento");
        assert_eq!(w.slot_size(), DEFAULT_SLOT_SIZE);
        let reader = OpenedMapping::open(&name).expect("abre mapeamento");
        let r = reader.region();
        assert!(r.len() >= frames_total_size(SLOT_COUNT, DEFAULT_SLOT_SIZE));
        assert!(read_latest_frame(&r).is_none());
        for k in 1..=4u32 {
            let data = pattern(320, 200, k as u8);
            w.write_frame(320, 200, 1280, &data, k as i64).unwrap();
            let f = read_latest_frame(&r).unwrap();
            assert_eq!(f.seq, k as u64);
            assert_eq!(f.data, data);
        }
    }

    #[cfg(windows)]
    #[test]
    fn real_frames_mapping_reuse_continues_sequence() {
        let name = unique_name("FramesReuse");
        let reader = {
            let mut w = FrameWriter::create(&name, 0).unwrap();
            let data = pattern(16, 16, 1);
            w.write_frame(16, 16, 64, &data, 1).unwrap();
            w.write_frame(16, 16, 64, &data, 2).unwrap();
            // o "SDK" segura o mapeamento enquanto o writer é destruído
            OpenedMapping::open(&name).unwrap()
        };
        let mut w2 = FrameWriter::create(&name, 0).unwrap();
        assert_eq!(w2.last_seq(), 2);
        let data = pattern(16, 16, 9);
        let p = w2.write_frame(16, 16, 64, &data, 3).unwrap();
        assert_eq!(p.seq, 3);
        let f = read_latest_frame(&reader.region()).unwrap();
        assert_eq!(f.seq, 3);
        assert_eq!(f.data, data);
    }

    #[cfg(windows)]
    #[test]
    fn real_audio_mapping_roundtrip() {
        let name = unique_name("Audio");
        let mut w = AudioWriter::create(&name, 48_000, 2, AUDIO_FORMAT_F32LE).unwrap();
        assert!(w.capacity().is_power_of_two());
        let reader_map = OpenedMapping::open(&name).unwrap();
        let r = reader_map.region();
        let mut reader = AudioReader::new(&r);
        let chunk: Vec<u8> = (0..4096u32).map(|k| (k % 251) as u8).collect();
        for t in 0..10 {
            w.write(&chunk, t);
            assert_eq!(reader.read(&r), chunk);
        }
        assert_eq!(reader.overruns, 0);
        assert_eq!(r.load_u64(AOFF_WRITE_POS, Ordering::Acquire), 40_960);
    }
}
