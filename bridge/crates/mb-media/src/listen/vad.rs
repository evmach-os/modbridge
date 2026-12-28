//! Detector de fala (Silero VAD, 16 kHz) em Rust puro: decide se 32 ms de áudio são voz.
//!
//! Os pesos oficiais (MIT, 1,2 MB, `assets/silero-vad`) vão embutidos no executável; a rede segue a
//! descrição publicada em `tinygrad_model.py`: STFT como convolução, quatro convoluções, uma LSTM de
//! 128 e uma saída sigmoide. São ~0,7 milhão de multiplicações por janela: roda em CPU sem pesar.

use std::sync::OnceLock;

/// Amostras novas por janela (32 ms a 16 kHz).
pub(crate) const FRAME: usize = 512;
/// Amostras da janela anterior que entram como contexto.
const CONTEXT: usize = 64;
const PAD: usize = 64;
const N_FFT: usize = 256;
const HOP: usize = 128;
const BINS: usize = N_FFT / 2 + 1;
const HIDDEN: usize = 128;

static WEIGHTS: &[u8] = include_bytes!("../../assets/silero-vad/silero_vad_16k.safetensors");

struct Conv {
    weight: Vec<f32>,
    bias: Vec<f32>,
    inputs: usize,
    outputs: usize,
    stride: usize,
}

struct Net {
    stft: Vec<f32>,
    convs: [Conv; 4],
    /// (512 × 128) entrada → portas e estado → portas.
    ih: Vec<f32>,
    hh: Vec<f32>,
    gate_bias: Vec<f32>,
    out: Vec<f32>,
    out_bias: f32,
}

/// Lê um tensor f32 do safetensors embutido (cabeçalho JSON + dados).
fn tensor(header: &serde_json::Value, data: &[u8], name: &str) -> Vec<f32> {
    let range = &header[name]["data_offsets"];
    let at = |i: usize| range[i].as_u64().expect("pesos do VAD embutidos") as usize;
    data[at(0)..at(1)]
        .chunks_exact(4)
        .map(|b| f32::from_le_bytes([b[0], b[1], b[2], b[3]]))
        .collect()
}

fn net() -> &'static Net {
    static NET: OnceLock<Net> = OnceLock::new();
    NET.get_or_init(|| {
        let (len, rest) = WEIGHTS.split_at(8);
        let len = u64::from_le_bytes(len.try_into().expect("8 bytes")) as usize;
        let header: serde_json::Value =
            serde_json::from_slice(&rest[..len]).expect("cabeçalho dos pesos do VAD");
        let data = &rest[len..];
        let t = |name: &str| tensor(&header, data, name);
        let conv = |name: &str, inputs, outputs, stride| Conv {
            weight: t(&format!("{name}.weight")),
            bias: t(&format!("{name}.bias")),
            inputs,
            outputs,
            stride,
        };
        let gate_bias = t("lstm_cell.bias_ih")
            .iter()
            .zip(t("lstm_cell.bias_hh"))
            .map(|(a, b)| a + b)
            .collect();
        Net {
            stft: t("stft_conv.weight"),
            convs: [
                conv("conv1", BINS, 128, 1),
                conv("conv2", 128, 64, 2),
                conv("conv3", 64, 64, 2),
                conv("conv4", 64, 128, 1),
            ],
            ih: t("lstm_cell.weight_ih"),
            hh: t("lstm_cell.weight_hh"),
            gate_bias,
            out: t("final_conv.weight"),
            out_bias: t("final_conv.bias")[0],
        }
    })
}

fn dot(a: &[f32], b: &[f32]) -> f32 {
    // Oito somas independentes: o compilador vetoriza.
    let mut acc = [0f32; 8];
    let (ca, cb) = (a.chunks_exact(8), b.chunks_exact(8));
    let tail: f32 = ca
        .remainder()
        .iter()
        .zip(cb.remainder())
        .map(|(x, y)| x * y)
        .sum();
    for (x, y) in ca.zip(cb) {
        for i in 0..8 {
            acc[i] += x[i] * y[i];
        }
    }
    acc.iter().sum::<f32>() + tail
}

