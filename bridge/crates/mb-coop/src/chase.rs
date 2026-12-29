//! O corpo de um amigo que anda pelo jogo atrás dele ([`crate::Rules::guided`] falso): na mesma velocidade, disparada incluída, um pouco à
//! frente do que chegou, e trazido aos poucos quando sobra diferença. Um salto inteiro é só para teleporte, queda ou corpo preso.

use mb_coop_pose::Pose;

use crate::spot::flat;
use crate::{Someone, Way};

/// Altura no eixo Y.
const UP: usize = 1;
/// O que se olha adiante: o corpo leva este tempo para obedecer.
const AHEAD_S: f32 = 0.15;
/// Daqui em diante o amigo está andando; e daqui em diante, correndo: a cópia vai com toda a força.
const MOVING: f32 = 0.4;
const RUN: f32 = 2.5;
/// Disparada: a partir de quanto começa e abaixo de quanto acaba.
const SPRINT: f32 = 4.8;
const SPRINT_END: f32 = 4.3;
/// Ficou para trás de quem corre: dispara até alcançar.
const BEHIND_M: f32 = 1.2;
const CAUGHT_M: f32 = 0.3;
/// Parado, só sai do lugar a partir desta distância, e então vai até bem perto.
const LEAVE_M: f32 = 0.5;
const THERE_M: f32 = 0.2;
const RUSH_M: f32 = 2.0;
/// Até aqui, andar resolve. O que passar disto some aos poucos: por segundo, este tanto da sobra, e nunca mais depressa que isto.
const SLACK_M: f32 = 0.3;
const PULL: f32 = 4.0;
const PULL_MOST: f32 = 2.5;
/// Bem longe, mais depressa, até este limite.
const FAR_M: f32 = 1.0;
const PULL_FAR: f32 = 8.0;
/// O desvio do rumo do amigo para os lados: de perto, e por metro além de [`FAR_M`]. E o quanto à frente se mira.
const ASIDE: f32 = 0.1;
const ASIDE_FAR: f32 = 2.0;
const AHEAD_M: f32 = 1.0;
/// O lugar do amigo mudou isto de uma vez, além do que ele anda: foi levado.
const LEAP_M: f32 = 3.0;
const FASTEST: f32 = 15.0;
const JUMP_M: f32 = 1.5;
const BORN_M: f32 = 5.0;
/// Outro andar, por este tempo: caiu, ou subiu num elevador.
const HEIGHT_M: f32 = 2.5;
const HEIGHT_MS: i64 = 400;
/// Longe, e sem chegar mais perto por este tempo: preso.
const STUCK_M: f32 = 2.0;
const STUCK_MS: i64 = 1_500;
const CLOSER_M: f32 = 0.2;
/// Longe demais para vir andando.
const LOST_M: f32 = 12.0;

/// Por que o corpo foi levado de uma vez.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Why {
    /// O amigo foi levado, ou acabou de aparecer.
    Leap,
    Height,
    Stuck,
    Lost,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Move {
    Jump(Why),
    /// O rumo, e o quanto somar ao lugar dele agora.
    Go(Way, [f32; 3]),
}

#[derive(Default)]
pub struct Chase {
    last: Option<(i64, [f32; 3])>,
    /// Um salto do amigo que o corpo daqui ainda não deu.
    owed: bool,
    high_ms: Option<i64>,
    /// O mais perto que chegou, e quando.
    best: Option<(i64, f32)>,
    sprint: bool,
    walking: bool,
}

