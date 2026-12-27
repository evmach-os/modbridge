//! Qual coisa a mão quer: a que ela toca ou, se não toca nenhuma, a que ela aponta de perto.

use std::time::{Duration, Instant};

use mb_vr::math::Vec3;

/// Distância da palma até onde a coisa conta como tocada.
const TOUCH: f32 = 0.32;
/// Até onde apontar vale, e a folga do cone (cosseno de 9°).
const POINT: f32 = 2.2;
const CONE: f32 = 0.987_7;
/// O ponto de uma porta fica na maçaneta ou no painel, mas a mão usa a porta toda.
const DOOR: f32 = 0.6;
/// Uma coisa alta vai do chão até aqui, e se olha para ela nesta altura.
const TALL: f32 = 1.9;
const EYES: f32 = 1.5;
/// Quem já é o alvo tem esta vantagem: a mão tremendo não troca de alvo.
const KEEP: f32 = 1.25;
/// Quanto o alvo sobrevive a uma falha curta.
const LINGER: Duration = Duration::from_millis(150);

/// Uma coisa do jogo que dá para usar.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Thing {
    pub id: u64,
    pub at: Vec3,
    pub what: What,
    /// O jogo só dá um ponto no chão para uma coisa da altura de uma pessoa, como o baú e o guarda-roupa da casa.
    pub tall: bool,
}

impl Thing {
    /// Para onde o jogador precisa olhar para o jogo oferecer a coisa.
    pub fn look(&self) -> Vec3 {
        let up = if self.tall { EYES } else { 0.0 };
        self.at + Vec3::new(0.0, 0.0, up)
    }
}

/// O que a coisa é, para a mão se preparar.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum What {
    /// Solto no mundo: arma, munição, comida, dinheiro.
    Item,
    /// Caixa, mala, gaveta.
    Container,
    Door,
    /// Tem uma tela: máquina, computador, elevador.
    Screen,
    /// Gente, viva ou não, com ou sem algo a fazer.
    Person,
    /// Outro aparelho.
    Thing,
}

/// O que está ao alcance de uma mão.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Near {
    pub what: What,
    /// No mundo do jogo, em metros.
    pub at: Vec3,
    /// Da palma até lá.
    pub distance: f32,
    /// O jogo tem uma ação para isto agora.
    pub usable: bool,
}

/// Até onde a mão começa a se preparar, em metros.
const NEAR: f32 = 0.45;

/// O mais perto da palma. O que dá para usar ganha de uma pessoa que só está ali.
pub fn nearest(palm: Vec3, around: impl Iterator<Item = (What, Vec3, bool)>) -> Option<Near> {
    around
        .map(|(what, at, usable)| Near {
            what,
            at,
            distance: at.distance(palm),
            usable,
        })
        .filter(|n| n.distance <= NEAR)
        .min_by(|a, b| {
            (!a.usable, a.distance)
                .partial_cmp(&(!b.usable, b.distance))
                .unwrap_or(std::cmp::Ordering::Equal)
        })
}

/// Uma mão livre, no mundo do jogo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Palm {
    pub at: Vec3,
    /// Para onde a mão aponta, com comprimento 1.
    pub forward: Vec3,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum How {
    Touch,
    Point,
}

/// O alvo de agora.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Target {
    pub hand: usize,
    pub thing: Thing,
    pub how: How,
}

#[derive(Debug, Default)]
pub struct Picker {
    last: Option<(Target, Instant)>,
}

impl Picker {
    pub const fn new() -> Self {
        Self { last: None }
    }

    /// O melhor alvo das duas mãos. `None` numa mão = ocupada ou fora da vista.
    pub fn step(
        &mut self,
        now: Instant,
        palms: [Option<Palm>; 2],
        things: &[Thing],
    ) -> Option<Target> {
        let last = self.last.map(|(t, _)| (t.hand, t.thing.id));
        let mut best: Option<(f32, Target)> = None;
        for (hand, palm) in palms.iter().enumerate() {
            let Some(palm) = palm else { continue };
            for &thing in things {
                let kept = last == Some((hand, thing.id));
                let Some((score, how)) = score(palm, thing, if kept { KEEP } else { 1.0 }) else {
                    continue;
                };
                if best.is_none_or(|(b, _)| score < b) {
                    best = Some((score, Target { hand, thing, how }));
                }
            }
        }
        if let Some((_, target)) = best {
            self.last = Some((target, now));
        } else if self.last.is_some_and(|(t, at)| {
            now.saturating_duration_since(at) > LINGER || palms[t.hand].is_none()
        }) {
            self.last = None;
        }
        self.last.map(|(t, _)| t)
    }
}

