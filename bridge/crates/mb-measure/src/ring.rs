//! O tempo de cada quadro, guardado pela thread do jogo sem trava, sem alocar e sem disco: uma leitura do relógio e uma gravação em
//! memória. Outra thread leva tudo embora, uma vez por segundo.

use std::sync::OnceLock;
use std::sync::atomic::{AtomicU64, Ordering::*, fence};
use std::time::Instant;

/// Mais que um segundo de qualquer jogo. O que passar disso é contado como perdido.
const SIZE: u64 = 2048;
const NONE: u64 = u64::MAX;

/// Um quadro: do começo dele ao começo do próximo.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Frame {
    pub wait_us: u32,
    /// Quanto dele foi do conector, até 65 ms. `None` = não medido.
    pub ours_us: Option<u16>,
    /// O trecho do conector que mais gastou, na lista de nomes dele.
    pub hook: Option<u8>,
    /// Menu, carregamento, cena parada: não é o andamento do jogo.
    pub aside: bool,
}

impl Frame {
    pub fn seconds(&self) -> f32 {
        self.wait_us as f32 / 1e6
    }

    /// Cabe num número só, e por isso outra thread nunca o lê pela metade.
    pub fn pack(self) -> u64 {
        let ours = self.ours_us.map_or(u16::MAX, |us| us.min(u16::MAX - 1));
        let hook = self.hook.unwrap_or(u8::MAX);
        u64::from(self.wait_us)
            | u64::from(ours) << 32
            | u64::from(hook) << 48
            | u64::from(self.aside) << 56
    }

    pub fn unpack(from: u64) -> Self {
        let (ours, hook) = ((from >> 32) as u16, (from >> 48) as u8);
        Self {
            wait_us: from as u32,
            ours_us: (ours != u16::MAX).then_some(ours),
            hook: (hook != u8::MAX).then_some(hook),
            aside: from >> 56 & 1 == 1,
        }
    }
}

/// A fila. Só uma thread por vez pode chamar [`Ring::frame`].
pub struct Ring {
    slots: [AtomicU64; SIZE as usize],
    head: AtomicU64,
    /// Quando o último quadro começou, em nanossegundos desde o primeiro uso.
    last: AtomicU64,
    epoch: OnceLock<Instant>,
}

impl Ring {
    #[allow(clippy::new_without_default)]
    pub const fn new() -> Self {
        Self {
            slots: [const { AtomicU64::new(0) }; SIZE as usize],
            head: AtomicU64::new(0),
            last: AtomicU64::new(NONE),
            epoch: OnceLock::new(),
        }
    }

    /// Um quadro começou agora. O resto fala do que acabou: quanto dele foi do conector e o trecho mais caro, e se estava fora do jogo.
    pub fn frame(&self, ours: Option<(u32, u8)>, aside: bool) {
        let epoch = self.epoch.get_or_init(Instant::now);
        let now = epoch.elapsed().as_nanos() as u64;
        let before = self.last.swap(now, Relaxed);
        if before == NONE {
            return;
        }
        let frame = Frame {
            wait_us: u32::try_from(now.saturating_sub(before) / 1000).unwrap_or(u32::MAX),
            ours_us: ours.map(|(us, _)| us.min(u32::from(u16::MAX)) as u16),
            hook: ours.map(|(_, hook)| hook),
            aside,
        };
        let head = self.head.load(Relaxed);
        // `Release` nos dois: quem ler um quadro novo no lugar de um velho também vê que a fila andou.
        self.slots[(head % SIZE) as usize].store(frame.pack(), Release);
        self.head.store(head + 1, Release);
    }

    /// Os quadros desde `from`, que avança, e quantos se perderam porque ninguém os buscou a tempo.
    pub fn take(&self, from: &mut u64) -> (Vec<Frame>, u64) {
        let head = self.head.load(Acquire);
        // Uma casa de folga: o jogo pode estar gravando na mais antiga.
        let oldest = |head: u64| head.saturating_sub(SIZE - 1);
        let first = (*from).max(oldest(head));
        let read = |i: u64| self.slots[(i % SIZE) as usize].load(Relaxed);
        let mut all: Vec<_> = (first..head).map(|i| Frame::unpack(read(i))).collect();
        fence(Acquire);
        // O jogo andou durante a leitura: as mais antigas podem ser outras.
        let gone = oldest(self.head.load(Relaxed)).clamp(first, head) - first;
        all.drain(..gone as usize);
        let missed = first + gone - *from;
        *from = head;
        (all, missed)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    #[test]
    fn a_frame_survives_the_packing() {
        for frame in [
            Frame::default(),
            Frame {
                wait_us: u32::MAX,
                ours_us: Some(65_534),
                hook: Some(254),
                aside: true,
            },
            Frame {
                wait_us: 16_000,
                ours_us: Some(0),
                hook: Some(0),
                aside: false,
            },
        ] {
            assert_eq!(Frame::unpack(frame.pack()), frame);
        }
    }

    #[test]
    fn each_frame_goes_from_one_start_to_the_next() {
        let ring = Ring::new();
        let mut from = 0;
        ring.frame(None, false);
        assert_eq!(ring.take(&mut from), (Vec::new(), 0));
        std::thread::sleep(Duration::from_millis(5));
        ring.frame(Some((120, 2)), true);
        let (all, missed) = ring.take(&mut from);
        assert_eq!((all.len(), missed), (1, 0));
        assert!((5_000..500_000).contains(&all[0].wait_us), "{all:?}");
        assert_eq!((all[0].ours_us, all[0].hook), (Some(120), Some(2)));
        assert!(all[0].aside);
        assert!(ring.take(&mut from).0.is_empty(), "já foi levado");
    }

    #[test]
    fn what_nobody_took_in_time_is_counted() {
        let ring = Ring::new();
        let mut from = 0;
        for _ in 0..=SIZE + 100 {
            ring.frame(None, false);
        }
        let (all, missed) = ring.take(&mut from);
        assert_eq!(all.len() as u64 + missed, SIZE + 100);
        assert_eq!(missed, 101);
    }

    #[test]
    fn the_reader_never_sees_a_frame_in_half() {
        static RING: Ring = Ring::new();
        let game = std::thread::spawn(|| {
            for i in 0..200_000u32 {
                RING.frame(Some((i % 60_000, (i % 200) as u8)), i % 2 == 0);
            }
        });
        let (mut from, mut seen, mut lost) = (0, 0, 0);
        loop {
            let done = game.is_finished();
            let (all, missed) = RING.take(&mut from);
            for pair in all.windows(2) {
                let next = (pair[0].ours_us.unwrap() + 1) % 60_000;
                assert_eq!(pair[1].ours_us, Some(next), "fora de ordem");
            }
            (seen, lost) = (seen + all.len() as u64, lost + missed);
            if done {
                break;
            }
        }
        assert_eq!(seen + lost, 199_999);
    }

    /// O custo por quadro. O limite do plano é 0,02 ms; a folga aqui é a de uma máquina de testes ocupada.
    #[test]
    fn a_frame_costs_almost_nothing() {
        const TIMES: u32 = 100_000;
        let ring = Ring::new();
        let begun = Instant::now();
        for _ in 0..TIMES {
            ring.frame(Some((10, 1)), false);
        }
        let each = begun.elapsed() / TIMES;
        println!("registro: {each:?} por quadro");
        assert!(each < Duration::from_micros(20), "{each:?}");
    }
}
