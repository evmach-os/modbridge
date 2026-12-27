//! Volante e guidão seguros com as mãos. O jogo só recebe quanto virar, de -1 (esquerda) a 1 (direita).
//!
//! Os lugares são contados da posição neutra da cabeça: +X direita, +Y cima, -Z frente, em metros.

use crate::Pose;

/// O que a pessoa dirige.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Kind {
    /// As mãos giram em volta do centro do volante.
    #[default]
    Wheel,
    /// Um lado do guidão vai para a frente e o outro vem para trás.
    Handlebar,
}

/// Quanto virar as mãos para o jogo virar tudo, em graus.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Config {
    pub wheel_deg: f32,
    pub handlebar_deg: f32,
}

impl Default for Config {
    fn default() -> Self {
        Self {
            wheel_deg: 110.0,
            handlebar_deg: 30.0,
        }
    }
}

/// Onde dá para pegar: da frente do peito até o colo.
const REACH: [[f32; 2]; 3] = [[-0.45, 0.45], [-0.75, -0.05], [-0.85, -0.12]];
/// Centro do volante quando só uma mão pegou.
const CENTER: [f32; 3] = [0.0, -0.38, -0.48];
/// O volante é inclinado: o de cima fica mais longe. Seno e cosseno de 25°.
const TILT: [f32; 2] = [0.422_62, 0.906_31];
/// Mais perto do centro que isto o ângulo não diz nada.
const TOO_CLOSE: f32 = 0.06;
/// Meia largura do guidão, para quando só uma mão segura.
const HALF_BAR: f32 = 0.35;
/// Sem mãos, volta ao meio neste tempo (s), de qualquer ângulo.
const RETURN: f32 = 0.35;
/// Uma falha de leitura maior que isto não gira nada.
const MAX_JUMP: f32 = 0.6;

#[derive(Debug, Clone, Copy, Default)]
struct Held {
    /// Último ângulo da mão, em radianos.
    angle: f32,
}

/// Um volante. Chame [`Wheel::step`] a cada quadro enquanto a pessoa dirige; [`Wheel::reset`] ao sair.
#[derive(Debug, Clone, Default)]
pub struct Wheel {
    config: Config,
    held: [Option<Held>; 2],
    closed: [bool; 2],
    center: [f32; 3],
    /// Quanto está virado agora, em radianos: positivo = direita.
    turned: f32,
}

impl Wheel {
    pub fn new(config: Config) -> Self {
        Self {
            config,
            ..Self::default()
        }
    }

    pub fn reset(&mut self) {
        *self = Self::new(self.config);
    }

    /// Que mãos seguram.
    pub fn holding(&self) -> [bool; 2] {
        self.held.map(|h| h.is_some())
    }

    /// `hands` = esquerda e direita (`None` = fora da vista); `closed` = lateral apertado. Devolve quanto virar, ou `None`
    /// com as mãos soltas e o volante no meio: aí vale o analógico.
    pub fn step(
        &mut self,
        dt: f32,
        kind: Kind,
        hands: [Option<Pose>; 2],
        closed: [bool; 2],
    ) -> Option<f32> {
        let at = hands.map(|h| {
            h.map(|h| h.position)
                .filter(|p| p.iter().all(|v| v.is_finite()))
        });
        let before = self.holding();
        // Pegar vale só ao fechar a mão no lugar certo; depois ela pode sair dali sem soltar.
        let closing = [0, 1].map(|i| closed[i] && !self.closed[i]);
        self.closed = closed;
        let holds =
            [0, 1].map(|i| closed[i] && at[i].is_some_and(|p| before[i] || closing[i] && near(p)));
        if holds != before {
            self.take(kind, at, holds);
        } else if holds != [false; 2] {
            self.follow(kind, at);
        }
        let full = match kind {
            Kind::Wheel => self.config.wheel_deg,
            Kind::Handlebar => self.config.handlebar_deg,
        }
        .clamp(10.0, 540.0)
        .to_radians();
        if holds == [false; 2] {
            let back = full / RETURN * dt.clamp(0.0, 0.1);
            self.turned -= self.turned.clamp(-back, back);
            if self.turned == 0.0 {
                return None;
            }
        }
        self.turned = self.turned.clamp(-full, full);
        Some(self.turned / full)
    }

