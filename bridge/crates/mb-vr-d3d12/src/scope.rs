//! A luneta: dentro do vidro, a imagem do olho aparece ampliada em volta do ponto mirado. O resto da vista fica como está,
//! porque um zoom na vista inteira enjoa.

use std::collections::VecDeque;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use mb_vr::math::{Pose, Vec3};

use crate::aim::seen_from;
use crate::painter::Over;

/// Uma luneta, no espaço da sessão, em metros.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Scope {
    /// O meio do vidro, metade da largura dele, e a altura pela largura (1 = redondo).
    pub glass: Vec3,
    pub radius: f32,
    pub flat: f32,
    /// Quanto os lados descem em relação ao meio, em metades da altura. 0 = uma elipse; mais que isso, a forma de óculos.
    pub bend: f32,
    /// Onde o tiro chega, e um ponto bem longe na mesma linha: é por ele que se sabe se o olho está atrás da luneta.
    pub target: Vec3,
    pub far: Vec3,
    pub zoom: f32,
}

/// A luneta de quando a imagem foi feita. Roda na thread de VR: rápido e sem espera.
pub type ImageScope = Arc<dyn Fn(Instant) -> Option<Scope> + Send + Sync>;

/// Uma imagem usa a luneta do quadro dela, com esta folga.
const NEAR_ENOUGH: Duration = Duration::from_millis(40);
const KEPT: usize = 32;

/// Onde o tiro cai, no espaço da sessão, quando a imagem foi feita: um ponto vermelho em cada olho, na distância certa. Com a luneta no
/// olho, vale a marca dela. Roda na thread de VR: rápido e sem espera.
pub type ImageSpot = Arc<dyn Fn(Instant) -> Option<Vec3> + Send + Sync>;

/// As lunetas dos últimos quadros.
pub type Scopes = Recent<Scope>;
/// Onde o tiro caía nos últimos quadros.
pub type Spots = Recent<Vec3>;

/// O que valia em cada um dos últimos quadros, o mais novo primeiro.
pub struct Recent<T>(Mutex<VecDeque<(Instant, T)>>);

impl<T: Copy> Default for Recent<T> {
    fn default() -> Self {
        Self::new()
    }
}

impl<T: Copy> Recent<T> {
    pub const fn new() -> Self {
        Self(Mutex::new(VecDeque::new()))
    }

    fn all(&self) -> MutexGuard<'_, VecDeque<(Instant, T)>> {
        self.0.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// `at`: quando a cabeça deste quadro foi lida.
    pub fn push(&self, at: Instant, value: T) {
        let mut all = self.all();
        all.truncate(KEPT - 1);
        all.push_front((at, value));
    }

    pub fn clear(&self) {
        self.all().clear();
    }

    pub fn newest(&self) -> Option<(Instant, T)> {
        self.all().front().copied()
    }

    /// O de quando a imagem foi feita.
    pub fn of_image(&self, at: Instant) -> Option<T> {
        let away = |t: Instant| t.max(at) - t.min(at);
        let all = self.all();
        let (t, value) = all.iter().min_by_key(|(t, _)| away(*t))?;
        (away(*t) <= NEAR_ENOUGH).then_some(*value)
    }
}

/// Até onde, do meio (0) para a beira do vidro (1), a imagem se amplia em volta do próprio ponto mirado. Com ele mais longe, vale
/// o lugar mais próximo: mais perto da beira, a parte ampliada sairia do vidro.
const INNER: f32 = 0.8;
/// A marca do tiro some aos poucos entre estes lugares.
const MARK: [f32; 2] = [0.8, 0.95];
/// E a ampliação, entre estes: só o olho atrás da luneta vê por ela.
const BEHIND: [f32; 2] = [1.3, 1.8];

/// Metade da largura do ponto, em tangentes: o mesmo tamanho a qualquer distância, para se achar o alvo de longe.
const SPOT: f32 = 0.0035;

/// O ponto visto pelo olho em `eye`. `None` = atrás dele.
pub(crate) fn spot(eye: Pose, at: Vec3) -> Option<Over> {
    let [x, y] = seen_from(eye, at)?;
    Some(Over {
        glass: [0.0, 0.0, SPOT, 0.0],
        aimed: [x, y, 0.0],
        dot: 1.0,
        ..Default::default()
    })
}

fn fade([full, none]: [f32; 2], at: f32) -> f32 {
    ((none - at) / (none - full)).clamp(0.0, 1.0)
}

impl Scope {
    pub fn moved(self, to: impl Fn(Pose) -> Pose) -> Self {
        let at = |p: Vec3| to(Pose::new(p, Default::default())).position;
        Self {
            glass: at(self.glass),
            target: at(self.target),
            far: at(self.far),
            ..self
        }
    }

    /// Quanto um ponto está do meio (0) para a beira do vidro (1). `v` já sem a descida dos lados.
    fn reach(&self, u: f32, v: f32) -> f32 {
        if self.bend > 0.0 {
            (u.powi(4) + v.powi(4)).sqrt().sqrt()
        } else {
            u.hypot(v)
        }
    }

