//! O que a pessoa escolheu levar em cada lugar do corpo, pelo painel da palma. Um toque nunca muda o que está na mão.
//!
//! Sem escolha nenhuma vale a arrumação do jogo ([`crate::holster`]). A escolha fica num arquivo nosso, por save.

use std::fs;
use std::io;
use std::path::PathBuf;

use crate::body::Place;
use crate::holster::Piece;

/// Uma arma que a pessoa tem.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Weapon {
    /// Igual enquanto for a mesma arma, também depois de carregar o save.
    pub key: u64,
    pub piece: Piece,
}

/// O que um toque faz numa arma que já está no corpo.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Tap {
    /// Tira dali.
    Toggle,
    /// Passa ao outro lugar que serve a ela, e só depois do último sai. Para um jogo com poucas armas, todas no corpo.
    Cycle,
}

/// O que um toque fez.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Moved {
    To(Place),
    Off,
}

/// Os lugares que servem a cada arma, do melhor ao pior.
fn own(piece: Piece) -> &'static [Place] {
    use Place::*;
    match piece {
        Piece::Knife => &[OtherChest],
        Piece::Club => &[OtherHip],
        Piece::Pistol => &[Hip, OtherHip],
        Piece::Great | Piece::Long => &[Shoulder, OtherShoulder, Back],
        Piece::Grenade => &[Chest],
    }
}

/// Marca curta para o painel. O corpo do canhoto fica no espelho.
pub fn mark(place: Place, left_handed: bool) -> &'static str {
    use Place::*;
    match (place, left_handed) {
        (Hip, false) | (OtherHip, true) => "quadril D",
        (OtherHip, false) | (Hip, true) => "quadril E",
        (Shoulder, false) | (OtherShoulder, true) => "ombro D",
        (OtherShoulder, false) | (Shoulder, true) => "ombro E",
        (Chest, false) | (OtherChest, true) => "peito D",
        (OtherChest, false) | (Chest, true) => "peito E",
        (Back, _) => "costas",
        (Belly, _) => "barriga",
        (Arm, _) => "braço",
        (Temple | Neck, _) => "",
    }
}

const NAMES: [(Place, &str); 7] = [
    (Place::Shoulder, "shoulder"),
    (Place::OtherShoulder, "other_shoulder"),
    (Place::Hip, "hip"),
    (Place::OtherHip, "other_hip"),
    (Place::Back, "back"),
    (Place::Chest, "chest"),
    (Place::OtherChest, "other_chest"),
];
const OFF: &str = "off";
/// Quantas armas lembrar por save: as mais antigas saem.
const KEEP: usize = 64;

/// As escolhas de um save, da mais antiga à mais nova. `None` = fora do corpo.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Rack(Vec<(u64, Option<Place>)>);

impl Rack {
    fn of(&self, key: u64) -> Option<Option<Place>> {
        self.0.iter().find(|c| c.0 == key).map(|c| c.1)
    }

    fn put(&mut self, key: u64, place: Option<Place>) {
        self.0.retain(|c| c.0 != key);
        self.0.push((key, place));
        let extra = self.0.len().saturating_sub(KEEP);
        self.0.drain(..extra);
    }

    /// O lugar de cada arma. `auto`: a arrumação do jogo, na mesma ordem. A arma que a pessoa já não tem não ocupa lugar, e volta ao
    /// dela se reaparecer.
    pub fn places(&self, owned: &[Weapon], auto: &[Option<Place>]) -> Vec<Option<Place>> {
        let mut out: Vec<_> = owned.iter().map(|w| self.of(w.key).flatten()).collect();
        // Uma arma nova, sem escolha: o lugar que o jogo daria, ou outro livre que sirva.
        for (i, weapon) in owned.iter().enumerate() {
            if self.of(weapon.key).is_some() {
                continue;
            }
            let Some(first) = auto.get(i).copied().flatten() else {
                continue;
            };
            let mut good = std::iter::once(&first).chain(own(weapon.piece));
            out[i] = good.find(|p| !out.contains(&Some(**p))).copied();
        }
        out
    }

