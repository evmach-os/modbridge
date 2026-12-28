//! O ritmo do jogo com os quadros intermediários ligados: quantas imagens de verdade por segundo, a intervalos iguais.
//!
//! O jogo chama [`Pace::wait`] onde ele mesmo dormiria: no começo do quadro, **antes** de ler a cabeça, as mãos e os comandos.
//! Segurar ali não cria fila. É o único limitador: com ele, a espera do Reflex e a do jogo ficam perto de zero.
//!
//! O alvo é uma parte da taxa do headset. Ela nem sempre cabe num número inteiro de quadros dele (72 em 120): as imagens saem
//! do jogo a intervalos iguais, e cada uma é levada para o horário em que aparece (ver `ahead`).

use std::sync::atomic::{AtomicU32, AtomicU64, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

/// Quadros gerados para cada tantos de verdade. Da maior taxa real para a menor.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Ratio {
    /// 90 em 120.
    OneThree,
    /// 80 em 120.
    OneTwo,
    /// 72 em 120.
    TwoThree,
    /// 60 em 120.
    #[default]
    OneOne,
}

impl Ratio {
    pub const ALL: [Self; 4] = [Self::OneThree, Self::OneTwo, Self::TwoThree, Self::OneOne];

    /// Gerados e de verdade.
    pub fn counts(self) -> (u32, u32) {
        match self {
            Self::OneThree => (1, 3),
            Self::OneTwo => (1, 2),
            Self::TwoThree => (2, 3),
            Self::OneOne => (1, 1),
        }
    }

    /// Entre uma imagem de verdade e outra, com o headset a `period` por quadro.
    pub fn interval(self, period: Duration) -> Duration {
        let (made, real) = self.counts();
        period * (made + real) / real
    }

    /// O nome no `vr.toml`.
    pub fn name(self) -> &'static str {
        match self {
            Self::OneThree => "1:3",
            Self::OneTwo => "1:2",
            Self::TwoThree => "2:3",
            Self::OneOne => "1:1",
        }
    }
}

/// O que a pessoa escolheu.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Choice {
    /// Nenhum quadro gerado, e o jogo anda solto.
    #[default]
    Off,
    Fixed(Ratio),
    /// A maior taxa real que o jogo aguenta.
    Auto,
    /// Um para cada um do jogo, pela geração da NVIDIA (ver `halfway`). Sem ela, vale a nossa.
    Nvidia,
    /// Os do próprio jogo, como estão no menu dele. Aqui nada é gerado.
    Game,
}

impl Choice {
    /// Na ordem em que o atalho passa por elas.
    pub const ALL: [Self; 8] = [
        Self::Off,
        Self::Fixed(Ratio::OneOne),
        Self::Fixed(Ratio::TwoThree),
        Self::Fixed(Ratio::OneTwo),
        Self::Fixed(Ratio::OneThree),
        Self::Auto,
        Self::Nvidia,
        Self::Game,
    ];

    pub fn name(self) -> &'static str {
        match self {
            Self::Off => "off",
            Self::Fixed(r) => r.name(),
            Self::Auto => "auto",
            Self::Nvidia => "nvidia",
            Self::Game => "game",
        }
    }

    /// Quem faz os quadros é o ModBridge, com a conta dele ou com a biblioteca da NVIDIA.
    pub fn is_ours(self) -> bool {
        !matches!(self, Self::Off | Self::Game)
    }

    /// Pede sempre a mesma taxa ao jogo.
    pub fn is_fixed(self) -> bool {
        matches!(self, Self::Fixed(_) | Self::Nvidia)
    }

    pub fn next(self) -> Self {
        let at = Self::ALL.iter().position(|c| *c == self).unwrap_or(0);
        Self::ALL[(at + 1) % Self::ALL.len()]
    }
}

/// Um atraso maior que esta parte do intervalo recomeça a contagem; menor, ela segue e o próximo quadro compensa.
const CATCH_UP: f64 = 0.25;
/// Chegar depois disto é não dar conta do ritmo.
const LATE: Duration = Duration::from_millis(1);
/// Sem quadro do jogo por este tempo (carregando, alt-tab), a contagem recomeça.
const PAUSE: Duration = Duration::from_millis(250);
/// Até aqui dorme; o resto espera acordado, para acertar a hora.
const SPIN: Duration = Duration::from_micros(700);

