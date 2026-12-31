//! O que foi trocado só é solto quando a placa terminou.
//!
//! O DLSS grava na lista de comandos do jogo, e não sabe em que fila ela vai rodar nem quando. Quem sabe é o jogo, e ele conta sem querer:
//! no Direct3D 12, a memória dos comandos (`ID3D12CommandAllocator`) só pode ser limpa quando a placa terminou todas as listas gravadas
//! nela, e depois disso nenhuma delas pode ser enviada outra vez. Vemos essa limpeza ([`recycled`], pelo gancho de [`crate::keep`]) e
//! soltamos ali. Vale para uma lista enviada de novo, para outra fila e para uma lista gravada e nunca enviada.
//!
//! Sem essa limpeza à vista (o jogo não a repete, ou os ganchos não estão postos), quem avisa é a própria lista: depois do nosso último
//! comando, [`seal`] manda a placa escrever um número numa memória nossa, quando tudo o que veio antes tiver terminado
//! (`WriteBufferImmediate`, `MARKER_OUT`). O resto da lista, que é do jogo, tem mais [`LONGEST`]: o Windows reinicia antes disso uma placa
//! presa num trabalho só. Aqui sobram dois limites: a lista enviada de novo depois desse prazo, e a nunca enviada, que segura o que é dela.
//!
//! Nada é solto só pelo relógio, a não ser numa lista em que a placa não sabe avisar e sem ganchos. Ao juntar demais, paramos de criar
//! ([`Later::is_full`]). Ninguém espera na thread do jogo. No Direct3D 11 nada disto é preciso: o driver segura o que ainda usa.
//!
//! Com a placa perdida nada mais está em uso, e o device do jogo é solto na hora ([`forget_lost`]): enquanto alguém o segura, o Direct3D
//! devolve o mesmo, perdido, a quem pede um novo.
//!
//! Há um cadeado só para as anotações ([`BOARD`]). Com ele preso, nada chama o Direct3D, o log ou o `Drop` de alguém.

