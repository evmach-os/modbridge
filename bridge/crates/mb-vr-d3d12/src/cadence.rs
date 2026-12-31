//! O ritmo dos quadros novos do jogo, medido no `Present` dele: quantos ficam abaixo da meta, o percentil 99,9 e o pior.
//!
//! Os quadros gerados pelo ModBridge não passam por aqui: nascem na thread de VR. O ritmo do headset também não conta, e por isso um
//! quadro do jogo que o headset não chegou a mostrar é medido do mesmo jeito.

use std::time::{Duration, Instant};

use mb_measure::Tail;
use mb_measure::tail::GOAL;
use mb_vr::Eye;

use crate::config::StereoMode;
use crate::stereo::Shot;

/// Mais que isto sem quadro novo é uma tela carregando, e não o andamento do jogo.
const LOADING: Duration = Duration::from_secs(1);
/// Um minuto a 120 por segundo, para não alocar no `Present`.
const ROOM: usize = 7200;

/// Que imagens o jogo faz, e de que tamanho.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
struct Kind {
    /// `None` = uma tela, sem a cabeça.
    world: Option<StereoMode>,
    size: (u32, u32),
}

/// Os quadros do jogo, à medida que chegam ao `Present`.
#[derive(Default)]
pub(crate) struct Cadence {
    /// O último quadro inteiro.
    last: Option<(Instant, Kind)>,
    /// Com uma imagem por olho: de que olho era a última, se ela fechou um par, e que tipo de imagem era.
    half: Option<(Option<Eye>, bool, Kind)>,
    all: Vec<(Kind, Vec<f32>)>,
}

impl Cadence {
    /// O jogo vai mostrar uma imagem. `head`: ela segue a cabeça, mesmo sem dizer como foi feita.
    pub fn image(&mut self, now: Instant, shot: Option<Shot>, head: bool, size: (u32, u32)) {
        let world = match shot {
            Some(Shot::Half { .. } | Shot::Both { .. }) => Some(StereoMode::Full),
            Some(Shot::One { .. }) => Some(StereoMode::Depth),
            Some(Shot::Same { .. }) => Some(StereoMode::Mono),
            None => head.then_some(StereoMode::Mono),
        };
        let kind = Kind { world, size };
        let Some(Shot::Half { eye, .. }) = shot else {
            self.half = None;
            return self.whole(now, kind);
        };
        // Os olhos se revezam. Duas do mesmo olho seguidas: uma se perdeu, e o par começa de novo.
        let second = (self.half).is_some_and(|(last, second, _)| !second && last != Some(eye));
        self.half = Some((Some(eye), second, kind));
        if second {
            self.whole(now, kind);
        }
    }

    /// Uma imagem passou sem que desse para perguntar como foi feita: é como a de antes.
    pub fn unseen(&mut self, now: Instant) {
        if let Some((_, second, kind)) = self.half {
            self.half = Some((None, !second, kind));
            if !second {
                self.whole(now, kind);
            }
        } else if let Some((_, kind)) = self.last {
            self.whole(now, kind);
        }
    }

    /// Daqui até a próxima imagem o tempo não é de um quadro.
    pub fn pause(&mut self) {
        (self.last, self.half) = (None, None);
    }

    fn whole(&mut self, now: Instant, kind: Kind) {
        let before = self.last.replace((now, kind));
        let wait = before
            .filter(|(_, k)| *k == kind)
            .map(|(at, _)| now.saturating_duration_since(at));
        let Some(wait) = wait.filter(|w| *w < LOADING) else {
            return;
        };
        let at = self.all.iter().position(|(k, _)| *k == kind);
        let at = at.unwrap_or_else(|| {
            self.all.push((kind, Vec::with_capacity(ROOM)));
            self.all.len() - 1
        });
        self.all[at].1.push(wait.as_secs_f32());
    }

    /// Tudo desde a última vez.
    pub fn take(&mut self) -> Vec<Measured> {
        let all = std::mem::take(&mut self.all).into_iter();
        all.map(|(kind, waits)| Measured { kind, waits }).collect()
    }
}

/// Os quadros de um tipo de imagem.
pub(crate) struct Measured {
    kind: Kind,
    waits: Vec<f32>,
}

