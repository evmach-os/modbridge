//! Só para teste (opção de compilação `trava-conquistas`): o jogo não consegue gravar conquista nem estatística na conta da Steam.
//!
//! Jogo offline e saves separados não bastam: num teste, uma marca escrita na memória deu uma conquista de verdade à conta da pessoa.
//! Aqui as funções que gravam respondem "feito" sem fazer nada, em todas as versões da interface; as que leem continuam iguais.
//! Se a trava não puder ligar, o jogo é fechado: sem ela, um teste não segue.
//!
//! A versão entregue é compilada sem a opção, e nela nada disto existe.

use std::ffi::{CStr, c_char};
use std::sync::OnceLock;
use std::sync::atomic::{AtomicU32, Ordering::*};
use std::time::Duration;

use mb_loader::hooks::VtableHook;
use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};

type Interface = *mut *const usize;
type Get = unsafe extern "system" fn() -> Interface;
type Handle = unsafe extern "system" fn() -> i32;
type ForUser = unsafe extern "system" fn(Interface, i32, i32, *const c_char) -> Interface;
type Set = unsafe extern "system" fn(Interface, *const c_char) -> bool;

/// `ISteamClient::GetISteamUserStats`.
const CLIENT_STATS: usize = 0x68 / 8;
/// As versões da interface, e quantas funções a menos cada uma tem no começo (a 013 perdeu a primeira). Lugares conferidos nas funções
/// planas da `steam_api64.dll` de dois jogos, um com a 012 e outro com a 013.
const VERSIONS: [(&CStr, usize); 3] = [
    (c"STEAMUSERSTATS_INTERFACE_VERSION011", 0),
    (c"STEAMUSERSTATS_INTERFACE_VERSION012", 0),
    (c"STEAMUSERSTATS_INTERFACE_VERSION013", 1),
];
const GET: usize = 6;
const SET: usize = 7;
const STORE: usize = 10;
const COUNT: usize = 14;
const NAME: usize = 15;
/// As duas de estatística, a de média, apagar conquista, mostrar progresso e apagar tudo.
const OTHERS: [usize; 6] = [3, 4, 5, 8, 13, 21];

type Log = Box<dyn Fn(&str) + Send + Sync>;
static LOG: OnceLock<Log> = OnceLock::new();
static PRIZES: AtomicU32 = AtomicU32::new(0);
static STORES: AtomicU32 = AtomicU32::new(0);
static STATS: AtomicU32 = AtomicU32::new(0);

fn log(text: &str) {
    if let Some(log) = LOG.get() {
        log(text);
    }
}

/// Quantas gravações foram barradas: conquistas, pedidos de guardar, e o resto.
pub fn stopped() -> (u32, u32, u32) {
    (
        PRIZES.load(Relaxed),
        STORES.load(Relaxed),
        STATS.load(Relaxed),
    )
}

fn tell(what: &str) {
    let (prizes, stores, stats) = stopped();
    log(&format!(
        "trava de conquistas: barrou {what} (até aqui: {prizes} conquistas, {stores} pedidos de guardar, {stats} estatísticas)"
    ));
}

unsafe extern "system" fn set(_: Interface, name: *const c_char) -> bool {
    PRIZES.fetch_add(1, Relaxed);
    let name = if name.is_null() {
        "sem nome".into()
    } else {
        // SAFETY: a Steam pede um texto terminado em zero.
        unsafe { CStr::from_ptr(name) }.to_string_lossy()
    };
    tell(&format!("a conquista {name}"));
    true
}

/// Estas o jogo pode chamar a cada quadro: só a 1ª, a 10ª, a 100ª... vão para o registro.
fn sometimes(count: &AtomicU32, what: &str) {
    let n = count.fetch_add(1, Relaxed) + 1;
    if n == 10u32.pow(n.ilog10()) {
        tell(what);
    }
}

unsafe extern "system" fn store(_: Interface) -> bool {
    sometimes(&STORES, "guardar na conta");
    true
}

/// As outras têm argumentos diferentes, que ficam em registradores e podem ser ignorados.
unsafe extern "system" fn other(_: Interface) -> bool {
    sometimes(&STATS, "uma estatística");
    true
}