use std::sync::atomic::{AtomicBool, AtomicPtr, AtomicU32, AtomicUsize, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::DXGI_SAMPLE_DESC;
use windows::core::Interface;

/// Números esperando ao mesmo tempo. Um lugar só volta a ser usado depois que o dele terminou.
const PLACES: usize = 4096;
/// Quantos lugares olhar atrás de um livre.
const TRIES: usize = 64;
/// Numa placa que não sabe avisar, e sem ver a limpeza.
const LINGER: Duration = Duration::from_secs(2);
/// O resto de uma lista, depois da nossa marca. O Windows reinicia uma placa que passa 2 s num trabalho só.
const LONGEST: Duration = Duration::from_secs(3);
/// Ao fechar, quanto uma thread nossa espera antes de deixar tudo como está: vazar não derruba o driver, soltar em uso sim.
const LIMIT: Duration = Duration::from_secs(8);

#[derive(Clone, Copy)]
struct Place {
    /// Zero = livre.
    number: u32,
    /// A memória de comandos da lista. Zero = não sabemos.
    allocator: usize,
    /// O jogo a limpou: acabou.
    recycled: bool,
    book: &'static Book,
    /// A placa escreve o número quando passar.
    told: bool,
    /// Quando vimos o número chegar.
    arrived: Option<Instant>,
    since: Instant,
}

impl Place {
    /// A placa já passou pelo nosso trabalho.
    fn passed(&mut self) -> bool {
        if self.recycled || self.book.lost.load(Acquire) {
            return true;
        }
        let here = self.told && self.book.written(self.number);
        if here && self.arrived.is_none() {
            self.arrived = Some(Instant::now());
        }
        here
    }

    /// `hurry`: não conte com a limpeza. O jogo pode ter deixado a lista parada na reserva dele.
    fn is_done(&mut self, hurry: bool) -> bool {
        // Olhar é o que anota a chegada.
        let passed = self.passed();
        if self.recycled || self.book.lost.load(Acquire) {
            return true;
        }
        if self.allocator != 0 && !hurry {
            return false;
        }
        if self.told {
            return passed && self.arrived.is_some_and(|a| a.elapsed() >= LONGEST);
        }
        self.allocator == 0 && self.since.elapsed() >= LINGER
    }
}

struct Board {
    places: Vec<Option<Place>>,
    last: u32,
    /// Por lista, o número ainda sem marca.
    open: Vec<(usize, u32)>,
    /// Por memória de comandos, os números que esperam a limpeza dela.
    waiting: Vec<(usize, u32)>,
}

static BOARD: Mutex<Board> = Mutex::new(Board {
    places: Vec::new(),
    last: 0,
    open: Vec::new(),
    waiting: Vec::new(),
});
/// Quantos há em `open` e em `waiting`, para as outras listas do jogo não pagarem nada.
static OPEN: AtomicUsize = AtomicUsize::new(0);
static ALLOCATORS: AtomicUsize = AtomicUsize::new(0);

fn lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> {
    m.lock().unwrap_or_else(PoisonError::into_inner)
}

impl Board {
    fn place(&mut self, number: u32) -> Option<&mut Place> {
        let place = self.places.get_mut(number as usize % PLACES)?.as_mut()?;
        (place.number == number).then_some(place)
    }

    /// O lugar já é de outro: este terminou.
    fn is_done(&mut self, number: u32, hurry: bool) -> bool {
        number != 0 && self.place(number).is_none_or(|p| p.is_done(hurry))
    }

    /// Zero = todos os lugares esperam a placa.
    fn take(&mut self, book: &'static Book, told: bool, allocator: usize) -> u32 {
        if self.places.is_empty() {
            self.places.resize(PLACES, None);
        }
        for _ in 0..TRIES {
            self.last = self.last.wrapping_add(1).max(1);
            let at = self.last as usize % PLACES;
            if !self.places[at].as_mut().is_none_or(|p| p.is_done(true)) {
                continue;
            }
            self.places[at] = Some(Place {
                number: self.last,
                allocator,
                recycled: false,
                book,
                told,
                arrived: None,
                since: Instant::now(),
            });
            if allocator != 0 {
                // Os de memórias soltas sem limpeza não ficam para sempre.
                if self.waiting.len() >= PLACES {
                    let mut waiting = std::mem::take(&mut self.waiting);
                    waiting.retain(|(_, n)| self.place(*n).is_some());
                    self.waiting = waiting;
                }
                self.waiting.push((allocator, self.last));
                ALLOCATORS.store(self.waiting.len(), Release);
            }
            return self.last;
        }
        0
    }
}

/// O jogo começou a gravar esta lista de novo. O que ficou anunciado sem [`seal`] não é desta vez.
pub(crate) fn begin(list: usize) {
    if OPEN.load(Acquire) == 0 {
        return;
    }
    let mut board = lock(&BOARD);
    board.open.retain(|(l, _)| *l != list);
    OPEN.store(board.open.len(), Release);
}

/// O jogo limpou esta memória de comandos: a placa terminou tudo o que foi gravado nela, e nada daquilo volta a ser enviado.
pub(crate) fn recycled(allocator: usize) {
    if ALLOCATORS.load(Acquire) == 0 {
        return;
    }
    let mut board = lock(&BOARD);
    let Board {
        places, waiting, ..
    } = &mut *board;
    waiting.retain(|(a, number)| {
        if *a == allocator
            && let Some(p) = &mut places[*number as usize % PLACES]
            && p.number == *number
        {
            p.recycled = true;
        }
        *a != allocator
    });
    ALLOCATORS.store(waiting.len(), Release);
}

fn say_once(said: &AtomicBool, text: &str) {
    if !said.swap(true, Relaxed) {
        crate::service::say(text);
    }
}

/// Um device, e a memória em que a placa escreve os números. A memória fica até a placa ser perdida, ou o processo fechar: listas do
/// jogo podem ter o endereço dela.
struct Book {
    id: usize,
    /// O endereço para a placa.
    gpu: u64,
    /// O mesmo lugar para nós. Só é lido com [`BOARD`] preso e sem `lost`.
    seen: AtomicPtr<AtomicU32>,
    /// Tipos de lista em que a placa aceita a marca, um bit para cada. Zero = ela não sabe avisar.
    kinds: u32,
    /// Só muda com [`BOARD`] preso.
    lost: AtomicBool,
    held: Mutex<Option<(ID3D12Device, Option<ID3D12Resource>)>>,
}

static BOOKS: Mutex<Vec<&'static Book>> = Mutex::new(Vec::new());

impl Book {
    fn new(device: ID3D12Device) -> Self {
        let mut able = D3D12_FEATURE_DATA_D3D12_OPTIONS3::default();
        let size = size_of_val(&able) as u32;
        let to = (&raw mut able).cast();
        // SAFETY: device vivo; a estrutura é a desta pergunta, com o tamanho dela.
        let asked = unsafe { device.CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS3, to, size) };
        let memory = asked.ok().and_then(|()| Self::memory(&device));
        let (gpu, seen, made) =
            memory.map_or((0, std::ptr::null_mut(), None), |(a, b, c)| (a, b, Some(c)));
        Self {
            id: device.as_raw() as usize,
            gpu,
            seen: AtomicPtr::new(seen),
            kinds: made
                .as_ref()
                .map_or(0, |_| able.WriteBufferImmediateSupportFlags.0 as u32),
            lost: AtomicBool::new(false),
            held: Mutex::new(Some((device, made))),
        }
    }

    fn memory(device: &ID3D12Device) -> Option<(u64, *mut AtomicU32, ID3D12Resource)> {
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
            Width: 4 * PLACES as u64,
            Height: 1,
            DepthOrArraySize: 1,
            MipLevels: 1,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            ..Default::default()
        };
        let heap = D3D12_HEAP_PROPERTIES {
            Type: D3D12_HEAP_TYPE_READBACK,
            ..Default::default()
        };
        let mut made: Option<ID3D12Resource> = None;
        let mut map = std::ptr::null_mut();
        // SAFETY: device vivo e descrição completa. A memória nasce zerada e fica aberta enquanto existir.
        unsafe {
            let (none, state) = (D3D12_HEAP_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST);
            (device.CreateCommittedResource(&heap, none, &desc, state, None, &mut made)).ok()?;
            let made = made?;
            made.Map(0, None, Some(&mut map)).ok()?;
            Some((made.GetGPUVirtualAddress(), map.cast(), made))
        }
    }

    /// O deste device. Criar a memória pode demorar: é feito sem cadeado nenhum nosso.
    fn of(device: ID3D12Device) -> &'static Self {
        let id = device.as_raw() as usize;
        // O endereço só é de outro depois de este ser perdido: até lá nós o seguramos.
        let find = |all: &[&'static Self]| {
            let mut all = all.iter().copied();
            all.find(|b| b.id == id && !b.lost.load(Acquire))
        };
        let known = find(&lock(&BOOKS));
        known.unwrap_or_else(|| {
            let new = Self::new(device);
            let mut all = lock(&BOOKS);
            // Duas threads ao mesmo tempo: vale o da primeira.
            let first = find(&all);
            if first.is_none() {
                all.push(Box::leak(Box::new(new)));
                return all[all.len() - 1];
            }
            drop(all);
            drop(new);
            first.expect("conferido acima")
        })
    }

    fn of_list(list: &ID3D12GraphicsCommandList) -> Option<&'static Self> {
        let mut device: Option<ID3D12Device> = None;
        // SAFETY: lista viva.
        unsafe { list.GetDevice(&mut device) }.ok()?;
        device.map(Self::of)
    }

    /// A placa aceita a marca nesta lista?
    fn tells(&self, list: &ID3D12GraphicsCommandList) -> bool {
        // SAFETY: lista viva.
        let able = self.kinds >> unsafe { list.GetType() }.0 & 1 == 1
            && list.cast::<ID3D12GraphicsCommandList2>().is_ok();
        if !able {
            static SAID: AtomicBool = AtomicBool::new(false);
            say_once(&SAID, "DLSS do mod: esta placa não avisa quando termina");
        }
        able
    }

    /// Com [`BOARD`] preso, e a placa de pé.
    fn written(&self, number: u32) -> bool {
        let seen = self.seen.load(Acquire);
        // SAFETY: a memória tem `PLACES` números, e só é solta depois de `lost`, que muda com o mesmo cadeado preso.
        !seen.is_null() && unsafe { &*seen.add(number as usize % PLACES) }.load(Acquire) == number
    }
}

