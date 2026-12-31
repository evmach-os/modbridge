//! O corpo de outra pessoa em cima dos olhos de quem joga.
//!
//! No co-op os corpos se atravessam, e quem acompanha também encosta. Por dentro, a roupa dele cobre um olho e não o outro. Enquanto a
//! cabeça está dentro do corpo, ele não se desenha. Decide-se uma vez por imagem, pelo meio dos olhos: vale igual para os dois.

use mb_vr::math::Vec3;

/// A distância até o eixo do corpo, dos pés à cabeça, em metros: some mais perto que a primeira e volta mais longe que a segunda, para não
/// piscar no limite. O ombro fica a uns 25 cm, e a aba de um boné, a 20.
const GONE: f32 = 0.38;
const BACK: f32 = 0.48;

/// Um corpo. `Default` = à vista.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Inside {
    gone: bool,
    /// Dos olhos ao eixo do corpo, na última imagem.
    pub away: f32,
}

impl Inside {
    /// Uma vez por imagem. `eyes` = o meio dos olhos. Devolve se o corpo deve sumir.
    pub fn step(&mut self, eyes: Vec3, feet: Vec3, head: Vec3) -> bool {
        let limit = if self.gone { BACK } else { GONE };
        // Um lugar que não se sabe não esconde ninguém.
        self.away = from_axis(eyes, feet, head);
        self.gone = self.away < limit;
        self.gone
    }
}

/// De um ponto ao trecho entre os outros dois. Vale também com o corpo deitado.
fn from_axis(point: Vec3, from: Vec3, to: Vec3) -> f32 {
    let (way, there) = (to - from, point - from);
    let dot = |a: Vec3, b: Vec3| a.x * b.x + a.y * b.y + a.z * b.z;
    let long = dot(way, way);
    let part = if long > 1e-6 {
        (dot(there, way) / long).clamp(0.0, 1.0)
    } else {
        0.0
    };
    point.distance(from + way * part)
}

#[cfg(test)]
mod tests {
    use super::*;

    const FEET: Vec3 = Vec3::new(2.0, 0.0, 1.0);
    const HEAD: Vec3 = Vec3::new(2.0, 1.7, 1.0);

    #[test]
    fn who_stands_in_the_same_place_does_not_cover_the_eyes() {
        for aside in [0.0, 0.1, 0.25, 0.35] {
            let eyes = Vec3::new(2.0 + aside, 1.6, 1.0);
            assert!(Inside::default().step(eyes, FEET, HEAD), "{aside}");
        }
        // Ao lado, ou em cima de um telhado, ele continua à vista.
        assert!(!Inside::default().step(Vec3::new(2.6, 1.6, 1.0), FEET, HEAD));
        assert!(!Inside::default().step(Vec3::new(2.0, 4.0, 1.0), FEET, HEAD));
    }

    #[test]
    fn a_body_at_the_limit_does_not_blink() {
        let mut body = Inside::default();
        let mut changes = 0;
        let mut was = false;
        for i in 0..200 {
            let aside = 0.40 + 0.04 * (i as f32 * 0.7).sin();
            let gone = body.step(Vec3::new(2.0 + aside, 1.6, 1.0), FEET, HEAD);
            changes += u32::from(gone != was);
            was = gone;
        }
        assert!(changes <= 1, "{changes}");
        assert!(!body.step(Vec3::new(2.5, 1.6, 1.0), FEET, HEAD));
    }

    #[test]
    fn a_lying_body_and_an_unknown_place() {
        let head = Vec3::new(3.7, 0.1, 1.0);
        assert!(Inside::default().step(Vec3::new(3.0, 0.3, 1.0), FEET, head));
        let nowhere = Vec3::new(f32::NAN, 0.0, 0.0);
        assert!(!Inside::default().step(Vec3::new(2.0, 1.6, 1.0), nowhere, HEAD));
    }
}
