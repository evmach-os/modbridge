//! Com o mod, o jogo guarda os saves numa pasta nossa, e a original só é lida. Assim um save que o mod alterou nunca vai parar no
//! online.
//!
//! O jogo continua pedindo a pasta de sempre: aqui o caminho é trocado no último ponto antes do Windows (`ntdll`), por onde passa
//! toda função de arquivo. O que não é da pasta original segue intacto.
//!
//! Quando quem grava é o programa da Steam, a pedido do jogo, nada passa por aqui: ver [`crate::steam_saves`].
//!
//! Limite: um caminho **relativo** a uma pasta acima da original não é visto. Jogos montam o caminho inteiro.

use std::cell::UnsafeCell;
use std::ffi::{CStr, OsStr, OsString, c_void};
use std::fs::{self, File, OpenOptions};
use std::io::{self, Read, Write};
use std::os::windows::ffi::{OsStrExt, OsStringExt};
use std::os::windows::fs::OpenOptionsExt;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicUsize, Ordering::*};
use std::sync::{Mutex, OnceLock, PoisonError};
use std::time::Duration;

use windows_sys::Win32::Storage::FileSystem::GetShortPathNameW;
use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};
use windows_sys::Win32::System::Threading::GetCurrentThreadId;

use crate::confine::{self, Change, DENIED, change, refuses};
use crate::hooks::{HookError, InlineHook};

/// O que levar de uma pasta para a outra.
#[derive(Debug, Clone)]
pub struct Folders {
    /// Onde o jogo guarda os saves sem o mod. Nada é escrito nela.
    pub original: PathBuf,
    /// Onde ficam com o mod.
    pub ours: PathBuf,
    /// O fim do nome de um save, como `.sl2`: é o que diz se a nossa pasta já está pronta.
    pub save: &'static str,
}

/// A pasta dos saves de um jogo com o mod, dentro da pasta de dados ([`crate::home`]).
pub fn folder(home: &Path, game: &str) -> PathBuf {
    home.join("saves").join(game)
}

// ---- a primeira cópia

/// Deixa a nossa pasta pronta. Sem nenhum save nela, traz os da original; devolve quantos arquivos vieram. Só no fim, com tudo
/// conferido, a cópia passa a valer.
pub fn prepare(folders: &Folders) -> Result<usize, String> {
    let Folders {
        original,
        ours,
        save,
    } = folders;
    let fail = |what: &str, e: io::Error| format!("{what}: {e}");
    if inside(original, ours) || inside(ours, original) {
        return Err("a pasta dos saves e a do ModBridge são a mesma".into());
    }
    if has_save(ours, save).map_err(|e| fail("não li a pasta dos saves do ModBridge", e))? {
        return Ok(0);
    }
    let old = match original.metadata() {
        Ok(_) => has_save(original, save).map_err(|e| fail("não li a pasta dos saves", e))?,
        Err(e) if e.kind() == io::ErrorKind::NotFound => false,
        Err(e) => return Err(fail("não li a pasta dos saves", e)),
    };
    if !old {
        // O jogo começa do zero, com as opções de imagem de antes, se houver.
        fs::create_dir_all(ours).map_err(|e| fail("não criei a pasta dos saves", e))?;
        if !original.is_dir() {
            return Ok(0);
        }
        return copy_all(original, ours).map_err(|e| fail("não copiei as opções do jogo", e));
    }
    fill(ours, |half| copy_all(original, half)).map_err(|e| fail("não copiei os saves", e))
}

/// Enche a nossa pasta com o que `copy` trouxer. Uma cópia que parou no meio fica na pasta ao lado, e a próxima vez a refaz.
pub(crate) fn fill(
    ours: &Path,
    copy: impl FnOnce(&Path) -> io::Result<usize>,
) -> io::Result<usize> {
    let half = beside(ours, "copiando");
    {
        remove(&half)?;
        fs::create_dir_all(&half)?;
        let count = copy(&half)?;
        // O que já estava na nossa pasta não é save: sai do caminho, sem apagar.
        if ours.exists() && fs::remove_dir(ours).is_err() {
            let aside = (1..1000).map(|n| beside(ours, &format!("antes-{n}")));
            let aside = aside.into_iter().find(|p| !p.exists());
            fs::rename(ours, aside.ok_or(io::ErrorKind::AlreadyExists)?)?;
        }
        fs::rename(&half, ours)?;
        Ok(count)
    }
}