impl Conv {
    /// Convolução de núcleo 3 com preenchimento 1 e ReLU. `x` é (canais × tempo), linha por canal.
    fn run(&self, x: &[f32], time: usize) -> (Vec<f32>, usize) {
        let out_time = (time - 1) / self.stride + 1;
        let mut y = vec![0f32; self.outputs * out_time];
        for (o, row) in y.chunks_exact_mut(out_time).enumerate() {
            let w = &self.weight[o * self.inputs * 3..(o + 1) * self.inputs * 3];
            for (t, value) in row.iter_mut().enumerate() {
                let center = t * self.stride;
                let mut sum = self.bias[o];
                for (c, k) in w.chunks_exact(3).enumerate() {
                    let channel = &x[c * time..(c + 1) * time];
                    if center > 0 {
                        sum += k[0] * channel[center - 1];
                    }
                    sum += k[1] * channel[center];
                    if center + 1 < time {
                        sum += k[2] * channel[center + 1];
                    }
                }
                *value = sum.max(0.0);
            }
        }
        (y, out_time)
    }
}

fn sigmoid(x: f32) -> f32 {
    1.0 / (1.0 + (-x).exp())
}

/// Detector com memória (LSTM): uma instância por fonte.
pub(crate) struct Vad {
    h: [f32; HIDDEN],
    c: [f32; HIDDEN],
    context: [f32; CONTEXT],
}

impl Vad {
    pub(crate) fn new() -> Self {
        Vad {
            h: [0.0; HIDDEN],
            c: [0.0; HIDDEN],
            context: [0.0; CONTEXT],
        }
    }

    /// Esquece o que ouviu (trecho novo, sem ligação com o anterior).
    pub(crate) fn reset(&mut self) {
        *self = Self::new();
    }

    /// Probabilidade (0 a 1) de haver voz nestas [`FRAME`] amostras (f32, −1 a 1).
    pub(crate) fn probability(&mut self, frame: &[f32]) -> f32 {
        assert_eq!(frame.len(), FRAME);
        let net = net();
        let mut x = Vec::with_capacity(CONTEXT + FRAME + PAD);
        x.extend_from_slice(&self.context);
        x.extend_from_slice(frame);
        self.context.copy_from_slice(&frame[FRAME - CONTEXT..]);
        // Preenchimento por reflexão à direita (sem repetir a última amostra).
        let last = x.len() - 1;
        for i in 1..=PAD {
            x.push(x[last - i]);
        }

        let time = (x.len() - N_FFT) / HOP + 1;
        let mut spectrum = vec![0f32; BINS * time];
        for t in 0..time {
            let window = &x[t * HOP..t * HOP + N_FFT];
            for b in 0..BINS {
                let re = dot(&net.stft[b * N_FFT..(b + 1) * N_FFT], window);
                let im = dot(
                    &net.stft[(b + BINS) * N_FFT..(b + BINS + 1) * N_FFT],
                    window,
                );
                spectrum[b * time + t] = (re * re + im * im).sqrt();
            }
        }
        let (mut y, mut t) = (spectrum, time);
        for conv in &net.convs {
            (y, t) = conv.run(&y, t);
        }
        debug_assert_eq!((y.len(), t), (HIDDEN, 1));

        // LSTM: portas na ordem entrada, esquecimento, candidato, saída.
        let mut gates = [0f32; 4 * HIDDEN];
        for (g, value) in gates.iter_mut().enumerate() {
            *value = net.gate_bias[g]
                + dot(&net.ih[g * HIDDEN..(g + 1) * HIDDEN], &y)
                + dot(&net.hh[g * HIDDEN..(g + 1) * HIDDEN], &self.h);
        }
        for i in 0..HIDDEN {
            let input = sigmoid(gates[i]);
            let forget = sigmoid(gates[HIDDEN + i]);
            let candidate = gates[2 * HIDDEN + i].tanh();
            let output = sigmoid(gates[3 * HIDDEN + i]);
            self.c[i] = forget * self.c[i] + input * candidate;
            self.h[i] = output * self.c[i].tanh();
        }
        let sum: f32 = self
            .h
            .iter()
            .zip(&net.out)
            .map(|(h, w)| h.max(0.0) * w)
            .sum();
        sigmoid(sum + net.out_bias)
    }
}