/// # Safety
/// `of` é uma interface viva da Steam, e a função `slot` dela tem a assinatura `F`.
unsafe fn method<F: Copy>(of: Interface, slot: usize) -> F {
    // SAFETY: contrato. Volátil: a tabela acabou de mudar.
    unsafe { std::mem::transmute_copy(&(*of).add(slot).read_volatile()) }
}

/// Troca as funções que gravam nesta tabela.
///
/// # Safety
/// `stats` é uma interface viva, com `less` funções a menos no começo.
unsafe fn shut(stats: Interface, less: usize) -> Result<(), String> {
    let ours = [
        (SET, set as *const () as usize),
        (STORE, store as *const () as usize),
    ];
    let others = OTHERS.map(|slot| (slot, other as *const () as usize));
    for (slot, detour) in ours.into_iter().chain(others) {
        // SAFETY: contrato; as versões podem dividir a mesma tabela, já trocada.
        unsafe {
            if method::<usize>(stats, slot - less) == detour {
                continue;
            }
            let mut hook = VtableHook::new(stats.cast(), slot - less, detour)
                .map_err(|e| format!("função {slot}: {e}"))?;
            hook.install().map_err(|e| format!("função {slot}: {e}"))?;
            std::mem::forget(hook);
        }
    }
    Ok(())
}

/// Pede, como o jogo pediria, uma conquista que a conta **já tem**, e confere que o pedido parou aqui. `None` = a conta não tem nenhuma.
///
/// # Safety
/// Como [`shut`].
unsafe fn proof(stats: Interface, less: usize) -> Option<bool> {
    type Count = unsafe extern "system" fn(Interface) -> u32;
    type Name = unsafe extern "system" fn(Interface, u32) -> *const c_char;
    type Has = unsafe extern "system" fn(Interface, *const c_char, *mut bool) -> bool;
    // SAFETY: contrato; só leituras, e o pedido de uma que não mudaria nada mesmo sem a trava.
    unsafe {
        for i in 0..method::<Count>(stats, COUNT - less)(stats) {
            let name = method::<Name>(stats, NAME - less)(stats, i);
            let mut has = false;
            if name.is_null() || !method::<Has>(stats, GET - less)(stats, name, &mut has) || !has {
                continue;
            }
            let before = PRIZES.load(Relaxed);
            method::<Set>(stats, SET - less)(stats, name);
            return Some(PRIZES.load(Relaxed) == before + 1);
        }
    }
    None
}

/// `None` = a Steam ainda não está pronta.
///
/// # Safety
/// As três são as funções da `steam_api64.dll` do jogo.
unsafe fn turn_on(client: Get, user: Handle, pipe: Handle) -> Option<Result<&'static str, String>> {
    // SAFETY: contrato; interfaces pedidas pela versão, com as posições dela.
    unsafe {
        let (client, user, pipe) = (client(), user(), pipe());
        if client.is_null() || user == 0 || pipe == 0 {
            return None;
        }
        let mut found = None;
        for (version, less) in VERSIONS {
            let ask = method::<ForUser>(client, CLIENT_STATS);
            let stats = ask(client, user, pipe, version.as_ptr());
            if stats.is_null() {
                continue;
            }
            if let Err(e) = shut(stats, less) {
                return Some(Err(e));
            }
            found = Some((stats, less));
        }
        let (stats, less) = found?;
        Some(match proof(stats, less) {
            Some(true) => Ok("conferida com uma conquista que a conta já tem"),
            None => Ok("sem conquista na conta para conferir"),
            Some(false) => Err("o pedido de teste passou".into()),
        })
    }
}

/// Depois de quantas tentativas, de 20 ms, dizer que não há Steam.
const WITHOUT: u32 = 500;

