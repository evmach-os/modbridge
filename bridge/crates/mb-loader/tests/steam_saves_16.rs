//! A nuvem 016 de mentira: o jogo grava e lê sem esperar, e recebe o resultado em `SteamAPI_RunCallbacks`. A troca vale para o
//! processo inteiro: um teste só.
#![cfg(all(windows, target_arch = "x86_64"))]

use std::ffi::{CStr, CString, c_char, c_void};
use std::sync::Mutex;
use std::sync::atomic::{AtomicU32, Ordering::SeqCst};

use mb_loader::steam_saves_16::{Plan, keep_apart, served};

static CLOUD: Mutex<Vec<(CString, Vec<u8>)>> = Mutex::new(Vec::new());
static TOUCHED: AtomicU32 = AtomicU32::new(0);

unsafe extern "system" fn touched(_this: *mut c_void) -> u64 {
    TOUCHED.fetch_add(1, SeqCst);
    0
}

unsafe extern "system" fn read(
    _this: *mut c_void,
    name: *const c_char,
    data: *mut c_void,
    room: i32,
) -> i32 {
    let cloud = CLOUD.lock().unwrap();
    // SAFETY: o ModBridge passa um nome e o espaço que diz ter.
    unsafe {
        let name = CStr::from_ptr(name);
        let (_, content) = cloud.iter().find(|(n, _)| n.as_c_str() == name).unwrap();
        assert_eq!(room as usize, content.len());
        std::ptr::copy_nonoverlapping(content.as_ptr(), data.cast(), content.len());
    }
    room
}

unsafe extern "system" fn count(_this: *mut c_void) -> i32 {
    CLOUD.lock().unwrap().len() as i32
}

unsafe extern "system" fn name_of(_this: *mut c_void, i: i32, size: *mut i32) -> *const c_char {
    let cloud = CLOUD.lock().unwrap();
    let (name, content) = &cloud[i as usize];
    // SAFETY: espaço do ModBridge.
    unsafe { *size = content.len() as i32 };
    name.as_ptr()
}

/// Quem espera um resultado, como o `CCallResult` do jogo.
#[repr(C)]
struct Waiter {
    table: *const usize,
    got: Vec<(u64, bool, [u32; 6])>,
    /// Quantos números de 32 bits a resposta tem.
    len: usize,
}

unsafe extern "system" fn deliver(who: *mut c_void, answer: *mut c_void, failed: bool, id: u64) {
    // SAFETY: o teste registrou um `Waiter`, e a resposta tem `len` números.
    unsafe {
        let who = &mut *who.cast::<Waiter>();
        let mut all = [0; 6];
        std::ptr::copy_nonoverlapping(answer.cast::<u32>(), all.as_mut_ptr(), who.len);
        who.got.push((id, failed, all));
    }
}

static TABLE: [unsafe extern "system" fn(*mut c_void, *mut c_void, bool, u64); 1] = [deliver];

fn waiter(len: usize) -> Waiter {
    Waiter {
        table: TABLE.as_ptr().cast(),
        got: Vec::new(),
        len,
    }
}

type Find = unsafe extern "C" fn(i32, *const c_char) -> *mut c_void;
type Register = unsafe extern "C" fn(*mut c_void, u64);
type Write = unsafe extern "system" fn(*mut c_void, *const c_char, *const c_void, u32) -> u64;
type Read = unsafe extern "system" fn(*mut c_void, *const c_char, u32, u32) -> u64;
type Complete = unsafe extern "system" fn(*mut c_void, u64, *mut c_void, u32) -> bool;
type ByName = unsafe extern "system" fn(*mut c_void, *const c_char) -> bool;
type Size = unsafe extern "system" fn(*mut c_void, *const c_char) -> i32;
type Count = unsafe extern "system" fn(*mut c_void) -> i32;