    /// O que o pintor precisa para o olho em `eye`. `None` = ele não vê pela luneta.
    pub(crate) fn seen_by(&self, eye: Pose) -> Option<Over> {
        let valid = |v: f32| v.is_finite() && v > 0.0;
        if !(valid(self.zoom - 1.0) && valid(self.radius) && valid(self.flat)) {
            return None;
        }
        let [x, y] = seen_from(eye, self.glass)?;
        let [a, b] = seen_from(eye, self.target)?;
        let away = -eye.inverse().transform_point(self.glass).z;
        let radius = self.radius / away;
        let u = (a - x) / radius;
        let v = (b - y) / (radius * self.flat) + self.bend * u * u;
        let reach = self.reach(u, v);
        // Sem isto, alguém passando perto do cano apagaria o zoom.
        let [c, d] = seen_from(eye, self.far)?;
        let clear = fade(
            BEHIND,
            self.reach((c - x) / radius, (d - y) / (radius * self.flat)),
        );
        if clear.is_nan() || clear <= 0.0 {
            return None;
        }
        let back = (INNER / reach.max(1e-6)).min(1.0);
        let (u, v) = (u * back, v * back);
        let still = [
            x + u * radius,
            y + (v - self.bend * u * u) * radius * self.flat,
        ];
        Some(Over {
            glass: [x, y, radius, self.zoom],
            aimed: [still[0], still[1], clear],
            flat: self.flat,
            bend: self.bend,
            dot: fade(MARK, reach),
            ..Default::default()
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn scope() -> Scope {
        Scope {
            glass: Vec3::new(0.032, 0.0, -0.2),
            radius: 0.02,
            flat: 1.0,
            bend: 0.0,
            target: Vec3::new(0.032, 0.0, -50.0),
            far: Vec3::new(0.032, 0.0, -200.0),
            zoom: 2.0,
        }
    }

    fn eye(x: f32) -> Pose {
        Pose::new(Vec3::new(x, 0.0, 0.0), Default::default())
    }

    #[test]
    fn so_o_olho_atras_do_vidro_ve_ampliado() {
        let over = scope().seen_by(eye(0.032)).unwrap();
        assert!((over.glass[2] - 0.1).abs() < 1e-5 && over.glass[3] == 2.0);
        assert_eq!((over.aimed, over.dot), ([0.0, 0.0, 1.0], 1.0));
        assert!(scope().seen_by(eye(-0.032)).is_none());
        // Saindo de trás do vidro, some primeiro a marca e depois a ampliação.
        let seen = |x: f32| scope().seen_by(eye(0.032 + x)).map(|o| (o.dot, o.aimed[2]));
        assert_eq!(seen(0.01), Some((1.0, 1.0)));
        assert_eq!(seen(0.022), Some((0.0, 1.0)));
        assert!(seen(0.03).is_some_and(|(_, clear)| clear > 0.0 && clear < 1.0));
        assert_eq!(seen(0.04), None);
    }

    #[test]
    fn alvo_perto_nao_apaga_o_zoom() {
        // A arma fica 19 cm abaixo do olho: a poucos metros, o tiro sai do vidro.
        let low = Scope {
            glass: Vec3::new(0.0, 0.0, -0.289),
            radius: 0.0315,
            flat: 0.45,
            bend: 0.66,
            target: Vec3::new(0.0, -0.19, -1.5),
            far: Vec3::new(0.0, -0.19, -200.0),
            ..scope()
        };
        let over = low.seen_by(eye(0.0)).unwrap();
        assert_eq!((over.aimed[2], over.dot), (1.0, 0.0));
        // O ponto parado continua dentro do vidro.
        assert!(over.aimed[1] < 0.0 && over.aimed[1] > -over.glass[2] * low.flat);
        let far = Scope {
            target: Vec3::new(0.0, -0.19, -30.0),
            ..low
        };
        let over = far.seen_by(eye(0.0)).unwrap();
        assert!((over.aimed[1] + 0.19 / 30.0).abs() < 1e-5 && over.dot == 1.0);
    }

    #[test]
    fn a_imagem_usa_a_luneta_do_quadro_dela() {
        let t = Instant::now();
        let ms = Duration::from_millis;
        let all = Scopes::new();
        for (at, zoom) in [(16, 2.0), (32, 3.0)] {
            all.push(t + ms(at), Scope { zoom, ..scope() });
        }
        assert_eq!(all.of_image(t + ms(18)).map(|s| s.zoom), Some(2.0));
        assert_eq!(all.of_image(t + ms(200)), None);
        (0..100).for_each(|i| all.push(t + ms(i), scope()));
        assert_eq!(all.all().len(), KEPT);
    }

    #[test]
    fn sem_zoom_ou_com_lixo_nada_muda() {
        for zoom in [1.0, 0.0, f32::NAN, f32::INFINITY] {
            assert!(Scope { zoom, ..scope() }.seen_by(eye(0.032)).is_none());
        }
        for radius in [0.0, f32::NAN] {
            assert!(Scope { radius, ..scope() }.seen_by(eye(0.032)).is_none());
        }
        for target in [Vec3::new(0.0, 0.0, 5.0), Vec3::new(f32::NAN, 0.0, -5.0)] {
            assert!(Scope { target, ..scope() }.seen_by(eye(0.032)).is_none());
        }
    }

    #[test]
    fn a_spot_is_where_each_eye_sees_the_point() {
        let at = Vec3::new(0.0, 0.5, -4.0);
        let [left, right] = [-0.032, 0.032].map(|x| spot(eye(x), at).unwrap());
        assert!((left.aimed[0] - 0.008).abs() < 1e-5 && (right.aimed[0] + 0.008).abs() < 1e-5);
        assert!((left.aimed[1] - 0.125).abs() < 1e-5 && left.dot == 1.0);
        assert_eq!(left.glass[3], 0.0, "não amplia nada");
        assert!(spot(eye(0.0), Vec3::new(0.0, 0.0, 1.0)).is_none(), "atrás");
    }
}
