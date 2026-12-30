//! O registro dos quadros lentos: o que entra e como fica escrito. Quem grava o arquivo é o bridge, uma vez por minuto.
//!
//! De cada minuto entram os [`PER_MINUTE`] piores, e não os primeiros, e de cada dia no máximo [`PER_DAY`]. O que ficou de fora é contado:
//! há uma linha por minuto e por jogo, que não gasta essa conta. No fim de cada jogo, uma linha com a sessão inteira.

use std::collections::BTreeMap;

use crate::batch::{Batch, Scene};
use crate::ring::Frame;
use crate::tail::{SLOW, Tail};

pub const PER_MINUTE: usize = 10;
pub const PER_DAY: usize = 1000;
/// Um quadro deste tamanho é uma tela carregando ou o jogo parado, mesmo que ele não diga.
const PAUSE: f32 = 1.0;
/// Quanto de uma sessão guardar para o resumo dela: 9 horas a 60 por segundo, em 8 MB.
const LONGEST: usize = 2_000_000;

/// O começo do arquivo: ele se explica sozinho.
pub const HEAD: &str = "\
# Quadros lentos dos jogos com o ModBridge, num arquivo por dia. Tempos em ms; vazio = não medido. Nada é enviado.
# linha: sessao = o que abriu; quadro = um dos 10 piores do minuto entre os de 16 ms ou mais (até 1000 por dia); minuto e resumo = a conta de todos os quadros.
# situacao: jogo; fora = menu, carregamento ou cena parada; pausa = mais de 1 s; fundo = outra janela na frente. Minuto e resumo só contam os de jogo.
linha;hora;jogo;ms;processador_ms;placa_ms;conector_ms;trecho_mais_caro;largura;altura;vr;upscaler;quadros_gerados;situacao;quadros;de_16_ou_mais;de_20_ou_mais;abaixo_de_20_pct;um_pct_low;zero_um_pct_low;pior;fora_da_conta;detalhe
";
const COLUMNS: usize = 23;

/// O que se sabe de um jogo que abriu.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Who {
    pub game: String,
    /// Versões, processador, placa: uma frase só.
    pub detail: String,
}

struct Slow {
    at_ms: i64,
    game: String,
    frame: Frame,
    hook: String,
    scene: Scene,
    place: Place,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
enum Place {
    Game,
    Aside,
    Pause,
    Background,
}

impl Place {
    fn of(frame: &Frame, scene: &Scene) -> Self {
        if scene.background {
            Self::Background
        } else if frame.seconds() >= PAUSE {
            Self::Pause
        } else if frame.aside {
            Self::Aside
        } else {
            Self::Game
        }
    }

    fn name(self) -> &'static str {
        match self {
            Self::Game => "jogo",
            Self::Aside => "fora",
            Self::Pause => "pausa",
            Self::Background => "fundo",
        }
    }
}

/// Os quadros que são do andamento do jogo, em segundos: os mesmos que o registro conta.
pub fn in_play(batch: &Batch) -> impl Iterator<Item = &Frame> {
    let all = batch.frames.iter();
    all.filter(|f| Place::of(f, &batch.scene) == Place::Game)
}

#[derive(Default)]
struct Session {
    who: Who,
    /// Em que dia ela já foi apresentada.
    told: Option<String>,
    minute: Vec<f32>,
    all: Vec<f32>,
    aside: [u64; 2],
    ended: bool,
}

/// As linhas à espera do próximo minuto.
#[derive(Default)]
pub struct Register {
    sessions: BTreeMap<String, Session>,
    worst: Vec<Slow>,
}

/// O que gravar, e quantas dessas linhas são de quadros.
#[derive(Debug, Default, PartialEq, Eq)]
pub struct Lines {
    pub text: String,
    pub frames: usize,
}

impl Register {
    pub fn open(&mut self, session: &str, who: Who) {
        let new = Session {
            who,
            ..Session::default()
        };
        self.sessions.entry(session.into()).or_insert(new);
    }

    pub fn is_open(&self, session: &str) -> bool {
        self.sessions.contains_key(session)
    }

