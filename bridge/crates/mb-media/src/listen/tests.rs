//! A detecção de fala com sons gerados (nenhum teste abre um dispositivo de verdade).

use std::path::{Path, PathBuf};
use std::sync::atomic::AtomicUsize;

use mb_proto::v1::{ListenSource, SpeechSensitivity};

use super::gate::GateSettings;
use super::input::{WavInput, read_wav};
use super::*;

/// Fala humana em português: FLEURS pt_br (Google, CC-BY 4.0).
const SPEECH: &[u8] = include_bytes!("../../assets/teste-fala/fala-pt.wav");

fn samples(bytes: &[u8]) -> Vec<f32> {
    let (rate, channels, pcm) = read_wav(bytes).expect("WAV PCM 16 bits");
    let mut out = Vec::new();
    ToMono16k::new(rate, channels).push(&pcm, &mut out);
    out
}

/// Gerador simples e repetível.
struct Rng(u32);

impl Rng {
    fn unit(&mut self) -> f32 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 17;
        self.0 ^= self.0 << 5;
        self.0 as f32 / u32::MAX as f32
    }

    fn noise(&mut self) -> f32 {
        self.unit() * 2.0 - 1.0
    }
}

const SECOND: usize = 16_000;

/// Sons que não são fala, `seconds` de cada: teclado, ventilador, música, tiros e respiração.
fn sound(kind: &str, seconds: usize, seed: u32) -> Vec<f32> {
    use std::f32::consts::TAU;
    let mut rng = Rng(seed.wrapping_mul(2_654_435_761) | 1);
    let n = seconds * SECOND;
    let mut out = vec![0f32; n];
    match kind {
        "teclado" => {
            let mut at = 0;
            while at < n {
                // Batida e volta da tecla: dois estalos curtos com ressonância do plástico.
                for (delay, gain) in [(0, 0.5), (1_300, 0.25)] {
                    let hz = 1_800.0 + rng.unit() * 2_500.0;
                    for i in 0..500 {
                        if let Some(v) = out.get_mut(at + delay + i) {
                            let decay = (-(i as f32) / 70.0).exp();
                            let ring = (TAU * hz * i as f32 / 16_000.0).sin();
                            *v += gain * decay * (0.6 * rng.noise() + 0.4 * ring);
                        }
                    }
                }
                at += 1_200 + (rng.unit() * 3_600.0) as usize;
            }
        }
        "ventilador" => {
            let mut low = 0.0;
            for (i, v) in out.iter_mut().enumerate() {
                low += 0.06 * (rng.noise() - low);
                *v = 0.9 * low + 0.02 * (TAU * 118.0 * i as f32 / 16_000.0).sin();
            }
        }
        "música" => {
            // Acordes com harmônicos, melodia e bateria, 110 batidas por minuto.
            let scale = [220.0, 246.9, 277.2, 329.6, 370.0, 440.0, 493.9];
            let beat = 8_727;
            let mut melody = 440.0;
            for i in 0..n {
                if i % (beat / 2) == 0 {
                    melody = scale[(rng.unit() * 6.99) as usize] * 2.0;
                }
                let t = i as f32 / 16_000.0;
                let root = [110.0, 146.8, 164.8, 130.8][(i / (beat * 4)) % 4];
                let mut v = 0.0;
                for (ratio, gain) in [
                    (1.0, 0.12),
                    (1.26, 0.08),
                    (1.5, 0.08),
                    (2.0, 0.05),
                    (3.0, 0.03),
                ] {
                    v += gain * (TAU * root * ratio * t).sin();
                }
                let note = (-((i % (beat / 2)) as f32) / 3_000.0).exp();
                for h in 1..5 {
                    v += 0.1 / h as f32 * note * (TAU * melody * h as f32 * t).sin();
                }
                let hit = i % beat;
                v += 0.25
                    * (-(hit as f32) / 900.0).exp()
                    * (TAU * 60.0 * hit as f32 / 16_000.0).sin();
                let snare = (i + beat) % (beat * 2);
                v += 0.12 * (-(snare as f32) / 700.0).exp() * rng.noise();
                out[i] = v;
            }
        }
        "tiros" => {
            let mut at = 2_000;
            while at < n {
                let mut low = 0.0;
                for i in 0..9_000.min(n - at) {
                    let noise = rng.noise();
                    low += 0.15 * (noise - low);
                    let crack = 0.8 * (-(i as f32) / 120.0).exp() * noise;
                    let boom = 1.2 * (-(i as f32) / 1_800.0).exp() * low;
                    out[at + i] += (crack + boom).clamp(-0.95, 0.95);
                }
                at += 2_500 + (rng.unit() * 14_000.0) as usize;
            }
        }
        "respiração" => {
            let (mut low, mut band) = (0.0, 0.0);
            for (i, v) in out.iter_mut().enumerate() {
                let phase = (i % 48_000) as f32 / 48_000.0;
                let envelope = (TAU * phase).sin().max(0.0).powi(2);
                low += 0.35 * (rng.noise() - low);
                band += 0.05 * (low - band);
                *v = 0.16 * envelope * (low - band);
            }
        }
        other => panic!("som desconhecido: {other}"),
    }
    out
}

