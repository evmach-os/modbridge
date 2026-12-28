//! Tratamento do sinal antes do detector: mono, 16 kHz, volume de captação com limitador e nível.

use std::f64::consts::PI;

/// Taxa em que o detector e a transcrição trabalham.
pub(crate) const RATE: u32 = 16_000;

/// Nível de "silêncio digital" (dBFS), para não aparecer −∞.
pub(crate) const FLOOR_DB: f32 = -100.0;

pub(crate) fn to_db(amplitude: f32) -> f32 {
    if amplitude <= 1e-5 {
        FLOOR_DB
    } else {
        20.0 * amplitude.log10()
    }
}

/// RMS em dBFS.
pub(crate) fn rms_db(samples: &[f32]) -> f32 {
    if samples.is_empty() {
        return FLOOR_DB;
    }
    let power = samples.iter().map(|v| v * v).sum::<f32>() / samples.len() as f32;
    to_db(power.sqrt())
}

/// Mistura os canais e converte para 16 kHz (sinc com janela, fases pré-calculadas).
pub(crate) struct ToMono16k {
    channels: usize,
    step: usize,
    phases: usize,
    half: usize,
    taps: Vec<f32>,
    buffer: Vec<f32>,
    /// Posição da próxima saída: `index + phase / phases`, em amostras de entrada.
    index: usize,
    phase: usize,
}

fn gcd(a: usize, b: usize) -> usize {
    if b == 0 { a } else { gcd(b, a % b) }
}

impl ToMono16k {
    pub(crate) fn new(rate: u32, channels: u16) -> Self {
        let rate = rate.max(1) as usize;
        let g = gcd(rate, RATE as usize);
        let (step, phases) = (rate / g, RATE as usize / g);
        // Corte abaixo da menor metade de taxa, com folga para a transição do filtro.
        let cutoff = (RATE as f64 / rate as f64).min(1.0) * 0.92;
        let half = (16.0 / cutoff).ceil() as usize;
        let mut taps = Vec::with_capacity(phases * half * 2);
        for phase in 0..phases {
            let start = taps.len();
            for k in 0..half * 2 {
                let x = k as f64 - (half as f64 - 1.0) - phase as f64 / phases as f64;
                let sinc = if x.abs() < 1e-9 {
                    1.0
                } else {
                    (PI * x * cutoff).sin() / (PI * x * cutoff)
                };
                let w = (x / half as f64).clamp(-1.0, 1.0);
                let window = 0.42 + 0.5 * (PI * w).cos() + 0.08 * (2.0 * PI * w).cos();
                taps.push((sinc * window) as f32);
            }
            let sum: f32 = taps[start..].iter().sum();
            taps[start..].iter_mut().for_each(|t| *t /= sum);
        }
        ToMono16k {
            channels: channels.max(1) as usize,
            step,
            phases,
            half,
            taps,
            buffer: vec![0.0; half - 1],
            index: 0,
            phase: 0,
        }
    }

    /// Converte PCM s16 intercalado e acrescenta em `out`.
    pub(crate) fn push(&mut self, pcm: &[i16], out: &mut Vec<f32>) {
        let scale = 1.0 / (32768.0 * self.channels as f32);
        self.buffer.extend(
            pcm.chunks_exact(self.channels)
                .map(|f| f.iter().map(|&s| s as f32).sum::<f32>() * scale),
        );
        let width = self.half * 2;
        while self.index + width <= self.buffer.len() {
            let taps = &self.taps[self.phase * width..(self.phase + 1) * width];
            let window = &self.buffer[self.index..self.index + width];
            out.push(taps.iter().zip(window).map(|(a, b)| a * b).sum());
            self.phase += self.step;
            self.index += self.phase / self.phases;
            self.phase %= self.phases;
        }
        let used = self.index.min(self.buffer.len());
        self.buffer.drain(..used);
        self.index -= used;
    }
}

/// Teto do limitador (−1 dBFS).
const CEILING: f32 = 0.891;

/// Volume de captação com limitador de pico: acima do teto o ganho baixa na hora e volta em ~150 ms,
/// em vez de cortar a onda (o que distorceria a fala).
pub(crate) struct Gain {
    linear: f32,
    reduction: f32,
    release: f32,
}

impl Gain {
    pub(crate) fn new(db: f32) -> Self {
        Gain {
            linear: 10f32.powf(db / 20.0),
            reduction: 1.0,
            release: 1.0 - (-1.0 / (0.15 * RATE as f32)).exp(),
        }
    }

    pub(crate) fn set_db(&mut self, db: f32) {
        self.linear = 10f32.powf(db / 20.0);
    }

    /// Aplica no lugar; devolve `true` se o limitador atuou.
    pub(crate) fn apply(&mut self, samples: &mut [f32]) -> bool {
        let mut limited = false;
        for s in samples {
            let v = *s * self.linear;
            self.reduction += (1.0 - self.reduction) * self.release;
            if v.abs() * self.reduction > CEILING {
                self.reduction = CEILING / v.abs();
                limited = true;
            }
            *s = v * self.reduction;
        }
        limited
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tone(rate: u32, hz: f64, channels: usize) -> Vec<i16> {
        (0..rate as usize)
            .flat_map(|i| {
                let v = (2.0 * PI * hz * i as f64 / rate as f64).sin() * 16_384.0;
                std::iter::repeat_n(v as i16, channels)
            })
            .collect()
    }

    #[test]
    fn resamples_common_rates_and_rejects_aliasing() {
        for (rate, channels) in [
            (48_000, 2),
            (44_100, 2),
            (16_000, 1),
            (8_000, 1),
            (96_000, 8),
        ] {
            let mut r = ToMono16k::new(rate, channels);
            let mut out = Vec::new();
            for block in tone(rate, 440.0, channels as usize).chunks(480 * channels as usize) {
                r.push(block, &mut out);
            }
            assert!(
                (out.len() as i64 - 16_000).abs() < 80,
                "{rate}: {}",
                out.len()
            );
            // tom de meia escala: RMS −9 dBFS
            assert!((rms_db(&out[500..15_000]) + 9.03).abs() < 0.3, "{rate}");
        }
        // 12 kHz não cabe em 16 kHz de taxa: some, em vez de virar 4 kHz
        let mut r = ToMono16k::new(48_000, 1);
        let mut out = Vec::new();
        r.push(&tone(48_000, 12_000.0, 1), &mut out);
        assert!(rms_db(&out[500..]) < -60.0);
    }

    #[test]
    fn gain_never_passes_the_ceiling() {
        let mut g = Gain::new(30.0);
        let mut x: Vec<f32> = (0..16_000).map(|i| (i as f32 * 0.05).sin() * 0.5).collect();
        assert!(g.apply(&mut x));
        assert!(x.iter().all(|v| v.abs() <= CEILING + 1e-4));
        let mut quiet: Vec<f32> = (0..16_000)
            .map(|i| (i as f32 * 0.05).sin() * 0.01)
            .collect();
        let mut g = Gain::new(6.0);
        assert!(!g.apply(&mut quiet));
        assert!((rms_db(&quiet) + 37.0).abs() < 0.3);
    }
}