/// Quadros olhados de cada vez pelo automático.
const LOOK: u32 = 120;
/// Atrasados, nessa conta, para baixar o ritmo.
const TOO_LATE: u32 = 18;
/// E para uma tentativa de subir ter dado certo.
const FEW_LATE: u32 = 4;
/// Quanto esperar antes de tentar um ritmo maior. Dobra a cada tentativa que não dá certo.
const TRY_AFTER: Duration = Duration::from_secs(15);
const TRY_AT_MOST: Duration = Duration::from_secs(240);
/// Só um ritmo que durou isto deu certo mesmo. Cair antes conta como tentativa falha: numa cena no limite, ele não fica
/// trocando.
const HOLD: Duration = Duration::from_secs(60);

/// Depois de uma escolha nova, o que esperar antes de medir e quanto medir.
const SETTLE: Duration = Duration::from_millis(500);
const MEASURE: Duration = Duration::from_secs(2);

#[derive(Debug, Clone, Copy)]
struct Auto {
    ratio: Ratio,
    seen: u32,
    late: u32,
    next_try: Option<Instant>,
    patience: Duration,
    /// O ritmo atual ainda é uma tentativa.
    trying: bool,
    /// Quando subiu para o ritmo atual, até ele durar o bastante.
    climbed: Option<Instant>,
}

impl Auto {
    const fn new() -> Self {
        Self {
            ratio: Ratio::OneOne,
            seen: 0,
            late: 0,
            next_try: None,
            patience: TRY_AFTER,
            trying: false,
            climbed: None,
        }
    }

    fn frame(&mut self, now: Instant, late: bool) {
        self.seen += 1;
        self.late += u32::from(late);
        let at = Ratio::ALL.iter().position(|r| *r == self.ratio);
        let at = at.unwrap_or(Ratio::ALL.len() - 1);
        // Numa tentativa, não espera o fim para desistir.
        if self.late > if self.trying { FEW_LATE } else { TOO_LATE } {
            if self.climbed.take().is_some() {
                self.patience = (self.patience * 2).min(TRY_AT_MOST);
            }
            self.go(at + 1);
            self.next_try = Some(now + self.patience);
            return;
        }
        if self.seen < LOOK {
            return;
        }
        let good = self.late <= FEW_LATE;
        (self.seen, self.late) = (0, 0);
        self.trying = false;
        if self
            .climbed
            .is_some_and(|c| now.saturating_duration_since(c) > HOLD)
        {
            self.climbed = None;
            self.patience = TRY_AFTER;
            self.next_try = Some(now + TRY_AFTER);
        }
        if good
            && self.climbed.is_none()
            && now >= *self.next_try.get_or_insert(now + self.patience)
            && at > 0
        {
            self.go(at - 1);
            self.trying = true;
            self.climbed = Some(now);
        }
    }

    fn go(&mut self, at: usize) {
        self.ratio = Ratio::ALL[at.min(Ratio::ALL.len() - 1)];
        (self.seen, self.late, self.trying) = (0, 0, false);
    }
}

/// O que aconteceu desde a última pergunta.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Seen {
    pub frames: u32,
    /// Os que não deram conta do ritmo.
    pub late: u32,
    /// Em ms: o intervalo médio entre os começos de quadro, o desvio dele e a espera média aqui.
    pub interval: f64,
    pub spread: f64,
    pub waited: f64,
    /// Imagens do jogo mostradas; e, em ms, quanto tempo antes ele leu os comandos de cada uma, e o desvio.
    pub shown: u32,
    pub age: f64,
    pub age_spread: f64,
}

#[derive(Default)]
struct Sums {
    shown: u32,
    age: f64,
    age_square: f64,
    frames: u32,
    late: u32,
    interval: f64,
    square: f64,
    waited: f64,
}