    /// A pessoa tocou na arma `key`. `now`: onde cada uma está agora, de [`Self::places`]. `room`: os lugares que o jogo tem.
    /// `None` = nada muda: a arma está na mão, ou não tem onde ficar.
    pub fn tap(
        &mut self,
        owned: &[Weapon],
        now: &[Option<Place>],
        room: &[Place],
        in_hand: Option<u64>,
        key: u64,
        way: Tap,
    ) -> Option<Moved> {
        let at = owned.iter().position(|w| w.key == key)?;
        if in_hand == Some(key) {
            return None;
        }
        let fits = |piece| own(piece).iter().copied().filter(|p| room.contains(p));
        let mine: Vec<_> = fits(owned[at].piece).collect();
        let old = now[at];
        let next = match old {
            None => {
                let free = mine.iter().find(|p| !now.contains(&Some(**p)));
                // Cheio: sai a escolhida há mais tempo, e a da mão só se for a única.
                let age = |p: &&Place| {
                    let holder = now.iter().position(|n| *n == Some(**p));
                    let key = holder.map(|i| owned[i].key);
                    let since = self.0.iter().position(|c| Some(c.0) == key);
                    (key == in_hand, since)
                };
                Some(*free.or_else(|| mine.iter().min_by_key(age))?)
            }
            Some(_) if way == Tap::Toggle => None,
            Some(old) => {
                let i = mine.iter().position(|p| *p == old);
                i.map_or(mine.first(), |i| mine.get(i + 1)).copied()
            }
        };
        // Daqui em diante vale o que está à vista, e não a arrumação do jogo: um lugar que ficou vazio não se enche sozinho.
        let mut decided = Self::default();
        std::mem::swap(self, &mut decided);
        let since = |w: &Weapon| decided.0.iter().position(|c| c.0 == w.key);
        let mut order: Vec<_> = owned.iter().zip(now).collect();
        order.sort_by_key(|(w, _)| since(w));
        self.0 = (decided.0.iter().copied())
            .filter(|c| owned.iter().all(|w| w.key != c.0))
            .collect();
        for (weapon, place) in order {
            self.put(weapon.key, *place);
        }
        if let Some(there) = next
            && let Some(other) = now.iter().position(|p| *p == Some(there))
        {
            // A que estava ali fica com outro lugar livre que sirva a ela, ou sai do corpo.
            let taken = |p: &Place| *p == there || Some(*p) != old && now.contains(&Some(*p));
            let goes = fits(owned[other].piece).find(|p| !taken(p));
            self.put(owned[other].key, goes);
        }
        self.put(key, next);
        Some(next.map_or(Moved::Off, Moved::To))
    }
}

/// As escolhas de todos os saves, em disco: uma linha por arma, com o save, a arma e o lugar.
#[derive(Debug, Default)]
pub struct Racks {
    file: PathBuf,
    all: Vec<(String, Rack)>,
}

impl Racks {
    /// Sem arquivo, ou com linhas estragadas, vale o que der para ler.
    pub fn open(file: PathBuf) -> Self {
        let text = fs::read_to_string(&file).unwrap_or_default();
        let mut racks = Self {
            file,
            all: Vec::new(),
        };
        for line in text.lines() {
            let mut parts = line.split('\t');
            let (Some(who), Some(key), Some(name), None) =
                (parts.next(), parts.next(), parts.next(), parts.next())
            else {
                continue;
            };
            let place = NAMES.iter().find(|n| n.1 == name).map(|n| n.0);
            let known = place.is_some() || name == OFF;
            if let Some(key) = u64::from_str_radix(key, 16).ok().filter(|_| known) {
                racks.of(who).put(key, place);
            }
        }
        racks
    }

    /// `who`: o save ou o personagem, sem tabulação nem quebra de linha.
    pub fn of(&mut self, who: &str) -> &mut Rack {
        let at = self.all.iter().position(|r| r.0 == who);
        let at = at.unwrap_or_else(|| {
            self.all.push((who.to_owned(), Rack::default()));
            self.all.len() - 1
        });
        &mut self.all[at].1
    }