pub(crate) fn beside(dir: &Path, tail: &str) -> PathBuf {
    let mut name = dir.file_name().unwrap_or_default().to_os_string();
    name.push(".");
    name.push(tail);
    dir.with_file_name(name)
}

fn remove(dir: &Path) -> io::Result<()> {
    match fs::remove_dir_all(dir) {
        Err(e) if e.kind() != io::ErrorKind::NotFound => Err(e),
        _ => Ok(()),
    }
}

fn is_save(name: &OsStr, save: &str) -> bool {
    let name = name.to_string_lossy().to_lowercase();
    name.ends_with(&save.to_lowercase())
}

/// Os arquivos de uma pasta e das de dentro. Pasta que não existe = nenhum.
fn files(dir: &Path) -> io::Result<Vec<PathBuf>> {
    let (mut todo, mut all) = (vec![dir.to_path_buf()], Vec::new());
    while let Some(dir) = todo.pop() {
        let list = match fs::read_dir(&dir) {
            Err(e) if e.kind() == io::ErrorKind::NotFound => continue,
            list => list?,
        };
        for entry in list {
            let entry = entry?;
            let kind = entry.file_type()?;
            if kind.is_dir() {
                todo.push(entry.path());
            } else if kind.is_file() {
                all.push(entry.path());
            } else {
                // Copiar o atalho deixaria o jogo gravar no arquivo original.
                let name = entry.path().display().to_string();
                return Err(io::Error::other(format!("{name} é um atalho")));
            }
        }
    }
    Ok(all)
}

pub(crate) fn has_save(dir: &Path, save: &str) -> io::Result<bool> {
    let all = files(dir)?;
    Ok((all.iter()).any(|f| f.file_name().is_some_and(|n| is_save(n, save))))
}

fn copy_all(from: &Path, to: &Path) -> io::Result<usize> {
    let mut count = 0;
    for file in files(from)? {
        let target = to.join(file.strip_prefix(from).map_err(io::Error::other)?);
        if target.exists() {
            continue;
        }
        fs::create_dir_all(target.parent().unwrap_or(to))?;
        let half = beside(&target, "modbridge");
        let content = fs::read(&file)?;
        let mut out = File::create(&half)?;
        out.write_all(&content)?;
        out.sync_all()?;
        drop(out);
        let mut written = Vec::with_capacity(content.len());
        File::open(&half)?.read_to_end(&mut written)?;
        if written != content {
            return Err(io::Error::other(format!(
                "{} não ficou igual",
                file.display()
            )));
        }
        fs::rename(&half, &target)?;
        count += 1;
    }
    Ok(count)
}

// ---- o desvio

/// Uma pasta como o Windows a escreve aqui: `\??\C:\…`.
const ROOT: &str = r"\??\";
/// O maior caminho que cabe em `UNICODE_STRING`, em letras.
const LONGEST: usize = 0x7FF0;

struct Detour {
    /// A pasta original, com o nome inteiro e com o curto (`PROGRA~1`), já em maiúsculas.
    from: Vec<Vec<u16>>,
    to: Vec<u16>,
}

static DETOUR: OnceLock<Vec<Detour>> = OnceLock::new();
static ACTIVE: AtomicBool = AtomicBool::new(false);
static MOVED: AtomicU32 = AtomicU32::new(0);
/// A thread que está mexendo na pasta original de propósito: só para conferi-la.
static HONEST: AtomicU32 = AtomicU32::new(0);
static HOOKS: Mutex<Vec<InlineHook>> = Mutex::new(Vec::new());

/// Quantas vezes um caminho foi trocado até agora.
pub fn moved() -> u32 {
    MOVED.load(Relaxed)
}