    /// O jogo fechou: a sessão sai depois do último minuto dela.
    pub fn close(&mut self, session: &str) {
        if let Some(s) = self.sessions.get_mut(session) {
            s.ended = true;
        }
    }

    /// Não há nada a escrever?
    pub fn is_empty(&self) -> bool {
        self.sessions.is_empty()
    }

    /// Os quadros de um segundo, que acabaram em `at_ms` (Unix).
    pub fn add(&mut self, session: &str, at_ms: i64, batch: &Batch) {
        let Some(s) = self.sessions.get_mut(session) else {
            return;
        };
        let mut after = 0;
        for frame in batch.frames.iter().rev() {
            let at_ms = at_ms - after / 1000;
            after += i64::from(frame.wait_us);
            let place = Place::of(frame, &batch.scene);
            if place == Place::Game {
                s.minute.push(frame.seconds());
            } else {
                s.aside[0] += 1;
            }
            if frame.seconds() < SLOW.as_secs_f32() {
                continue;
            }
            let rank = (place, std::cmp::Reverse(frame.wait_us));
            let at = (self.worst)
                .partition_point(|w| (w.place, std::cmp::Reverse(w.frame.wait_us)) <= rank);
            if at >= PER_MINUTE {
                continue;
            }
            self.worst.truncate(PER_MINUTE - 1);
            let slow = Slow {
                at_ms,
                game: s.who.game.clone(),
                frame: *frame,
                hook: batch.hook(frame).into(),
                scene: batch.scene.clone(),
                place,
            };
            self.worst.insert(at, slow);
        }
    }

    /// Passou um minuto. `day` é o de hoje, `written` quantos quadros o arquivo dele já tem, e `clock` escreve uma hora.
    pub fn minute(
        &mut self,
        now_ms: i64,
        day: &str,
        written: usize,
        clock: impl Fn(i64) -> String,
    ) -> Lines {
        let mut out = Lines::default();
        for s in self.sessions.values_mut() {
            let quiet = s.minute.is_empty() && s.aside[0] == 0;
            if !quiet && s.told.as_deref() != Some(day) {
                s.told = Some(day.into());
                let mut row = Row::new("sessao", clock(now_ms), &s.who.game);
                row.0[COLUMNS - 1] = clean(&s.who.detail);
                out.text += &row.line();
            }
        }
        let mut worst = std::mem::take(&mut self.worst);
        worst.truncate(PER_DAY.saturating_sub(written));
        worst.sort_by_key(|w| w.at_ms);
        out.frames = worst.len();
        for w in worst {
            out.text += &w.row(clock(w.at_ms)).line();
        }
        self.sessions.retain(|_, s| {
            let aside = std::mem::take(&mut s.aside[0]);
            s.aside[1] += aside;
            let room = LONGEST - s.all.len();
            s.all.extend(s.minute.iter().take(room));
            let mut minute = std::mem::take(&mut s.minute);
            if !minute.is_empty() || aside > 0 {
                let row = Row::new("minuto", clock(now_ms), &s.who.game);
                out.text += &row.count(Tail::of(&mut minute), aside).line();
            }
            if s.ended
                && let Some(tail) = Tail::of(&mut s.all)
            {
                let mut row = Row::new("resumo", clock(now_ms), &s.who.game);
                row.0[COLUMNS - 1] = verdict(&tail);
                out.text += &row.count(Some(tail), s.aside[1]).line();
            }
            !s.ended
        });
        out
    }
}

/// As duas metas, em palavras.
pub fn verdict(tail: &Tail) -> String {
    let yes = |met: bool| if met { "sim" } else { "não" };
    let few = if tail.count < crate::tail::ENOUGH_FOR_LOW {
        " (poucos quadros para ter certeza)"
    } else {
        ""
    };
    format!(
        "0,1% low abaixo de 16 ms: {} | 99,9% abaixo de 20 ms: {}{few}",
        yes(tail.is_quick()),
        yes(tail.is_met())
    )
}