impl Chase {
    /// `yaw` = para onde olhar parado.
    pub fn step(&mut self, who: &Someone, goal: &Pose, yaw: f32, now: i64) -> Move {
        let before = self.last.replace((now, goal.at));
        let seconds = before.map_or(0.0, |(then, _)| (now - then) as f32 / 1000.0);
        let off = flat(goal.at, who.at);
        let high = (goal.at[UP] - who.at[UP]).abs() > HEIGHT_M;
        // O corpo nasce onde o amigo está: na primeira vez, só se já nasceu longe.
        self.owed |= before.map_or(off > BORN_M || high, |(_, at)| {
            apart(at, goal.at) > LEAP_M + FASTEST * seconds.clamp(0.0, 1.0)
        });
        if self.owed && off <= JUMP_M && !high {
            self.owed = false;
        }
        if let Some(why) = self.far(off, high, now) {
            return Move::Jump(why);
        }
        let v = [goal.velocity[0], goal.velocity[2]];
        let speed = v[0].hypot(v[1]);
        let lead = [
            goal.at[0] + v[0] * AHEAD_S - who.at[0],
            goal.at[2] + v[1] * AHEAD_S - who.at[2],
        ];
        let left = lead[0].hypot(lead[1]);
        let moving = speed > MOVING;
        let behind = if moving {
            (lead[0] * v[0] + lead[1] * v[1]) / speed
        } else {
            left
        };
        let limit = if self.sprint { SPRINT_END } else { SPRINT };
        let late = if self.sprint { CAUGHT_M } else { BEHIND_M };
        self.sprint = speed > limit || speed > RUN && behind > late;
        self.walking = !moving && left > if self.walking { THERE_M } else { LEAVE_M };
        let (toward, pace) = if moving {
            // O rumo dele. Para os lados quase não se vira: um rolamento sai para onde o corpo olha, e a sobra é da correção aos poucos.
            // Longe, vai direto até ele.
            let toward = [v[0] / speed, v[1] / speed];
            let aside = lead[1] * toward[0] - lead[0] * toward[1];
            let most = ASIDE + (left - FAR_M).max(0.0) * ASIDE_FAR;
            let ahead = behind.max(AHEAD_M);
            let aside = (aside / ahead).clamp(-most, most);
            let to = [toward[0] - toward[1] * aside, toward[1] + toward[0] * aside];
            let pace = (speed / RUN + (behind - THERE_M).max(0.0)).clamp(0.4, 1.0);
            (to, pace)
        } else if self.walking {
            (lead, (left / RUSH_M).clamp(0.4, 1.0))
        } else {
            (lead, 0.0)
        };
        let long = toward[0].hypot(toward[1]).max(1e-3);
        let ahead = toward.map(|t| t / long * pace);
        let way = Way {
            ahead,
            yaw: if pace > 0.0 {
                (-ahead[0]).atan2(ahead[1]).to_degrees()
            } else {
                yaw
            },
            sprint: self.sprint && pace > 0.0,
        };
        // Quem está parado e já chegou não é mexido: tremeria.
        let over = if moving || self.walking {
            (left - SLACK_M).max(0.0)
        } else {
            0.0
        };
        let most = (PULL_MOST + (over - FAR_M).max(0.0) * PULL).min(PULL_FAR);
        let by = (over * PULL).min(most) * seconds.clamp(0.0, 0.1);
        let k = (by / left.max(1e-3)).min(1.0);
        Move::Go(way, [lead[0] * k, 0.0, lead[1] * k])
    }

    fn far(&mut self, off: f32, high: bool, now: i64) -> Option<Why> {
        let since = high.then(|| *self.high_ms.get_or_insert(now));
        self.high_ms = since;
        let (then, best) = *self.best.get_or_insert((now, off));
        if off <= STUCK_M || off < best - CLOSER_M {
            self.best = Some((now, off));
        }
        if self.owed {
            Some(Why::Leap)
        } else if since.is_some_and(|t| now - t >= HEIGHT_MS) {
            Some(Why::Height)
        } else if off > LOST_M {
            Some(Why::Lost)
        } else if off > STUCK_M && now - then >= STUCK_MS {
            Some(Why::Stuck)
        } else {
            None
        }
    }

    /// Foi levado agora: a conta de quem está preso recomeça.
    pub fn jumped(&mut self) {
        (self.high_ms, self.best) = (None, None);
    }
}

fn apart(a: [f32; 3], b: [f32; 3]) -> f32 {
    flat(a, b).max((a[UP] - b[UP]).abs())
}
