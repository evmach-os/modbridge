//! Uma memória de mentira para os testes, com zero onde nada foi escrito.

use std::cell::RefCell;

use mb_loader::memory::Memory;

pub const BASE: u64 = 0x10_0000;

pub struct Fake(RefCell<Vec<u8>>);

impl Memory for Fake {
    fn read(&self, addr: u64, buf: &mut [u8]) -> bool {
        let all = self.0.borrow();
        let Some(from) = addr.checked_sub(BASE).map(|a| a as usize) else {
            return false;
        };
        let Some(part) = all.get(from..from + buf.len()) else {
            return false;
        };
        buf.copy_from_slice(part);
        true
    }
}

impl Fake {
    pub fn new(size: usize) -> Self {
        Self(RefCell::new(vec![0; size]))
    }
    pub fn put(&self, at: u64, bytes: &[u8]) {
        let from = (at - BASE) as usize;
        self.0.borrow_mut()[from..from + bytes.len()].copy_from_slice(bytes);
    }
    pub fn number(&self, at: u64, v: i32) {
        self.put(at, &v.to_le_bytes());
    }
    pub fn pointer(&self, at: u64, to: u64) {
        self.put(at, &to.to_le_bytes());
    }
}
