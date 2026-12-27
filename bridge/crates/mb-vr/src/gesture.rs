//! Peças genéricas para gestos: velocidade da mão, zonas perto do corpo e segurar para acionar.
//!
//! Nada aqui conhece um jogo. O adaptador diz onde ficam as zonas e o que cada gesto faz.
//! Tempo sempre em nanossegundos, no relógio de quem chama (no VR, o do OpenXR).

use std::collections::VecDeque;

use crate::math::{Pose, Quat, Vec3};

/// Velocidade da mão pelas últimas posições. Serve quando o runtime não informa a dele.
#[derive(Debug, Clone)]
pub struct VelocityTracker {
    amostras: VecDeque<(i64, Vec3)>,
    janela_ns: i64,
}

impl Default for VelocityTracker {
    fn default() -> Self {
        Self::new(50_000_000)
    }
}

impl VelocityTracker {
    /// Buraco no rastreamento maior que isto recomeça a medida: a mão "salta" ao voltar.
    const BURACO_NS: i64 = 100_000_000;

    pub fn new(window_ns: i64) -> Self {
        Self {
            amostras: VecDeque::new(),
            janela_ns: window_ns.max(1),
        }
    }

    pub fn push(&mut self, time_ns: i64, position: Vec3) {
        if !position.is_finite() {
            return;
        }
        if let Some(&(ultimo, _)) = self.amostras.back() {
            if time_ns == ultimo {
                return;
            }
            if time_ns < ultimo || time_ns - ultimo > Self::BURACO_NS {
                self.amostras.clear();
            }
        }
        self.amostras.push_back((time_ns, position));
        while self.amostras.len() > 2 && time_ns - self.amostras[0].0 > self.janela_ns {
            self.amostras.pop_front();
        }
    }

    pub fn reset(&mut self) {
        self.amostras.clear();
    }

    /// m/s, pela reta que melhor passa pelas amostras: um tremor isolado pesa pouco.
    pub fn velocity(&self) -> Vec3 {
        if self.amostras.len() < 2 {
            return Vec3::ZERO;
        }
        let t0 = self.amostras[0].0;
        let n = self.amostras.len() as f32;
        let t = |ns: i64| (ns - t0) as f32 * 1e-9;
        let tm = self.amostras.iter().map(|a| t(a.0)).sum::<f32>() / n;
        let pm = self.amostras.iter().fold(Vec3::ZERO, |s, a| s + a.1) * (1.0 / n);
        let (mut num, mut den) = (Vec3::ZERO, 0.0);
        for &(ns, p) in &self.amostras {
            let dt = t(ns) - tm;
            num = num + (p - pm) * dt;
            den += dt * dt;
        }
        if den > 0.0 {
            num * (1.0 / den)
        } else {
            Vec3::ZERO
        }
    }
}

/// Corpo estimado pela cabeça: mesma posição, só o giro horizontal. As zonas ficam presas nele,
/// para não subirem quando o usuário olha para baixo.
pub fn body_from_head(head: Pose) -> Pose {
    Pose::new(head.position, Quat::from_yaw(head.rotation.heading()))
}

/// Esfera com dois raios: entra pelo menor e só sai pelo maior, para não piscar na borda.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Zone {
    /// Escolhido por quem chama.
    pub id: u32,
    /// Centro no espaço do corpo ([`body_from_head`]).
    pub center: Vec3,
    pub enter_radius: f32,
    pub exit_radius: f32,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ZoneEvent {
    Entered(u32),
    Left(u32),
}

/// Em que zona uma mão está. Uma por vez: na sobreposição vale a que já estava ativa, e ao
/// entrar vale a mais próxima.
#[derive(Debug, Clone, Default)]
pub struct ZoneTracker {
    ativa: Option<u32>,
}

impl ZoneTracker {
    pub fn active(&self) -> Option<u32> {
        self.ativa
    }

    /// `hand`: mão no espaço do corpo; `None` sem rastreamento, que tira a mão da zona.
    pub fn update(&mut self, zones: &[Zone], hand: Option<Vec3>) -> Option<ZoneEvent> {
        if let Some(id) = self.ativa {
            let dentro = hand.is_some_and(|m| {
                zones.iter().any(|z| {
                    z.id == id && m.distance(z.center) <= z.exit_radius.max(z.enter_radius)
                })
            });
            if dentro {
                return None;
            }
            self.ativa = None;
            return Some(ZoneEvent::Left(id));
        }
        let mao = hand?;
        let nova = zones
            .iter()
            .map(|z| (z, mao.distance(z.center)))
            .filter(|(z, d)| *d <= z.enter_radius)
            .min_by(|a, b| a.1.total_cmp(&b.1))?
            .0
            .id;
        self.ativa = Some(nova);
        Some(ZoneEvent::Entered(nova))
    }
}

