//! O que roda a cada quadro não aloca e cabe folgado nos 8 ms de 120 Hz, com a tabela cheia.

use std::alloc::{GlobalAlloc, Layout, System};
use std::cell::Cell;
use std::time::Instant;

use mb_gesture::Pose;
use mb_vr_rules::{
    Anchor, Catalog, Fit, Follow, Frame, HandFrame, MAX_TOTAL, Reader, RuleSpec, Rules, Slot, When,
};

struct Counting;

thread_local!(static ALLOCS: Cell<usize> = const { Cell::new(0) });

unsafe impl GlobalAlloc for Counting {
    unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
        let _ = ALLOCS.try_with(|n| n.set(n.get() + 1));
        unsafe { System.alloc(layout) }
    }
    unsafe fn dealloc(&self, at: *mut u8, layout: Layout) {
        unsafe { System.dealloc(at, layout) }
    }
}

#[global_allocator]
static COUNTING: Counting = Counting;

#[test]
fn a_full_table_costs_microseconds_and_never_allocates() {
    let anchors = [Anchor::Body, Anchor::Head, Anchor::OtherHand];
    let whens = [When::Press, When::Hold, When::Release, When::Move];
    let rules: Vec<_> = (0..MAX_TOTAL)
        .map(|i| {
            let spec = RuleSpec {
                name: format!("r{i}"),
                anchor: anchors[i % 3],
                // De quatro em quatro no mesmo lugar, e todos perto por onde a mão passa.
                at: Some([(i / 12) as f32 * 0.05, -0.3, 0.1]),
                radius: 0.5,
                when: whens[i / 3 % 4],
                ..RuleSpec::default()
            };
            (1 + (i / 32) as u32, spec)
        })
        .collect();
    let slot = Slot::default();
    slot.set(Rules::build(&Catalog::default(), &rules).expect("tabela boa"));

    let (mut follow, mut reader) = (Follow::default(), Reader::new());
    let frame = |i: u32| {
        let t = f64::from(i) / 120.0;
        let (sin, cos) = (t * 3.0).sin_cos();
        let pose = |x: f64| Pose {
            position: [(x + sin * 0.3) as f32, (1.3 + cos * 0.2) as f32, -0.1],
            rotation: [0.0, 0.1, 0.0, 0.995],
        };
        let hand = |x| HandFrame {
            pose: Some(pose(x)),
            buttons: [if i % 90 < 80 { 1.0 } else { 0.0 }; 3],
        };
        Frame {
            time_s: t,
            playing: true,
            head: Some(Pose {
                position: [0.0, 1.7, 0.0],
                ..pose(0.0)
            }),
            hands: [hand(-0.1), hand(0.1)],
        }
    };
    const N: u32 = 20_000;
    let mut fired = 0;
    let before = ALLOCS.get();
    let start = Instant::now();
    for i in 0..N {
        reader.step(follow.get(&slot), &frame(i), &Fit::default(), |_| {
            fired += 1
        });
    }
    let each = start.elapsed() / N;
    assert_eq!(ALLOCS.get(), before, "alocou no quadro");
    assert!(fired > 1000, "a tabela precisa trabalhar: {fired}");
    println!("{MAX_TOTAL} regras, duas mãos, três botões: {each:?} por quadro, {fired} saíram");
    // Folga para compilação de debug e máquina ocupada: 5% do quadro.
    assert!(each.as_micros() < 400, "{each:?}");
}
