//! Quem está na sala, para o HUD de cada jogo: o nome e a vida dos amigos, como a sala os conta.

use std::collections::BTreeMap;

use mb_shim::v1::CoopLife;

#[derive(Clone, Debug, PartialEq)]
pub struct Mate {
    pub name: String,
    /// De 0 a 1.
    pub life: f32,
}

#[derive(Default)]
pub(crate) struct Mates(BTreeMap<u32, Mate>);

impl Mates {
    pub fn join(&mut self, key: u32, name: &str) {
        let mate = Mate {
            name: name.into(),
            life: 1.0,
        };
        self.0.insert(key, mate);
    }

    pub fn leave(&mut self, key: u32) {
        self.0.remove(&key);
    }

    pub fn clear(&mut self) {
        self.0.clear();
    }

    pub fn told(&mut self, l: &CoopLife) {
        if let Some(mate) = self.0.get_mut(&l.key) {
            if l.dead {
                mate.life = 0.0;
            } else if l.damage <= 0.0 && l.max_health > 0.0 && l.health.is_finite() {
                mate.life = (l.health / l.max_health).clamp(0.0, 1.0) as f32;
            }
        }
    }

    pub fn name(&self, key: u32) -> Option<&str> {
        self.0.get(&key).map(|m| m.name.as_str())
    }

    /// Na ordem de [`Mates::all`].
    pub fn keys(&self) -> impl Iterator<Item = u32> {
        self.0.keys().copied()
    }

    pub fn all(&self) -> Vec<Mate> {
        self.0.values().cloned().collect()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn everyone_keeps_their_name_and_the_last_life_told() {
        let mut m = Mates::default();
        m.join(9, "Ana");
        m.join(7, "Bia");
        let life = |key, health, dead| CoopLife {
            key,
            health,
            max_health: 200.0,
            dead,
            ..CoopLife::default()
        };
        m.told(&life(9, 50.0, false));
        m.told(&life(7, 80.0, true));
        m.told(&life(3, 10.0, false));
        let seen: Vec<_> = m.all().into_iter().map(|m| (m.name, m.life)).collect();
        assert_eq!(seen, [("Bia".into(), 0.0), ("Ana".into(), 0.25)]);
        m.leave(7);
        assert_eq!(m.all().len(), 1);
        m.clear();
        assert!(m.all().is_empty());
    }
}
