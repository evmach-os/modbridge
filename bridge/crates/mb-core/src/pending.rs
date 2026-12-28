//! Correlação de pedidos (`request_id` dos comandos, `nonce` dos pings).
//!
//! Cada pedido registra um `oneshot`; a resposta do link completa o pedido. Quando o
//! link cai, todos os pedidos dele falham (`UNAVAILABLE`). O [`PendingGuard`] remove o
//! pedido se quem espera desistir (timeout ou cancelamento do cliente gRPC).

use std::collections::HashMap;
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::Instant;

use parking_lot::Mutex;
use tokio::sync::oneshot;

use crate::error::CoreError;
use crate::link::LinkId;

/// Receptor da resposta de um pedido.
pub type PendingReceiver<T> = oneshot::Receiver<Result<T, CoreError>>;

struct Entry<T> {
    link_id: LinkId,
    started: Instant,
    tx: oneshot::Sender<Result<T, CoreError>>,
}

/// Mapa de pedidos pendentes, com gerador atômico de IDs (começa em 1).
pub struct PendingMap<T> {
    next_id: AtomicU64,
    entries: Mutex<HashMap<u64, Entry<T>>>,
}

impl<T> Default for PendingMap<T> {
    fn default() -> Self {
        Self::new()
    }
}

impl<T> PendingMap<T> {
    /// Mapa vazio.
    pub fn new() -> Self {
        Self {
            next_id: AtomicU64::new(1),
            entries: Mutex::new(HashMap::new()),
        }
    }

    /// Registra um pedido para o link e devolve `(id, receptor)`.
    pub fn register(&self, link_id: LinkId) -> (u64, PendingReceiver<T>) {
        let id = self.next_id.fetch_add(1, Ordering::Relaxed);
        let (tx, rx) = oneshot::channel();
        self.entries.lock().insert(
            id,
            Entry {
                link_id,
                started: Instant::now(),
                tx,
            },
        );
        (id, rx)
    }

    /// Completa o pedido `id` com `value`, se ele existir e pertencer a `link_id`.
    /// Devolve `false` se o pedido não existe (expirado) ou é de outro link.
    pub fn complete(&self, id: u64, link_id: LinkId, value: T) -> bool {
        self.complete_with(id, link_id, |_| value)
    }

    /// Como [`complete`](Self::complete), mas calcula o valor a partir do instante em
    /// que o pedido foi registrado (usado para medir RTT).
    pub fn complete_with(&self, id: u64, link_id: LinkId, make: impl FnOnce(Instant) -> T) -> bool {
        let entry = {
            let mut map = self.entries.lock();
            let owned_by_link = map.get(&id).is_some_and(|e| e.link_id == link_id);
            if owned_by_link { map.remove(&id) } else { None }
        };
        match entry {
            Some(e) => {
                let value = make(e.started);
                e.tx.send(Ok(value)).is_ok()
            }
            None => false,
        }
    }

    /// Remove o pedido sem responder (quem espera recebe "canal fechado").
    pub fn remove(&self, id: u64) -> bool {
        self.entries.lock().remove(&id).is_some()
    }

    /// Falha todos os pedidos do link com o erro produzido por `err`.
    /// Devolve quantos pedidos foram falhados.
    pub fn fail_link(&self, link_id: LinkId, err: impl Fn() -> CoreError) -> usize {
        let failed: Vec<Entry<T>> = {
            let mut map = self.entries.lock();
            let ids: Vec<u64> = map
                .iter()
                .filter(|(_, e)| e.link_id == link_id)
                .map(|(id, _)| *id)
                .collect();
            ids.into_iter().filter_map(|id| map.remove(&id)).collect()
        };
        let count = failed.len();
        for e in failed {
            let _ = e.tx.send(Err(err()));
        }
        count
    }

    /// Quantidade de pedidos pendentes.
    pub fn len(&self) -> usize {
        self.entries.lock().len()
    }

    /// Nenhum pedido pendente?
    pub fn is_empty(&self) -> bool {
        self.len() == 0
    }

    /// Guarda que remove o pedido `id` ao sair de escopo (no-op se já completado).
    pub fn guard(&self, id: u64) -> PendingGuard<'_, T> {
        PendingGuard { map: self, id }
    }
}

/// Remove um pedido pendente quando sai de escopo.
pub struct PendingGuard<'a, T> {
    map: &'a PendingMap<T>,
    id: u64,
}

impl<T> Drop for PendingGuard<'_, T> {
    fn drop(&mut self) {
        self.map.remove(self.id);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ids_are_unique_and_start_at_one() {
        let map: PendingMap<u32> = PendingMap::new();
        let (a, _ra) = map.register(1);
        let (b, _rb) = map.register(1);
        assert_eq!(a, 1);
        assert_eq!(b, 2);
        assert_eq!(map.len(), 2);
    }

    #[test]
    fn completes_only_for_owning_link() {
        let map: PendingMap<u32> = PendingMap::new();
        let (id, mut rx) = map.register(7);
        assert!(!map.complete(id, 8, 1), "outro link não pode completar");
        assert!(map.complete(id, 7, 5));
        assert_eq!(rx.try_recv().ok().and_then(Result::ok), Some(5));
        assert!(!map.complete(id, 7, 6), "não completa duas vezes");
        assert!(map.is_empty());
    }

    #[test]
    fn fail_link_fails_only_that_link() {
        let map: PendingMap<u32> = PendingMap::new();
        let (_a, mut ra) = map.register(1);
        let (_b, mut rb) = map.register(2);
        assert_eq!(
            map.fail_link(1, || CoreError::Unavailable("caiu".into())),
            1
        );
        assert!(matches!(ra.try_recv(), Ok(Err(CoreError::Unavailable(_)))));
        assert!(
            rb.try_recv().is_err(),
            "o pedido do link 2 continua pendente"
        );
        assert_eq!(map.len(), 1);
    }

    #[test]
    fn guard_removes_on_drop() {
        let map: PendingMap<u32> = PendingMap::new();
        let (id, _rx) = map.register(1);
        {
            let _g = map.guard(id);
        }
        assert!(map.is_empty());
        assert!(!map.complete(id, 1, 3));
    }
}