#[test]
fn async_saves_stay_in_our_folder() {
    let ours = std::env::temp_dir().join(format!("modbridge-nuvem16-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&ours);
    let first: Vec<u8> = (0..5000u32).map(|i| i as u8).collect();
    *CLOUD.lock().unwrap() = vec![(c"win64_save/data00-1.bin".into(), first.clone())];

    let mut path = std::env::current_exe().unwrap();
    while !path.join("examples").join("steam_falsa_16.dll").is_file() {
        assert!(path.pop(), "falta o exemplo steam_falsa_16");
    }
    let path = path.join("examples").join("steam_falsa_16.dll");
    static ANSWER: Mutex<Option<Result<usize, String>>> = Mutex::new(None);
    let plan = Plan {
        ours: ours.clone(),
        save: ".bin",
        ready: Box::new(|r| *ANSWER.lock().unwrap() = Some(r)),
    };
    keep_apart(&path, plan).unwrap();

    // SAFETY: funções da DLL de mentira e do objeto abaixo, com as assinaturas da Steam.
    unsafe {
        use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};
        let wide: Vec<u16> = path.to_str().unwrap().encode_utf16().chain([0]).collect();
        let module = LoadLibraryW(wide.as_ptr());
        let find = |n: &CStr| GetProcAddress(module, n.as_ptr().cast()).unwrap() as usize;
        let set: unsafe extern "C" fn(*mut c_void) = std::mem::transmute(find(c"definir"));
        let passed: unsafe extern "C" fn() -> u32 = std::mem::transmute(find(c"registros"));
        let ask: Find = std::mem::transmute(find(c"SteamInternal_FindOrCreateUserInterface"));
        let register: Register = std::mem::transmute(find(c"SteamAPI_RegisterCallResult"));
        let unregister: Register = std::mem::transmute(find(c"SteamAPI_UnregisterCallResult"));
        let run: unsafe extern "C" fn() = std::mem::transmute(find(c"SteamAPI_RunCallbacks"));

        let mut table = [touched as *const () as usize; 60];
        table[1] = read as *const () as usize;
        table[18] = count as *const () as usize;
        table[19] = name_of as *const () as usize;
        let mut object = table.as_mut_ptr();
        set((&raw mut object).cast());

        // Outra parte da Steam não é a nuvem.
        ask(1, c"SteamUser021".as_ptr());
        assert_eq!(*ANSWER.lock().unwrap(), None);
        let cloud = ask(1, c"STEAMREMOTESTORAGE_INTERFACE_VERSION016".as_ptr());
        assert_eq!(*ANSWER.lock().unwrap(), Some(Ok(1)));

        let table = *cloud.cast::<*const usize>();
        let write: Write = std::mem::transmute(*table.add(2));
        let read: Read = std::mem::transmute(*table.add(3));
        let complete: Complete = std::mem::transmute(*table.add(4));
        let delete: ByName = std::mem::transmute(*table.add(6));
        let exists: ByName = std::mem::transmute(*table.add(13));
        let size: Size = std::mem::transmute(*table.add(15));
        let count: Count = std::mem::transmute(*table.add(18));

        // Ler: o resultado só chega em `RunCallbacks`, e o conteúdo, quando o jogo o busca.
        let save = c"./win64_save/data00-1.bin".as_ptr();
        assert!(exists(cloud, save) && size(cloud, save) == 5000);
        let id = read(cloud, save, 1000, 4500);
        assert_ne!(id, 0);
        let mut who = waiter(5);
        let at = (&raw mut who).cast::<c_void>();
        register(at, id);
        assert!(who.got.is_empty());
        run();
        run();
        let expected = [id as u32, (id >> 32) as u32, 1, 1000, 4000, 0];
        assert_eq!(who.got, [(id, false, expected)]);
        let mut back = vec![0u8; 4000];
        assert!(complete(cloud, id, back.as_mut_ptr().cast(), 4000));
        assert_eq!(back, first[1000..]);
        assert!(!complete(cloud, id, back.as_mut_ptr().cast(), 4000));

        // Gravar: vai para a nossa pasta.
        let new = [9u8; 300];
        let id = write(cloud, save, new.as_ptr().cast(), 300);
        let mut who = waiter(1);
        let at = (&raw mut who).cast::<c_void>();
        register(at, id);
        run();
        assert_eq!(who.got, [(id, false, [1, 0, 0, 0, 0, 0])]);
        let saved = ours.join("win64_save").join("data00-1.bin");
        assert_eq!(std::fs::read(&saved).unwrap(), new);

        // Quem desiste não recebe; o que não existe e o que sai da pasta dão erro.
        let mut who = waiter(5);
        let at = (&raw mut who).cast::<c_void>();
        let id = read(cloud, save, 0, 300);
        register(at, id);
        unregister(at, id);
        run();
        assert!(who.got.is_empty());
        let id = read(cloud, c"nada.bin".as_ptr(), 0, 10);
        register(at, id);
        run();
        assert_eq!(who.got[0].2[2], 9);
        let id = write(cloud, c"../fora.bin".as_ptr(), new.as_ptr().cast(), 10);
        let mut who = waiter(1);
        register((&raw mut who).cast(), id);
        run();
        assert_eq!(who.got[0].2[0], 2);
        assert!(!ours.with_file_name("fora.bin").exists());

        assert_eq!(count(cloud), 1);
        assert!(delete(cloud, save) && !exists(cloud, save));

        // O que não é nosso passa para a Steam; o nosso, nunca. `RunCallbacks` sempre passa.
        assert_eq!(passed(), 60_000);
        register(at, 77);
        unregister(at, 77);
        assert_eq!(passed(), 60_101);
    }
    assert_eq!(served(), 3);
    assert_eq!(
        TOUCHED.load(SeqCst),
        0,
        "algo foi pedido à nuvem de verdade"
    );
    assert_eq!(CLOUD.lock().unwrap()[0].1, first);
    std::fs::remove_dir_all(&ours).unwrap();
}
