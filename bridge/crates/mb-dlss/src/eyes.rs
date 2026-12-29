//! Um DLSS para cada imagem lado a lado, com o seu histórico. Refaz os dois quando o tamanho muda.

use std::time::{Duration, Instant};

use crate::{Api, Camera, Frame, Guide, Mode, Runtime, Setup, Upscaler};

/// Depois disto a placa já não usa o que foi trocado.
const LINGER: Duration = Duration::from_secs(2);

/// O que muda de uma imagem para a outra.
#[derive(Debug, Clone, Copy, Default)]
pub struct View {
    /// Ver [`Frame::motion_scale`].
    pub motion_scale: [f32; 2],
    /// Ver [`Frame::jitter`].
    pub jitter: [f32; 2],
    pub camera: Camera,
}

/// As texturas só de uma vista, que começam no canto.
#[derive(Debug)]
pub struct Own<R> {
    /// `None` = a parte dela na inteira.
    pub motion: Option<R>,
    pub guides: Vec<(Guide, R)>,
}

impl<R> Default for Own<R> {
    fn default() -> Self {
        Self {
            motion: None,
            guides: Vec::new(),
        }
    }
}

pub struct Eyes<A: Api + 'static> {
    runtime: &'static Runtime<A>,
    ready: Vec<Upscaler<'static, A>>,
    whole: Option<(Setup, usize)>,
    old: Vec<(Instant, Vec<Upscaler<'static, A>>)>,
}

impl<A: Api + 'static> Eyes<A> {
    /// O `runtime` fica até o processo fechar, como a biblioteca.
    pub fn new(runtime: Runtime<A>) -> Self {
        let [one] = Self::several(runtime);
        one
    }

    /// Vários com a mesma biblioteca, cada um com os seus históricos.
    pub fn several<const N: usize>(runtime: Runtime<A>) -> [Self; N] {
        let runtime = &*Box::leak(Box::new(runtime));
        std::array::from_fn(|_| Self {
            runtime,
            ready: Vec::new(),
            whole: None,
            old: Vec::new(),
        })
    }

    /// Amplia as imagens lado a lado, uma para cada vista. `setup` e `frame` falam da imagem inteira.
    /// `own`: por vista, o que não deve ser lido da inteira.
    /// Devolve se os históricos começaram agora.
    ///
    /// # Safety
    /// Ver [`Upscaler::draw`].
    pub unsafe fn draw(
        &mut self,
        commands: &A::Commands,
        setup: Setup,
        views: &[View],
        own: &[Own<A::Resource>],
        frame: &Frame<'_, A::Resource>,
    ) -> Result<bool, String> {
        self.old.retain(|(at, _)| at.elapsed() < LINGER);
        let count = views.len().max(1);
        let fresh = self.whole != Some((setup, count));
        if fresh {
            self.whole = None;
            let old = std::mem::take(&mut self.ready);
            if !old.is_empty() {
                self.old.push((Instant::now(), old));
            }
            let one = part(setup, count);
            for _ in 0..count {
                self.ready.push(self.runtime.upscaler(commands, one)?);
            }
            self.whole = Some((setup, count));
        }
        for (i, (dlss, view)) in self.ready.iter_mut().zip(views).enumerate() {
            let one = dlss.setup();
            let aside = |from: [u32; 2], width: u32| [from[0] + i as u32 * width, from[1]];
            let guides: Vec<_> = (frame.guides.iter())
                .map(|(g, r, from)| (*g, *r, aside(*from, one.input[0])))
                .chain(
                    own.get(i)
                        .into_iter()
                        .flat_map(|o| &o.guides)
                        .map(|(g, r)| (*g, r, [0; 2])),
                )
                .collect();
            let motion = own.get(i).and_then(|o| o.motion.as_ref());
            let frame = Frame {
                motion: motion.unwrap_or(frame.motion),
                motion_scale: view.motion_scale,
                jitter: view.jitter,
                camera: view.camera,
                guides: &guides,
                color_from: aside(frame.color_from, one.input[0]),
                depth_from: aside(frame.depth_from, one.input[0]),
                motion_from: match motion {
                    Some(_) => [0; 2],
                    None => aside(frame.motion_from, one.input[0]),
                },
                output_from: aside(frame.output_from, one.output[0]),
                reset: frame.reset || fresh,
                ..*frame
            };
            // SAFETY: contrato desta função.
            unsafe { dlss.draw(commands, &frame) }?;
        }
        Ok(fresh)
    }
}

fn part(whole: Setup, count: usize) -> Setup {
    let one = |[w, h]: [u32; 2]| [w / count as u32, h];
    Setup {
        input: one(whole.input),
        output: one(whole.output),
        ..whole
    }
}

impl Mode {
    /// O modo cujo tamanho chega mais perto do que o jogo desenhou.
    pub fn of(input: [u32; 2], output: [u32; 2]) -> Self {
        const ALL: [Mode; 5] = [
            Mode::Dlaa,
            Mode::Quality,
            Mode::Balanced,
            Mode::Performance,
            Mode::Ultra,
        ];
        *ALL.iter()
            .min_by_key(|m| m.input(output)[1].abs_diff(input[1]))
            .expect("a lista não é vazia")
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_mode_comes_from_the_size() {
        let of = |h| Mode::of([h * 2, h], [4128, 2208]);
        assert_eq!(of(2208), Mode::Dlaa);
        assert_eq!(of(1479), Mode::Quality);
        assert_eq!(of(1281), Mode::Balanced);
        assert_eq!(of(1100), Mode::Performance);
        assert_eq!(of(700), Mode::Ultra);
    }

    #[test]
    fn two_eyes_split_the_width() {
        let whole = Setup {
            mode: Mode::Quality,
            input: [2752, 1472],
            output: [4128, 2208],
            hdr: true,
            depth_reversed: true,
            noise: Default::default(),
        };
        let one = part(whole, 2);
        assert_eq!((one.input, one.output), ([1376, 1472], [2064, 2208]));
        assert_eq!(part(whole, 1), whole);
    }
}
