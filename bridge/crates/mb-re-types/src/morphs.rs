//! As malhas que se deformam (o rosto) quando o mesmo instante é desenhado duas vezes, uma para cada olho.
//!
//! O motor guarda mais de uma cópia dos pontos de cada uma e lê a do número do desenho. No segundo desenho a cópia da vez fica com uma pose
//! antiga: o rosto aparece fora do lugar, só num olho. Aqui as cópias mudam de lugar entre os dois desenhos, em todas as malhas de uma vez: a da
//! vez passa a ser a que o primeiro calculou, e a do desenho de antes, que diz para onde cada ponto andou, a do instante anterior.
//!
//! Nada fica guardado de um quadro para o outro: a lista é a do motor, lida na hora.

use mb_loader::memory::{Memory, is_object_address, u32_at};

use crate::find::{all, one};

/// Mais do que isto de rostos numa cena é leitura errada.
const MOST: u32 = 512;
/// Quantas cópias cabem no lugar delas.
const COPIES: u32 = 4;

/// Onde o motor guarda isso. Os dois donos e a conta das cópias são distâncias do começo do executável; o resto, de dentro de cada objeto.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Morphs {
    renderer: u64,
    drawing: u64,
    copies: u64,
    meshes: u64,
    work: u64,
    lists: u64,
    faces: u64,
    count: u64,
    instances: u64,
    mesh: u64,
    shape: u64,
    /// Ligado: a malha usa uma cópia só, à parte.
    fixed: u64,
    slots: u64,
}

/// Um lugar e o que passa a ficar nele.
type Put = (u64, u64);

impl Morphs {
    /// `to(trecho, i)`: para onde aponta a distância escrita em `i`.
    pub(crate) fn find(code: &[u8], to: impl Fn(&[u8], usize) -> i64) -> Option<Self> {
        let only =
            |pattern| one(all(code, pattern).map(|b| b.as_ptr().addr() - code.as_ptr().addr()));
        let only = |pattern| only(pattern).map(|at| &code[at..]);
        let read = only(
            "80 79 ?? 00 48 8B DA 74 0C 48 8B 89 ?? ?? 00 00 48 89 0A EB 20 48 8B 05 ?? ?? ?? ?? 33 D2 8B 80 ?? ?? 00 00 F7 35 ?? ?? ?? ?? 48 8B 8C D1 ?? ?? 00 00",
        )?;
        let turn = only(
            "80 B8 ?? ?? 00 00 00 0F 84 ?? ?? ?? ?? 41 8B 6E ?? F0 49 0F C1 8F ?? ?? 00 00 48 3B CD 0F 8D ?? ?? ?? ?? 66 90 41 80 7D ?? 00 49 8B 46 ?? 0F B7 0C 48 49 8B 45 ?? 48 8B 3C C8 48 8B 77 ??",
        )?;
        let shape = only(
            "48 83 B9 ?? ?? 00 00 00 49 8B F9 49 8B F0 48 8B EA 48 8B D9 0F 84 ?? ?? ?? ?? 80 B9 ?? ?? 00 00 00",
        )?;
        let owner = only("4C 8B 25 ?? ?? ?? ?? 4D 89 6B D8 4C 8B 2D ?? ?? ?? ?? 4D 89 73 D0")?;
        let work = only("48 8B 81 ?? ?? 00 00 48 8B D9 80 78 ?? 00 75 08 33 C0 48 83 C4 20 5B C3")?;
        let lists =
            only("4C 8B 72 ?? 4D 8B E0 4C 8B FA B9 01 00 00 00 80 B8 ?? ?? 00 00 00 0F 84")?;
        let place = |b, at| u64::try_from(to(b, at)).ok();
        let wide = |b: &[u8], at| u32_at(b, at).map(u64::from);
        let short = |b: &[u8], at: usize| u64::from(b[at]);
        Some(Self {
            renderer: place(read, 24)?,
            drawing: wide(read, 32)?,
            copies: place(read, 38)?,
            meshes: place(owner, 3)?,
            work: wide(work, 3)?,
            lists: short(lists, 3),
            faces: short(turn, 45),
            count: short(turn, 16),
            instances: short(turn, 53),
            mesh: short(turn, 61),
            shape: wide(shape, 3)?,
            fixed: short(read, 2),
            slots: wide(read, 46)?,
        })
    }