    /// Depois de cada toque. Quem lê no meio vê o arquivo de antes, inteiro.
    pub fn save(&self) -> io::Result<()> {
        let mut text = String::new();
        for (who, rack) in &self.all {
            for (key, place) in &rack.0 {
                let name = NAMES.iter().find(|n| Some(n.0) == *place);
                let name = name.map_or(OFF, |n| n.1);
                text += &format!("{who}\t{key:x}\t{name}\n");
            }
        }
        let new = self.file.with_extension("novo");
        fs::write(&new, text)?;
        fs::rename(&new, &self.file)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use Piece::*;
    use Place::*;

    const ROOM: [Place; 7] = [
        Shoulder,
        OtherShoulder,
        Hip,
        OtherHip,
        Back,
        Chest,
        OtherChest,
    ];

    /// Uma pessoa com estas armas; a chave é a posição, a partir de 1.
    struct Person {
        rack: Rack,
        owned: Vec<Weapon>,
        auto: Vec<Option<Place>>,
        hand: Option<u64>,
        way: Tap,
    }

    impl Person {
        fn new(pieces: &[Piece], auto: &[Option<Place>]) -> Self {
            let owned = pieces.iter().zip(1..);
            Self {
                rack: Rack::default(),
                owned: owned
                    .map(|(piece, key)| Weapon { key, piece: *piece })
                    .collect(),
                auto: auto.to_vec(),
                hand: None,
                way: Tap::Toggle,
            }
        }

        fn at(&self) -> Vec<Option<Place>> {
            let at = self.rack.places(&self.owned, &self.auto);
            for (i, p) in at.iter().enumerate() {
                assert!(p.is_none() || !at[i + 1..].contains(p), "dois em {p:?}");
            }
            at
        }

        fn tap(&mut self, key: u64) -> Option<Moved> {
            let now = self.at();
            self.rack
                .tap(&self.owned, &now, &ROOM, self.hand, key, self.way)
        }
    }

    #[test]
    fn a_tapped_weapon_takes_the_place_of_its_kind() {
        let mut p = Person::new(
            &[Pistol, Pistol, Pistol, Long, Knife, Knife, Grenade, Club],
            &[Some(Hip), None, None, Some(Shoulder), Some(OtherChest)],
        );
        assert_eq!(
            p.at(),
            [
                Some(Hip),
                None,
                None,
                Some(Shoulder),
                Some(OtherChest),
                None,
                None,
                None
            ]
        );
        assert_eq!(p.tap(2), Some(Moved::To(OtherHip)));
        // Os dois quadris cheios: sai a que está há mais tempo.
        assert_eq!(p.tap(3), Some(Moved::To(Hip)));
        assert_eq!(p.at()[..3], [None, Some(OtherHip), Some(Hip)]);
        assert_eq!(p.tap(6), Some(Moved::To(OtherChest)));
        assert_eq!(p.at()[4..6], [None, Some(OtherChest)]);
        assert_eq!(p.tap(7), Some(Moved::To(Chest)));
        // O quadril esquerdo é da branca. A pistola que estava ali não tem outro lugar.
        assert_eq!(p.tap(8), Some(Moved::To(OtherHip)));
        assert_eq!(p.at()[1], None);
    }

    #[test]
    fn a_worn_one_leaves_and_nothing_fills_its_place() {
        let mut p = Person::new(&[Pistol, Pistol], &[Some(Hip), None]);
        assert_eq!(p.tap(1), Some(Moved::Off));
        assert_eq!(p.at(), [None, None]);
        // Uma arma nova pode ir para lá, como o jogo faria.
        p.owned.push(Weapon {
            key: 9,
            piece: Pistol,
        });
        p.auto.push(Some(Hip));
        assert_eq!(p.at(), [None, None, Some(Hip)]);
    }

    #[test]
    fn the_one_in_hand_does_not_change() {
        let mut p = Person::new(
            &[Pistol, Pistol, Pistol],
            &[Some(Hip), Some(OtherHip), None],
        );
        p.hand = Some(1);
        let before = p.at();
        assert_eq!(p.tap(1), None);
        assert_eq!(p.at(), before);
        // A outra é que cede o lugar.
        assert_eq!(p.tap(3), Some(Moved::To(OtherHip)));
        assert_eq!(p.at(), [Some(Hip), None, Some(OtherHip)]);
    }

    #[test]
    fn with_few_weapons_a_tap_walks_through_the_places() {
        let mut p = Person::new(
            &[Long, Long, Pistol],
            &[Some(Shoulder), Some(OtherShoulder), Some(Hip)],
        );
        p.way = Tap::Cycle;
        // Trocam de ombro.
        assert_eq!(p.tap(1), Some(Moved::To(OtherShoulder)));
        assert_eq!(p.at()[..2], [Some(OtherShoulder), Some(Shoulder)]);
        assert_eq!(p.tap(1), Some(Moved::To(Back)));
        assert_eq!(p.tap(1), Some(Moved::Off));
        assert_eq!(p.at(), [None, Some(Shoulder), Some(Hip)]);
        assert_eq!(p.tap(1), Some(Moved::To(OtherShoulder)));
        assert_eq!(p.tap(3), Some(Moved::To(OtherHip)));
        // De um lugar que não é o dela, volta ao primeiro que é.
        let mut p = Person::new(&[Pistol], &[Some(Shoulder)]);
        p.way = Tap::Cycle;
        assert_eq!(p.tap(1), Some(Moved::To(Hip)));
    }

    #[test]
    fn a_sold_weapon_leaves_its_place_and_finds_it_again() {
        let mut p = Person::new(&[Pistol, Long], &[Some(Hip), None]);
        p.tap(2);
        let gone = p.owned.pop().unwrap();
        assert_eq!(p.at(), [Some(Hip)]);
        p.tap(1);
        p.owned.push(gone);
        assert_eq!(p.at(), [None, Some(Shoulder)]);
    }

    #[test]
    fn each_save_keeps_its_choice_in_our_file() {
        let dir = std::env::temp_dir().join(format!("mb-rack-{}", std::process::id()));
        fs::create_dir_all(&dir).unwrap();
        let file = dir.join("lugares.txt");
        let mut p = Person::new(&[Pistol, Pistol], &[Some(Hip), None]);
        p.tap(2);
        p.tap(1);
        let mut racks = Racks::open(file.clone());
        *racks.of("save 1") = p.rack.clone();
        racks.save().unwrap();
        let mut again = Racks::open(file.clone());
        assert_eq!(*again.of("save 1"), p.rack);
        assert_eq!(*again.of("save 2"), Rack::default());
        fs::write(
            &file,
            "lixo\nsave 1\tzz\thip\nsave 1\t1\tlua\nsave 1\t2\thip\n",
        )
        .unwrap();
        assert_eq!(Racks::open(file).of("save 1").0, [(2, Some(Hip))]);
        fs::remove_dir_all(dir).unwrap();
    }
}
