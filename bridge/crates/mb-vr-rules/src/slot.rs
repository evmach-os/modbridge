//! Da rede para a thread do quadro, sem que uma espere a outra.

use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::{Arc, Mutex, PoisonError, TryLockError};

use crate::Rules;

/// Onde a rede deixa a tabela nova.
#[derive(Debug, Default)]
pub struct Slot {
    version: AtomicU32,
    rules: Mutex<Arc<Rules>>,
}

impl Slot {
    pub fn set(&self, rules: Rules) {
        *self.rules.lock().unwrap_or_else(PoisonError::into_inner) = Arc::new(rules);
        self.version.fetch_add(1, Ordering::Release);
    }

    /// Volta aos gestos padrão.
    pub fn clear(&self) {
        self.set(Rules::default());
    }
}

/// O lado do quadro: a última tabela que ele viu.
#[derive(Debug, Default)]
pub struct Follow {
    seen: u32,
    rules: Arc<Rules>,
}

impl Follow {
    /// A tabela de agora. Se a rede estiver trocando neste instante, vale a de antes por mais um quadro.
    pub fn get(&mut self, slot: &Slot) -> &Rules {
        let version = slot.version.load(Ordering::Acquire);
        if version != self.seen {
            let rules = match slot.rules.try_lock() {
                Ok(rules) => Some(rules),
                Err(TryLockError::Poisoned(e)) => Some(e.into_inner()),
                Err(TryLockError::WouldBlock) => None,
            };
            if let Some(rules) = rules {
                self.rules = rules.clone();
                self.seen = version;
            }
        }
        &self.rules
    }

    /// A tabela que o último [`Follow::get`] devolveu, para levar a outra thread junto com o que saiu dela.
    pub fn shared(&self) -> &Arc<Rules> {
        &self.rules
    }
}