fn scaled(samples: &[f32], db: f32) -> Vec<f32> {
    let gain = 10f32.powf((db - dsp::rms_db(samples)) / 20.0);
    samples.iter().map(|v| v * gain).collect()
}

/// Soma dois sons (o mais curto acaba antes).
fn mix(a: &[f32], b: &[f32]) -> Vec<f32> {
    (0..a.len().max(b.len()))
        .map(|i| a.get(i).unwrap_or(&0.0) + b.get(i).unwrap_or(&0.0))
        .collect()
}

fn padded(samples: &[f32], before_ms: usize, after_ms: usize) -> Vec<f32> {
    let mut out = vec![0.0; before_ms * 16];
    out.extend_from_slice(samples);
    out.resize(out.len() + after_ms * 16, 0.0);
    out
}

fn gate(source: ListenSource, sensitivity: SpeechSensitivity) -> GateSettings {
    let config = ListenConfig {
        source: source as i32,
        sensitivity: sensitivity as i32,
        ..Default::default()
    };
    ListenSettings::from_config(&config)
        .expect("padrões válidos")
        .gate
}

fn run(settings: GateSettings, audio: &[f32]) -> Vec<GateEvent> {
    let mut gate = Gate::new(settings);
    let mut events: Vec<GateEvent> = audio
        .chunks_exact(FRAME)
        .filter_map(|f| gate.push(f, false))
        .collect();
    events.extend(gate.finish());
    events
}

fn segments(events: &[GateEvent]) -> Vec<&Segment> {
    events
        .iter()
        .filter_map(|e| match e {
            GateEvent::Segment(s) => Some(s),
            GateEvent::Discarded(_) => None,
        })
        .collect()
}

#[test]
fn speech_becomes_one_segment_with_its_beginning() {
    let speech = samples(SPEECH);
    let audio = padded(&speech, 1_000, 1_500);
    let events = run(
        gate(ListenSource::Microphone, SpeechSensitivity::Medium),
        &audio,
    );
    let found = segments(&events);
    assert!(!found.is_empty(), "{events:?}");
    let total: usize = found.iter().map(|s| s.samples.len()).sum();
    assert!(
        total as f32 > speech.len() as f32 * 0.8,
        "{total} de {}",
        speech.len()
    );
    assert_eq!(found[0].reason, EndReason::Silence);
    assert!(found[0].probability > 0.7);
}

#[test]
fn noise_is_discarded_with_a_reason() {
    for source in [ListenSource::Microphone, ListenSource::Game] {
        for kind in ["teclado", "ventilador", "música", "tiros", "respiração"] {
            let audio = padded(&scaled(&sound(kind, 8, 7), -25.0), 200, 1_500);
            let events = run(gate(source, SpeechSensitivity::Medium), &audio);
            assert!(
                segments(&events).is_empty(),
                "{source:?}: {kind} virou fala"
            );
            assert!(
                !events.is_empty(),
                "{source:?}: {kind} sem registro do descarte"
            );
        }
    }
}

#[test]
fn speech_ends_even_with_continuous_noise_below() {
    // O ventilador nunca para: o fim precisa vir do silêncio de FALA.
    let speech = padded(&scaled(&samples(SPEECH), -20.0), 1_000, 4_000);
    let fan = scaled(&sound("ventilador", speech.len() / SECOND + 1, 3), -38.0);
    let events = run(
        gate(ListenSource::Microphone, SpeechSensitivity::Medium),
        &mix(&speech, &fan),
    );
    let found = segments(&events);
    assert!(!found.is_empty());
    assert!(
        found.iter().all(|s| s.reason == EndReason::Silence),
        "não encerrou sozinho"
    );
}

#[test]
fn quiet_room_never_runs_the_detector() {
    let mut gate = Gate::new(gate(ListenSource::Microphone, SpeechSensitivity::High));
    for frame in scaled(&sound("ventilador", 5, 9), -60.0).chunks_exact(FRAME) {
        assert_eq!(gate.push(frame, false), None);
        assert_eq!(
            (gate.state(), gate.probability()),
            (GateState::Silence, 0.0)
        );
    }
}