impl Slow {
    fn row(&self, clock: String) -> Row {
        let mut row = Row::new("quadro", clock, &self.game);
        let s = &self.scene;
        let size = |n: u32| if n > 0 { n.to_string() } else { String::new() };
        row.0[3] = ms(self.frame.seconds() * 1e3);
        let ours = self.frame.ours_us.map(|us| f32::from(us) / 1e3);
        row.0[6] = ours.map(|n| format!("{n:.3}")).unwrap_or_default();
        row.0[7] = clean(&self.hook);
        (row.0[8], row.0[9]) = (size(s.width), size(s.height));
        (row.0[10], row.0[11]) = (clean(&s.vr), clean(&s.upscaler));
        (row.0[12], row.0[13]) = (clean(&s.generated), self.place.name().into());
        row.0[COLUMNS - 1] = clean(&s.quality);
        row
    }
}

struct Row([String; COLUMNS]);

impl Row {
    fn new(kind: &str, clock: String, game: &str) -> Self {
        let mut row = Self([const { String::new() }; COLUMNS]);
        (row.0[0], row.0[1], row.0[2]) = (kind.into(), clock, clean(game));
        row
    }

    fn count(mut self, tail: Option<Tail>, aside: u64) -> Self {
        if let Some(t) = tail {
            self.0[14] = t.count.to_string();
            self.0[15] = t.slow.to_string();
            self.0[16] = t.over.to_string();
            self.0[17] = format!("{:.2}", t.under_percent());
            (self.0[18], self.0[19], self.0[20]) = (ms(t.low1), ms(t.low01), ms(t.worst));
        } else {
            self.0[14] = "0".into();
        }
        self.0[21] = aside.to_string();
        self
    }

    fn line(self) -> String {
        self.0.join(";") + "\n"
    }
}

fn ms(n: f32) -> String {
    format!("{n:.2}")
}

/// Um texto que veio do jogo não abre coluna, linha nem fórmula de planilha.
fn clean(text: &str) -> String {
    let one = |c: char| match c {
        ';' => ',',
        '"' => '\'',
        c if c.is_control() => ' ',
        c => c,
    };
    let text: String = text.trim().chars().take(400).map(one).collect();
    let text = text.trim_start_matches(['=', '+', '-', '@', '#', ' ']);
    text.to_string()
}