    /// Uma mão entrou ou saiu: o ângulo de agora continua, contado de novo a partir daqui.
    fn take(&mut self, kind: Kind, at: [Option<[f32; 3]>; 2], holds: [bool; 2]) {
        self.center = match (kind, at) {
            (Kind::Wheel, [Some(l), Some(r)]) if holds == [true; 2] => {
                [0, 1, 2].map(|i| (l[i] + r[i]) / 2.0)
            }
            _ => CENTER,
        };
        self.held = [0, 1].map(|i| {
            let angle = self.angle(kind, i, at, holds).unwrap_or_default();
            holds[i].then_some(Held { angle })
        });
    }

    fn follow(&mut self, kind: Kind, at: [Option<[f32; 3]>; 2]) {
        let holds = self.holding();
        let (mut sum, mut count) = (0.0, 0.0);
        for i in 0..2 {
            let now = self.angle(kind, i, at, holds);
            if let (Some(held), Some(now)) = (&mut self.held[i], now) {
                let moved = wrap(now - held.angle);
                held.angle = now;
                if moved.abs() < MAX_JUMP {
                    sum += moved;
                    count += 1.0;
                }
            }
        }
        if count > 0.0 {
            self.turned += sum / count;
        }
    }

    /// O ângulo da mão `i`, crescendo quando o veículo deve virar para a direita.
    fn angle(
        &self,
        kind: Kind,
        i: usize,
        at: [Option<[f32; 3]>; 2],
        holds: [bool; 2],
    ) -> Option<f32> {
        let p = at[i]?;
        match kind {
            Kind::Wheel => {
                let d = [0, 1, 2].map(|k| p[k] - self.center[k]);
                // No plano do volante: para o lado, e para cima e para longe.
                let (x, y) = (d[0], d[1] * TILT[1] - d[2] * TILT[0]);
                (x.hypot(y) > TOO_CLOSE).then(|| x.atan2(y))
            }
            Kind::Handlebar => {
                let other = at[1 - i].filter(|_| holds[1 - i]);
                let (across, ahead) = match other {
                    Some(o) => ((p[0] - o[0]).abs().max(0.1), o[2] - p[2]),
                    None => (HALF_BAR, CENTER[2] - p[2]),
                };
                // A mão esquerda indo para a frente vira para a direita; a direita, para a esquerda.
                let side = if i == 0 { 1.0 } else { -1.0 };
                Some(side * ahead.atan2(across))
            }
        }
    }
}

fn near(p: [f32; 3]) -> bool {
    p.iter().zip(REACH).all(|(v, [a, b])| (a..=b).contains(v))
}

fn wrap(a: f32) -> f32 {
    use std::f32::consts::{PI, TAU};
    (a + PI).rem_euclid(TAU) - PI
}

#[cfg(test)]
mod tests {
    use super::*;

    const DT: f32 = 1.0 / 90.0;

    fn pose(p: [f32; 3]) -> Option<Pose> {
        Some(Pose {
            position: p,
            rotation: [0.0, 0.0, 0.0, 1.0],
        })
    }

    /// Um ponto do aro, a `deg` do alto do volante, no sentido do relógio.
    fn rim(deg: f32) -> Option<Pose> {
        let (s, c) = deg.to_radians().sin_cos();
        let r = 0.19;
        pose([
            CENTER[0] + r * s,
            CENTER[1] + r * c * TILT[1],
            CENTER[2] - r * c * TILT[0],
        ])
    }