#[test]
fn push_to_talk_follows_the_key() {
    let settings = GateSettings {
        push_to_talk: true,
        ..gate(ListenSource::Microphone, SpeechSensitivity::Medium)
    };
    let audio = padded(&samples(SPEECH), 500, 500);
    let frames: Vec<&[f32]> = audio.chunks_exact(FRAME).collect();
    let mut g = Gate::new(settings);
    assert!(
        frames.iter().all(|f| g.push(f, false).is_none()),
        "sem a tecla nada é captado"
    );
    let mut g = Gate::new(settings);
    let events: Vec<_> = frames
        .iter()
        .enumerate()
        .filter_map(|(i, f)| g.push(f, i + 1 < frames.len()))
        .collect();
    assert_eq!(segments(&events).len(), 1);
    assert_eq!(segments(&events)[0].reason, EndReason::KeyReleased);
    // apertou e não falou
    let mut g = Gate::new(settings);
    let silent = vec![0.0; FRAME];
    g.push(&silent, true);
    assert!(matches!(
        g.push(&silent, false),
        Some(GateEvent::Discarded(d)) if d.reason == DiscardReason::NoSpeech
    ));
}

static OPENED: AtomicUsize = AtomicUsize::new(0);
static CLOSED: AtomicUsize = AtomicUsize::new(0);

/// Conta quantas vezes o "dispositivo" abriu e fechou, e cai no meio da primeira vez.
struct Counted(WavInput, usize);

impl Drop for Counted {
    fn drop(&mut self) {
        CLOSED.fetch_add(1, Ordering::SeqCst);
    }
}

impl Input for Counted {
    fn sample_rate(&self) -> u32 {
        self.0.sample_rate()
    }
    fn channels(&self) -> u16 {
        self.0.channels()
    }
    fn device(&self) -> (String, String) {
        self.0.device()
    }
    fn read(&mut self, out: &mut Vec<i16>) -> Result<(), MediaError> {
        self.1 += 1;
        if OPENED.load(Ordering::SeqCst) == 1 && self.1 > 5 {
            return Err(MediaError::unavailable("desconectado"));
        }
        self.0.read(out)
    }
}

#[tokio::test]
async fn device_reopens_after_loss_and_is_released_by_mute_and_drop() {
    let path = Path::new(env!("CARGO_MANIFEST_DIR")).join("assets/teste-fala/fala-pt.wav");
    let listening = Listening::default();
    let mut config = ListenConfig {
        source: ListenSource::Microphone as i32,
        ..Default::default()
    };
    let opener: Opener = Box::new(move |_| {
        OPENED.fetch_add(1, Ordering::SeqCst);
        Ok(Box::new(Counted(WavInput::open(&path)?, 0)))
    });
    let mut listener = listening
        .listen_to(&config, opener, |_| false)
        .expect("abre");
    assert!(
        listening
            .listen_to(&config, Box::new(|_| unreachable!()), |_| false)
            .is_err()
    );

    // Caiu, reabriu e ainda assim ouviu a frase.
    let segment = loop {
        match listener.next().await.expect("escuta viva").kind {
            Some(Kind::Segment(s)) => break s,
            _ => continue,
        }
    };
    assert!(segment.duration_ms > 1_000);
    assert_eq!(
        (OPENED.load(Ordering::SeqCst), CLOSED.load(Ordering::SeqCst)),
        (2, 1)
    );

    config.muted = true;
    listener.configure(&config).expect("mudo");
    loop {
        if let Some(Kind::Level(l)) = listener.next().await.expect("viva").kind
            && l.state() == ListenState::Muted
        {
            break;
        }
    }
    assert_eq!(
        CLOSED.load(Ordering::SeqCst),
        2,
        "o mudo solta o dispositivo"
    );

    config.muted = false;
    listener.configure(&config).expect("volta");
    while OPENED.load(Ordering::SeqCst) < 3 {
        tokio::time::sleep(Duration::from_millis(10)).await;
    }
    drop(listener);
    let since = Instant::now();
    while CLOSED.load(Ordering::SeqCst) < 3 {
        assert!(
            since.elapsed() < Duration::from_secs(1),
            "desligar precisa soltar na hora"
        );
        tokio::time::sleep(Duration::from_millis(5)).await;
    }
}

#[test]
fn key_is_required() {
    let none = ListeningConfig::default();
    assert!(!none.allows(None) && !none.allows(Some("")));
    let some = ListeningConfig {
        key: Some("abc".into()),
        ..Default::default()
    };
    assert!(some.allows(Some("abc")));
    assert!(!some.allows(Some("abd")) && !some.allows(Some("ab")) && !some.allows(None));
    assert!(!format!("{some:?}").contains("abc"));
}

// ─── medição (docs/AUDIO.md) ────────────────────────────────────────────────────────────────────

