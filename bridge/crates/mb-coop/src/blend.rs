//! Os valores que vão com o movimento de alguém: de um inimigo ou aliado, os que escolhem a mistura (para onde ele anda, quanto vira, de onde
//! veio o golpe que levou); de uma pessoa, o que o jogo dela põe por cima da animação. Só o jogo sabe o que cada um é; a sala os leva na ordem
//! em que vêm.
//!
//! Na rede, cada um vai em milésimos. O que não se sabe não vai.

use mb_shim::v1::CoopBlend;

/// Quantos valores cabem, e o maior: vêm de outro computador.
const MOST: usize = 24;
const LARGEST: f32 = 400.0;
/// Quanto um valor muda para contar como notícia.
const DRIFT: f32 = 0.01;
const KEEP: usize = 24;

/// `None` = nada que se saiba.
pub(crate) fn pack(all: &[f32]) -> Option<CoopBlend> {
    let known = |i: usize| all.get(i).filter(|v| v.abs() <= LARGEST);
    let v: [Option<i32>; MOST] = std::array::from_fn(|i| Some((known(i)? * 1000.0).round() as i32));
    let [
        v0,
        v1,
        v2,
        v3,
        v4,
        v5,
        v6,
        v7,
        v8,
        v9,
        v10,
        v11,
        v12,
        v13,
        v14,
        v15,
        v16,
        v17,
        v18,
        v19,
        v20,
        v21,
        v22,
        v23,
    ] = v;
    v.iter().any(Option::is_some).then_some(CoopBlend {
        v0,
        v1,
        v2,
        v3,
        v4,
        v5,
        v6,
        v7,
        v8,
        v9,
        v10,
        v11,
        v12,
        v13,
        v14,
        v15,
        v16,
        v17,
        v18,
        v19,
        v20,
        v21,
        v22,
        v23,
    })
}

/// O que falta, e o que não faz sentido, vem como NaN.
pub(crate) fn unpack(sent: &CoopBlend) -> Vec<f32> {
    let CoopBlend {
        v0,
        v1,
        v2,
        v3,
        v4,
        v5,
        v6,
        v7,
        v8,
        v9,
        v10,
        v11,
        v12,
        v13,
        v14,
        v15,
        v16,
        v17,
        v18,
        v19,
        v20,
        v21,
        v22,
        v23,
    } = *sent;
    let all = [
        v0, v1, v2, v3, v4, v5, v6, v7, v8, v9, v10, v11, v12, v13, v14, v15, v16, v17, v18, v19,
        v20, v21, v22, v23,
    ];
    let last = all.iter().rposition(Option::is_some);
    let value = |v: &Option<i32>| v.map(|v| v as f32 / 1000.0).filter(|v| v.abs() <= LARGEST);
    let all = all.iter().take(last.map_or(0, |i| i + 1));
    all.map(|v| value(v).unwrap_or(f32::NAN)).collect()
}

/// Mudou o bastante para ser dito já?
pub(crate) fn moved(before: &[f32], now: &[f32]) -> bool {
    let differ = |(a, b): (&f32, &f32)| a.is_nan() != b.is_nan() || (a - b).abs() > DRIFT;
    before.len() != now.len() || before.iter().zip(now).any(differ)
}

/// De quem copia: o que se ouviu, com a hora de quem mandou.
#[derive(Default)]
pub(crate) struct Heard(Vec<(i64, Vec<f32>)>);

impl Heard {
    /// Nem toda pose os traz: valem os últimos.
    pub fn push(&mut self, ms: i64, sent: Option<&CoopBlend>) {
        let old = self.0.last().is_some_and(|(last, _)| *last >= ms);
        let values = sent.map(unpack).unwrap_or_default();
        if old || values.is_empty() {
            return;
        }
        self.0.push((ms, values));
        let old = self.0.len().saturating_sub(KEEP);
        self.0.drain(..old);
    }

    pub fn clear(&mut self) {
        self.0.clear();
    }

    /// Os que valiam neste instante de quem mandou.
    pub fn at(&self, when: f64) -> Option<Vec<f32>> {
        let next = self.0.partition_point(|(ms, _)| *ms as f64 <= when);
        Some(self.0.get(next.checked_sub(1)?)?.1.clone())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_values_cross_and_the_unknown_ones_stay_home() {
        let back = unpack(&pack(&[0.5, f32::NAN, -170.25, 9.0e9, 2.0]).unwrap());
        assert_eq!((back[0], back[2], back[4]), (0.5, -170.25, 2.0));
        assert!(back.len() == 5 && back[1].is_nan() && back[3].is_nan());
        assert!(pack(&[]).is_none() && pack(&[f32::NAN]).is_none());
        // Mais do que cabe não derruba os primeiros.
        assert_eq!(unpack(&pack(&[1.0; 40]).unwrap()), [1.0; MOST]);
    }

    #[test]
    fn what_comes_from_the_wire_never_explodes() {
        let wild = CoopBlend {
            v0: Some(i32::MIN),
            v1: Some(i32::MAX),
            v2: Some(300),
            ..CoopBlend::default()
        };
        let back = unpack(&wild);
        assert!(back[0].is_nan() && back[1].is_nan() && back[2] == 0.3);
        assert!(unpack(&CoopBlend::default()).is_empty());
    }

    #[test]
    fn a_pose_without_them_keeps_the_last_and_each_has_its_time() {
        let mut heard = Heard::default();
        heard.push(100, pack(&[0.2]).as_ref());
        heard.push(120, None);
        heard.push(140, pack(&[0.4]).as_ref());
        assert_eq!(heard.at(90.0), None);
        assert_eq!(heard.at(130.0), Some(vec![0.2]));
        assert_eq!(heard.at(900.0), Some(vec![0.4]));
        assert!(!moved(&[0.2, f32::NAN], &[0.205, f32::NAN]) && moved(&[0.2], &[0.3]));
    }
}