    /// Gira as duas mãos de 0 a `deg` em passos pequenos.
    fn turn(w: &mut Wheel, deg: f32, closed: [bool; 2]) -> Option<f32> {
        let mut out = None;
        for i in 0..=40 {
            let d = deg * i as f32 / 40.0;
            let hands = [rim(-90.0 + d), rim(90.0 + d)];
            out = w.step(DT, Kind::Wheel, hands, closed);
        }
        out
    }

    #[test]
    fn duas_maos_uma_mao_e_soltar() {
        let mut w = Wheel::default();
        let half = turn(&mut w, 55.0, [true; 2]).unwrap();
        assert!((half - 0.5).abs() < 0.01, "{half}");

        let mut w = Wheel::default();
        let left = turn(&mut w, -110.0, [true, false]).unwrap();
        assert!((left + 1.0).abs() < 0.01, "{left}");
        assert_eq!(w.holding(), [true, false]);

        // Solto, volta sozinho ao meio e devolve o analógico.
        let mut last = None;
        for _ in 0..60 {
            last = w.step(DT, Kind::Wheel, [rim(0.0), rim(0.0)], [false; 2]);
        }
        assert_eq!(last, None);
    }

    #[test]
    fn mais_de_meia_volta_e_o_limite() {
        let mut w = Wheel::new(Config {
            wheel_deg: 270.0,
            ..Config::default()
        });
        let v = turn(&mut w, 250.0, [true; 2]).unwrap();
        assert!((v - 250.0 / 270.0).abs() < 0.01, "{v}");
        assert_eq!(turn(&mut Wheel::default(), 300.0, [true; 2]), Some(1.0));
    }

    #[test]
    fn trocar_de_mao_nao_da_salto() {
        let mut w = Wheel::default();
        let a = turn(&mut w, 44.0, [true; 2]).unwrap();
        let hands = [rim(-46.0), rim(134.0)];
        let b = w.step(DT, Kind::Wheel, hands, [true, false]).unwrap();
        let c = w.step(DT, Kind::Wheel, hands, [true, true]).unwrap();
        assert!((a - b).abs() < 1e-3 && (a - c).abs() < 1e-3, "{a} {b} {c}");
    }

    #[test]
    fn so_pega_no_lugar_do_volante() {
        let mut w = Wheel::default();
        let window = [pose([-0.8, -0.2, -0.2]), pose([0.2, 0.2, -0.4])];
        assert_eq!(w.step(DT, Kind::Wheel, window, [true; 2]), None);
        // Fechada fora, a mão não gruda ao passar por ali: só se abrir e fechar de novo.
        let inside = [rim(-90.0), rim(90.0)];
        assert_eq!(w.step(DT, Kind::Wheel, inside, [true; 2]), None);
        w.step(DT, Kind::Wheel, inside, [false; 2]);
        w.step(DT, Kind::Wheel, inside, [true; 2]);
        assert_eq!(w.holding(), [true; 2]);
        w.reset();
        assert_eq!(w.step(DT, Kind::Wheel, [None, None], [true; 2]), None);
        let bad = [pose([f32::NAN, 0.0, 0.0]), None];
        assert_eq!(w.step(DT, Kind::Wheel, bad, [true; 2]), None);
    }

    #[test]
    fn guidao() {
        let mut w = Wheel::default();
        let bar = |push: f32| {
            [
                pose([-0.35, -0.35, -0.48 - push]),
                pose([0.35, -0.35, -0.48 + push]),
            ]
        };
        w.step(DT, Kind::Handlebar, bar(0.0), [true; 2]);
        let mut out = None;
        for i in 0..=20 {
            out = w.step(DT, Kind::Handlebar, bar(0.1 * i as f32 / 20.0), [true; 2]);
        }
        let want = (0.2f32 / 0.7).atan() / 30f32.to_radians();
        assert!((out.unwrap() - want).abs() < 0.01, "{out:?} {want}");
    }
}