struct Inner {
    /// `None` = o jogo anda solto.
    choice: Option<Choice>,
    period: Duration,
    /// Quando o último quadro devia ter começado, e quando começou.
    last: Option<(Instant, Instant)>,
    auto: Auto,
    sums: Sums,
    /// Desde a última escolha: quando ela veio, e a hora do primeiro quadro medido e quantos vieram depois dele.
    chosen: Option<Instant>,
    measured: Option<(Instant, u32)>,
}

impl Inner {
    fn ratio(&self) -> Option<Ratio> {
        match self.choice? {
            Choice::Off | Choice::Game => None,
            Choice::Fixed(r) => Some(r),
            Choice::Auto => Some(self.auto.ratio),
            Choice::Nvidia => Some(Ratio::OneOne),
        }
    }

    /// O jogo chegou aqui em `now`: quando este quadro começa.
    fn step(&mut self, now: Instant) -> Instant {
        let interval = self.ratio().map(|r| r.interval(self.period));
        let last = self
            .last
            .filter(|(_, began)| now.saturating_duration_since(*began) < PAUSE);
        let Some((due, began)) = last else {
            self.last = Some((now, now));
            return now;
        };
        // Solto, só mede.
        let (due, start, late) = match interval {
            None => (now, now, false),
            Some(interval) => {
                let due = due + interval;
                let behind = now.saturating_duration_since(due);
                let due = if behind > interval.mul_f64(CATCH_UP) {
                    now
                } else {
                    due
                };
                (due, due.max(now), behind > LATE)
            }
        };
        if self.choice == Some(Choice::Auto) {
            self.auto.frame(now, late);
        }
        self.last = Some((due, start));
        if self
            .chosen
            .is_some_and(|c| now.saturating_duration_since(c) > SETTLE)
        {
            self.measured.get_or_insert((start, 0)).1 += 1;
        }
        let ms = |d: Duration| d.as_secs_f64() * 1e3;
        let took = ms(start - began);
        self.sums.frames += 1;
        self.sums.late += u32::from(late);
        self.sums.interval += took;
        self.sums.square += took * took;
        self.sums.waited += ms(start - now);
        start
    }
}

/// Ver o módulo. Um por processo: [`PACE`].
pub struct Pace {
    inner: Mutex<Inner>,
    /// Quantas vezes o jogo chamou, para saber se ele chama.
    calls: AtomicU64,
}

/// Até onde levar o que se mexe no jogo: 0 = só o tempo desde que a imagem chegou, para o movimento sair regular; 1 = até o horário
/// em que ela aparece. Com 1 são 2 ou 3 intervalos de adivinhação em **todas** as imagens, e o que anda deixa rastro. A cabeça
/// não depende disto: a posição dela é conhecida.
static REACH: AtomicU32 = AtomicU32::new(0);

pub fn set_reach(reach: f32) {
    REACH.store(reach.clamp(0.0, 1.0).to_bits(), Relaxed);
}

/// A hora do headset, regular: o começo de cada quadro dele visto pelo horário em que vai aparecer, sem os atrasos da thread.
#[derive(Default)]
pub(crate) struct Clock {
    /// Do começo da conta até agora, pelo relógio do headset menos o nosso, em segundos.
    offset: Option<(Instant, i64, f64)>,
    /// Quanto uma imagem do jogo costuma ter quando chega, em segundos.
    age: Option<f64>,
}

impl Clock {
    /// Chame logo depois de o quadro começar.
    pub(crate) fn tick(&mut self, now: Instant, display_ns: i64) -> Instant {
        let fresh = (now, display_ns, 0.0);
        let (start, first, offset) = self.offset.unwrap_or(fresh);
        let theirs = (display_ns - first) as f64 / 1e9;
        let apart = now.duration_since(start).as_secs_f64() - theirs;
        if (apart - offset).abs() > 0.03 || theirs < 0.0 {
            self.offset = Some(fresh);
            return now;
        }
        // Devagar: um atraso isolado não pode mexer na hora.
        let offset = offset + (apart - offset) * 0.02;
        self.offset = Some((start, first, offset));
        start + Duration::from_secs_f64((theirs + offset).max(0.0))
    }