/// Transforma um eixo (gatilho, lateral) em botão, com histerese.
#[derive(Debug, Clone, Copy)]
pub struct AnalogButton {
    pub press_at: f32,
    pub release_at: f32,
    apertado: bool,
}

impl Default for AnalogButton {
    fn default() -> Self {
        Self::new(0.7, 0.5)
    }
}

impl AnalogButton {
    pub fn new(press_at: f32, release_at: f32) -> Self {
        Self {
            press_at,
            release_at: release_at.min(press_at),
            apertado: false,
        }
    }

    pub fn update(&mut self, value: f32) -> bool {
        self.apertado = if self.apertado {
            value > self.release_at
        } else {
            value >= self.press_at
        };
        self.apertado
    }

    pub fn is_pressed(&self) -> bool {
        self.apertado
    }
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum HoldEvent {
    /// Segurando; de 0 a 1. Bom para a vibração crescente.
    Progress(f32),
    /// Uma vez por aperto. Para repetir, é preciso soltar.
    Activated,
    /// Soltou antes da hora ou ficou bloqueado.
    Cancelled,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Fase {
    Solto,
    Contando(i64),
    /// Já acionou ou foi bloqueado: espera soltar.
    Gasto,
}

/// Segurar por um tempo para acionar.
#[derive(Debug, Clone)]
pub struct Hold {
    duracao_ns: i64,
    fase: Fase,
}

impl Default for Hold {
    /// 0,3 s.
    fn default() -> Self {
        Self::new(300_000_000)
    }
}

impl Hold {
    pub fn new(duration_ns: i64) -> Self {
        Self {
            duracao_ns: duration_ns.max(1),
            fase: Fase::Solto,
        }
    }

    /// `blocked`: o botão agora significa outra coisa (mão ocupada ou numa zona). Bloqueado no
    /// meio do aperto, o gesto só volta a valer depois de soltar.
    pub fn update(&mut self, now_ns: i64, pressed: bool, blocked: bool) -> Option<HoldEvent> {
        match (self.fase, pressed) {
            (Fase::Solto, false) => None,
            (Fase::Gasto, true) => None,
            (Fase::Gasto, false) => {
                self.fase = Fase::Solto;
                None
            }
            (Fase::Contando(_), false) => {
                self.fase = Fase::Solto;
                Some(HoldEvent::Cancelled)
            }
            (Fase::Contando(_), true) if blocked => {
                self.fase = Fase::Gasto;
                Some(HoldEvent::Cancelled)
            }
            (Fase::Solto, true) if blocked => {
                self.fase = Fase::Gasto;
                None
            }
            (Fase::Solto, true) => {
                self.fase = Fase::Contando(now_ns);
                Some(HoldEvent::Progress(0.0))
            }
            (Fase::Contando(inicio), true) => {
                let passou = now_ns - inicio;
                if passou >= self.duracao_ns {
                    self.fase = Fase::Gasto;
                    return Some(HoldEvent::Activated);
                }
                Some(HoldEvent::Progress(
                    (passou as f32 / self.duracao_ns as f32).clamp(0.0, 1.0),
                ))
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const MS: i64 = 1_000_000;

    #[test]
    fn velocidade_constante() {
        let mut v = VelocityTracker::default();
        for i in 0..20 {
            v.push(i * 8 * MS, Vec3::new(0.0, 1.0, -(i as f32) * 0.016));
        }
        assert!(
            v.velocity().distance(Vec3::new(0.0, 0.0, -2.0)) < 1e-2,
            "{:?}",
            v.velocity()
        );
    }

    #[test]
    fn velocidade_ignora_salto_depois_de_perder_a_mao() {
        let mut v = VelocityTracker::default();
        v.push(0, Vec3::ZERO);
        v.push(8 * MS, Vec3::ZERO);
        v.push(500 * MS, Vec3::new(1.0, 0.0, 0.0));
        assert_eq!(v.velocity(), Vec3::ZERO);
        // Tempo repetido ou que volta não divide por zero.
        v.push(500 * MS, Vec3::new(5.0, 0.0, 0.0));
        v.push(400 * MS, Vec3::new(5.0, 0.0, 0.0));
        v.push(408 * MS, Vec3::new(f32::NAN, 0.0, 0.0));
        assert_eq!(v.velocity(), Vec3::ZERO);
    }

    const ZONAS: [Zone; 2] = [
        Zone {
            id: 1,
            center: Vec3::new(0.2, -0.6, 0.0),
            enter_radius: 0.12,
            exit_radius: 0.18,
        },
        Zone {
            id: 2,
            center: Vec3::new(0.0, -0.6, 0.0),
            enter_radius: 0.12,
            exit_radius: 0.18,
        },
    ];

    #[test]
    fn zona_tem_histerese() {
        let mut t = ZoneTracker::default();
        let em = |x: f32| Some(Vec3::new(0.2 + x, -0.6, 0.0));
        assert_eq!(t.update(&ZONAS, em(0.15)), None);
        assert_eq!(t.update(&ZONAS, em(0.10)), Some(ZoneEvent::Entered(1)));
        assert_eq!(t.update(&ZONAS, em(0.15)), None);
        assert_eq!(t.active(), Some(1));
        assert_eq!(t.update(&ZONAS, em(0.20)), Some(ZoneEvent::Left(1)));
        assert_eq!(t.update(&ZONAS, em(0.15)), None);
    }

    #[test]
    fn zona_mais_proxima_ganha_e_a_ativa_segura() {
        let mut t = ZoneTracker::default();
        let em = |x: f32| Some(Vec3::new(x, -0.6, 0.0));
        assert_eq!(t.update(&ZONAS, em(0.11)), Some(ZoneEvent::Entered(1)));
        // Mais perto da outra, mas ainda dentro da saída da primeira.
        assert_eq!(t.update(&ZONAS, em(0.05)), None);
        assert_eq!(t.update(&ZONAS, None), Some(ZoneEvent::Left(1)));
        assert_eq!(t.update(&ZONAS, em(0.05)), Some(ZoneEvent::Entered(2)));
        // Zona retirada da lista também solta a mão.
        assert_eq!(t.update(&ZONAS[..1], em(0.0)), Some(ZoneEvent::Left(2)));
    }

    #[test]
    fn corpo_nao_segue_a_inclinacao_da_cabeca() {
        let cabeca = Pose::new(
            Vec3::new(1.0, 1.7, 0.0),
            Quat::from_yaw(0.9) * Quat::from_axis_angle(Vec3::RIGHT, -1.2),
        );
        let quadril = body_from_head(cabeca).transform_point(Vec3::new(0.2, -0.6, 0.0));
        assert!((quadril.y - 1.1).abs() < 1e-5);
    }

    #[test]
    fn segurar_aciona_uma_vez_aos_300_ms() {
        let mut h = Hold::default();
        assert_eq!(h.update(0, true, false), Some(HoldEvent::Progress(0.0)));
        assert_eq!(
            h.update(150 * MS, true, false),
            Some(HoldEvent::Progress(0.5))
        );
        assert!(matches!(
            h.update(299 * MS, true, false),
            Some(HoldEvent::Progress(_))
        ));
        assert_eq!(h.update(300 * MS, true, false), Some(HoldEvent::Activated));
        assert_eq!(h.update(900 * MS, true, false), None);
        assert_eq!(h.update(910 * MS, false, false), None);
        assert_eq!(
            h.update(920 * MS, true, false),
            Some(HoldEvent::Progress(0.0))
        );
    }

    #[test]
    fn soltar_antes_cancela() {
        let mut h = Hold::default();
        h.update(0, true, false);
        assert_eq!(h.update(200 * MS, false, false), Some(HoldEvent::Cancelled));
        h.update(250 * MS, true, false);
        assert!(matches!(
            h.update(400 * MS, true, false),
            Some(HoldEvent::Progress(_))
        ));
    }

    #[test]
    fn bloqueado_exige_soltar() {
        let mut h = Hold::default();
        assert_eq!(h.update(0, true, true), None);
        assert_eq!(h.update(500 * MS, true, false), None);
        h.update(510 * MS, false, false);
        h.update(520 * MS, true, false);
        assert_eq!(h.update(600 * MS, true, true), Some(HoldEvent::Cancelled));
        assert_eq!(h.update(1000 * MS, true, false), None);
    }

    #[test]
    fn eixo_vira_botao_sem_piscar() {
        let mut b = AnalogButton::default();
        let r: Vec<bool> = [0.6, 0.71, 0.65, 0.55, 0.5, 0.65]
            .into_iter()
            .map(|v| b.update(v))
            .collect();
        assert_eq!(r, [false, true, true, true, false, false]);
    }
}