/// Menor = melhor. Tocar ganha sempre de apontar. Gente só conta tocada, e perde de qualquer coisa que a mão toque.
fn score(palm: &Palm, thing: Thing, slack: f32) -> Option<(f32, How)> {
    let (mut at, mut forward) = (thing.at, palm.forward);
    if thing.tall {
        // Vale a coluna inteira: só conta para que lado a mão está e aponta.
        at.z = palm.at.z.clamp(at.z, at.z + TALL);
        forward.z = 0.0;
        forward = forward * (1.0 / forward.length().max(0.01));
    }
    let d = at - palm.at;
    let distance = d.length();
    if !distance.is_finite() {
        return None;
    }
    let person = thing.what == What::Person;
    let reach = if thing.what == What::Door {
        DOOR
    } else {
        TOUCH
    };
    if distance <= reach * slack {
        let after = if person { 5.0 } else { 0.0 };
        return Some((after + distance / (reach * slack), How::Touch));
    }
    if person {
        return None;
    }
    let along = d.dot(forward);
    let cos = along / distance;
    // De perto o cone fica estreito demais para uma coisa grande: conta também a distância até a linha.
    let aside = (distance * distance - along * along).max(0.0).sqrt();
    let inside = along > 0.0 && (1.0 - cos <= (1.0 - CONE) * slack * slack || aside < 0.08 * slack);
    (inside && distance <= POINT * slack)
        .then(|| (10.0 + (aside * 4.0 + distance) / slack, How::Point))
}

/// O lateral apertado vira um toque no botão de usar: uma vez por aperto, só se já havia alvo ao apertar.
#[derive(Debug, Default)]
pub struct Grab {
    down: [bool; 2],
}

impl Grab {
    pub const fn new() -> Self {
        Self { down: [false; 2] }
    }

    /// `squeezed` já com a folga entre apertar e soltar. `Some` = usar o alvo agora.
    pub fn step(&mut self, squeezed: [bool; 2], target: Option<Target>) -> Option<Target> {
        let before = std::mem::replace(&mut self.down, squeezed);
        target.filter(|t| squeezed[t.hand] && !before[t.hand])
    }
}

/// Mais rápida que isto (m/s, contra a pessoa), a mão só está passando.
const STILL: f32 = 0.5;
/// Fechada mais rápida que isto, nem se espera ela parar.
const SWING: f32 = 1.2;
/// Quanto ela tem para parar depois de fechar, e até onde (m).
const SETTLE: Duration = Duration::from_millis(300);
const DRIFT: f32 = 0.1;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Settle {
    Wait,
    Go,
    /// Era só o braço passando.
    Drop,
}

/// Fechar a mão em alguém só vale com ela parada ali: passar perto com o braço balançando não agarra nem puxa conversa.
/// `on` = ela ainda está na mesma pessoa; `speed` = a velocidade dela, sem a da pessoa; `drift` = quanto andou desde que fechou.
pub fn settle(waited: Duration, on: bool, speed: f32, drift: f32) -> Settle {
    if !on || waited > SETTLE || speed > SWING || drift > DRIFT {
        Settle::Drop
    } else if speed < STILL {
        Settle::Go
    } else {
        Settle::Wait
    }
}

/// O que o jogo oferece no alvo de agora: `Some(true)` = é preciso segurar o botão.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Offers {
    pub first: Option<bool>,
    /// A segunda ação da mesma coisa, como carregar um corpo.
    pub second: Option<bool>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Decision {
    Wait,
    Press {
        second: bool,
        hold: bool,
    },
    /// O jogo não ofereceu nada: apertar agora faria outra coisa, como recarregar a arma.
    GiveUp,
}

/// Quanto o jogo pode demorar para oferecer algo depois de a mão fechar.
const OFFERED: Duration = Duration::from_millis(400);
/// As duas mãos fecham quase juntas.
const TOGETHER: Duration = Duration::from_millis(250);