/// Daqui até o processo acabar, tudo o que ele pedir na pasta original acontece na nossa. Em erro, nada é trocado.
///
/// `untouched` diz se o jogo ainda não leu os saves: quem os leu da pasta original gravaria o conteúdo antigo na nossa.
pub fn redirect(folders: &Folders, untouched: impl Fn() -> bool) -> Result<(), String> {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    if !hooks.is_empty() {
        return Err("os saves já foram desviados".into());
    }
    if !untouched() {
        return Err("o jogo já tinha lido os saves".into());
    }
    let original = std::path::absolute(&folders.original).map_err(|e| e.to_string())?;
    if DETOUR.set(vec![detour(folders)?]).is_err() {
        return Err("os saves já foram desviados".into());
    }
    *hooks = install()?;
    // Um save aberto antes do desvio seria gravado na pasta original.
    let saves: Vec<PathBuf> = (files(&original).unwrap_or_default().into_iter())
        .filter(|f| f.file_name().is_some_and(|n| is_save(n, folders.save)))
        .collect();
    // SAFETY: só lê o número desta thread.
    HONEST.store(unsafe { GetCurrentThreadId() }, Release);
    ACTIVE.store(true, Release);
    let free = |file: &PathBuf| match OpenOptions::new().read(true).share_mode(0).open(file) {
        Err(e) => e.kind() == io::ErrorKind::NotFound,
        Ok(_) => true,
    };
    let mut quiet = false;
    for _ in 0..100 {
        quiet = saves.iter().all(free);
        if quiet {
            break;
        }
        std::thread::sleep(Duration::from_millis(20));
    }
    HONEST.store(0, Release);
    let problem = if !quiet {
        "o save já estava em uso"
    } else if !untouched() {
        "o jogo já tinha lido os saves"
    } else {
        return Ok(());
    };
    ACTIVE.store(false, Release);
    Err(problem.into())
}

/// Como [`redirect`], para várias pastas e sem perguntar o que o jogo já leu: só para teste, com [`crate::confine`].
pub(crate) fn redirect_all(folders: &[Folders]) -> Result<(), String> {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    let all: Result<Vec<Detour>, String> = folders.iter().map(detour).collect();
    if !hooks.is_empty() || DETOUR.set(all?).is_err() {
        return Err("os saves já foram desviados".into());
    }
    // Antes dos ganchos: o primeiro pedido que passar por eles já é desviado.
    ACTIVE.store(true, Release);
    *hooks = install()?;
    Ok(())
}

fn detour(folders: &Folders) -> Result<Detour, String> {
    let ours = std::path::absolute(&folders.ours).map_err(|e| e.to_string())?;
    if !ours.is_dir() {
        return Err("a pasta dos saves do ModBridge não existe".into());
    }
    let original = std::path::absolute(&folders.original).map_err(|e| e.to_string())?;
    Ok(Detour {
        from: spellings(&original),
        to: inner(&ours),
    })
}

/// O caminho com o nome inteiro e com o curto, em maiúsculas.
pub(crate) fn spellings(path: &Path) -> Vec<Vec<u16>> {
    let all = [Some(path.to_path_buf()), short(path)];
    let all = all.into_iter().flatten();
    all.map(|p| upper(&inner(&p))).collect()
}

fn inner(path: &Path) -> Vec<u16> {
    let plain: Vec<u16> = path.as_os_str().encode_wide().collect();
    let verbatim: Vec<u16> = r"\\?\".encode_utf16().collect();
    let plain = plain.strip_prefix(&verbatim[..]).unwrap_or(&plain);
    let mut all: Vec<u16> = ROOT.encode_utf16().chain(plain.iter().copied()).collect();
    while all.last() == Some(&u16::from(b'\\')) {
        all.pop();
    }
    all
}

fn short(path: &Path) -> Option<PathBuf> {
    // A pasta pode não existir ainda; a de cima, sim.
    let (parent, name) = (path.parent()?, path.file_name()?);
    let ask = |path: &Path| {
        let wide: Vec<u16> = path.as_os_str().encode_wide().chain([0]).collect();
        let mut out = vec![0u16; LONGEST];
        // SAFETY: texto terminado em zero e espaço com o tamanho informado.
        let n = unsafe { GetShortPathNameW(wide.as_ptr(), out.as_mut_ptr(), out.len() as u32) };
        let n = n as usize;
        (n > 0 && n < out.len()).then(|| PathBuf::from(OsString::from_wide(&out[..n])))
    };
    ask(path).or_else(|| Some(ask(parent)?.join(name)))
}

