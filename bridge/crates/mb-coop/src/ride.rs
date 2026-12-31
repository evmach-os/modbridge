//! O que anda com gente em cima: barco, vagonete, moto de água, gôndola, elevador. O lugar de quem está nele vai em relação a ele, e não ao
//! mundo: assim o corpo de um amigo fica no banco mesmo com o atraso da rede.
//!
//! Um dirige: quem entrou primeiro. O veículo do jogo dele é o que vale, e o dos outros a bordo o segue; assim o comando não espera a rede.
//! Ninguém precisa perguntar quem é: cada um guarda a sua ordem de entrada, e a menor dirige. Se ele sai, cai ou perde a conexão, o próximo
//! já é o motorista. Quem fica com o resto, como atirar, pode pedir o leme.

type At = [f32; 3];
/// x, y, z, w.
type Turn = [f32; 4];

const RIDER: &str = "ride:";
const VEHICLE: &str = "cart:";
/// Ninguém está tão longe do meio do veículo em que está.
const REACH_M: f32 = 30.0;
/// Quanto do atraso se adivinha pela velocidade.
const AHEAD_S: f32 = 0.3;
/// Longe assim do lugar certo, o veículo vai direto para lá.
const JUMP_M: f32 = 8.0;
/// Nenhuma ordem de entrada chega aqui: um número assim só pode ser estrago.
const MOST: i32 = 1_000_000;
/// Em quanto tempo ele chega ao lugar certo.
const CATCH_S: f32 = 0.25;

/// Num trilho: em quanto tempo se alcança o outro, e quanto do próprio passo se pode ganhar ou perder para isso.
const RAIL_CATCH_S: f32 = 1.0;
const RAIL_RUSH: f32 = 0.35;

/// Onde um veículo está.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Place {
    pub at: At,
    pub turn: Turn,
}

/// Alguém em cima de um veículo.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Rider {
    pub vehicle: u32,
    /// O lugar dele visto do veículo.
    pub at: At,
    /// Para onde ele olha, visto do veículo, em graus no sentido do motor.
    pub yaw: f32,
    pub order: Order,
}

/// A ordem de quem entrou; a menor dirige. Se dois entram juntos, o segundo número decide: o de quem hospeda é zero.
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub struct Order(pub i32, pub u32);

/// O veículo de quem dirige, no jogo dele.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Told {
    pub vehicle: u32,
    pub place: Place,
}

fn cross(a: At, b: At) -> At {
    [
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    ]
}

/// Gira um ponto.
fn rotate([x, y, z, w]: Turn, p: At) -> At {
    let q = [x, y, z];
    let t = cross(q, p).map(|v| v * 2.0);
    let u = cross(q, t);
    std::array::from_fn(|i| p[i] + w * t[i] + u[i])
}

fn back([x, y, z, w]: Turn) -> Turn {
    [-x, -y, -z, w]
}

fn whole(turn: Turn) -> Option<Turn> {
    let long = turn.iter().map(|v| v * v).sum::<f32>().sqrt();
    (long.is_finite() && long > 0.5).then(|| turn.map(|v| v / long))
}

/// Para onde a frente (+Z) fica, em graus; cresce para +X.
fn heading(turn: Turn) -> f32 {
    let [x, _, z] = rotate(turn, [0.0, 0.0, 1.0]);
    x.atan2(z).to_degrees()
}

fn around(yaw: f32) -> f32 {
    (yaw + 180.0).rem_euclid(360.0) - 180.0
}

impl Place {
    /// Um lugar do mundo, visto do veículo.
    pub fn inside(&self, at: At, yaw: f32) -> (At, f32) {
        let far = std::array::from_fn(|i| at[i] - self.at[i]);
        let yaw = around(yaw - heading(self.turn));
        (rotate(back(self.turn), far), yaw)
    }

    /// Onde fica no mundo um lugar do veículo.
    pub fn outside(&self, at: At, yaw: f32) -> (At, f32) {
        let far = rotate(self.turn, at);
        let yaw = around(yaw + heading(self.turn));
        (std::array::from_fn(|i| self.at[i] + far[i]), yaw)
    }

