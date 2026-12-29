//! Uma nuvem da Steam de mentira, numa DLL já carregada: o jogo pede, e nada do que ele grava chega a ela. A troca vale para o
//! processo inteiro: um teste só.
#![cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]

use std::ffi::{CStr, CString, c_char, c_void};
use std::sync::Mutex;
use std::sync::atomic::{AtomicU32, Ordering::SeqCst};

use mb_loader::steam_saves::{Plan, keep_apart};

static CLOUD: Mutex<Vec<(CString, Vec<u8>)>> = Mutex::new(Vec::new());
static TOUCHED: AtomicU32 = AtomicU32::new(0);

macro_rules! abi {
    ($(fn $name:ident($($arg:ident: $ty:ty),*) -> $out:ty $body:block)*) => { $(
        #[cfg(target_arch = "x86")]
        unsafe extern "thiscall" fn $name(_this: *mut c_void, $($arg: $ty),*) -> $out $body
        #[cfg(not(target_arch = "x86"))]
        unsafe extern "system" fn $name(_this: *mut c_void, $($arg: $ty),*) -> $out $body
    )* };
}

abi! {
    fn touched() -> bool {
        TOUCHED.fetch_add(1, SeqCst);
        false
    }
    fn read(name: *const c_char, data: *mut c_void, room: i32) -> i32 {
        let cloud = CLOUD.lock().unwrap();
        // SAFETY: o ModBridge passa um nome e o espaço que diz ter.
        unsafe {
            let (_, content) = cloud.iter().find(|(n, _)| n.as_c_str() == CStr::from_ptr(name)).unwrap();
            assert_eq!(room as usize, content.len());
            std::ptr::copy_nonoverlapping(content.as_ptr(), data.cast(), content.len());
        }
        room
    }
    fn count() -> i32 {
        CLOUD.lock().unwrap().len() as i32
    }
    fn name_of(index: i32, size: *mut i32) -> *const c_char {
        let cloud = CLOUD.lock().unwrap();
        let (name, content) = &cloud[index as usize];
        // SAFETY: espaço do ModBridge.
        unsafe { *size = content.len() as i32 };
        name.as_ptr()
    }
}

#[cfg(target_arch = "x86")]
macro_rules! method { ($($t:ty),* => $o:ty) => { unsafe extern "thiscall" fn(*mut c_void, $($t),*) -> $o }; }
#[cfg(not(target_arch = "x86"))]
macro_rules! method { ($($t:ty),* => $o:ty) => { unsafe extern "system" fn(*mut c_void, $($t),*) -> $o }; }

#[test]
fn the_cloud_is_only_read_once() {
    let ours = std::env::temp_dir().join(format!("modbridge-nuvem-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&ours);
    let first = vec![7u8; 5000];
    *CLOUD.lock().unwrap() = vec![
        (c"savegame00.sav".into(), first.clone()),
        (c"extra/opcoes.bin".into(), vec![]),
    ];
    // SAFETY: o teste é o dono da DLL de mentira.
    let (steam, set) = unsafe {
        use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};
        let mut path = std::env::current_exe().unwrap();
        while !path.join("examples").join("steam_falsa.dll").is_file() {
            assert!(path.pop(), "falta o exemplo steam_falsa");
        }
        let path = path.join("examples").join("steam_falsa.dll");
        let wide: Vec<u16> = path.to_str().unwrap().encode_utf16().chain([0]).collect();
        let module = LoadLibraryW(wide.as_ptr());
        assert!(!module.is_null());
        let find = |n: &CStr| GetProcAddress(module, n.as_ptr().cast()).unwrap() as usize;
        type Ask = unsafe extern "C" fn() -> *mut c_void;
        type Set = unsafe extern "C" fn(*mut c_void);
        (
            std::mem::transmute::<usize, Ask>(find(c"SteamRemoteStorage")),
            std::mem::transmute::<usize, Set>(find(c"definir")),
        )
    };
    let mut table = [touched as *const () as usize; 24];
    table[1] = read as *const () as usize;
    table[15] = count as *const () as usize;
    table[16] = name_of as *const () as usize;
    let mut object = table.as_mut_ptr();

    static ANSWER: Mutex<Option<Result<usize, String>>> = Mutex::new(None);
    let plan = Plan {
        ours: ours.clone(),
        save: ".sav",
        ready: Box::new(|r| *ANSWER.lock().unwrap() = Some(r)),
    };
    keep_apart("steam_falsa.dll", plan).unwrap();
    // SAFETY: funções da DLL de mentira e do objeto acima, com as assinaturas da Steam.
    unsafe {
        // Antes de a Steam abrir, ela não tem nuvem.
        assert!(steam().is_null());
        assert_eq!(*ANSWER.lock().unwrap(), None);
        set((&raw mut object).cast());
        let cloud = steam();
        assert_eq!(*ANSWER.lock().unwrap(), Some(Ok(2)));
        let table = *cloud.cast::<*const usize>();
        let at = |i: usize| *table.add(i);
        let write =
            std::mem::transmute::<usize, method!(*const c_char, *const c_void, i32 => bool)>(at(0));
        let read =
            std::mem::transmute::<usize, method!(*const c_char, *mut c_void, i32 => i32)>(at(1));
        let delete = std::mem::transmute::<usize, method!(*const c_char => bool)>(at(3));
        let exists = std::mem::transmute::<usize, method!(*const c_char => bool)>(at(10));
        let size = std::mem::transmute::<usize, method!(*const c_char => i32)>(at(12));
        let time = std::mem::transmute::<usize, method!(*const c_char => i64)>(at(13));
        let count = std::mem::transmute::<usize, method!( => i32)>(at(15));
        let name_of = std::mem::transmute::<usize, method!(i32, *mut i32 => *const c_char)>(at(16));

        let save = c"savegame00.sav".as_ptr();
        assert!(exists(cloud, save) && size(cloud, save) == 5000);
        assert!(time(cloud, save) > 1_700_000_000);
        let new = [9u8; 300];
        assert!(write(cloud, save, new.as_ptr().cast(), 300));
        let mut back = [0u8; 400];
        assert_eq!(read(cloud, save, back.as_mut_ptr().cast(), 400), 300);
        assert_eq!(back[..300], new);
        assert!(write(
            cloud,
            c"savegame01.sav".as_ptr(),
            new.as_ptr().cast(),
            10
        ));
        assert_eq!(count(cloud), 3);
        let mut len = 0;
        assert_eq!(
            CStr::from_ptr(name_of(cloud, 0, &mut len)),
            c"extra/opcoes.bin"
        );
        assert_eq!(
            CStr::from_ptr(name_of(cloud, 2, &mut len)),
            c"savegame01.sav"
        );
        assert_eq!(len, 10);
        assert!(delete(cloud, c"savegame01.sav".as_ptr()));
        assert!(!exists(cloud, c"savegame01.sav".as_ptr()));
        // Nada sai da nossa pasta.
        for wrong in [c"../fora.sav", c"C:/fora.sav", c""] {
            assert!(
                !write(cloud, wrong.as_ptr(), new.as_ptr().cast(), 10),
                "{wrong:?}"
            );
        }
    }
    assert_eq!(
        TOUCHED.load(SeqCst),
        0,
        "algo foi pedido à nuvem de verdade"
    );
    assert_eq!(CLOUD.lock().unwrap()[0].1, first);
    assert_eq!(
        std::fs::read(ours.join("savegame00.sav")).unwrap(),
        [9u8; 300]
    );
    std::fs::remove_dir_all(&ours).unwrap();
}