/// Solta o que é de uma placa perdida. Com alguma coisa esperando já é feito; chame também de tempos em tempos.
pub fn forget_lost() {
    for i in 0.. {
        let Some(book) = lock(&BOOKS).get(i).copied() else {
            return;
        };
        let Some(device) = lock(&book.held).as_ref().map(|(d, _)| d.clone()) else {
            continue;
        };
        // SAFETY: device vivo.
        if unsafe { device.GetDeviceRemovedReason() }.is_err() {
            let board = lock(&BOARD);
            book.lost.store(true, Release);
            drop(board);
            let held = lock(&book.held).take();
            drop(held);
        }
    }
}

/// Cria já o que este módulo precisa no device, para não ser na thread do jogo. Repetir não faz mal.
pub fn prepare(device: &ID3D12Device) {
    Book::of(device.clone());
}

/// Um trabalho nosso numa lista.
#[derive(Clone, Copy)]
pub struct Use {
    /// Zero = não havia lugar para ele: nunca se dá por terminado.
    number: u32,
}

/// Esta lista, a partir de agora, usa coisas nossas. Quem chama garante um [`seal`] depois do último uso.
pub fn used(list: &ID3D12GraphicsCommandList) -> Use {
    let id = list.as_raw() as usize;
    let find = |board: &Board| board.open.iter().find(|(l, _)| *l == id).map(|o| o.1);
    let known = (OPEN.load(Acquire) > 0).then(|| find(&lock(&BOARD)));
    let number = known.flatten().unwrap_or_else(|| {
        let number = take(Book::of_list(list), list);
        if number != 0 {
            let mut board = lock(&BOARD);
            board.open.push((id, number));
            OPEN.store(board.open.len(), Release);
        }
        number
    });
    Use { number }
}

fn take(book: Option<&'static Book>, list: &ID3D12GraphicsCommandList) -> u32 {
    let Some(book) = book else { return 0 };
    let (told, allocator) = (book.tells(list), crate::keep::allocator(list));
    lock(&BOARD).take(book, told, allocator)
}

/// Grava o aviso de que acabou o que [`used`] anunciou nesta lista. Sem nada anunciado, não faz nada.
///
/// # Safety
/// A lista está aberta nesta thread, fora de um passo de desenho (`BeginRenderPass`).
pub unsafe fn seal(list: &ID3D12GraphicsCommandList) {
    let id = list.as_raw() as usize;
    let number = {
        let mut board = lock(&BOARD);
        let Some(i) = board.open.iter().position(|(l, _)| *l == id) else {
            return;
        };
        let number = board.open.swap_remove(i).1;
        OPEN.store(board.open.len(), Release);
        number
    };
    // SAFETY: contrato desta função.
    unsafe { mark(Book::of_list(list), list, number) };
}

/// Um uso já terminado de gravar: o número é só dele, e o que [`used`] anunciou nesta lista continua em aberto.
///
/// # Safety
/// Ver [`seal`].
pub unsafe fn once(list: &ID3D12GraphicsCommandList) -> Use {
    let book = Book::of_list(list);
    let number = take(book, list);
    // SAFETY: contrato desta função.
    unsafe { mark(book, list, number) };
    Use { number }
}

/// # Safety
/// Ver [`seal`].
unsafe fn mark(book: Option<&Book>, list: &ID3D12GraphicsCommandList, number: u32) {
    let Some(book) = book.filter(|b| number != 0 && b.tells(list)) else {
        return;
    };
    let Ok(list) = list.cast::<ID3D12GraphicsCommandList2>() else {
        return;
    };
    let write = D3D12_WRITEBUFFERIMMEDIATE_PARAMETER {
        Dest: book.gpu + 4 * (number as usize % PLACES) as u64,
        Value: number,
    };
    let when = D3D12_WRITEBUFFERIMMEDIATE_MODE_MARKER_OUT;
    // SAFETY: contrato desta função; o endereço é da nossa memória, que nunca é solta.
    unsafe { list.WriteBufferImmediate(1, &write, Some(&when)) };
}

/// Os trabalhos ainda não terminados em que uma coisa aparece: todos, e não só o último.
#[derive(Clone, Default)]
pub struct Uses(Vec<Use>);

impl Uses {
    pub fn add(&mut self, new: Option<Use>) {
        let Some(new) = new else { return };
        // O mesmo número é a mesma gravação.
        if self.0.last().is_some_and(|u| u.number == new.number) {
            return;
        }
        let mut board = lock(&BOARD);
        self.0
            .retain(|u| u.number != new.number && !board.is_done(u.number, false));
        self.0.push(new);
    }

    fn is_done_in(&self, board: &mut Board, hurry: bool) -> bool {
        // Todos, sem parar no primeiro: olhar é o que anota a chegada.
        (self.0.iter().filter(|u| !board.is_done(u.number, hurry))).count() == 0
    }

    pub fn is_done(&self) -> bool {
        forget_lost();
        self.is_done_in(&mut lock(&BOARD), false)
    }