/// Uma mão faz a primeira ação; as duas na mesma coisa, a segunda. `other` = a outra mão está nela; `both` = e fechada.
pub fn decide(waited: Duration, offers: Offers, other: bool, both: bool) -> Decision {
    match offers {
        Offers {
            first: None,
            second: None,
        } if waited < OFFERED => Decision::Wait,
        Offers {
            first: None,
            second: None,
        } => Decision::GiveUp,
        Offers {
            first,
            second: Some(hold),
        } if both || first.is_none() && !hold => Decision::Press { second: true, hold },
        // Só dá para carregar: uma mão sozinha não levanta ninguém.
        Offers { first: None, .. } if waited < OFFERED => Decision::Wait,
        Offers { first: None, .. } => Decision::GiveUp,
        Offers {
            second: Some(_), ..
        } if other && waited < TOGETHER => Decision::Wait,
        Offers { first, .. } => Decision::Press {
            second: false,
            hold: first == Some(true),
        },
    }
}

/// Um empurrão: a mão aberta chega rápido em alguém.
const PUSH_SPEED: f32 = 1.2;
const PUSH_REACH: f32 = 0.35;
/// Vai na direção da pessoa (cosseno de 50°).
const PUSH_TOWARDS: f32 = 0.64;
const PUSH_AGAIN: Duration = Duration::from_millis(1500);

#[derive(Debug, Default)]
pub struct Push {
    last: Option<Instant>,
}

impl Push {
    /// `moving` = a velocidade da mão em m/s, sem o andar do jogador; `gap` = da palma até a pessoa.
    pub fn step(&mut self, now: Instant, open: bool, moving: Vec3, gap: Vec3) -> bool {
        let (speed, distance) = (moving.length(), gap.length());
        let hit = open
            && speed >= PUSH_SPEED
            && distance <= PUSH_REACH
            && moving.dot(gap) >= PUSH_TOWARDS * speed * distance
            && self
                .last
                .is_none_or(|t| now.saturating_duration_since(t) >= PUSH_AGAIN);
        if hit {
            self.last = Some(now);
        }
        hit
    }
}

/// Quanto a mão fechada no corpo que o jogador carrega precisa puxar para largá-lo.
const PULL: f32 = 0.22;

/// O corpo carregado fica no ombro esquerdo. A mão esquerda o segura ali, puxa e ele cai.
#[derive(Debug, Default)]
pub struct Unload {
    from: Option<Vec3>,
    squeezed: bool,
}

