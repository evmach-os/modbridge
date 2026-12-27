//! Compila, carrega e usa as DLLs falsas.
#![allow(dead_code)]

use std::ffi::{CString, c_void};
use std::path::Path;
use std::process::Command;

use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};

pub struct Dll(*mut c_void);
// SAFETY: um endereço de módulo, que vale em qualquer thread.
unsafe impl Send for Dll {}
unsafe impl Sync for Dll {}

impl Dll {
    /// `test` separa as pastas: os testes rodam em processos paralelos.
    pub fn load(test: &str, kind: &str, name: &str) -> Dll {
        let dir = Path::new(env!("CARGO_TARGET_TMPDIR")).join(test);
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join(name);
        let source = Path::new(env!("CARGO_MANIFEST_DIR")).join("tests/falsa/dll.rs");
        let rustc = std::env::var_os("RUSTC").unwrap_or("rustc".into());
        let done = Command::new(rustc)
            .args([
                "--edition=2024",
                "--crate-type=cdylib",
                "--crate-name=falsa",
                "-O",
                "-Awarnings",
                "--cfg",
                kind,
                "-o",
            ])
            .arg(&path)
            .arg(source)
            .status()
            .unwrap();
        assert!(done.success());
        let wide: Vec<u16> = path.to_str().unwrap().encode_utf16().chain([0]).collect();
        // SAFETY: caminho terminado em zero.
        let module = unsafe { LoadLibraryW(wide.as_ptr()) };
        assert!(!module.is_null());
        Dll(module)
    }

    pub fn address(&self, name: &str) -> usize {
        let name = CString::new(name).unwrap();
        // SAFETY: módulo carregado e nome terminado em zero.
        unsafe { GetProcAddress(self.0, name.as_ptr().cast()) }.unwrap() as usize
    }

    pub fn call1(&self, name: &str, a: i64) -> i64 {
        // SAFETY: as funções usadas assim recebem um inteiro.
        unsafe { std::mem::transmute::<usize, extern "C" fn(i64) -> i64>(self.address(name))(a) }
    }

    pub fn is_on(&self) -> bool {
        self.call1("estado", 0) == 1
    }
    pub fn calls(&self) -> i64 {
        self.call1("estado", 1)
    }
    pub fn sum(&self) -> i64 {
        self.call1("estado", 2)
    }
}

pub fn dlss_function(dll: &Dll) -> usize {
    type Get = unsafe extern "C" fn(u32, *const i8, *mut usize) -> i32;
    let mut function = 0;
    // SAFETY: a função falsa, com a assinatura de verdade.
    let code = unsafe {
        std::mem::transmute::<usize, Get>(dll.address("slGetFeatureFunction"))(
            1000,
            c"slDLSSGSetOptions".as_ptr().cast(),
            &mut function,
        )
    };
    assert_eq!(code, 0);
    function
}

/// O pedido que o Cyberpunk 2.51 monta, em palavras de 32 bits.
pub fn dlss_options(mode: u32, version: u32) -> [u32; 30] {
    let mut o = [0; 30];
    o[2..6].copy_from_slice(&[0xFAC5_F1CB, 0x4F36_2DFD, 0x9E3A_E6A1, 0xC556_5286]);
    (o[6], o[8], o[9], o[10], o[26]) = (version, mode, 1, 8, 2);
    o
}

pub fn dlss_set(function: usize, options: &[u32; 30]) -> i32 {
    let viewport = [0u32; 10];
    // SAFETY: mesma assinatura; os dois vetores têm o tamanho das estruturas. O alinhamento de 8 vem do `Aligned`.
    #[repr(align(8))]
    struct Aligned([u32; 30]);
    let options = Aligned(*options);
    let before = options.0;
    let set = unsafe {
        std::mem::transmute::<usize, extern "C" fn(*const u32, *const Aligned) -> i32>(function)
    };
    let code = set(viewport.as_ptr(), &options);
    assert_eq!(options.0, before, "a estrutura do jogo não pode mudar");
    code
}

pub fn bytes(address: usize) -> [u8; 16] {
    // SAFETY: código de um módulo carregado.
    unsafe { (address as *const [u8; 16]).read() }
}