    fn far(&self, other: &Self) -> f32 {
        let by: At = std::array::from_fn(|i| other.at[i] - self.at[i]);
        by.iter().map(|v| v * v).sum::<f32>().sqrt()
    }

    /// A caminho de `to`, `k` de 0 a 1.
    fn toward(&self, to: &Self, k: f32) -> Self {
        let same: f32 = (0..4).map(|i| self.turn[i] * to.turn[i]).sum();
        let side = if same < 0.0 { -1.0 } else { 1.0 };
        let turn = std::array::from_fn(|i| self.turn[i] + (to.turn[i] * side - self.turn[i]) * k);
        Self {
            at: std::array::from_fn(|i| self.at[i] + (to.at[i] - self.at[i]) * k),
            turn: whole(turn).unwrap_or(to.turn),
        }
    }
}

fn words(all: &[f32], times: f32) -> String {
    let all = all.iter().map(|v| ((v * times).round() as i64).to_string());
    all.collect::<Vec<_>>().join(":")
}

fn numbers<const N: usize>(text: &str) -> Option<[i64; N]> {
    let all: Result<Vec<i64>, _> = text.split(':').map(str::parse).collect();
    all.ok()?.try_into().ok()
}

fn said<'a>(text: &'a str, what: &'static str) -> impl Iterator<Item = &'a str> {
    text.split(' ').filter_map(move |w| w.strip_prefix(what))
}

impl Rider {
    pub fn write(&self) -> String {
        let (at, yaw) = (words(&self.at, 100.0), self.yaw.round());
        let (vehicle, Order(first, second)) = (self.vehicle, self.order);
        format!("{RIDER}{vehicle}:{at}:{yaw}:{first}:{second}")
    }

    /// O que não der para ler, ou não couber num veículo, não vale: vem de outro computador.
    pub fn read(text: &str) -> Option<Self> {
        said(text, RIDER).find_map(|w| {
            let [vehicle, x, y, z, yaw, first, second] = numbers(w)?;
            let at = [x, y, z].map(|v| v as f32 / 100.0);
            let near = at.iter().all(|v| v.abs() <= REACH_M);
            Some(Self {
                vehicle: vehicle.try_into().ok()?,
                at,
                yaw: around(yaw as f32),
                order: Order(first.try_into().ok()?, second.try_into().ok()?),
            })
            .filter(|r| near && r.order.0.abs() < MOST)
        })
    }
}

impl Told {
    pub fn write(&self) -> String {
        let (at, turn) = (
            words(&self.place.at, 100.0),
            words(&self.place.turn, 10_000.0),
        );
        format!("{VEHICLE}{}:{at}:{turn}", self.vehicle)
    }

    pub fn read(text: &str) -> Option<Self> {
        said(text, VEHICLE).find_map(|w| {
            let [vehicle, x, y, z, a, b, c, d] = numbers(w)?;
            Some(Self {
                vehicle: vehicle.try_into().ok()?,
                place: Place {
                    at: [x, y, z].map(|v| v as f32 / 100.0),
                    turn: whole([a, b, c, d].map(|v| v as f32 / 10_000.0))?,
                },
            })
        })
    }
}

/// Num trilho o carro anda sozinho, e o lugar dele é um número só: quanto já andou. `gap` = quanto falta para o de quem marca o ritmo
/// (negativo = passou dele); `moved` = quanto o daqui anda neste quadro. Devolve quanto somar: ele alcança aos poucos, nunca para, nunca anda
/// para trás e nunca salta um trecho, onde pode haver um inimigo ou uma agulha.
pub fn catch_up(gap: f32, moved: f32, passed: f32) -> f32 {
    let most = moved.abs() * RAIL_RUSH;
    let step = gap * (passed / RAIL_CATCH_S).clamp(0.0, 1.0);
    step.clamp(-most, most)
}

/// O veículo daqui, que segue o de quem dirige.
#[derive(Debug, Default)]
pub struct Follow {
    told: Option<(Place, i64)>,
    /// Metros por segundo.
    speed: At,
}