    /// O que trocar para o segundo desenho ler o que o primeiro calculou.
    fn swaps(&self, m: &impl Memory, base: u64) -> Vec<[Put; 3]> {
        let look = || {
            let copies = m.u32(base + self.copies)?;
            // Com uma cópia só, os dois desenhos já leem a mesma.
            if !(2..=COPIES).contains(&copies) {
                return None;
            }
            let now = m.u32(m.ptr(base + self.renderer)? + self.drawing)?;
            let slot = |drawing: u32| self.slots + u64::from(drawing % copies) * 8;
            // Com duas cópias, a do instante anterior é a mesma da vez.
            let before = slot(now.checked_sub(2)?);
            let (first, second) = (slot(now - 1), slot(now));
            let meshes = m.ptr(base + self.meshes)?;
            let instances = m.ptr(meshes + self.instances)?;
            let lists = m.ptr(m.ptr(meshes + self.work)? + self.lists)?;
            let count = m.u32(lists + self.count).filter(|n| *n <= MOST)?;
            let list = m.block(m.ptr(lists + self.faces)?, count as usize * 2)?;
            let swap = |at: &[u8; 2]| {
                let at = u64::from(u16::from_le_bytes(*at));
                let mesh = m.ptr(m.ptr(instances + at * 8)? + self.mesh)?;
                let shape = m.ptr(mesh + self.shape)?;
                if m.u8(shape + self.fixed)? != 0 {
                    return None;
                }
                // A que acabou de nascer ainda não tem todas, e fica como está.
                let copy = |at| m.ptr(shape + at).filter(|p| is_object_address(*p));
                let (made, last, old) = (copy(first)?, copy(before)?, copy(second)?);
                // Nesta ordem, com duas cópias a última escrita desfaz a primeira.
                Some([
                    (shape + before, old),
                    (shape + first, last),
                    (shape + second, made),
                ])
            };
            Some(list.as_chunks().0.iter().filter_map(swap).collect())
        };
        look().unwrap_or_default()
    }

