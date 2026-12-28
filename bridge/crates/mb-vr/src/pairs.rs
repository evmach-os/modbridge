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

/// O último HUD serve a um quadro sem o seu por até este tempo, em ms. Depois é um HUD que o jogo já tirou.
const LASTS: u64 = 500;
const MARKED: usize = 8;

/// Que HUD um quadro mostra.
#[derive(Debug, PartialEq)]
pub enum Which {
    /// O do próprio quadro.
    Own,
    /// O último guardado: só o dele falta, e um quadro sem HUD pisca.
    Newest,
    /// O jogo o pôs na imagem, ou não há nenhum.
    Nothing,
}

/// Onde foi parar o HUD de cada quadro.
pub struct Marks {
    /// Os números dos quadros com o HUD desenhado na própria imagem.
    burned: [AtomicU64; MARKED],
    /// Quando o último foi guardado inteiro, em ms, mais 1. 0 = o último ficou na imagem.
    kept: AtomicU64,
}

impl Default for Marks {
    fn default() -> Self {
        Self::new()
    }
}

impl Marks {
    pub const fn new() -> Self {
        Self {
            burned: [const { AtomicU64::new(0) }; MARKED],
            kept: AtomicU64::new(0),
        }
    }

    /// O HUD do quadro mais novo foi guardado inteiro. `now`: em ms.
    pub fn kept(&self, now: u64) {
        self.kept.store(now + 1, Release);
    }

    /// O jogo pôs o HUD do quadro `number` na própria imagem.
    pub fn burned(&self, number: u64) {
        self.burned[number as usize % MARKED].store(number, Release);
        self.kept.store(0, Release);
    }

    /// Menu, mapa ou cena: o último não serve mais.
    pub fn forget(&self) {
        self.kept.store(0, Release);
    }

    /// `number`: o do quadro, se o par não se perdeu. `own`: a cópia dele existe.
    pub fn which(&self, number: Option<u64>, own: bool, now: u64) -> Which {
        if own {
            return Which::Own;
        }
        if number.is_some_and(|n| self.burned[n as usize % MARKED].load(Acquire) == n) {
            return Which::Nothing;
        }
        match self.kept.load(Acquire) {
            0 => Which::Nothing,
            at if (now + 1).saturating_sub(at) > LASTS => Which::Nothing,
            _ => Which::Newest,
        }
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

    #[test]
    fn hud_atrasado_ou_ausente_usa_o_ultimo() {
        let (pairs, marks) = (Pairs::new(), Marks::new());
        pairs.named(1);
        // Ainda não houve nenhum: o quadro sai sem HUD.
        assert_eq!(marks.which(pairs.number(1), false, 0), Which::Nothing);
        let first = pairs.hud();
        marks.kept(0);
        assert_eq!(pairs.number(1), Some(first));
        assert_eq!(marks.which(Some(first), true, 0), Which::Own);
        // Atrasado: o quadro 2 já tem nome e o HUD dele ainda não veio.
        pairs.named(2);
        assert_eq!(marks.which(pairs.number(2), false, 16), Which::Newest);
        let second = pairs.hud();
        marks.kept(17);
        assert_eq!(pairs.number(2), Some(second));
        assert_eq!(marks.which(Some(second), true, 17), Which::Own);
        // Ausente: o jogo não o desenhou, ou o par se perdeu.
        pairs.named(3);
        assert_eq!(marks.which(pairs.number(3), false, 33), Which::Newest);
        assert_eq!(marks.which(None, false, 33), Which::Newest);
        // O jogo tirou o HUD: o último não fica para sempre.
        assert_eq!(marks.which(None, false, 17 + LASTS), Which::Newest);
        assert_eq!(marks.which(None, false, 18 + LASTS), Which::Nothing);
    }

    #[test]
    fn hud_ja_desenhado_na_imagem_nao_sai_dobrado() {
        let marks = Marks::new();
        marks.kept(10);
        marks.burned(7);
        assert_eq!(marks.which(Some(7), false, 11), Which::Nothing);
        assert_eq!(marks.which(None, false, 11), Which::Nothing);
        // Outro já foi guardado depois: a imagem 7 continua com o dela.
        marks.kept(20);
        assert_eq!(marks.which(Some(7), false, 21), Which::Nothing);
        assert_eq!(marks.which(Some(8), false, 21), Which::Newest);
        // Menu, mapa ou cena: o de antes não volta.
        marks.forget();
        assert_eq!(marks.which(Some(8), false, 22), Which::Nothing);
    }
}