    /// Para o que é usado em rodízio: a placa ainda não passou por aqui.
    pub fn is_held(&self) -> bool {
        let mut board = lock(&BOARD);
        let mut passed = |n| n != 0 && board.place(n).is_none_or(Place::passed);
        !self.0.iter().all(|u| passed(u.number))
    }
}

static WAITING: AtomicUsize = AtomicUsize::new(0);
/// As que ninguém mais vai soltar.
static LEFT: AtomicUsize = AtomicUsize::new(0);

/// Já deixamos coisas demais para trás, de listas que o jogo gravou e não enviou: quem cria por conta própria para.
pub fn too_many_left() -> bool {
    let full = LEFT.load(Relaxed) >= 16;
    if full {
        static SAID: AtomicBool = AtomicBool::new(false);
        say_once(
            &SAID,
            "a placa não terminou o que já foi trocado: não crio mais cópias da profundidade e do movimento",
        );
    }
    full
}

/// Quantas coisas trocadas ainda esperam a placa, no processo todo.
pub fn waiting() -> usize {
    WAITING.load(Relaxed)
}

struct Old<T> {
    /// Só é guardado: o que importa é quando sai.
    _what: T,
    uses: Uses,
}

/// O que foi trocado e espera a placa. Solto com coisas dentro, uma thread nossa espera por elas, com limite.
pub struct Later<T: Send + 'static> {
    old: Vec<Old<T>>,
    most: usize,
}

impl<T: Send + 'static> Later<T> {
    /// `most`: quantas podem esperar antes de [`Self::is_full`]. Da metade em diante, a limpeza que não vem deixa de ser esperada.
    pub const fn new(most: usize) -> Self {
        Self {
            old: Vec::new(),
            most,
        }
    }

    /// `uses`: todos em que `what` apareceu. Vazio = nenhum, e é solto já.
    pub fn put(&mut self, what: T, uses: Uses) {
        if !uses.0.is_empty() {
            WAITING.fetch_add(1, Relaxed);
            self.old.push(Old { _what: what, uses });
        }
    }

    /// Solta o que a placa já largou.
    pub fn tidy(&mut self) {
        if !self.old.is_empty() {
            let hurry = self.old.len() * 2 >= self.most;
            drop(self.take_done(hurry));
        }
    }

    /// Quem chama solta o que volta daqui, já sem cadeado nenhum.
    fn take_done(&mut self, hurry: bool) -> Vec<Old<T>> {
        forget_lost();
        let mut board = lock(&BOARD);
        let done: Vec<_> = (self.old)
            .extract_if(.., |o| o.uses.is_done_in(&mut board, hurry))
            .collect();
        drop(board);
        WAITING.fetch_sub(done.len(), Relaxed);
        done
    }

    /// Mais do que a placa pode ter atrasado. Não crie mais nada, e nada é solto.
    pub fn is_full(&self) -> bool {
        let full = self.old.len() >= self.most;
        if full {
            static SAID: AtomicBool = AtomicBool::new(false);
            say_once(
                &SAID,
                "DLSS do mod: a placa não terminou o que já foi trocado; até lá, num tamanho novo, fica a imagem do jogo",
            );
        }
        full
    }

    #[doc(hidden)]
    pub fn len(&self) -> usize {
        self.old.len()
    }

    #[doc(hidden)]
    pub fn is_empty(&self) -> bool {
        self.old.is_empty()
    }
}

/// O que sobrar aqui não pode ser solto: passou do limite, ou a thread não nasceu.
struct Rest<T: Send + 'static>(Later<T>);

impl<T: Send + 'static> Drop for Rest<T> {
    fn drop(&mut self) {
        let left = std::mem::take(&mut self.0.old);
        WAITING.fetch_sub(left.len(), Relaxed);
        LEFT.fetch_add(left.len(), Relaxed);
        std::mem::forget(left);
    }
}

impl<T: Send + 'static> Drop for Later<T> {
    fn drop(&mut self) {
        if self.old.is_empty() {
            return;
        }
        let mut rest = Rest(Self {
            old: std::mem::take(&mut self.old),
            most: 0,
        });
        let wait = move || {
            let start = Instant::now();
            while start.elapsed() < LIMIT && !rest.0.is_empty() {
                drop(rest.0.take_done(true));
                std::thread::sleep(Duration::from_millis(10));
            }
        };
        let name = "modbridge-sobras".to_string();
        let _ = std::thread::Builder::new().name(name).spawn(wait);
    }
}

#[cfg(test)]
mod tests {
    use std::collections::VecDeque;
    use std::sync::Arc;

    use windows::Win32::Foundation::HANDLE;
    use windows::Win32::Graphics::Direct3D::D3D_FEATURE_LEVEL_11_0;
    use windows::Win32::Graphics::Dxgi::Common::*;
    use windows::Win32::Graphics::Dxgi::{
        CreateDXGIFactory1, DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE, IDXGIAdapter1, IDXGIFactory6,
    };

    use super::*;
    use crate::Guide;
    use crate::crisp::{Crisp12, Whole};
    use crate::keep;
    use crate::layers::Layers;
    use crate::layers::tests::alone;
    use crate::service::Part;

    /// Quantos quadros a placa fica atrás.
    const LATE: u64 = 4;
    const WRITE: D3D12_RESOURCE_STATES = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;

    /// Uma fila que só anda quando `gate` deixa: o quadro `n` espera `n`.
    struct Slow {
        device: ID3D12Device,
        queue: ID3D12CommandQueue,
        gate: ID3D12Fence,
        /// A cerca de verdade, sinalizada depois de cada lista.
        done: ID3D12Fence,
        free: Vec<(ID3D12CommandAllocator, ID3D12GraphicsCommandList)>,
        going: VecDeque<(ID3D12CommandAllocator, ID3D12GraphicsCommandList)>,
        frame: u64,
    }