    /// O instante do jogo a mostrar em `now`, para uma imagem começada em `made`.
    pub(crate) fn target(&mut self, now: Instant, made: Instant) -> Instant {
        let age = now.saturating_duration_since(made).as_secs_f64().min(0.1);
        // A idade só cresce até a imagem seguinte: a menor é a da chegada.
        let old = self.age.unwrap_or(age);
        let part = if age < old { 0.5 } else { 0.005 };
        let new = old + (age - old) * part;
        self.age = Some(new);
        let less = f64::from(1.0 - f32::from_bits(REACH.load(Relaxed))) * new;
        now.checked_sub(Duration::from_secs_f64(less))
            .unwrap_or(now)
    }
}

/// O ritmo do jogo deste processo.
pub static PACE: Pace = Pace::new();

impl Default for Pace {
    fn default() -> Self {
        Self::new()
    }
}

impl Pace {
    pub const fn new() -> Self {
        Self {
            inner: Mutex::new(Inner {
                choice: None,
                period: Duration::from_nanos(8_333_333),
                last: None,
                chosen: None,
                measured: None,
                auto: Auto::new(),
                sums: Sums {
                    shown: 0,
                    age: 0.0,
                    age_square: 0.0,
                    frames: 0,
                    late: 0,
                    interval: 0.0,
                    square: 0.0,
                    waited: 0.0,
                },
            }),
            calls: AtomicU64::new(0),
        }
    }

    fn lock(&self) -> MutexGuard<'_, Inner> {
        self.inner.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// Na thread do jogo, no começo de cada quadro. Espera o bastante, nunca mais que um intervalo.
    pub fn wait(&self) {
        self.calls.fetch_add(1, Relaxed);
        let until = self.lock().step(Instant::now());
        loop {
            let left = until.saturating_duration_since(Instant::now());
            if left.is_zero() {
                break;
            } else if left > SPIN {
                std::thread::sleep(left - SPIN);
            } else {
                std::hint::spin_loop();
            }
        }
    }

    /// `None` = sem limite. Da thread de VR, a cada quadro do headset.
    pub(crate) fn set(&self, choice: Option<Choice>, period: Duration) {
        let mut inner = self.lock();
        if inner.choice != choice {
            inner.choice = choice;
            inner.auto = Auto::new();
            inner.chosen = Some(Instant::now());
            inner.measured = None;
        }
        if !period.is_zero() {
            inner.period = period;
        }
    }

    /// Uma imagem nova do jogo vai para o headset, `age` depois de ele ler os comandos dela.
    pub(crate) fn shown(&self, age: Duration) {
        let ms = age.as_secs_f64() * 1e3;
        let sums = &mut self.lock().sums;
        sums.shown += 1;
        sums.age += ms;
        sums.age_square += ms * ms;
    }

    /// Com uma proporção fixa, uns 2 segundos depois de ela ser escolhida: imagens do jogo por segundo, e quantas ela pede.
    /// `None` = ainda medindo, ou nada a cumprir.
    pub(crate) fn reached(&self, choice: Choice) -> Option<(f64, f64)> {
        let inner = self.lock();
        let fixed = inner.choice == Some(choice) && choice.is_fixed();
        let ratio = inner.ratio().filter(|_| fixed)?;
        let ((first, frames), (_, last)) = (inner.measured?, inner.last?);
        let took = last.saturating_duration_since(first);
        // O primeiro só abre a conta.
        let rate = f64::from(frames - 1) / took.as_secs_f64();
        (took >= MEASURE).then(|| (rate, 1.0 / ratio.interval(inner.period).as_secs_f64()))
    }

    /// O ritmo que vale agora.
    pub fn ratio(&self) -> Option<Ratio> {
        self.lock().ratio()
    }

    pub fn calls(&self) -> u64 {
        self.calls.load(Relaxed)
    }

    /// Zera a conta.
    pub fn take_seen(&self) -> Seen {
        let s = std::mem::take(&mut self.lock().sums);
        let n = f64::from(s.frames.max(1));
        let interval = s.interval / n;
        let shown = f64::from(s.shown.max(1));
        let age = s.age / shown;
        Seen {
            shown: s.shown,
            age,
            age_spread: (s.age_square / shown - age * age).max(0.0).sqrt(),
            frames: s.frames,
            late: s.late,
            interval,
            spread: (s.square / n - interval * interval).max(0.0).sqrt(),
            waited: s.waited / n,
        }
    }
}