fn capital(c: u16) -> u16 {
    let up = char::from_u32(c.into()).map(char::to_uppercase);
    match up.map(|mut u| (u.next(), u.next())) {
        Some((Some(u), None)) => u16::try_from(u32::from(u)).unwrap_or(c),
        _ => c,
    }
}

fn upper(text: &[u16]) -> Vec<u16> {
    text.iter().copied().map(capital).collect()
}

fn inside(dir: &Path, path: &Path) -> bool {
    let (Ok(dir), Ok(path)) = (std::path::absolute(dir), std::path::absolute(path)) else {
        return true;
    };
    tail(&upper(&inner(&dir)), &inner(&path)).is_some()
}

/// O que vem depois de `dir` em `path`, se `path` for ela ou estiver nela.
pub(crate) fn tail<'a>(dir: &[u16], path: &'a [u16]) -> Option<&'a [u16]> {
    let (start, rest) = path.split_at_checked(dir.len())?;
    let edge = matches!(rest.first(), None | Some(0x5C));
    (edge && start.iter().zip(dir).all(|(a, b)| capital(*a) == *b)).then_some(rest)
}

/// O caminho novo, se este for da pasta original.
fn moved_path(path: &[u16]) -> Option<Vec<u16>> {
    if !ACTIVE.load(Acquire) {
        return None;
    }
    let (detour, rest) = (DETOUR.get()?.iter())
        .find_map(|d| Some((d, d.from.iter().find_map(|dir| tail(dir, path))?)))?;
    let honest = HONEST.load(Acquire);
    // SAFETY: só lê o número desta thread.
    if honest != 0 && honest == unsafe { GetCurrentThreadId() } {
        return None;
    }
    MOVED.fetch_add(1, Relaxed);
    let mut new = detour.to.clone();
    new.extend_from_slice(rest);
    // Um caminho grande demais não abre em lugar nenhum: melhor falhar do que cair na pasta original.
    new.truncate(LONGEST);
    Some(new)
}

// ---- as funções do Windows

#[repr(C)]
#[derive(Clone, Copy)]
struct Text {
    len: u16,
    room: u16,
    at: *const u16,
}

#[repr(C)]
#[derive(Clone, Copy)]
struct Attributes {
    size: u32,
    root: *mut c_void,
    name: *const Text,
    flags: u32,
    security: *const c_void,
    quality: *const c_void,
}

/// Os atributos com o nome trocado, vivos enquanto a chamada durar.
struct Swapped {
    _path: Vec<u16>,
    _text: Box<UnsafeCell<Text>>,
    attributes: Attributes,
}

/// # Safety
/// `at` é nulo ou o `OBJECT_ATTRIBUTES` de quem chamou.
unsafe fn swap(at: *const Attributes) -> Option<Swapped> {
    // SAFETY: contrato; o Windows exige que o nome tenha `len` bytes. Endereços tortos ficam para ele recusar.
    unsafe {
        let mut attributes = *at.as_ref()?;
        let name = attributes.name.as_ref()?;
        if !attributes.root.is_null() || name.at.is_null() || !name.at.is_aligned() {
            return None;
        }
        let path = std::slice::from_raw_parts(name.at, usize::from(name.len) / 2);
        let path = moved_path(path)?;
        let bytes = (path.len() * 2) as u16;
        let text = Box::new(UnsafeCell::new(Text {
            len: bytes,
            room: bytes,
            at: path.as_ptr(),
        }));
        attributes.name = text.get();
        Some(Swapped {
            _path: path,
            _text: text,
            attributes,
        })
    }
}

type Pointer = *mut c_void;