    impl Slow {
        /// Com `MB_DLSS_PLACA`, na placa mais rápida; senão, por software. `MB_DLSS_DEPURAR`: 1 liga a camada de depuração, e 2 também a validação
        /// na placa.
        fn new() -> Self {
            let on = |name| std::env::var(name).ok();
            // SAFETY: criação comum; as saídas são conferidas.
            unsafe {
                if let Some(level) = on("MB_DLSS_DEPURAR") {
                    static ONE: std::sync::Once = std::sync::Once::new();
                    ONE.call_once(|| {
                        let mut debug: Option<ID3D12Debug1> = None;
                        D3D12GetDebugInterface(&mut debug).unwrap();
                        let debug = debug.unwrap();
                        debug.EnableDebugLayer();
                        debug.SetEnableGPUBasedValidation(level == "2");
                    });
                }
                let mut device: Option<ID3D12Device> = None;
                let factory: IDXGIFactory6 = CreateDXGIFactory1().unwrap();
                let adapter: IDXGIAdapter1 = if on("MB_DLSS_PLACA").is_some() {
                    let best = DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE;
                    factory.EnumAdapterByGpuPreference(0, best).unwrap()
                } else {
                    factory.EnumWarpAdapter().unwrap()
                };
                let name = adapter.GetDesc1().unwrap().Description;
                println!(
                    "placa: {}",
                    String::from_utf16_lossy(&name).trim_end_matches('\0')
                );
                D3D12CreateDevice(&adapter, D3D_FEATURE_LEVEL_11_0, &mut device).unwrap();
                let device = device.unwrap();
                let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
                let free = (0..LATE + 2).map(|_| {
                    let allocator: ID3D12CommandAllocator =
                        device.CreateCommandAllocator(kind).unwrap();
                    let list: ID3D12GraphicsCommandList =
                        (device.CreateCommandList(0, kind, &allocator, None)).unwrap();
                    keep::watch(&list).unwrap();
                    list.Close().unwrap();
                    (allocator, list)
                });
                let free = free.collect();
                let queue = D3D12_COMMAND_QUEUE_DESC {
                    Type: kind,
                    ..Default::default()
                };
                Self {
                    queue: device.CreateCommandQueue(&queue).unwrap(),
                    gate: device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap(),
                    done: device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap(),
                    device,
                    free,
                    going: VecDeque::new(),
                    frame: 0,
                }
            }
        }

        /// Grava e envia. A placa só roda depois de [`Self::open`].
        fn send(&mut self, record: impl FnOnce(&ID3D12GraphicsCommandList, u64)) {
            self.frame += 1;
            let (allocator, list) = self.free.remove(0);
            // SAFETY: a placa terminou com este par.
            unsafe {
                allocator.Reset().unwrap();
                list.Reset(&allocator, None).unwrap();
                record(&list, self.frame);
                list.Close().unwrap();
                self.queue.Wait(&self.gate, self.frame).unwrap();
                (self.queue).ExecuteCommandLists(&[Some(list.cast().unwrap())]);
                self.queue.Signal(&self.done, self.frame).unwrap();
            }
            self.going.push_back((allocator, list));
        }

        /// Deixa a placa ir até `frame`, e espera por ela.
        fn open(&mut self, frame: u64) {
            // SAFETY: cercas vivas; a espera é sem prazo, e a fila vai chegar lá.
            unsafe {
                self.gate.Signal(frame).unwrap();
                self.done
                    .SetEventOnCompletion(frame, HANDLE::default())
                    .unwrap();
            }
            while self.going.len() as u64 > self.frame - frame {
                self.free.extend(self.going.pop_front());
            }
        }

        fn guard(&self, frame: u64, log: &Arc<Mutex<Vec<(u64, u64)>>>) -> Guard {
            Guard(frame, self.done.clone(), log.clone())
        }

        fn image(&self, size: [u32; 2]) -> ID3D12Resource {
            let desc = D3D12_RESOURCE_DESC {
                Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
                Width: size[0].into(),
                Height: size[1],
                DepthOrArraySize: 1,
                MipLevels: 1,
                Format: DXGI_FORMAT_R16G16B16A16_FLOAT,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                Flags: D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS,
                ..Default::default()
            };
            let heap = D3D12_HEAP_PROPERTIES {
                Type: D3D12_HEAP_TYPE_DEFAULT,
                ..Default::default()
            };
            let mut made: Option<ID3D12Resource> = None;
            let none = D3D12_HEAP_FLAG_NONE;
            // SAFETY: descrição completa e saída válida.
            unsafe {
                (self.device)
                    .CreateCommittedResource(&heap, none, &desc, WRITE, None, &mut made)
                    .unwrap();
            }
            made.unwrap()
        }

        /// O que a camada de depuração reclamou.
        fn complaints(&self) -> Vec<String> {
            let Ok(all) = self.device.cast::<ID3D12InfoQueue>() else {
                assert!(std::env::var_os("MB_DLSS_DEPURAR").is_none());
                return Vec::new();
            };
            // SAFETY: cada mensagem é lida para uma memória do tamanho que ela pede, alinhada em 8.
            unsafe {
                let texts = (0..all.GetNumStoredMessages()).filter_map(|i| {
                    let mut size = 0;
                    all.GetMessage(i, None, &mut size).ok()?;
                    let mut room = vec![0u64; size.div_ceil(8)];
                    let m = room.as_mut_ptr().cast::<D3D12_MESSAGE>();
                    all.GetMessage(i, Some(m), &mut size).ok()?;
                    let bytes = std::slice::from_raw_parts(
                        (*m).pDescription.cast::<u8>(),
                        (*m).DescriptionByteLength,
                    );
                    let bad = (*m).Severity.0 <= D3D12_MESSAGE_SEVERITY_WARNING.0;
                    bad.then(|| String::from_utf8_lossy(bytes).into_owned())
                });
                let texts = texts.collect();
                all.ClearStoredMessages();
                texts
            }
        }
    }