/// Quadros do headset com uma imagem diferente da anterior.
pub static IMAGES: std::sync::atomic::AtomicU64 = std::sync::atomic::AtomicU64::new(0);

#[cfg(test)]
mod tests {
    use super::*;

    const HZ120: Duration = Duration::from_nanos(8_333_333);

    fn inner(choice: Choice) -> Inner {
        Inner {
            choice: Some(choice),
            period: HZ120,
            last: None,
            auto: Auto::new(),
            sums: Sums::default(),
            chosen: None,
            measured: None,
        }
    }

    /// Roda `seconds` com cada quadro levando `cost(t)` ms. Devolve quantos começaram.
    fn play(p: &mut Inner, now: &mut Instant, seconds: f32, cost: impl Fn(u32) -> f32) -> u32 {
        let end = *now + Duration::from_secs_f32(seconds);
        let mut n = 0;
        while *now < end {
            *now = p.step(*now) + Duration::from_secs_f32(cost(n) / 1e3);
            n += 1;
        }
        n
    }

    #[test]
    fn cada_proporcao_da_a_taxa_certa() {
        for (ratio, at120, at90) in [
            (Ratio::OneOne, 60.0, 45.0),
            (Ratio::TwoThree, 72.0, 54.0),
            (Ratio::OneTwo, 80.0, 60.0),
            (Ratio::OneThree, 90.0, 67.5),
        ] {
            let rate = |hz: f64| {
                1.0 / ratio
                    .interval(Duration::from_secs_f64(1.0 / hz))
                    .as_secs_f64()
            };
            assert!((rate(120.0) - at120).abs() < 0.01);
            assert!((rate(90.0) - at90).abs() < 0.01);
        }
    }

    #[test]
    fn um_quadro_atrasado_nao_muda_a_contagem() {
        let mut p = inner(Choice::Fixed(Ratio::OneOne));
        let mut now = Instant::now();
        // Um em cada dez passa 2 ms do intervalo de 16,7.
        let n = play(
            &mut p,
            &mut now,
            10.0,
            |i| if i % 10 == 9 { 18.7 } else { 9.0 },
        );
        assert!((599..=602).contains(&n), "{n}");
        let s = std::mem::take(&mut p.sums);
        assert!((50..=70).contains(&s.late), "{}", s.late);
    }

    #[test]
    fn sem_dar_conta_ele_nao_espera_nunca() {
        let mut p = inner(Choice::Fixed(Ratio::OneThree));
        let mut now = Instant::now();
        play(&mut p, &mut now, 2.0, |_| 20.0);
        assert!(p.sums.waited < 1.0, "{}", p.sums.waited);
        assert!(p.sums.late * 10 > p.sums.frames * 9);
    }

    #[test]
    fn automatico_acha_a_taxa_e_fica_nela() {
        let mut p = inner(Choice::Auto);
        let mut now = Instant::now();
        // 13 ms por quadro: 72 cabe, 80 não.
        play(&mut p, &mut now, 60.0, |_| 13.0);
        assert_eq!(p.auto.ratio, Ratio::TwoThree);
        // Em 5 minutos, as tentativas ficam raras e curtas.
        p.sums = Sums::default();
        play(&mut p, &mut now, 300.0, |_| 13.0);
        assert!(p.sums.late < 60, "{}", p.sums.late);
        // Uma cena pesada baixa em menos de um segundo.
        play(&mut p, &mut now, 1.0, |_| 16.0);
        assert_eq!(p.auto.ratio, Ratio::OneOne);
        // E a leve sobe até o fim.
        play(&mut p, &mut now, 600.0, |_| 8.0);
        assert_eq!(p.auto.ratio, Ratio::OneThree);
    }

