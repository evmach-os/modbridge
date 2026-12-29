//! Atirar, golpear e recarregar com um botão só, num jogo que pede para erguer a arma antes. Aqui a arma sobe, faz e desce; quem segura
//! o botão de mirar continua mandando.

/// O que a pessoa segura.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Wish {
    pub aim: bool,
    pub fire: bool,
    pub knife: bool,
    pub reload: bool,
}

/// Mirar com um toque: o primeiro ergue a arma, o segundo a abaixa.
#[derive(Debug, Clone, Copy, Default)]
pub struct Toggle {
    on: bool,
    before: bool,
}

impl Toggle {
    pub const fn new() -> Self {
        Self {
            on: false,
            before: false,
        }
    }

    /// `pressed` é o botão. `allowed` diz se dá para mirar: uma cena ou um golpe abaixam a arma.
    pub fn step(&mut self, pressed: bool, allowed: bool) -> bool {
        self.on = allowed && (self.on ^ (pressed && !self.before));
        self.before = pressed;
        self.on
    }
}

/// Como o corpo está.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub enum Stance {
    /// Livre para começar.
    #[default]
    Down,
    Raising,
    /// Com a arma (ou a faca) pronta.
    Ready,
    /// No meio de um tiro ou de um golpe.
    Striking,
    Reloading,
    /// O jogo não deixa agora: uma cena, um golpe, uma escada.
    Busy,
}

/// O que apertar no jogo.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Press {
    pub aim: bool,
    pub knife: bool,
    pub fire: bool,
    pub reload: bool,
    /// A arma está erguida sem a pessoa ter pedido a mira: a câmera pode ficar onde está.
    pub quick: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Doing {
    Fire,
    Knife,
    Reload,
}

/// Depois do último tiro a arma ainda fica erguida: o próximo sai na hora.
const LINGER: f32 = 0.6;
/// Um toque vale por este tempo, para o jogo o ver.
const TAP: f32 = 0.08;
/// Sem ficar pronto neste tempo, desiste.
const PATIENCE: f32 = 2.0;
const RELOAD: f32 = 4.0;

#[derive(Debug, Clone, Copy, Default)]
pub struct Quick {
    doing: Option<Doing>,
    /// Desde que começou, desde que ficou pronto, e desde que o botão foi solto.
    since: f32,
    ready: Option<f32>,
    idle: f32,
    last: Wish,
    /// A recarga ou o golpe já foi visto.
    seen: bool,
    /// Acabou, e a arma ainda está descendo.
    lowering: bool,
}

impl Quick {
    pub const fn new() -> Self {
        Self {
            doing: None,
            since: 0.0,
            ready: None,
            idle: 0.0,
            last: Wish {
                aim: false,
                fire: false,
                knife: false,
                reload: false,
            },
            seen: false,
            lowering: false,
        }
    }