/// Liga a trava assim que a Steam do jogo estiver pronta. Chame uma vez, logo ao entrar no jogo.
pub fn start(to: impl Fn(&str) + Send + Sync + 'static) {
    if LOG.set(Box::new(to)).is_err() {
        return;
    }
    std::thread::spawn(|| {
        let name: Vec<u16> = "steam_api64.dll\0".encode_utf16().collect();
        for tries in 1_u32.. {
            // SAFETY: nome terminado em zero; o jogo nunca solta a DLL da Steam. Assinaturas iguais desde as versões mais antigas.
            let done = unsafe {
                let library = GetModuleHandleW(name.as_ptr());
                let find = |f: &CStr| {
                    (!library.is_null())
                        .then(|| GetProcAddress(library, f.as_ptr().cast()))
                        .flatten()
                };
                match (
                    find(c"SteamClient"),
                    find(c"SteamAPI_GetHSteamUser"),
                    find(c"SteamAPI_GetHSteamPipe"),
                ) {
                    (Some(client), Some(user), Some(pipe)) => turn_on(
                        std::mem::transmute::<_, Get>(client),
                        std::mem::transmute::<_, Handle>(user),
                        std::mem::transmute::<_, Handle>(pipe),
                    ),
                    _ => None,
                }
            };
            match done {
                Some(Ok(how)) => return log(&format!("trava de conquistas ligada: {how}")),
                Some(Err(why)) => {
                    log(&format!(
                        "trava de conquistas FALHOU, fechando o jogo: {why}"
                    ));
                    std::process::abort();
                }
                None => {
                    if tries == WITHOUT {
                        // SAFETY: nome terminado em zero.
                        let loaded = unsafe { !GetModuleHandleW(name.as_ptr()).is_null() };
                        log(&format!(
                            "trava de conquistas NÃO ligada: o jogo está sem a Steam (biblioteca dela carregada: {loaded}), sem conta \
                             para receber uma conquista. Se ela se conectar, a trava liga na hora"
                        ));
                    }
                    std::thread::sleep(Duration::from_millis(20));
                }
            }
        }
    });
}

#[cfg(test)]
mod tests {
    //! Uma Steam de mentira. Quem grava de verdade derruba o teste.

    use super::*;

    extern "system" fn real() {
        panic!("gravou na conta");
    }
    extern "system" fn count(_: Interface) -> u32 {
        2
    }
    extern "system" fn name(_: Interface, i: u32) -> *const c_char {
        [c"NOVA", c"ANTIGA"][i as usize].as_ptr()
    }
    unsafe extern "system" fn has(_: Interface, name: *const c_char, has: *mut bool) -> bool {
        unsafe { *has = CStr::from_ptr(name) == c"ANTIGA" };
        true
    }
    fn object(slots: Vec<usize>) -> usize {
        let table = Box::leak(slots.into_boxed_slice()).as_ptr();
        Box::leak(Box::new(table)) as *mut *const usize as usize
    }
    unsafe extern "system" fn stats(_: Interface, _: i32, _: i32, v: *const c_char) -> Interface {
        static ALL: OnceLock<[usize; 3]> = OnceLock::new();
        let all = ALL.get_or_init(|| {
            VERSIONS.map(|(_, less)| {
                let mut slots = vec![real as *const () as usize; 40];
                slots[GET - less] = has as *const () as usize;
                slots[COUNT - less] = count as *const () as usize;
                slots[NAME - less] = name as *const () as usize;
                object(slots)
            })
        });
        let v = unsafe { CStr::from_ptr(v) };
        all[VERSIONS.iter().position(|(of, _)| *of == v).unwrap()] as Interface
    }
    extern "system" fn client() -> Interface {
        static ONE: OnceLock<usize> = OnceLock::new();
        *ONE.get_or_init(|| {
            let mut slots = vec![real as *const () as usize; 40];
            slots[CLIENT_STATS] = stats as *const () as usize;
            object(slots)
        }) as Interface
    }
    extern "system" fn nobody() -> Interface {
        std::ptr::null_mut()
    }
    extern "system" fn one() -> i32 {
        1
    }

    #[test]
    fn nothing_reaches_the_account_in_any_version() {
        unsafe {
            assert!(
                turn_on(nobody, one, one).is_none(),
                "a Steam ainda não abriu"
            );
            let how = turn_on(client, one, one).unwrap().unwrap();
            assert!(how.starts_with("conferida"), "{how}");
            assert_eq!(stopped(), (1, 0, 0));
            for (version, less) in VERSIONS {
                let of = stats(std::ptr::null_mut(), 1, 1, version.as_ptr());
                assert!(method::<Set>(of, SET - less)(of, c"NOVA".as_ptr()));
                for slot in OTHERS.into_iter().chain([STORE]) {
                    type Plain = unsafe extern "system" fn(Interface) -> bool;
                    assert!(method::<Plain>(of, slot - less)(of));
                }
            }
            assert_eq!(stopped(), (4, 3, 18));
        }
    }
}