impl Follow {
    /// Chegou o lugar dele.
    pub fn hear(&mut self, place: Place, now: i64) {
        if let Some((old, at)) = self.told {
            if old == place {
                return;
            }
            let passed = (now - at) as f32 / 1_000.0;
            self.speed = if (0.02..1.0).contains(&passed) && old.far(&place) < JUMP_M {
                std::array::from_fn(|i| (place.at[i] - old.at[i]) / passed)
            } else {
                [0.0; 3]
            };
        }
        self.told = Some((place, now));
    }

    /// Onde o de quem dirige está agora.
    fn goal(&self, now: i64) -> Option<Place> {
        let (told, at) = self.told?;
        // Sem notícia nova, ele parou: o que se adivinhou a mais é devolvido.
        let since = ((now - at) as f32 / 1_000.0).max(0.0);
        let since = since.min((2.0 * AHEAD_S - since).max(0.0));
        Some(Place {
            at: std::array::from_fn(|i| told.at[i] + self.speed[i] * since),
            ..told
        })
    }

    /// Onde o daqui, que está em `here`, deve ficar depois de `passed` segundos.
    pub fn step(&self, here: Place, passed: f32, now: i64) -> Option<Place> {
        let to = self.goal(now)?;
        if here.far(&to) > JUMP_M {
            return Some(to);
        }
        Some(here.toward(&to, (passed / CATCH_S).clamp(0.0, 1.0)))
    }

    pub fn end(&mut self) {
        *self = Self::default();
    }
}

/// O que cabe a quem joga aqui, agora.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Duty {
    /// Fora de qualquer veículo.
    Out,
    /// Dirige; `alone` = sem mais ninguém a bordo.
    Drives { alone: bool },
    /// Outro dirige: o veículo daqui fica neste lugar, quando já se sabe onde.
    Follows(Option<Place>),
}

/// A viagem de quem joga aqui.
#[derive(Debug, Default)]
pub struct Trip {
    aboard: Option<(u32, Order)>,
    follow: Follow,
}

impl Trip {
    /// Um quadro. `mine` = o veículo em que a pessoa está e onde ele está; `tie` desempata, e o de quem hospeda é zero. `others` = o que
    /// cada amigo disse. `passed` = segundos desde o último quadro.
    pub fn step(
        &mut self,
        mine: Option<(u32, Place)>,
        tie: u32,
        others: &[(Rider, Option<Told>)],
        passed: f32,
        now: i64,
    ) -> Duty {
        let Some((vehicle, here)) = mine else {
            *self = Self::default();
            return Duty::Out;
        };
        let with = || others.iter().filter(|(r, _)| r.vehicle == vehicle);
        let order = match self.aboard {
            Some((same, order)) if same == vehicle => order,
            _ => {
                let last = with().map(|(r, _)| r.order.0).max();
                self.follow.end();
                Order(last.map_or(0, |n| n + 1), tie)
            }
        };
        self.aboard = Some((vehicle, order));
        let first = with().min_by_key(|(r, _)| r.order);
        let Some((_, told)) = first.filter(|(r, _)| r.order < order) else {
            self.follow.end();
            return Duty::Drives {
                alone: first.is_none(),
            };
        };
        if let Some(told) = told.filter(|t| t.vehicle == vehicle) {
            self.follow.hear(told.place, now);
        }
        Duty::Follows(self.follow.step(here, passed, now))
    }

    /// Onde está o de quem dirige, para quem não pode ir direto ao lugar dele ([`catch_up`]).
    pub fn goal(&self, now: i64) -> Option<Place> {
        self.follow.goal(now)
    }

    /// Quem dirige passa o leme; quem não dirige o toma.
    pub fn swap(&mut self, others: &[(Rider, Option<Told>)]) {
        let Some((vehicle, order)) = &mut self.aboard else {
            return;
        };
        let with = || others.iter().filter(|(r, _)| r.vehicle == *vehicle);
        let orders = || with().map(|(r, _)| r.order);
        let (Some(first), Some(last)) = (orders().min(), orders().max()) else {
            return;
        };
        order.0 = if *order < first {
            last.0 + 1
        } else {
            first.0 - 1
        };
        self.follow.end();
    }