    pub fn step(&mut self, wish: Wish, stance: Stance, dt: f32) -> Press {
        let last = std::mem::replace(&mut self.last, wish);
        if stance == Stance::Busy {
            self.doing = None;
            self.lowering = false;
            return Press::default();
        }
        if wish.aim {
            // Quem manda é a pessoa.
            self.doing = None;
            self.lowering = false;
            return Press {
                aim: true,
                fire: wish.fire,
                reload: wish.reload && !last.reload,
                ..Press::default()
            };
        }
        let begin = if wish.knife && !last.knife {
            Some(Doing::Knife)
        } else if wish.fire && !last.fire {
            Some(Doing::Fire)
        } else if wish.reload && !last.reload {
            Some(Doing::Reload)
        } else {
            None
        };
        // Um tiro a mais na mesma arma erguida não recomeça.
        if let Some(begin) = begin.filter(|b| self.doing != Some(*b)) {
            *self = Self {
                doing: Some(begin),
                last: wish,
                ..Self::new()
            };
        }
        let Some(doing) = self.doing else {
            self.lowering &= stance != Stance::Down;
            return Press {
                quick: self.lowering,
                ..Press::default()
            };
        };
        // Outro toque no meio do golpe pede mais um.
        if doing == Doing::Knife && wish.knife && !last.knife && self.seen {
            self.ready = None;
            self.since = 0.0;
            self.seen = false;
        }
        self.since += dt;
        if stance == Stance::Ready || (stance == Stance::Striking && self.ready.is_some()) {
            *self.ready.get_or_insert(0.0) += dt;
        }
        let held = match doing {
            Doing::Fire => wish.fire,
            Doing::Knife => wish.knife,
            Doing::Reload => false,
        };
        self.idle = if held { 0.0 } else { self.idle + dt };
        let tap = self.ready.is_some_and(|t| t <= TAP);
        let press = Press {
            aim: doing != Doing::Knife,
            knife: doing == Doing::Knife,
            fire: doing != Doing::Reload && self.ready.is_some() && (held || tap),
            reload: doing == Doing::Reload && self.ready.is_some() && !self.seen,
            quick: true,
        };
        self.seen |= match doing {
            Doing::Reload => stance == Stance::Reloading,
            Doing::Knife => stance == Stance::Striking && self.ready.is_some(),
            Doing::Fire => false,
        };
        let over = match (doing, self.ready) {
            (Doing::Reload, _) => {
                (self.seen && stance != Stance::Reloading)
                    || self.since > RELOAD
                    || (!self.seen && self.since > PATIENCE)
            }
            (_, None) => self.since > PATIENCE,
            // A faca desce assim que o golpe acaba.
            (Doing::Knife, _) if self.seen => stance != Stance::Striking && !held,
            (_, Some(ready)) => ready > TAP && self.idle > LINGER,
        };
        if over {
            self.doing = None;
            self.lowering = true;
        }
        press
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const DT: f32 = 1.0 / 60.0;
    const NONE: Wish = Wish {
        aim: false,
        fire: false,
        knife: false,
        reload: false,
    };
    const FIRE: Wish = Wish { fire: true, ..NONE };

    #[test]
    fn a_tap_raises_and_another_lowers() {
        let mut aim = Toggle::new();
        let mut run = |all: &[(bool, bool)]| -> Vec<bool> {
            all.iter().map(|(p, a)| aim.step(*p, *a)).collect()
        };
        let (up, down) = ((true, true), (false, true));
        assert_eq!(run(&[up, up, down, down]), [true; 4]);
        assert_eq!(run(&[up, down]), [false; 2]);
        // Um golpe abaixa a arma, e o botão ainda apertado não a ergue de novo.
        assert_eq!(
            run(&[up, (true, false), up, down]),
            [true, false, false, false]
        );
    }

    fn run(quick: &mut Quick, wish: Wish, stance: Stance, frames: u32) -> Vec<Press> {
        (0..frames).map(|_| quick.step(wish, stance, DT)).collect()
    }

    #[test]
    fn a_tap_raises_shoots_and_lowers() {
        let mut quick = Quick::new();
        assert!(quick.step(FIRE, Stance::Down, DT).aim);
        // Solto antes de a arma subir: o tiro sai assim mesmo, quando ela estiver pronta.
        let up = run(&mut quick, NONE, Stance::Raising, 20);
        assert!(up.iter().all(|p| p.aim && p.quick && !p.fire));
        let ready = run(&mut quick, NONE, Stance::Ready, 60);
        assert!(ready[0].fire && !ready[10].fire);
        assert!(ready[10].aim && !ready[59].aim);
    }

    #[test]
    fn the_aim_button_is_the_persons() {
        let mut quick = Quick::new();
        run(&mut quick, FIRE, Stance::Ready, 5);
        let aim = Wish { aim: true, ..FIRE };
        let press = quick.step(aim, Stance::Ready, DT);
        assert!(press.aim && press.fire && !press.quick);
        // Soltar a mira com o gatilho ainda apertado não recomeça sozinho.
        assert_eq!(quick.step(FIRE, Stance::Ready, DT), Press::default());
    }

    #[test]
    fn a_reload_is_asked_until_it_begins_and_lowers_when_it_ends() {
        let mut quick = Quick::new();
        let ask = Wish {
            reload: true,
            ..NONE
        };
        quick.step(ask, Stance::Down, DT);
        assert!(quick.step(NONE, Stance::Ready, DT).reload);
        let during = run(&mut quick, NONE, Stance::Reloading, 60);
        assert!(during.iter().all(|p| p.aim && p.quick));
        assert!(!during[5].reload);
        quick.step(NONE, Stance::Ready, DT);
        assert_eq!(quick.step(NONE, Stance::Down, DT), Press::default());
    }

    #[test]
    fn the_knife_goes_down_when_the_blow_ends() {
        let mut quick = Quick::new();
        let cut = Wish {
            knife: true,
            ..NONE
        };
        quick.step(cut, Stance::Down, DT);
        run(&mut quick, NONE, Stance::Raising, 10);
        assert!(quick.step(NONE, Stance::Ready, DT).fire);
        let blow = run(&mut quick, NONE, Stance::Striking, 60);
        assert!(blow.iter().all(|p| p.knife));
        quick.step(NONE, Stance::Ready, DT);
        // Guardando a faca, a pessoa ainda não pediu a mira.
        let away = quick.step(NONE, Stance::Raising, DT);
        assert!(away.quick && !away.knife && !away.aim);
        assert_eq!(quick.step(NONE, Stance::Down, DT), Press::default());
    }

    #[test]
    fn a_second_tap_during_the_blow_cuts_again() {
        let mut quick = Quick::new();
        let cut = Wish {
            knife: true,
            ..NONE
        };
        quick.step(cut, Stance::Down, DT);
        run(&mut quick, NONE, Stance::Ready, 2);
        run(&mut quick, NONE, Stance::Striking, 20);
        quick.step(cut, Stance::Striking, DT);
        run(&mut quick, NONE, Stance::Striking, 20);
        assert!(quick.step(NONE, Stance::Ready, DT).fire);
    }

    #[test]
    fn a_full_weapon_or_a_hit_gives_up() {
        let mut quick = Quick::new();
        let ask = Wish {
            reload: true,
            ..NONE
        };
        quick.step(ask, Stance::Down, DT);
        assert!(!run(&mut quick, NONE, Stance::Ready, 130)[129].aim);
        run(&mut quick, FIRE, Stance::Ready, 3);
        assert_eq!(quick.step(FIRE, Stance::Busy, DT), Press::default());
    }
}