    /// Entre os dois desenhos do mesmo instante, com o número do segundo já valendo e antes de ele começar. Devolve quantas malhas trocaram.
    ///
    /// # Safety
    /// Só na thread do motor, nessa hora, quando nenhum desenho está em andamento; `base` é onde o executável está.
    #[cfg(windows)]
    pub unsafe fn share(&self, base: u64) -> usize {
        let swaps = self.swaps(&mb_loader::memory::ProcessMemory, base);
        for (at, value) in swaps.iter().flatten() {
            // SAFETY: os lugares são da mesma malha, acabaram de ser lidos, e só trocam entre si: cada cópia continua com um dono.
            unsafe { mb_loader::memory::poke(*at, *value) };
        }
        swaps.len()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::HashMap;

    const AT: Morphs = Morphs {
        renderer: 0x10,
        drawing: 0x20,
        copies: 0x18,
        meshes: 0x20,
        work: 0xC8,
        lists: 0x18,
        faces: 0x70,
        count: 0x78,
        instances: 0x78,
        mesh: 0x40,
        shape: 0x460,
        fixed: 0x34,
        slots: 0x1D8,
    };
    const BASE: u64 = 0x1_4000_0000;
    const RENDERER: u64 = 0x2_0000_0000;
    const MESHES: u64 = 0x2_1000_0000;
    const WORK: u64 = 0x2_2000_0000;
    const LISTS: u64 = 0x2_3000_0000;
    const FACES: u64 = 0x2_4000_0000;
    const INSTANCES: u64 = 0x2_5000_0000;
    const FIRST: u64 = 0x3_0000_0000;

    struct Fake(HashMap<u64, u8>);

    impl Fake {
        fn put(&mut self, at: u64, bytes: &[u8]) {
            self.0.extend((at..).zip(bytes.iter().copied()));
        }

        fn wide(&mut self, at: u64, value: u64) {
            self.put(at, &value.to_le_bytes());
        }

        /// Uma cena com `faces` rostos, no desenho `now`, com `copies` cópias de cada um.
        fn new(now: u32, copies: u32, faces: u16) -> Self {
            let mut all = Self(HashMap::new());
            all.wide(BASE + AT.renderer, RENDERER);
            all.put(RENDERER + AT.drawing, &now.to_le_bytes());
            all.put(BASE + AT.copies, &copies.to_le_bytes());
            all.wide(BASE + AT.meshes, MESHES);
            all.wide(MESHES + AT.work, WORK);
            all.wide(MESHES + AT.instances, INSTANCES);
            all.wide(WORK + AT.lists, LISTS);
            all.wide(LISTS + AT.faces, FACES);
            all.put(LISTS + AT.count, &u32::from(faces).to_le_bytes());
            for i in 0..faces {
                all.put(FACES + u64::from(i) * 2, &i.to_le_bytes());
                let own = FIRST + u64::from(i) * 0x10_0000;
                all.wide(INSTANCES + u64::from(i) * 8, own);
                all.wide(own + AT.mesh, own + 0x1000);
                all.wide(own + 0x1000 + AT.shape, own + 0x2000);
                all.put(own + 0x2000 + AT.fixed, &[0]);
                for copy in 0..u64::from(copies) {
                    all.wide(slot(i, copy), copy_of(i, copy));
                }
            }
            all
        }

        fn swap(&mut self) -> usize {
            let swaps = AT.swaps(self, BASE);
            for (at, value) in swaps.iter().flatten() {
                self.wide(*at, *value);
            }
            swaps.len()
        }

        fn read_by(&self, face: u16, drawing: u32, copies: u32) -> u64 {
            self.u64(slot(face, u64::from(drawing % copies))).unwrap()
        }
    }

    fn slot(face: u16, copy: u64) -> u64 {
        FIRST + u64::from(face) * 0x10_0000 + 0x2000 + AT.slots + copy * 8
    }

    fn copy_of(face: u16, copy: u64) -> u64 {
        0x4_0000_0000 + u64::from(face) * 0x1000 + copy * 0x100
    }

    impl Memory for Fake {
        fn read(&self, at: u64, buf: &mut [u8]) -> bool {
            (at..).zip(buf).all(|(at, to)| {
                let found = self.0.get(&at);
                found.map(|b| *to = *b).is_some()
            })
        }
    }

    #[test]
    fn the_second_eye_reads_what_the_first_one_made_in_every_face() {
        for copies in 2..=4 {
            for now in [2, 3, 7, 8, 9] {
                let mut all = Fake::new(now, copies, 3);
                let made: Vec<_> = (0..3).map(|f| all.read_by(f, now - 1, copies)).collect();
                assert_eq!(all.swap(), 3);
                let second: Vec<_> = (0..3).map(|f| all.read_by(f, now, copies)).collect();
                assert_eq!(second, made, "{copies} cópias, desenho {now}");
            }
        }
    }

    /// O desenho lê também a cópia do desenho de antes: tem de ser a do instante anterior, nos dois olhos, ou a imagem ganha rastro.
    #[test]
    fn the_pose_before_is_the_one_from_the_instant_before_in_both_eyes() {
        for copies in 2..=4 {
            let mut all = Fake::new(3, copies, 1);
            let mut before = None;
            for instant in 1..14 {
                let first = instant * 2 + 1;
                let made = all.read_by(0, first, copies);
                let said = format!("{copies} cópias, instante {instant}");
                // O que o primeiro olho escreve não pode ser o que ele lê como o instante anterior.
                assert_ne!(Some(made), before, "{said}");
                if before.is_some() {
                    assert_eq!(Some(all.read_by(0, first - 1, copies)), before, "{said}");
                }
                all.put(RENDERER + AT.drawing, &(first + 1).to_le_bytes());
                assert_eq!(all.swap(), 1);
                assert_eq!(all.read_by(0, first + 1, copies), made, "{said}");
                if before.is_some() {
                    assert_eq!(Some(all.read_by(0, first, copies)), before, "{said}");
                }
                before = Some(made);
                let kept = (0..u64::from(copies)).map(|i| all.u64(slot(0, i)).unwrap());
                let kept: std::collections::HashSet<_> = kept.collect();
                assert_eq!(
                    kept.len(),
                    copies as usize,
                    "cada cópia continua num lugar só"
                );
            }
        }
    }

    #[test]
    fn one_copy_or_a_strange_count_changes_nothing() {
        for copies in [0, 1, 5, 900] {
            let mut all = Fake::new(8, 2, 2);
            all.put(BASE + AT.copies, &u32::to_le_bytes(copies));
            assert_eq!(all.swap(), 0);
        }
        let mut all = Fake::new(8, 2, 2);
        all.put(LISTS + AT.count, &u32::MAX.to_le_bytes());
        assert_eq!(all.swap(), 0);
        assert_eq!(Fake(HashMap::new()).swap(), 0);
    }

    /// Uma malha que sumiu, ou que ainda não ficou pronta, não impede as outras.
    #[test]
    fn a_face_that_left_or_just_arrived_is_skipped_alone() {
        let mut gone = Fake::new(8, 2, 3);
        gone.wide(INSTANCES + 8, 0);
        assert_eq!(gone.swap(), 2);
        let mut fresh = Fake::new(8, 2, 3);
        fresh.wide(slot(1, 1), 0);
        assert_eq!(fresh.swap(), 2);
        assert_eq!(fresh.read_by(1, 0, 2), copy_of(1, 0));
        let mut fixed = Fake::new(8, 2, 3);
        fixed.put(FIRST + 0x10_0000 + 0x2000 + AT.fixed, &[1]);
        assert_eq!(fixed.swap(), 2);
    }
}
