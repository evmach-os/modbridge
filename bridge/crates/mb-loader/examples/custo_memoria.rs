//! Quanto custa ler e escrever na memória do próprio processo, numa região pequena e numa grande como as dos jogos.
#[cfg(windows)]
fn main() {
    use mb_loader::memory::{Memory, ProcessMemory};
    use std::hint::black_box;
    use std::time::Instant;
    let time = |what: &str, f: &mut dyn FnMut()| {
        let from = Instant::now();
        (0..2000).for_each(|_| f());
        println!(
            "{what}: {:.3} us",
            from.elapsed().as_secs_f64() * 1e6 / 2000.0
        );
    };
    for mb in [1usize, 64, 1024] {
        let mut room = vec![1u8; mb << 20];
        let at = room.as_mut_ptr().expose_provenance() as u64 + 4096;
        let m = ProcessMemory;
        time(&format!("{mb} MB, ler 8"), &mut || {
            black_box(m.u64(at));
        });
        time(&format!("{mb} MB, ler 4096"), &mut || {
            black_box(m.block(at, 4096));
        });
        time(&format!("{mb} MB, escrever 8"), &mut || {
            black_box(m.write(at, &[2; 8]));
        });
        black_box(&room);
    }
}
#[cfg(not(windows))]
fn main() {}
