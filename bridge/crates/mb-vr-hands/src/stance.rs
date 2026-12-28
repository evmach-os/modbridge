//! A postura de mãos vazias, guardada para valer também com arma.
//!
//! As animações com arma inclinam o tronco e levam os ombros para outro lugar, feitas para uma câmera presa ao corpo. No VR o
//! braço passaria a nascer de outro ponto a cada saque. [`Kept`] aprende a postura sem nada nas mãos e diz quanto dela vale.

use mb_vr::math::Quat;

use crate::Item;
use crate::limb::{Bone, mix, quat};

/// `N` ossos, cada um a partir do osso pai. A coluna vem primeiro. `None` = o esqueleto não o tem.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Stance<const N: usize>(pub [Option<Bone>; N]);

/// Quantos ossos do começo são a coluna.
const SPINE: usize = 5;
/// Em quanto tempo a postura guardada acompanha a animação, e em quanto se passa de uma para a outra, em segundos.
const LEARN: f32 = 0.5;
const STAND: f32 = 0.3;
/// Uma troca de arma: a animação muda uns quadros antes de o jogo dizer o que há na mão. Só o que durar mais que isto, em
/// segundos, é postura nova.
const SWAP: f32 = 0.4;
/// Mais que isto, em radianos ao longo da coluna, não é respiração nem passo.
const AWAY: f32 = 0.15;

impl<const N: usize> Stance<N> {
    /// Quanto uma postura difere da outra, em radianos: a soma do que a coluna gira.
    pub fn apart(&self, other: &Self) -> f32 {
        let turn = |(a, b): (&Option<Bone>, &Option<Bone>)| {
            let [a, b] = [a.as_ref()?, b.as_ref()?].map(|b| quat(b.rotation));
            Some(2.0 * (a.conjugate() * b).w.abs().min(1.0).acos())
        };
        let spine = self.0.iter().zip(&other.0).take(SPINE);
        spine.filter_map(turn).sum()
    }

    /// Anda `part` do caminho até `new`.
    pub fn follow(&mut self, new: &Self, part: f32) {
        for (old, new) in self.0.iter_mut().zip(new.0) {
            *old = old.zip(new).map(|(a, b)| between_bones(a, b, part));
        }
    }
}

/// Um osso a `part` do caminho de `a` até `b`.
pub fn between_bones(a: Bone, b: Bone, part: f32) -> Bone {
    let at = |v: [f32; 4], w: [f32; 4]| std::array::from_fn(|i| v[i] + (w[i] - v[i]) * part);
    let q: Quat = mix(quat(a.rotation), quat(b.rotation), part);
    Bone {
        position: at(a.position, b.position),
        rotation: [q.x, q.y, q.z, q.w],
        scale: at(a.scale, b.scale),
    }
}

/// A postura guardada e o que o personagem tem na mão, de um quadro para o outro.
#[derive(Debug, Clone, Copy)]
pub struct Kept<const N: usize> {
    stance: Option<Stance<N>>,
    /// Quanto da postura guardada vale agora.
    standing: f32,
    /// Há quanto tempo a animação está longe dela, em segundos.
    away: f32,
    /// O que havia na mão na última vez que o jogo disse, e há quanto tempo ele não diz.
    item: Item,
    unsaid: f32,
}

impl<const N: usize> Default for Kept<N> {
    fn default() -> Self {
        Self::new()
    }
}

impl<const N: usize> Kept<N> {
    pub const fn new() -> Self {
        Self {
            stance: None,
            standing: 0.0,
            away: 0.0,
            item: Item::Unknown,
            unsaid: 0.0,
        }
    }

    /// O que há na mão. No meio de uma troca o jogo não sabe: vale o de antes, para as mãos não saírem do lugar.
    pub fn holds(&mut self, said: Item, dt: f32) -> Item {
        if said != Item::Unknown {
            (self.item, self.unsaid) = (said, 0.0);
            return said;
        }
        self.unsaid += dt;
        match self.unsaid < SWAP {
            true => self.item,
            false => Item::Unknown,
        }
    }

    /// Um quadro com a animação em `now`. `empty`: de mãos vazias e livre, a postura guardada a segue devagar, e só depois de
    /// ela mostrar que não é o começo de um saque. `armed`: com arma. Devolve a postura a usar e quanto dela.
    pub fn step(
        &mut self,
        now: &Stance<N>,
        empty: bool,
        armed: bool,
        dt: f32,
    ) -> Option<(Stance<N>, f32)> {
        if empty {
            let stance = self.stance.get_or_insert(*now);
            self.away = match stance.apart(now) > AWAY {
                true => self.away + dt,
                false => 0.0,
            };
            if self.away == 0.0 || self.away > SWAP {
                stance.follow(now, (dt / LEARN).min(1.0));
            }
        }
        let hold = armed || (empty && self.away > 0.0);
        // Ao sacar vale na hora: a postura guardada é a do instante anterior.
        self.standing = f32::from(u8::from(hold)).max(self.standing - dt / STAND);
        self.stance.map(|s| (s, self.standing))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::math::Vec3;

    const DT: f32 = 0.01;

    fn leaning(angle: f32) -> Stance<5> {
        let q = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), angle);
        Stance(
            [Some(Bone {
                position: [0.0, 0.0, 0.1, 1.0],
                rotation: [q.x, q.y, q.z, q.w],
                scale: [1.0; 4],
            }); 5],
        )
    }

    #[test]
    fn a_draw_never_shows_the_games_stance() {
        let mut kept = Kept::new();
        let (still, armed) = (leaning(0.0), leaning(0.1));
        for _ in 0..10 {
            let (_, weight) = kept.step(&still, true, false, DT).unwrap();
            assert_eq!(weight, 0.0);
        }
        // A animação já mudou, e o jogo ainda diz que a mão está vazia; depois não diz nada; depois diz a arma.
        assert_eq!(kept.holds(Item::Empty, DT), Item::Empty);
        for (empty, gun) in [(true, false); 15].into_iter().chain([(false, true); 100]) {
            let (stance, weight) = kept.step(&armed, empty, gun, DT).unwrap();
            assert_eq!((stance, weight), (still, 1.0));
        }
        assert_eq!(kept.holds(Item::Unknown, DT), Item::Empty);
        assert_eq!(kept.holds(Item::Unknown, SWAP), Item::Unknown);
        // Guardou: volta aos poucos para a da animação.
        let (_, weight) = kept.step(&still, true, false, DT).unwrap();
        assert!(weight > 0.9 && weight < 1.0);
    }

    #[test]
    fn a_stance_that_lasts_is_learned() {
        let mut kept = Kept::new();
        kept.step(&leaning(0.0), true, false, DT);
        let crouched = leaning(0.2);
        let mut last = None;
        for _ in 0..500 {
            last = kept.step(&crouched, true, false, DT);
        }
        let (stance, weight) = last.unwrap();
        assert!(stance.apart(&crouched) < 0.02 && weight == 0.0);
    }
}