impl Unload {
    /// `hand` = a mão esquerda em direita, cima e frente dos olhos. Devolve se ela está no corpo e se é para largar agora.
    pub fn step(&mut self, carrying: bool, hand: Option<Vec3>, squeezed: bool) -> (bool, bool) {
        let before = std::mem::replace(&mut self.squeezed, squeezed);
        let Some(hand) = hand.filter(|_| carrying) else {
            self.from = None;
            return (false, false);
        };
        let on = (-0.45..=-0.02).contains(&hand.x)
            && (-0.45..=0.1).contains(&hand.y)
            && (-0.25..=0.35).contains(&hand.z);
        if !squeezed {
            self.from = None;
        } else if on && !before {
            self.from = Some(hand);
        }
        let drop = self.from.is_some_and(|from| hand.distance(from) >= PULL);
        let held = on || self.from.is_some();
        if drop {
            self.from = None;
        }
        (held, drop)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const AHEAD: Vec3 = Vec3::new(0.0, 1.0, 0.0);

    #[test]
    fn duas_maos_fazem_a_segunda_acao() {
        let ms = Duration::from_millis;
        let body = Offers {
            first: Some(false),
            second: Some(true),
        };
        let first = Decision::Press {
            second: false,
            hold: false,
        };
        let second = Decision::Press {
            second: true,
            hold: true,
        };
        assert_eq!(decide(ms(0), body, false, false), first);
        assert_eq!(decide(ms(0), body, true, false), Decision::Wait);
        assert_eq!(decide(ms(100), body, true, true), second);
        assert_eq!(decide(ms(300), body, true, false), first);
        let carry = Offers {
            first: None,
            ..body
        };
        assert_eq!(decide(ms(0), carry, false, false), Decision::Wait);
        assert_eq!(decide(ms(500), carry, true, false), Decision::GiveUp);
        assert_eq!(decide(ms(100), carry, true, true), second);
        let tap = Offers {
            first: None,
            second: Some(false),
        };
        let tapped = Decision::Press {
            second: true,
            hold: false,
        };
        assert_eq!(decide(ms(0), tap, false, false), tapped);
        assert_eq!(decide(ms(0), Offers::default(), true, true), Decision::Wait);
        let late = decide(ms(500), Offers::default(), false, false);
        assert_eq!(late, Decision::GiveUp);
    }

    #[test]
    fn a_mao_sabe_o_que_esta_perto() {
        let at = |x| Vec3::new(x, 0.0, 0.0);
        let around = [
            (What::Person, at(0.1), false),
            (What::Item, at(0.3), true),
            (What::Door, at(0.9), true),
        ];
        let near = nearest(Vec3::ZERO, around.into_iter()).unwrap();
        assert_eq!((near.what, near.usable), (What::Item, true));
        let near = nearest(Vec3::ZERO, around.into_iter().take(1)).unwrap();
        assert_eq!(near.what, What::Person);
        assert_eq!(nearest(at(3.0), around.into_iter()), None);
    }

    fn v(x: f32, y: f32, z: f32) -> Vec3 {
        Vec3::new(x, y, z)
    }

    fn palm(at: Vec3) -> Option<Palm> {
        Some(Palm { at, forward: AHEAD })
    }

    fn thing(id: u64, at: Vec3) -> Thing {
        let what = What::Item;
        Thing {
            id,
            at,
            what,
            tall: false,
        }
    }

    #[test]
    fn a_mao_passando_nao_agarra() {
        let ms = Duration::from_millis;
        assert_eq!(settle(ms(0), true, 0.1, 0.0), Settle::Go);
        assert_eq!(settle(ms(0), true, 0.9, 0.0), Settle::Wait);
        assert_eq!(settle(ms(200), true, 0.3, 0.05), Settle::Go, "parou nela");
        assert_eq!(settle(ms(200), false, 0.3, 0.05), Settle::Drop, "já passou");
        assert_eq!(settle(ms(0), true, 2.0, 0.0), Settle::Drop, "balanço");
        assert_eq!(
            settle(ms(200), true, 0.3, 0.2),
            Settle::Drop,
            "parou adiante"
        );
        assert_eq!(settle(ms(400), true, 0.9, 0.0), Settle::Drop);
        assert_eq!(settle(ms(100), true, f32::NAN, 0.0), Settle::Wait);
    }

    #[test]
    fn coisa_alta_vale_do_chao_a_cabeca() {
        let see = |tall, at| {
            let things = [Thing {
                tall,
                ..thing(1, at)
            }];
            let t = Picker::new().step(Instant::now(), [palm(Vec3::ZERO), None], &things);
            t.map(|t| t.how)
        };
        let (ahead, beside) = (v(0.0, 1.8, -1.2), v(1.5, 1.8, -1.2));
        assert_eq!(see(false, ahead), None);
        assert_eq!(see(true, ahead), Some(How::Point));
        assert_eq!(see(true, beside), None);
        assert_eq!(see(true, v(0.0, 0.3, -1.2)), Some(How::Touch));
        assert_eq!(
            see(true, v(0.0, 1.0, 1.2)),
            None,
            "a mão abaixo do chão dela"
        );
        let wardrobe = Thing {
            tall: true,
            ..thing(1, ahead)
        };
        assert!((wardrobe.look().z - 0.3).abs() < 1e-5);
    }

    #[test]
    fn gente_so_tocada_e_porta_inteira() {
        let see = |things: &[Thing]| {
            let palms = [palm(Vec3::ZERO), None];
            let t = Picker::new().step(Instant::now(), palms, things);
            t.map(|t| (t.thing.id, t.how))
        };
        let person = |id, y| Thing {
            what: What::Person,
            ..thing(id, v(0.0, y, 0.0))
        };
        assert_eq!(see(&[person(1, 1.0)]), None, "gente não se aponta");
        assert_eq!(see(&[person(1, 0.2)]), Some((1, How::Touch)));
        let things = [person(1, 0.05), thing(2, v(0.3, 0.0, 0.0))];
        assert_eq!(see(&things), Some((2, How::Touch)), "o item ganha");
        let door = Thing {
            what: What::Door,
            ..thing(3, v(0.5, 0.0, 0.0))
        };
        assert_eq!(see(&[door]), Some((3, How::Touch)));
        assert_eq!(see(&[thing(3, door.at)]), None);
    }

    #[test]
    fn empurra_so_com_a_mao_aberta_rapida_e_na_direcao() {
        let now = Instant::now();
        let (fast, gap) = (v(0.0, 2.0, 0.0), v(0.0, 0.2, 0.0));
        let one = |open, moving, gap| Push::default().step(now, open, moving, gap);
        assert!(one(true, fast, gap));
        assert!(!one(false, fast, gap), "punho");
        assert!(!one(true, v(0.0, 0.5, 0.0), gap), "devagar");
        assert!(!one(true, v(0.0, -2.0, 0.0), gap), "saindo");
        assert!(!one(true, fast, v(0.0, 0.8, 0.0)), "longe");
        assert!(!one(true, fast, v(0.0, f32::NAN, 0.0)));
        let mut p = Push::default();
        assert!(p.step(now, true, fast, gap));
        assert!(!p.step(now + PUSH_AGAIN / 2, true, fast, gap));
        assert!(p.step(now + PUSH_AGAIN, true, fast, gap));
    }

    #[test]
    fn larga_o_corpo_puxando_do_ombro() {
        let shoulder = Some(v(-0.2, -0.1, 0.0));
        let down = Some(v(-0.3, -0.4, 0.1));
        let mut u = Unload::default();
        assert_eq!(u.step(true, shoulder, false), (true, false));
        assert_eq!(u.step(true, shoulder, true), (true, false));
        assert_eq!(u.step(true, down, true), (true, true));
        assert!(!u.step(true, down, true).1, "uma vez só");
        // Já chegou fechada, ou não carrega ninguém: nada.
        let mut u = Unload::default();
        u.step(true, Some(v(0.3, -0.6, 0.3)), true);
        u.step(true, shoulder, true);
        assert!(!u.step(true, down, true).1);
        assert_eq!(u.step(false, shoulder, true), (false, false));
    }

    #[test]
    fn toca_antes_de_apontar() {
        let mut p = Picker::new();
        let things = [thing(1, v(0.0, 1.0, 0.0)), thing(2, v(0.2, 0.0, 0.0))];
        let t = p.step(Instant::now(), [None, palm(Vec3::ZERO)], &things);
        let t = t.unwrap();
        assert_eq!((t.hand, t.thing.id, t.how), (1, 2, How::Touch));
    }

    #[test]
    fn aponta_so_para_a_frente_e_de_perto() {
        let now = Instant::now();
        let see = |at| {
            let mut p = Picker::new();
            p.step(now, [palm(Vec3::ZERO), None], &[thing(1, at)])
        };
        assert_eq!(see(v(0.05, 1.5, 0.0)).unwrap().how, How::Point);
        assert_eq!(see(v(0.6, 1.5, 0.0)), None, "ao lado");
        assert_eq!(see(v(0.0, -1.0, 0.0)), None, "atrás");
        assert_eq!(see(v(0.0, 3.0, 0.0)), None, "longe");
        assert_eq!(see(v(f32::NAN, 1.0, 0.0)), None);
    }

    #[test]
    fn a_mao_tremendo_nao_troca_de_alvo() {
        let mut p = Picker::new();
        let now = Instant::now();
        let things = [thing(1, v(0.0, 0.2, 0.0)), thing(2, v(0.0, -0.22, 0.0))];
        assert_eq!(
            p.step(now, [palm(Vec3::ZERO), None], &things)
                .unwrap()
                .thing
                .id,
            1
        );
        // Agora a 2 está um pouco mais perto, mas não o bastante.
        let moved = palm(v(0.0, -0.02, 0.0));
        assert_eq!(p.step(now, [moved, None], &things).unwrap().thing.id, 1);
        let far = palm(v(0.0, -0.15, 0.0));
        assert_eq!(p.step(now, [far, None], &things).unwrap().thing.id, 2);
    }

    #[test]
    fn some_logo_depois_de_perder_o_alvo() {
        let mut p = Picker::new();
        let now = Instant::now();
        let free = [palm(Vec3::ZERO), None];
        assert!(p.step(now, free, &[thing(1, v(0.1, 0.0, 0.0))]).is_some());
        assert!(p.step(now + LINGER / 2, free, &[]).is_some());
        assert!(p.step(now + LINGER * 2, free, &[]).is_none());
        // A mão que pegou uma arma larga o alvo na hora.
        assert!(p.step(now, free, &[thing(1, v(0.1, 0.0, 0.0))]).is_some());
        assert!(p.step(now, [None, None], &[]).is_none());
    }

    #[test]
    fn um_uso_por_aperto() {
        let mut g = Grab::new();
        let target = Some(Target {
            hand: 0,
            thing: thing(1, Vec3::ZERO),
            how: How::Touch,
        });
        assert_eq!(g.step([false, true], target), None, "a outra mão");
        assert_eq!(g.step([true, false], target), target);
        assert_eq!(g.step([true, false], target), None, "ainda apertado");
        assert_eq!(g.step([false, false], target), None);
        // Já estava fechada quando chegou perto: não usa sem querer.
        assert_eq!(g.step([true, false], None), None);
        assert_eq!(g.step([true, false], target), None);
    }
}