    /// O que dizer aos amigos: o lugar desta pessoa no veículo.
    pub fn rider(&self, here: Place, at: At, yaw: f32) -> Option<Rider> {
        let (vehicle, order) = self.aboard?;
        let (at, yaw) = here.inside(at, yaw);
        Some(Rider {
            vehicle,
            at,
            yaw,
            order,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn on_rails_the_one_behind_catches_up_without_a_jump() {
        // A 12 m/s e 60 quadros por segundo, 8 m atrás do amigo.
        let (moved, passed) = (0.2, 1.0 / 60.0);
        let (mut mine, mut theirs) = (0.0_f32, 8.0_f32);
        for _ in 0..60 * 4 {
            let step = moved + catch_up(theirs - mine, moved, passed);
            assert!(step > 0.0 && step < 2.0 * moved, "{step}");
            mine += step;
            theirs += moved;
        }
        assert!((theirs - mine).abs() < 0.3, "{}", theirs - mine);
        // Na frente, ele só anda mais devagar. Parado, fica parado.
        assert!(moved + catch_up(-50.0, moved, passed) > 0.0);
        assert_eq!(catch_up(8.0, 0.0, passed), 0.0);
    }

    fn turned(yaw: f32, roll: f32) -> Turn {
        let (y, r) = (yaw.to_radians() / 2.0, roll.to_radians() / 2.0);
        // Primeiro inclina de lado, depois vira.
        [
            y.sin() * r.sin(),
            y.sin() * r.cos(),
            y.cos() * r.sin(),
            y.cos() * r.cos(),
        ]
    }

    fn close(a: At, b: At) -> bool {
        a.iter().zip(b).all(|(a, b)| (a - b).abs() < 0.02)
    }

    #[test]
    fn who_sits_in_it_goes_where_it_goes() {
        let boat = Place {
            at: [10.0, -8.0, 5.0],
            turn: turned(90.0, 0.0),
        };
        // Um metro à frente do barco, que olha para +X.
        let (at, yaw) = boat.inside([11.0, -7.5, 5.0], 90.0);
        assert!(close(at, [0.0, 0.5, 1.0]), "{at:?}");
        assert!(yaw.abs() < 0.1, "{yaw}");
        let gone = Place {
            at: [50.0, -8.0, 5.0],
            turn: turned(180.0, 0.0),
        };
        let (at, yaw) = gone.outside(at, yaw);
        assert!(close(at, [50.0, -7.5, 4.0]), "{at:?}");
        assert!((yaw.abs() - 180.0).abs() < 0.1);
    }

    #[test]
    fn a_leaning_boat_carries_him_up_and_down() {
        let boat = Place {
            at: [0.0; 3],
            turn: turned(35.0, 20.0),
        };
        let seat = [0.8, 0.4, -1.0];
        let (out, yaw) = boat.outside(seat, 12.0);
        let (again, back) = boat.inside(out, yaw);
        assert!(close(again, seat) && (back - 12.0).abs() < 0.1);
        let flat = Place {
            at: [0.0; 3],
            turn: turned(35.0, 0.0),
        };
        assert!((out[1] - flat.outside(seat, 12.0).0[1]).abs() > 0.2);
    }

    #[test]
    fn what_is_said_is_read_and_nonsense_is_not() {
        let rider = Rider {
            vehicle: 538_902_706,
            at: [-0.25, 0.4, 1.5],
            yaw: -90.0,
            order: Order(-2, 77),
        };
        let told = Told {
            vehicle: 538_902_706,
            place: Place {
                at: [232.03, -8.0, 56.89],
                turn: turned(100.0, 5.0),
            },
        };
        let text = format!("0:1.2.0.0.0 {} a:43300 {}", rider.write(), told.write());
        assert_eq!(Rider::read(&text), Some(rider));
        let read = Told::read(&text).unwrap();
        assert!(close(read.place.at, told.place.at));
        for bad in [
            "",
            "ride:1:2",
            "ride:1:999999:0:0:0:5:0",
            "ride:1:0:0:0:0:2000000:0",
            "ride:-1:0:0:0:0:5:0",
        ] {
            assert_eq!(Rider::read(bad), None, "{bad}");
        }
        assert_eq!(Told::read("cart:1:0:0:0:0:0:0:0"), None, "giro nenhum");
    }

    /// Dois jogos, cada um com o que o outro disse por último.
    #[derive(Default)]
    struct Two([Trip; 2], [Option<(Rider, Option<Told>)>; 2]);

    impl Two {
        fn step(&mut self, aboard: [bool; 2], at: [f32; 2]) -> [Duty; 2] {
            let before = self.1;
            std::array::from_fn(|i| {
                let here = Place {
                    at: [at[i], 0.0, 0.0],
                    turn: turned(0.0, 0.0),
                };
                let others: Vec<_> = before[1 - i].into_iter().collect();
                let mine = aboard[i].then_some((7, here));
                let duty = self.0[i].step(mine, [0, 55][i], &others, 0.016, 0);
                let drives = matches!(duty, Duty::Drives { .. });
                let told = drives.then_some(Told {
                    vehicle: 7,
                    place: here,
                });
                self.1[i] = self.0[i].rider(here, here.at, 0.0).map(|r| (r, told));
                duty
            })
        }
    }

    #[test]
    fn the_first_aboard_drives_and_the_other_takes_over_when_he_leaves() {
        const ALONE: Duty = Duty::Drives { alone: true };
        const DRIVES: Duty = Duty::Drives { alone: false };
        let mut two = Two::default();
        assert_eq!(two.step([false, true], [0.0, 90.0]), [Duty::Out, ALONE]);
        // Quem hospeda entra depois: vai para o barco do outro, que já está longe.
        let [host, _] = two.step([true, true], [0.0, 90.0]);
        let Duty::Follows(Some(to)) = host else {
            panic!("{host:?}")
        };
        assert_eq!(to.at[0], 90.0);
        assert_eq!(two.step([true, true], [90.0; 2])[1], DRIVES);
        let left = two.step([true, false], [90.0; 2]);
        assert!(matches!(left[0], Duty::Follows(_)), "ainda não soube");
        assert_eq!(two.step([true, false], [90.0; 2])[0], ALONE);
        // Ele volta, e agora é o segundo.
        two.step([true, true], [90.0; 2]);
        assert!(matches!(
            two.step([true, true], [90.0; 2])[1],
            Duty::Follows(_)
        ));
    }

    #[test]
    fn who_gets_in_together_does_not_fight_for_it_and_they_can_swap() {
        let mut two = Two::default();
        two.step([true, true], [0.0; 2]);
        let drives = |d: &[Duty; 2]| d.map(|d| matches!(d, Duty::Drives { .. }));
        assert_eq!(drives(&two.step([true, true], [0.0; 2])), [true, false]);
        for (who, then) in [(1, [false, true]), (1, [true, false]), (0, [false, true])] {
            let others: Vec<_> = two.1[1 - who].into_iter().collect();
            two.0[who].swap(&others);
            two.step([true, true], [0.0; 2]);
            assert_eq!(drives(&two.step([true, true], [0.0; 2])), then);
        }
    }

    #[test]
    fn the_copy_follows_without_jumps_and_stops_with_it() {
        let mut follow = Follow::default();
        let mut here = Place {
            at: [0.0; 3],
            turn: turned(0.0, 0.0),
        };
        assert_eq!(follow.step(here, 0.016, 0), None, "ainda não se sabe dele");
        let (mut now, mut worst) = (0, 0.0f32);
        let real = |ms: i64| 10.0 * (ms.min(3_000) as f32) / 1_000.0;
        let mut last = 0.0;
        while now < 5_000 {
            if now % 96 == 0 && now >= 80 {
                let at = [0.0, 0.0, real(now - 80)];
                follow.hear(
                    Place {
                        at,
                        turn: turned(0.0, 0.0),
                    },
                    now,
                );
            }
            if let Some(next) = follow.step(here, 0.016, now) {
                here = next;
            }
            if (1_000..3_000).contains(&now) {
                worst = worst.max((here.at[2] - last - 0.16).abs());
            }
            last = here.at[2];
            now += 16;
        }
        assert!(worst < 0.08, "a 10 m/s, sem solavanco: {worst}");
        assert!(
            (here.at[2] - 30.0).abs() < 0.05,
            "parou com ele: {}",
            here.at[2]
        );
        let away = Place {
            at: [500.0, 0.0, 0.0],
            ..here
        };
        follow.hear(away, now);
        assert_eq!(follow.step(here, 0.016, now).unwrap().at, away.at);
    }
}