    #[test]
    fn automatico_nao_fica_trocando_no_limite() {
        let mut p = inner(Choice::Auto);
        let mut now = Instant::now();
        // Entre 70 e 74 por segundo, em ondas de 20 s: 72 ora cabe, ora não.
        let cost = |t: f32| 13.9 + 0.38 * (t * std::f32::consts::TAU / 20.0).sin();
        let (start, mut last, mut changes) = (now, p.auto.ratio, Vec::new());
        while now < start + Duration::from_secs(1200) {
            let t = (now - start).as_secs_f32();
            now = p.step(now) + Duration::from_secs_f32(cost(t) / 1e3);
            if p.auto.ratio != last {
                last = p.auto.ratio;
                changes.push(t);
            }
        }
        let late = changes.iter().filter(|t| **t > 300.0).count();
        println!(
            "{} trocas em 20 min, {late} depois dos primeiros 5",
            changes.len()
        );
        assert!(late <= 10, "{changes:?}");
    }

    #[test]
    fn diz_quanto_falta_para_a_proporcao() {
        for (cost, rate) in [(1000.0 / 70.0, 70.0), (9.0, 80.0)] {
            let choice = Choice::Fixed(Ratio::OneTwo);
            let mut p = inner(choice);
            let mut now = Instant::now();
            p.chosen = Some(now);
            play(&mut p, &mut now, 2.0, |_| cost);
            let pace = Pace {
                inner: Mutex::new(p),
                calls: AtomicU64::new(0),
            };
            assert_eq!(pace.reached(choice), None, "ainda medindo");
            play(&mut pace.lock(), &mut now, 1.0, |_| cost);
            let (reached, wanted) = pace.reached(choice).unwrap();
            assert!(
                (reached - rate).abs() < 0.5 && (wanted - 80.0).abs() < 0.1,
                "{reached} {wanted}"
            );
            assert_eq!(pace.reached(Choice::Auto), None, "outra escolha");
        }
    }

    #[test]
    fn o_que_se_mexe_so_anda_o_que_falta_ate_a_imagem_seguinte() {
        // Imagens que o jogo começou a cada `every`, e que chegam 34 ms depois. Com 72 por segundo num headset de 120 Hz, uma
        // delas espera até 4/5 do intervalo pela vez dela.
        for (every, most) in [(HZ120 * 2, 8.4), (HZ120 * 5 / 3, 11.2)] {
            let (start, late) = (Instant::now(), Duration::from_millis(34));
            let (mut clock, mut last) = (Clock::default(), None);
            for i in 0..2000u32 {
                let since = HZ120 * i;
                let n = (since.as_nanos() / every.as_nanos()) as u32;
                let (now, made) = (start + late + since, start + every * n);
                let at = clock.target(now, made);
                let step = last.replace(at).map(|l| (at - l).as_secs_f64() * 1e3);
                if i < 600 {
                    continue;
                }
                let ahead = at.saturating_duration_since(made).as_secs_f64() * 1e3;
                assert!(ahead < most, "{ahead} ms de adivinhação");
                assert!((step.unwrap() - 8.333).abs() < 0.3, "{step:?}");
            }
        }
    }

    #[test]
    fn a_hora_do_headset_sai_regular() {
        let start = Instant::now();
        let mut clock = Clock::default();
        let mut last = None;
        for i in 0..1000u64 {
            let ideal = start + HZ120 * i as u32;
            // A thread acorda até 2 ms atrasada.
            let woke = ideal + Duration::from_micros((i * 7919) % 2000);
            let at = clock.tick(woke, 5_000_000 + (HZ120 * i as u32).as_nanos() as i64);
            if let Some(last) = last.replace(at).filter(|_| i > 300) {
                let step = (at - last).as_secs_f64() * 1e3;
                assert!((step - 8.333).abs() < 0.05, "{step}");
            }
        }
    }

    #[test]
    fn depois_de_uma_pausa_nao_corre_atras() {
        let mut p = inner(Choice::Fixed(Ratio::OneOne));
        let start = Instant::now();
        p.step(start);
        let back = start + Duration::from_secs(3);
        assert_eq!(p.step(back), back);
        assert_eq!(p.sums.late, 0);
        assert_eq!(p.step(back), back + Ratio::OneOne.interval(HZ120));
    }
}