/// Este pedido muda algo que [`crate::confine`] não deixa?
///
/// # Safety
/// O mesmo de [`swap`].
unsafe fn denied(at: *const Attributes, change: Change) -> bool {
    if change == Change::Nothing || !confine::active() {
        return false;
    }
    // SAFETY: contrato.
    unsafe {
        let Some(attributes) = at.as_ref() else {
            return false;
        };
        let name = attributes.name.as_ref();
        let name = name.filter(|n| !n.at.is_null() && n.at.is_aligned());
        let name = name.map_or(&[][..], |n| {
            std::slice::from_raw_parts(n.at, usize::from(n.len) / 2)
        });
        // Criar o que já existe não muda nada, e o jogo espera ouvir "já existe".
        if change == Change::Create && exists(at) {
            return false;
        }
        refuses(attributes.root, name)
    }
}

/// # Safety
/// O mesmo de [`swap`].
unsafe fn exists(at: *const Attributes) -> bool {
    type Query = unsafe extern "system" fn(*const Attributes, Pointer) -> i32;
    let mut out = [0u64; 5];
    // SAFETY: o original foi guardado antes do gancho; a resposta tem 40 bytes.
    unsafe {
        let query = std::mem::transmute::<usize, Query>(ORIGINALS[2].load(Acquire));
        query(at, out.as_mut_ptr().cast()) >= 0
    }
}

/// Uma função cujo argumento `$at` é o `OBJECT_ATTRIBUTES`, e o que ela muda.
macro_rules! by_attributes {
    ($slot:expr, $name:ident, $change:expr, ($($before:ident: $bt:ty),*), ($($after:ident: $at:ty),*)) => {
        #[allow(clippy::too_many_arguments)]
        unsafe extern "system" fn $name($($before: $bt,)* at: *const Attributes, $($after: $at),*) -> i32 {
            type Original = unsafe extern "system" fn($($bt,)* *const Attributes, $($at),*) -> i32;
            // SAFETY: os argumentos são os de quem chamou; o original foi guardado antes do gancho, com esta assinatura.
            unsafe {
                let original = std::mem::transmute::<usize, Original>(ORIGINALS[$slot].load(Acquire));
                let swapped = swap(at);
                let at = swapped.as_ref().map_or(at, |s| &raw const s.attributes);
                if denied(at, $change) {
                    return DENIED;
                }
                original($($before,)* at, $($after),*)
            }
        }
    };
}

static ORIGINALS: [AtomicUsize; 7] = [const { AtomicUsize::new(0) }; 7];

by_attributes!(0, create_file, change(access, how), (file: Pointer, access: u32), (status: Pointer, size: Pointer, flags: u32, share: u32, how: u32, options: u32, extra: Pointer, extra_len: u32));
by_attributes!(1, open_file, change(access, 1), (file: Pointer, access: u32), (status: Pointer, share: u32, options: u32));
by_attributes!(2, query_attributes, Change::Nothing, (), (out: Pointer));
by_attributes!(3, query_full_attributes, Change::Nothing, (), (out: Pointer));
by_attributes!(4, delete_file, Change::Write, (), ());
by_attributes!(5, query_by_name, Change::Nothing, (), (status: Pointer, out: Pointer, len: u32, class: u32));

/// Renomear e ligar, com e sem opções novas: o nome de destino vem no conteúdo.
const NAMES_A_TARGET: [u32; 4] = [10, 11, 65, 72];
const TARGET_ROOT: usize = size_of::<usize>();
const TARGET_LEN: usize = TARGET_ROOT * 2;
const TARGET: usize = TARGET_LEN + 4;

type SetInformation = unsafe extern "system" fn(Pointer, Pointer, *const u8, u32, u32) -> i32;

unsafe extern "system" fn set_information(
    file: Pointer,
    status: Pointer,
    data: *const u8,
    len: u32,
    class: u32,
) -> i32 {
    // SAFETY: como em `by_attributes`; `data` tem `len` bytes.
    unsafe {
        let original = std::mem::transmute::<usize, SetInformation>(ORIGINALS[6].load(Acquire));
        if NAMES_A_TARGET.contains(&class) && !data.is_null() {
            let data = std::slice::from_raw_parts(data, len as usize);
            if let Some((root, name)) = target(data)
                && moved_path(&name).is_none()
                && names_a_place(root, &name)
                && refuses(root, &name)
            {
                return DENIED;
            }
            if let Some(new) = retarget(data) {
                let bytes = new.as_ptr().cast();
                return original(file, status, bytes, new.len() as u32 * 8, class);
            }
        }
        original(file, status, data, len, class)
    }
}

