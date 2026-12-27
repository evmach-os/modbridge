//! De que quadro é cada HUD. O jogo grava o HUD e o DLSS do mesmo quadro ao mesmo tempo, em threads diferentes e em qualquer
//! ordem, e só o DLSS diz o nome do quadro. Um quadro só começa a ser gravado depois do anterior, então os dois formam par.

use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering::*};

const HUD: u64 = 1;
const NAMED: u64 = 2;
/// Mais do que um jogo tem em andamento.
const KEPT: usize = 8;

/// Só atômicos: serve na thread de desenho.
pub struct Pairs {
    /// O número do quadro em aberto, e nos dois bits de baixo o que dele já chegou.
    open: AtomicU64,
    names: [(AtomicU64, AtomicUsize); KEPT],
    last: AtomicUsize,
}

impl Default for Pairs {
    fn default() -> Self {
        Self::new()
    }
}

impl Pairs {
    pub const fn new() -> Self {
        Self {
            open: AtomicU64::new(1 << 2),
            names: [const { (AtomicU64::new(0), AtomicUsize::new(0)) }; KEPT],
            last: AtomicUsize::new(0),
        }
    }

    /// O que já chegou neste quadro só pode ser do seguinte.
    fn join(&self, what: u64) -> u64 {
        let next = |open: u64| {
            if open & what == 0 {
                open | what
            } else {
                (((open >> 2) + 1) << 2) | what
            }
        };
        match self.open.try_update(AcqRel, Acquire, |o| Some(next(o))) {
            Ok(old) | Err(old) => next(old) >> 2,
        }
    }

    /// Um HUD foi desenhado: o número do quadro dele.
    pub fn hud(&self) -> u64 {
        self.join(HUD)
    }

    /// O DLSS de um quadro foi gravado; `name` é o nome dele no Streamline. Dois avisos seguidos com o mesmo nome (um por olho)
    /// são um só.
    pub fn named(&self, name: usize) {
        if self.last.swap(name, AcqRel) == name {
            return;
        }
        let number = self.join(NAMED);
        let (n, at) = &self.names[number as usize % KEPT];
        n.store(0, Release);
        at.store(name, Release);
        n.store(number, Release);
    }

    /// O número do quadro com esse nome. O Streamline repete nomes: vale o mais novo.
    pub fn number(&self, name: usize) -> Option<u64> {
        let of = |(n, at): &(AtomicU64, AtomicUsize)| {
            let number = n.load(Acquire);
            (number != 0 && at.load(Acquire) == name && n.load(Acquire) == number).then_some(number)
        };
        self.names.iter().filter_map(of).max()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn um_aviso_por_olho_vale_um_quadro() {
        let p = Pairs::new();
        for frame in 0..20usize {
            let name = 100 + frame % 3;
            let hud = p.hud();
            p.named(name);
            p.named(name);
            assert_eq!(p.number(name), Some(hud));
        }
    }

    /// A ordem vista no jogo, em 26/12/2026.
    #[test]
    fn hud_e_nome_formam_par_em_qualquer_ordem() {
        let p = Pairs::new();
        for frame in 0..40usize {
            let name = 100 + frame % 3;
            let hud = if frame % 5 < 2 {
                p.named(name);
                p.hud()
            } else {
                let hud = p.hud();
                p.named(name);
                hud
            };
            assert_eq!(p.number(name), Some(hud));
        }
        assert_eq!(p.number(7), None);
    }

    #[test]
    fn um_quadro_sem_dlss_nao_embaralha_os_seguintes() {
        let p = Pairs::new();
        p.hud();
        p.hud();
        let hud = p.hud();
        p.named(5);
        assert_eq!(p.number(5), Some(hud));
    }
}