    impl Drop for Slow {
        fn drop(&mut self) {
            if std::thread::panicking() {
                // Soltar uma fila que ainda espera prende o processo no sistema, sem volta.
                // SAFETY: cerca viva.
                let _ = unsafe { self.gate.Signal(u64::MAX - 1) };
            } else if self.frame > 0 {
                self.open(self.frame);
            }
        }
    }

    /// Anota, ao ser solto, em que ponto a cerca de verdade estava.
    struct Guard(u64, ID3D12Fence, Arc<Mutex<Vec<(u64, u64)>>>);

    impl Drop for Guard {
        fn drop(&mut self) {
            // SAFETY: cerca viva.
            let done = unsafe { self.1.GetCompletedValue() };
            lock(&self.2).push((self.0, done));
        }
    }

    fn one(new: Use) -> Uses {
        let mut uses = Uses::default();
        uses.add(Some(new));
        uses
    }

    #[test]
    fn with_a_late_queue_nothing_leaves_before_the_fence_and_nothing_piles_up() {
        let _alone = alone();
        let mut gpu = Slow::new();
        let log = Arc::new(Mutex::new(Vec::new()));
        let mut old = Later::<Guard>::new(16);
        let mut crisp = Crisp12::new(&gpu.device).unwrap();
        let mut layers = Layers::default();
        // As do jogo, que ele guarda até a placa terminar.
        let mut game = VecDeque::new();
        let (mut most, mut before) = ([0; 3], None);
        const FRAMES: u64 = 300;
        for frame in 1..=FRAMES {
            // Outro tamanho a cada quadro, e no fim um só.
            let step = if frame > FRAMES - 30 {
                0
            } else {
                frame as u32 % 9
            };
            let size = [64 + 16 * step, 32];
            let image = gpu.image(size);
            let guard = gpu.guard(frame, &log);
            gpu.send(|list, _| {
                let now = used(list);
                old.tidy();
                if let Some((guard, uses)) = before.replace((guard, one(now))) {
                    old.put(guard, uses);
                }
                let part = || Part {
                    texture: &image,
                    state: WRITE,
                    area: [0, 0, size[0], size[1]],
                };
                let whole = Whole {
                    texture: &image,
                    area: [0, 0, size[0], size[1]],
                    views: 2,
                    hdr: true,
                };
                let guides = [(Guide::BeforeParticles, part())];
                // SAFETY: a imagem vive em `game` até a placa terminar.
                unsafe {
                    layers.split(list, &part(), &guides, 2).unwrap();
                    crisp.draw(list, &whole, 1.0).unwrap();
                    seal(list);
                }
            });
            game.push_back(image);
            most[0] = most[0].max(old.len());
            most[1] = most[1].max(crisp.waiting());
            most[2] = most[2].max(layers.waiting());
            if frame > LATE {
                gpu.open(frame - LATE);
                game.pop_front();
            }
        }
        let seen = lock(&log).clone();
        println!(
            "esperando ao mesmo tempo, no máximo: {most:?}; soltos: {}",
            seen.len()
        );
        assert!(seen.iter().all(|(frame, done)| done >= frame), "{seen:?}");
        assert!(seen.len() as u64 > FRAMES - 20, "{}", seen.len());
        assert!(most[0] < 16 && most[1] < 16 && most[2] < 64, "{most:?}");
        assert_eq!([crisp.waiting(), layers.waiting()], [0; 2]);
        gpu.open(FRAMES);
        assert_eq!(gpu.complaints(), Vec::<String>::new());
        drop((crisp, layers, before));
    }

    /// Sem isto, "sem reclamações" não prova nada.
    #[test]
    fn the_debug_layer_is_really_looking() {
        let _alone = alone();
        let gpu = Slow::new();
        gpu.complaints();
        let queue = D3D12_COMMAND_QUEUE_DESC {
            Type: D3D12_COMMAND_LIST_TYPE_BUNDLE,
            ..Default::default()
        };
        // SAFETY: o erro é de propósito: não existe fila deste tipo.
        let wrong = unsafe { gpu.device.CreateCommandQueue::<ID3D12CommandQueue>(&queue) };
        assert!(wrong.is_err());
        let on = std::env::var_os("MB_DLSS_DEPURAR").is_some();
        assert_eq!(!gpu.complaints().is_empty(), on);
    }

    /// O jogo grava, desiste, limpa e grava de novo: nada disso volta a rodar.
    #[test]
    fn a_list_never_sent_holds_its_things_until_its_memory_is_cleared() {
        let _alone = alone();
        let mut gpu = Slow::new();
        let log = Arc::new(Mutex::new(Vec::new()));
        let mut old = Later::<Guard>::new(16);
        let mut crisp = Crisp12::new(&gpu.device).unwrap();
        let (allocator, list) = gpu.free.pop().unwrap();
        for i in 0..40 {
            let size = [64 + 16 * i, 32];
            let image = gpu.image(size);
            // SAFETY: a lista nunca é enviada.
            unsafe {
                allocator.Reset().unwrap();
                list.Reset(&allocator, None).unwrap();
                old.tidy();
                assert!(old.is_empty(), "{i}");
                old.put(gpu.guard(0, &log), one(used(&list)));
                let whole = Whole {
                    texture: &image,
                    area: [0, 0, size[0], size[1]],
                    views: 1,
                    hdr: true,
                };
                crisp.draw(&list, &whole, 1.0).unwrap();
                assert!(crisp.waiting() <= 1);
                seal(&list);
                list.Close().unwrap();
            }
        }
        assert_eq!(lock(&log).len(), 39);
    }