/// A linha do registro: fala do tipo de imagem do mundo que teve mais quadros, e só sem nenhum, de uma tela.
pub(crate) fn line(mut all: Vec<Measured>, frames: &str, theirs: bool) -> Option<String> {
    let frames_of = |m: &Measured| (m.kind.world.is_some(), m.waits.len());
    let best = (0..all.len()).max_by_key(|i| frames_of(&all[*i]))?;
    let mut best = all.swap_remove(best);
    let tail = Tail::of(&mut best.waits)?;
    let (w, h) = best.kind.size;
    let what = best.kind.world.map_or("tela", StereoMode::name);
    let mut line = format!(
        "medida: modo {what}, imagem em {w}x{h}, geração {frames}: {} quadros novos do jogo, 99,9% em até {:.1} ms, {:.2}% abaixo de {} ms ({} não ficaram), o pior com {:.1} ms",
        tail.count,
        tail.p999,
        tail.under_percent(),
        GOAL.as_millis(),
        tail.over,
        tail.worst,
    );
    line += match (tail.is_enough(), tail.is_met()) {
        (false, _) => "; poucos quadros para o 99,9% ter sentido",
        (_, true) => "; meta cumprida",
        (_, false) => "; abaixo da meta",
    };
    if theirs {
        line += "; os que o próprio jogo gera estão na conta";
    }
    let others: Vec<_> = (all.iter())
        .map(|m| {
            let (w, h) = m.kind.size;
            let what = m.kind.world.map_or("tela", StereoMode::name);
            format!("{} de {what} em {w}x{h}", m.waits.len())
        })
        .collect();
    if !others.is_empty() {
        line += &format!("; fora da conta: {}", others.join(", "));
    }
    Some(line)
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::View;
    use mb_vr::math::{Fov, Pose};

    const EYE: (u32, u32) = (2064, 2208);

    fn view() -> View {
        let fov = Fov {
            left: -0.8,
            right: 0.8,
            up: 0.8,
            down: -0.8,
        };
        View {
            pose: Pose::IDENTITY,
            fov,
        }
    }

    fn half(pair: u64, eye: Eye) -> Option<Shot> {
        let view = view();
        Some(Shot::Half { pair, eye, view })
    }

    fn mono() -> Option<Shot> {
        Some(Shot::Same { views: [view(); 2] })
    }

    fn waits(c: &mut Cadence) -> Vec<Vec<u32>> {
        let ms = |w: &f32| (w * 1e3).round() as u32;
        let all = c.take().into_iter();
        all.map(|m| m.waits.iter().map(ms).collect()).collect()
    }

    #[test]
    fn a_pair_is_one_frame_even_when_an_eye_goes_unseen() {
        let start = Instant::now();
        let at = |ms| start + Duration::from_millis(ms);
        let mut c = Cadence::default();
        for i in 0..4 {
            c.image(at(i * 18), half(i, Eye::Left), true, EYE);
            c.image(at(i * 18 + 8), half(i, Eye::Right), true, EYE);
        }
        assert_eq!(waits(&mut c), [[18, 18, 18]]);
        // Falta o segundo olho de um par, e depois o primeiro de outro.
        c.image(at(72), half(4, Eye::Left), true, EYE);
        c.unseen(at(80));
        c.unseen(at(90));
        c.image(at(98), half(5, Eye::Right), true, EYE);
        c.image(at(108), half(6, Eye::Left), true, EYE);
        c.image(at(116), half(6, Eye::Right), true, EYE);
        assert_eq!(waits(&mut c), [[18, 18, 18]]);
        // Uma imagem que nunca foi mostrada: o par seguinte se acerta sozinho.
        c.image(at(126), half(7, Eye::Left), true, EYE);
        c.image(at(144), half(8, Eye::Left), true, EYE);
        c.image(at(152), half(8, Eye::Right), true, EYE);
        assert_eq!(waits(&mut c), [[36]]);
    }

    #[test]
    fn each_kind_of_image_has_its_own_count() {
        let start = Instant::now();
        let at = |ms| start + Duration::from_millis(ms);
        let mut c = Cadence::default();
        for i in 0..5 {
            c.image(at(i * 10), mono(), true, EYE);
        }
        c.unseen(at(50));
        // Um menu, de outro tamanho; depois um carregamento e uma pausa: nenhum deles é um quadro.
        c.image(at(90), None, false, (1920, 1080));
        c.image(at(106), None, false, (1920, 1080));
        c.image(at(3000), mono(), true, EYE);
        c.image(at(5000), mono(), true, EYE);
        c.pause();
        c.image(at(5100), mono(), true, EYE);
        c.image(at(5112), mono(), true, EYE);
        let all = c.take();
        let line = line(all, "off", false).unwrap();
        assert!(
            line.starts_with(
                "medida: modo mono, imagem em 2064x2208, geração off: 6 quadros novos"
            ),
            "{line}"
        );
        assert!(line.contains("100.00% abaixo de 20 ms (0 não ficaram), o pior com 12.0 ms"));
        assert!(line.contains("poucos quadros"));
        assert!(line.ends_with("fora da conta: 1 de tela em 1920x1080"));
        assert!(waits(&mut c).is_empty());
        assert!(super::line(Vec::new(), "off", false).is_none());
    }

    #[test]
    fn the_share_never_rounds_up_to_the_goal() {
        let kind = Kind {
            world: Some(StereoMode::Full),
            size: EYE,
        };
        let mut waits = vec![0.01; 29_999];
        waits.push(0.02);
        let line = line(vec![Measured { kind, waits }], "nvidia", true).unwrap();
        assert!(line.contains("99.99% abaixo"), "{line}");
        assert!(line.contains("meta cumprida; os que o próprio jogo gera"));
    }
}
