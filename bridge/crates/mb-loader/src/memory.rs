//! Leitura defensiva de memória. Tudo no crate passa por aqui: um endereço inválido vira `None`, nunca uma queda.

/// Fonte de memória: o processo do jogo ou, nos testes, uma imagem montada à mão.
pub trait Memory {
    /// Copia `buf.len()` bytes de `addr`. `false` se qualquer byte não puder ser lido.
    fn read(&self, addr: u64, buf: &mut [u8]) -> bool;

    fn array<const N: usize>(&self, addr: u64) -> Option<[u8; N]> {
        let mut b = [0u8; N];
        (is_user_address(addr) && self.read(addr, &mut b)).then_some(b)
    }

    fn u8(&self, addr: u64) -> Option<u8> {
        self.array::<1>(addr).map(|b| b[0])
    }

    fn u32(&self, addr: u64) -> Option<u32> {
        self.array(addr).map(u32::from_le_bytes)
    }

    fn u64(&self, addr: u64) -> Option<u64> {
        self.array(addr).map(u64::from_le_bytes)
    }

    fn f32(&self, addr: u64) -> Option<f32> {
        self.array(addr).map(f32::from_le_bytes)
    }

    /// Ponteiro alinhado a 8 bytes e em endereço de usuário.
    fn ptr(&self, addr: u64) -> Option<u64> {
        self.u64(addr).filter(|p| is_object_address(*p))
    }

    /// Bloco de tamanho variável, com teto.
    fn block(&self, addr: u64, len: usize) -> Option<Vec<u8>> {
        if len > MAX_BLOCK || !is_user_address(addr) {
            return None;
        }
        let mut b = vec![0u8; len];
        self.read(addr, &mut b).then_some(b)
    }
}

/// Maior bloco lido de uma vez.
pub const MAX_BLOCK: usize = 64 << 20;

/// Faixa de endereços de um processo de usuário no Windows x64.
pub fn is_user_address(addr: u64) -> bool {
    (0x1_0000..0x7FFF_FFFF_0000).contains(&addr)
}

/// Endereço possível para um objeto do motor.
pub fn is_object_address(addr: u64) -> bool {
    is_user_address(addr) && addr.is_multiple_of(8)
}

/// Campo dentro de um bloco já copiado.
pub fn at<const N: usize>(block: &[u8], off: usize) -> Option<[u8; N]> {
    block.get(off..off.checked_add(N)?)?.try_into().ok()
}

pub fn u32_at(block: &[u8], off: usize) -> Option<u32> {
    at(block, off).map(u32::from_le_bytes)
}

pub fn i32_at(block: &[u8], off: usize) -> Option<i32> {
    at(block, off).map(i32::from_le_bytes)
}

pub fn u64_at(block: &[u8], off: usize) -> Option<u64> {
    at(block, off).map(u64::from_le_bytes)
}

pub fn f32_at(block: &[u8], off: usize) -> Option<f32> {
    at(block, off).map(f32::from_le_bytes)
}

/// Memória do próprio processo, lida pelo `ReadProcessMemory`: o Windows confere o endereço e devolve erro em vez de
/// gerar uma exceção no jogo.
#[cfg(windows)]
#[derive(Debug, Default, Clone, Copy)]
pub struct ProcessMemory;

#[cfg(windows)]
mod win {
    use core::ffi::c_void;

    #[link(name = "kernel32")]
    unsafe extern "system" {
        pub fn GetCurrentProcess() -> *mut c_void;
        pub fn ReadProcessMemory(
            process: *mut c_void,
            addr: *const c_void,
            buf: *mut c_void,
            len: usize,
            read: *mut usize,
        ) -> i32;
        pub fn WriteProcessMemory(
            process: *mut c_void,
            addr: *const c_void,
            buf: *const c_void,
            len: usize,
            written: *mut usize,
        ) -> i32;
        pub fn GetModuleHandleW(name: *const u16) -> *mut c_void;
    }
}

#[cfg(windows)]
impl Memory for ProcessMemory {
    fn read(&self, addr: u64, buf: &mut [u8]) -> bool {
        let mut done = 0usize;
        // SAFETY: `buf` é nosso e tem o tamanho informado; o endereço de origem é validado pelo próprio Windows, que
        // devolve 0 se não puder lê-lo.
        let ok = unsafe {
            win::ReadProcessMemory(
                win::GetCurrentProcess(),
                std::ptr::with_exposed_provenance(addr as usize),
                buf.as_mut_ptr().cast(),
                buf.len(),
                &mut done,
            )
        };
        ok != 0 && done == buf.len()
    }
}

#[cfg(windows)]
impl ProcessMemory {
    /// Escreve `bytes` em `addr`. Falso = o endereço não aceita escrita. Quem chama garante que ali está o campo esperado.
    pub fn write(&self, addr: u64, bytes: &[u8]) -> bool {
        let mut done = 0usize;
        // SAFETY: `bytes` é nosso; o destino é validado pelo Windows, que devolve 0 se não puder escrever.
        let ok = is_user_address(addr)
            && unsafe {
                win::WriteProcessMemory(
                    win::GetCurrentProcess(),
                    std::ptr::with_exposed_provenance(addr as usize),
                    bytes.as_ptr().cast(),
                    bytes.len(),
                    &mut done,
                )
            } != 0;
        ok && done == bytes.len()
    }
}

/// Endereço onde o executável do processo foi carregado.
#[cfg(windows)]
pub fn module_base() -> u64 {
    // SAFETY: nome nulo = o executável do processo; a função não tem outra pré-condição.
    unsafe { win::GetModuleHandleW(std::ptr::null()) }.addr() as u64
}