    /// Sem a limpeza à vista, uma lista nunca enviada segura o que é dela, e paramos de criar.
    #[test]
    fn without_the_clearing_a_list_never_sent_stops_us() {
        let _alone = alone();
        let mut gpu = Slow::new();
        let log = Arc::new(Mutex::new(Vec::new()));
        let mut old = Later::<Guard>::new(16);
        for _ in 0..40 {
            let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
            // SAFETY: device vivo. A lista nasce aberta, sem `Reset`, e nunca é enviada.
            unsafe {
                let allocator: ID3D12CommandAllocator =
                    gpu.device.CreateCommandAllocator(kind).unwrap();
                let list: ID3D12GraphicsCommandList =
                    (gpu.device.CreateCommandList(0, kind, &allocator, None)).unwrap();
                old.tidy();
                if !old.is_full() {
                    old.put(gpu.guard(u64::MAX, &log), one(used(&list)));
                }
                seal(&list);
                list.Close().unwrap();
            }
        }
        for _ in 0..10 {
            gpu.send(|_, _| old.tidy());
            gpu.open(gpu.frame);
        }
        assert_eq!(old.len(), 16);
        assert!(lock(&log).is_empty());
        std::mem::forget(old);
    }

    /// O jogo destrói uma lista, e outra nasce aberta no mesmo endereço, gravando noutra memória.
    #[test]
    fn a_new_list_in_an_old_place_does_not_inherit_its_memory() {
        let _alone = alone();
        let gpu = Slow::new();
        let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
        let mut same = 0;
        for _ in 0..200 {
            // SAFETY: device vivo; nenhuma destas listas é enviada.
            unsafe {
                let [first, second]: [ID3D12CommandAllocator; 2] =
                    std::array::from_fn(|_| gpu.device.CreateCommandAllocator(kind).unwrap());
                let new = |a: &ID3D12CommandAllocator| {
                    let list = gpu.device.CreateCommandList(0, kind, a, None);
                    let list: ID3D12GraphicsCommandList = list.unwrap();
                    list
                };
                let old = new(&first);
                old.Close().unwrap();
                old.Reset(&first, None).unwrap();
                assert_eq!(keep::allocator(&old), first.as_raw() as usize);
                old.Close().unwrap();
                let place = old.as_raw() as usize;
                drop(old);
                let list = new(&second);
                same += usize::from(list.as_raw() as usize == place);
                assert_eq!(keep::allocator(&list), 0);
                let uses = one(used(&list));
                seal(&list);
                first.Reset().unwrap();
                assert!(!uses.is_done(), "a memória limpa é de outra lista");
                list.Close().unwrap();
            }
        }
        println!("no mesmo endereço: {same} de 200");
    }

    #[test]
    fn a_thing_waits_for_every_list_and_for_the_last_time_each_is_sent() {
        let _alone = alone();
        let mut gpu = Slow::new();
        let log = Arc::new(Mutex::new(Vec::new()));
        let mut old = Later::<Guard>::new(16);
        let mut uses = Uses::default();
        for _ in 0..2 {
            gpu.send(|list, _| {
                uses.add(Some(used(list)));
                // SAFETY: lista aberta.
                unsafe { seal(list) };
            });
        }
        old.put(gpu.guard(3, &log), uses.clone());
        gpu.open(1);
        assert!(uses.is_held(), "falta a segunda");
        gpu.open(2);
        assert!(
            !uses.is_held() && !uses.is_done(),
            "podem ser enviadas de novo"
        );
        // Muito depois, a segunda vai outra vez, e a fila está parada.
        std::thread::sleep(LONGEST + Duration::from_millis(200));
        let (allocator, list) = gpu.free.pop().unwrap();
        gpu.frame += 1;
        // SAFETY: a placa terminou com ela, e a lista está fechada.
        unsafe {
            gpu.queue.Wait(&gpu.gate, 3).unwrap();
            (gpu.queue).ExecuteCommandLists(&[Some(list.cast().unwrap())]);
            gpu.queue.Signal(&gpu.done, 3).unwrap();
        }
        gpu.going.push_back((allocator, list));
        // As outras listas são limpas, e a primeira também.
        for (allocator, _) in &gpu.free {
            // SAFETY: a placa terminou com elas.
            unsafe { allocator.Reset() }.unwrap();
        }
        old.tidy();
        assert_eq!(old.len(), 1, "falta a segunda, que está na fila");
        gpu.open(3);
        // SAFETY: a placa terminou.
        unsafe { gpu.free.last().unwrap().0.Reset() }.unwrap();
        old.tidy();
        assert_eq!((old.len(), &*lock(&log)), (0, &vec![(3, 3)]));
    }

    /// O que anda numa fila não diz nada da outra.
    #[test]
    fn another_queue_does_not_release_what_this_one_still_uses() {
        let _alone = alone();
        let (mut stuck, mut free) = (Slow::new(), Slow::new());
        let log = Arc::new(Mutex::new(Vec::new()));
        let mut old = Later::<Guard>::new(16);
        let guard = stuck.guard(1, &log);
        let record = |list: &ID3D12GraphicsCommandList| {
            let now = used(list);
            // SAFETY: lista aberta.
            unsafe { seal(list) };
            now
        };
        stuck.send(|list, _| old.put(guard, one(record(list))));
        for _ in 0..30 {
            free.send(|list, _| {
                old.tidy();
                record(list);
            });
            free.open(free.frame);
        }
        assert_eq!(old.len(), 1);
        stuck.open(1);
        for _ in 0..LATE + 2 {
            stuck.send(|_, _| ());
            stuck.open(stuck.frame);
        }
        old.tidy();
        assert_eq!((old.len(), lock(&log).len()), (0, 1));
    }