/// Quantos quadros um arquivo já tem.
pub fn frames_in(text: &str) -> usize {
    text.lines().filter(|l| l.starts_with("quadro;")).count()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn frames(ms: &[u32]) -> Batch {
        let one = |ms: &u32| Frame {
            wait_us: ms * 1000,
            ..Frame::default()
        };
        Batch {
            frames: ms.iter().map(one).collect(),
            ..Batch::default()
        }
    }

    fn open() -> Register {
        let mut r = Register::default();
        let who = Who {
            game: "teste".into(),
            detail: "jogo 1.0".into(),
        };
        r.open("s", who);
        r
    }

    fn flush(r: &mut Register, written: usize) -> Lines {
        r.minute(60_000, "2030-01-02", written, |ms| ms.to_string())
    }

    fn rows<'a>(lines: &'a Lines, kind: &str) -> Vec<Vec<&'a str>> {
        let all = lines.text.lines().map(|l| l.split(';').collect::<Vec<_>>());
        all.filter(|row| row[0] == kind).collect()
    }

    #[test]
    fn the_ten_worst_go_in_and_the_rest_is_counted() {
        let mut r = open();
        // O maior engasgo vem no fim do minuto.
        for ms in 16..40 {
            r.add("s", 1000, &frames(&[ms, 10]));
        }
        r.add("s", 5000, &frames(&[90]));
        let lines = flush(&mut r, 0);
        assert_eq!(lines.frames, PER_MINUTE);
        let slow = rows(&lines, "quadro");
        assert_eq!(slow.len(), PER_MINUTE);
        assert!(slow.iter().any(|row| row[3] == "90.00"));
        assert!(slow.iter().all(|row| row[3].parse::<f32>().unwrap() > 30.0));
        let minute = &rows(&lines, "minuto")[0];
        assert_eq!(minute[14..18], ["49", "25", "21", "57.14"]);
        assert_eq!((minute[20], minute[21]), ("90.00", "0"));
        assert_eq!(rows(&lines, "sessao")[0][COLUMNS - 1], "jogo 1.0");
        assert_eq!(flush(&mut r, 10), Lines::default(), "um minuto sem quadros");
        r.add("s", 9000, &frames(&[17]));
        let next = flush(&mut r, 10);
        assert!(rows(&next, "sessao").is_empty(), "uma vez por dia");
        assert_eq!(next.frames, 1);
    }

    #[test]
    fn a_day_has_a_limit_and_the_minutes_go_on() {
        let mut r = open();
        for (written, wanted) in [(995, 5), (1000, 0), (1200, 0)] {
            r.add("s", 1000, &frames(&[30; 12]));
            let lines = flush(&mut r, written);
            assert_eq!(lines.frames, wanted);
            assert_eq!(rows(&lines, "quadro").len(), wanted);
            assert_eq!(rows(&lines, "minuto")[0][15], "12");
        }
    }

    #[test]
    fn a_menu_is_marked_and_does_not_hide_a_stutter() {
        let mut r = open();
        let mut menu = frames(&[500; 12]);
        menu.frames.iter_mut().for_each(|f| f.aside = true);
        r.add("s", 1000, &menu);
        r.add("s", 2000, &frames(&[25, 3000, 10]));
        let mut away = frames(&[40]);
        away.scene.background = true;
        r.add("s", 3000, &away);
        let lines = flush(&mut r, 0);
        let places: Vec<_> = rows(&lines, "quadro").iter().map(|r| r[13]).collect();
        assert_eq!(places.iter().filter(|p| **p == "jogo").count(), 1);
        assert_eq!(places.iter().filter(|p| **p == "fora").count(), 9);
        let minute = &rows(&lines, "minuto")[0];
        assert_eq!(
            (minute[14], minute[21]),
            ("2", "14"),
            "só os 25 e 10 são jogo"
        );
    }

    #[test]
    fn each_frame_has_its_own_time_and_what_was_on() {
        let mut r = open();
        let mut batch = frames(&[20, 30]);
        batch.scene = Scene {
            width: 2064,
            height: 2208,
            vr: "um olho".into(),
            ..Scene::default()
        };
        batch.hooks = vec!["=conta;\"x\"".into()];
        batch.frames[0].ours_us = Some(250);
        batch.frames[0].hook = Some(0);
        r.add("s", 1000, &batch);
        let lines = flush(&mut r, 0);
        let slow = rows(&lines, "quadro");
        assert_eq!((slow[0][1], slow[1][1]), ("970", "1000"));
        assert_eq!(
            slow[0][6..11],
            ["0.250", "conta,'x'", "2064", "2208", "um olho"]
        );
        assert_eq!(
            slow[1][4..8],
            ["", "", "", ""],
            "o que não foi medido fica vazio"
        );
        let columns = HEAD.lines().last().unwrap().split(';').count();
        assert!(slow.iter().all(|row| row.len() == columns) && columns == COLUMNS);
        assert_eq!(frames_in(&(HEAD.to_string() + &lines.text)), 2);
    }

    #[test]
    fn the_end_of_a_game_says_if_the_goals_were_met() {
        let mut r = open();
        for _ in 0..6000 {
            r.add("s", 1000, &frames(&[10, 10]));
        }
        flush(&mut r, 0);
        r.add("s", 1000, &frames(&[17; 24]));
        r.close("s");
        let lines = flush(&mut r, 0);
        let end = &rows(&lines, "resumo")[0];
        assert_eq!((end[14], end[15], end[16]), ("12024", "24", "0"));
        assert_eq!(end[19], "17.00");
        assert_eq!(
            end[COLUMNS - 1],
            "0,1% low abaixo de 16 ms: não | 99,9% abaixo de 20 ms: sim"
        );
        assert!(r.is_empty());
        r.add("s", 1000, &frames(&[17]));
        assert_eq!(flush(&mut r, 0), Lines::default());
    }
}