/// Um nome sozinho fica na mesma pasta do arquivo, que já passou pela trava ao ser aberto.
fn names_a_place(root: Pointer, name: &[u16]) -> bool {
    !root.is_null() || name.contains(&u16::from(b'\\'))
}

/// A pasta aberta e o nome do destino.
fn target(data: &[u8]) -> Option<(Pointer, Vec<u16>)> {
    let root = data.get(TARGET_ROOT..TARGET_LEN)?.try_into().ok()?;
    let len = data.get(TARGET_LEN..TARGET)?.try_into().ok()?;
    let len = u32::from_le_bytes(len) as usize;
    let name = data.get(TARGET..TARGET.checked_add(len)?)?;
    let name = name.as_chunks::<2>().0.iter();
    let name = name.map(|b| u16::from_le_bytes(*b)).collect();
    Some((usize::from_le_bytes(root) as Pointer, name))
}

/// O mesmo pedido, com o destino trocado. Em palavras de 8 bytes, pelo alinhamento.
fn retarget(data: &[u8]) -> Option<Vec<u64>> {
    let (root, name) = target(data)?;
    if !root.is_null() {
        return None;
    }
    let name = moved_path(&name)?;
    let mut all = data[..TARGET_LEN].to_vec();
    all.extend_from_slice(&(name.len() as u32 * 2).to_le_bytes());
    all.extend(name.iter().flat_map(|c| c.to_le_bytes()));
    all.resize(all.len().next_multiple_of(8).max(24), 0);
    let words = all.as_chunks::<8>().0.iter();
    Some(words.map(|b| u64::from_le_bytes(*b)).collect())
}

fn install() -> Result<Vec<InlineHook>, String> {
    let name: Vec<u16> = "ntdll.dll\0".encode_utf16().collect();
    // SAFETY: nome terminado em zero; está em todo processo.
    let library = unsafe { GetModuleHandleW(name.as_ptr()) };
    if library.is_null() {
        return Err("não achei o ntdll".into());
    }
    let all: [(&CStr, usize); 7] = [
        (c"NtCreateFile", create_file as *const () as usize),
        (c"NtOpenFile", open_file as *const () as usize),
        (
            c"NtQueryAttributesFile",
            query_attributes as *const () as usize,
        ),
        (
            c"NtQueryFullAttributesFile",
            query_full_attributes as *const () as usize,
        ),
        (c"NtDeleteFile", delete_file as *const () as usize),
        (
            c"NtQueryInformationByName",
            query_by_name as *const () as usize,
        ),
        (
            c"NtSetInformationFile",
            set_information as *const () as usize,
        ),
    ];
    let mut made = Vec::new();
    for ((function, detour), original) in all.into_iter().zip(&ORIGINALS) {
        // SAFETY: módulo carregado, nome terminado em zero.
        let Some(target) = (unsafe { GetProcAddress(library, function.as_ptr().cast()) }) else {
            // Só existe nos Windows mais novos.
            if function == c"NtQueryInformationByName" {
                continue;
            }
            return Err(format!("o ntdll não tem {function:?}"));
        };
        // SAFETY: começo de uma função do sistema; o desvio tem a mesma assinatura.
        let hook = unsafe { InlineHook::new(target as usize, detour) }
            .map_err(|e| format!("{function:?}: {e}"))?;
        original.store(hook.trampoline(), Release);
        made.push(hook);
    }
    for hook in &mut made {
        let mut tries = 0;
        // SAFETY: o original já está guardado, e o desvio fica até o processo acabar.
        while let Err(e) = unsafe { hook.install() } {
            tries += 1;
            if !matches!(e, HookError::Busy(_)) || tries > 50 {
                return Err(format!("não desviei os saves: {e}"));
            }
            std::thread::sleep(Duration::from_millis(2));
        }
    }
    Ok(made)
}
