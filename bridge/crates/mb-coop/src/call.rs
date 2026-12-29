//! Quem se afasta demais de quem hospeda: a sala avisa uma vez e oferece a volta por um botão. Ninguém é puxado por ter ido longe, porque
//! explorar é do jogo.

/// Longe assim, por este tempo, a sala oferece a volta. Ela deixa de valer mais perto, para não ir e vir na beirada.
const FAR_M: f32 = 70.0;
const NEAR_M: f32 = 50.0;
const FAR_MS: i64 = 5_000;
/// Um toque sem querer não leva ninguém.
const HOLD_MS: i64 = 800;

#[derive(Default)]
pub(crate) struct Call {
    far_ms: Option<i64>,
    offered: bool,
    held_ms: Option<i64>,
    /// Já pediu neste aperto.
    asked: bool,
}

impl Call {
    /// `far` = a distância até quem hospeda; `None` = ele não está à vista. Verdadeiro uma vez: é hora de avisar.
    pub fn see(&mut self, far: Option<f32>, now: i64) -> bool {
        let limit = if self.offered { NEAR_M } else { FAR_M };
        match far {
            Some(far) if far <= limit => (self.far_ms, self.offered) = (None, false),
            Some(_) => {
                let since = *self.far_ms.get_or_insert(now);
                return now - since >= FAR_MS && !std::mem::replace(&mut self.offered, true);
            }
            None if !self.offered => self.far_ms = None,
            None => {}
        }
        false
    }

    /// Só com a oferta de pé o botão é da sala.
    pub fn is_offered(&self) -> bool {
        self.offered
    }

    /// `held` = a pessoa segura o botão. Verdadeiro uma vez por aperto: quer voltar.
    pub fn pressed(&mut self, held: bool, now: i64) -> bool {
        if !held || !self.offered {
            (self.held_ms, self.asked) = (None, false);
            return false;
        }
        let since = *self.held_ms.get_or_insert(now);
        now - since >= HOLD_MS && !std::mem::replace(&mut self.asked, true)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn who_goes_far_is_told_once_until_they_come_back() {
        let mut c = Call::default();
        assert!(!c.see(Some(90.0), 0) && !c.see(Some(90.0), 4_900));
        assert!(c.see(Some(90.0), 5_000), "ficou longe");
        assert!(!c.see(Some(200.0), 60_000), "uma vez só");
        assert!(!c.see(Some(60.0), 61_000) && c.is_offered(), "na beirada");
        assert!(!c.see(None, 62_000) && c.is_offered());
        assert!(!c.see(Some(40.0), 63_000) && !c.is_offered());
        assert!(!c.see(Some(90.0), 64_000) && c.see(Some(90.0), 69_000));
    }

    #[test]
    fn a_short_trip_says_nothing() {
        let mut c = Call::default();
        for t in 0..20 {
            let far = if t % 4 == 3 { 60.0 } else { 80.0 };
            assert!(!c.see(Some(far), t * 1_200));
        }
    }

    #[test]
    fn the_button_only_counts_held_and_offered() {
        let mut c = Call::default();
        assert!(!c.pressed(true, 0) && !c.pressed(true, 5_000), "sem oferta");
        c.see(Some(90.0), 0);
        c.see(Some(90.0), 5_000);
        assert!(!c.pressed(true, 6_000) && !c.pressed(false, 6_100));
        assert!(!c.pressed(true, 6_200) && !c.pressed(true, 6_900));
        assert!(c.pressed(true, 7_000));
        assert!(!c.pressed(true, 9_000), "um pedido por aperto");
        assert!(!c.pressed(false, 9_100) && !c.pressed(true, 9_200) && c.pressed(true, 10_000));
    }
}