    /// Anunciado e não marcado, por um erro no meio: a gravação seguinte da mesma lista não herda o número.
    #[test]
    fn a_number_does_not_pass_to_the_next_recording() {
        let _alone = alone();
        let mut gpu = Slow::new();
        let mut first = None;
        gpu.send(|list, _| first = Some(used(list)));
        gpu.open(1);
        gpu.free.rotate_right(1);
        gpu.send(|list, _| {
            let first = first.unwrap();
            assert!(one(first).is_done());
            let second = used(list);
            assert!(second.number != first.number && !one(second).is_done());
            // SAFETY: lista aberta.
            unsafe { seal(list) };
        });
    }

    #[test]
    fn closing_does_not_wait_and_the_rest_goes_after_the_fence() {
        let _alone = alone();
        let mut gpu = Slow::new();
        let log = Arc::new(Mutex::new(Vec::new()));
        let mut old = Later::<Guard>::new(16);
        let guard = gpu.guard(1, &log);
        gpu.send(|list, _| {
            old.put(guard, one(used(list)));
            // SAFETY: lista aberta.
            unsafe { seal(list) };
        });
        let start = Instant::now();
        drop(old);
        assert!(start.elapsed() < Duration::from_millis(100));
        std::thread::sleep(Duration::from_millis(300));
        assert!(lock(&log).is_empty(), "a placa nem começou");
        gpu.open(1);
        while lock(&log).is_empty() {
            assert!(start.elapsed() < LIMIT);
            std::thread::sleep(Duration::from_millis(20));
        }
        assert_eq!(*lock(&log), [(1, 1)]);
    }

    #[test]
    fn each_place_ends_only_by_what_can_be_known() {
        let mut memory = vec![0u32; PLACES];
        let book: &'static Book = Box::leak(Box::new(Book {
            id: 0,
            gpu: 0,
            seen: AtomicPtr::new(memory.as_mut_ptr().cast()),
            kinds: 0,
            lost: AtomicBool::new(false),
            held: Mutex::new(None),
        }));
        let ago = |t| Instant::now().checked_sub(t).unwrap();
        let place = |allocator, told, since| Place {
            number: 7,
            allocator,
            recycled: false,
            book,
            told,
            arrived: None,
            since: ago(since),
        };
        // Sem aviso nenhum, vale o tempo.
        assert!(!place(0, false, Duration::ZERO).is_done(false));
        assert!(place(0, false, LINGER).is_done(false));
        // Com a limpeza à vista, só ela.
        let mut watched = place(9, false, LIMIT);
        assert!(!watched.is_done(false) && !watched.is_done(true));
        watched.recycled = true;
        assert!(watched.is_done(false));
        // Com a marca: não chegou, chegou agora, chegou há tempo.
        let mut marked = place(9, true, LIMIT);
        assert!(!marked.is_done(true) && !marked.passed());
        // SAFETY: memória viva, com `PLACES` números.
        unsafe { &*book.seen.load(Relaxed).add(7) }.store(7, Relaxed);
        assert!(marked.passed() && !marked.is_done(true));
        marked.arrived = Some(ago(LONGEST));
        assert!(marked.is_done(true) && !marked.is_done(false));
        // A placa perdida não usa mais nada.
        book.lost.store(true, Relaxed);
        assert!(place(9, true, Duration::ZERO).is_done(false));
    }

    #[test]
    #[ignore = "derruba a placa por software do processo: rode sozinho"]
    fn a_lost_gpu_does_not_hold_anything() {
        let mut gpu = Slow::new();
        let log = Arc::new(Mutex::new(Vec::new()));
        let mut old = Later::<Guard>::new(16);
        let guard = gpu.guard(1, &log);
        let mut uses = Uses::default();
        gpu.send(|list, _| {
            uses.add(Some(used(list)));
            // SAFETY: lista aberta.
            unsafe { seal(list) };
        });
        assert!(!uses.is_done());
        old.put(guard, uses.clone());
        let device: ID3D12Device5 = gpu.device.cast().unwrap();
        // SAFETY: device vivo.
        unsafe { device.RemoveDevice() };
        assert!(uses.is_done());
        let start = Instant::now();
        drop(old);
        while lock(&log).is_empty() {
            assert!(start.elapsed() < Duration::from_secs(1));
            std::thread::sleep(Duration::from_millis(5));
        }
        let Slow {
            device,
            queue,
            gate,
            done,
            ..
        } = &*std::mem::ManuallyDrop::new(gpu);
        // Nada nosso segura o device: ver o fim de `perda`, no `mb-vr-d3d12`.
        assert!(lock(&BOOKS).iter().all(|b| lock(&b.held).is_none()));
        let _ = (device, queue, gate, done);
    }

    /// `cargo test --release -p mb-dlss --lib -- --ignored --nocapture --test-threads=1 what_the_mark_costs`
    #[test]
    #[ignore = "mede"]
    fn what_the_mark_costs() {
        let mut gpu = Slow::new();
        let mut spent = Vec::new();
        let (mut uses, mut old) = (Uses::default(), Later::<u8>::new(16));
        for frame in 1..=5000 {
            gpu.send(|list, _| {
                let start = Instant::now();
                old.tidy();
                uses.add(Some(used(list)));
                // SAFETY: lista aberta.
                unsafe { seal(list) };
                spent.push(start.elapsed());
            });
            gpu.open(frame);
        }
        spent.sort();
        let at = |part: f64| spent[(spent.len() as f64 * part) as usize];
        println!(
            "mediana {:?}, 99% {:?}, 99,9% {:?}",
            at(0.5),
            at(0.99),
            at(0.999)
        );
        // A limpeza de uma memória de comandos qualquer do jogo, com 20 números esperando.
        for i in 0..20 {
            lock(&BOARD).take(Book::of(gpu.device.clone()), true, 1 + i);
        }
        let start = Instant::now();
        (0..100_000).for_each(|_| recycled(usize::MAX));
        println!("cada limpeza do jogo: {:?}", start.elapsed() / 100_000);
    }
}