fn wavs(dir: &Path) -> Vec<(PathBuf, Vec<f32>)> {
    let mut list: Vec<_> = std::fs::read_dir(dir)
        .expect("pasta das falas")
        .filter_map(|e| Some(e.ok()?.path()))
        .filter(|p| p.extension().is_some_and(|e| e == "wav"))
        .map(|p| (p.clone(), samples(&std::fs::read(&p).expect("wav"))))
        .collect();
    list.sort_by(|a, b| a.0.cmp(&b.0));
    list
}

/// Acertos e erros por conjunto. `MODBRIDGE_FALAS` = pasta com `humana/`, `frases/` e `curtas/`:
/// `cargo test --release -p mb-media medir_deteccao -- --ignored --nocapture`
#[test]
#[ignore = "medição: precisa das falas de teste em MODBRIDGE_FALAS"]
fn medir_deteccao() {
    let root = PathBuf::from(std::env::var("MODBRIDGE_FALAS").expect("MODBRIDGE_FALAS"));
    let human = wavs(&root.join("humana"));
    let phrases = wavs(&root.join("frases"));
    let short = wavs(&root.join("curtas"));
    let kinds = ["teclado", "ventilador", "música", "tiros", "respiração"];
    // Fala com um som por baixo, `snr` dB mais fraco que ela.
    let over = |speech: &[(PathBuf, Vec<f32>)], kind: &str, snr: f32| -> Vec<Vec<f32>> {
        speech
            .iter()
            .enumerate()
            .map(|(i, (_, s))| {
                let s = padded(&scaled(s, -23.0), 1_000, 1_500);
                let n = sound(kind, s.len() / SECOND + 1, i as u32 + 1);
                mix(&s, &scaled(&n, -23.0 - snr))
            })
            .collect()
    };
    let at = |speech: &[(PathBuf, Vec<f32>)], db: f32| -> Vec<Vec<f32>> {
        speech
            .iter()
            .map(|(_, s)| padded(&scaled(s, db), 1_000, 1_500))
            .collect()
    };
    for source in [ListenSource::Microphone, ListenSource::Game] {
        for sensitivity in [
            SpeechSensitivity::Low,
            SpeechSensitivity::Medium,
            SpeechSensitivity::High,
        ] {
            let settings = gate(source, sensitivity);
            println!("== {source:?} {sensitivity:?} ({:?})", settings.thresholds);
            // Ouvidas = virou trecho; captado = quanto da frase entrou (as bordas de 1 s e 1,5 s fora).
            let heard = |name: &str, set: &[Vec<f32>]| {
                let (mut hits, mut pieces, mut captured, mut spoken) = (0, 0, 0, 0);
                for audio in set {
                    let events = run(settings, audio);
                    let found = segments(&events);
                    let length = audio.len() - 2_500 * 16;
                    hits += usize::from(!found.is_empty());
                    pieces += found.len();
                    captured += found
                        .iter()
                        .map(|s| s.samples.len())
                        .sum::<usize>()
                        .min(length);
                    spoken += length;
                }
                println!(
                    "  {name:<28} ouvidas {hits}/{} em {pieces} trechos, captado {:.0}%",
                    set.len(),
                    100.0 * captured as f64 / spoken as f64
                );
            };
            heard("fala limpa (humana)", &at(&human, -23.0));
            heard("fala limpa (sintética)", &at(&phrases, -23.0));
            heard("fala baixa (-40 dBFS)", &at(&human, -40.0));
            heard("fala baixa (-48 dBFS)", &at(&human, -48.0));
            heard("fala curta", &at(&short, -23.0));
            for (kind, snr) in [
                ("teclado", 5.0),
                ("ventilador", 5.0),
                ("tiros", 5.0),
                ("música", 10.0),
            ] {
                heard(
                    &format!("fala + {kind} ({snr} dB)"),
                    &over(&human, kind, snr),
                );
            }
            heard("fala + música (0 dB)", &over(&human, "música", 0.0));
            heard("fala + música (-5 dB)", &over(&human, "música", -5.0));
            heard("curta + música (5 dB)", &over(&short, "música", 5.0));
            heard("curta + música (0 dB)", &over(&short, "música", 0.0));
            for kind in kinds {
                let mut wrong = 0;
                for seed in 1..=8 {
                    let audio = padded(&scaled(&sound(kind, 15, seed), -25.0), 200, 1_500);
                    wrong += segments(&run(settings, &audio)).len();
                }
                println!("  só {kind:<29} falsos {wrong} em 2 min");
            }
        }
    }
    let audio = &human[0].1;
    let mut vad = vad::Vad::new();
    let started = Instant::now();
    let frames = audio
        .chunks_exact(FRAME)
        .map(|f| vad.probability(f))
        .count();
    println!(
        "detector: {:.3} ms por janela de 32 ms",
        started.elapsed().as_secs_f64() * 1e3 / frames as f64
    );
}
