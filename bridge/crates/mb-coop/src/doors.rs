//! As portas que se abrem e se fecham sozinhas atrás de quem passa. Um jogo só decide cada uma: aquele em que uma pessoa a abriu. Os outros a
//! abrem para o mesmo lado e a fecham quando ele diz. A que se abriu sem ninguém junto (um inimigo, uma cena) vai à parte: os outros a mostram
//! aberta uma vez, para o inimigo não atravessar a madeira, e não insistem. O corpo de um amigo perto dela não abre nada: se cada jogo
//! abrisse por causa do corpo do outro, os dois a segurariam, e ela não pararia.
//!
//! A porta trancada fica fora disso: aberta num jogo (os inimigos passando, uma cena) e trancada no outro, este a fecharia e a sala a
//! reabriria sem parar. Quem a destranca é a marca que o jogo guarda, e não a porta aberta do outro lado.
//!
//! O portão que se abre uma vez para uma área nova é outra regra: ele fica aberto ([`Stays`]).

use std::collections::{HashMap, HashSet};

/// Quem está a esta distância ainda pode estar passando.
pub const NEAR_M: f32 = 2.5;
/// Mandada abrir ou fechar e parada, a porta ouve o pedido de novo só depois disto.
const AGAIN_MS: i64 = 1_500;
/// Aberta por causa de um amigo e fechada de novo pelo jogo daqui tantas vezes, ele não a quer aberta: ela fica como está até o amigo a
/// fechar. É o que resta quando o jogo a prende de um jeito que ninguém leu.
const TRIES: u8 = 3;
/// Quantas portas cabem no que se diz, as mais novas primeiro.
const MOST: usize = 12;
const DOORS: &str = "d:";
const SIDES: &str = "l:";
/// As que se abriram sem uma pessoa: porta e lado, aos pares. Um conector antigo não as lê, e para ele estão fechadas.
const ALONE: &str = "e:";

/// Uma porta aberta: o número dela e o lado, no número do jogo. Quem tem um conector antigo não diz o lado.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Told {
    pub door: u32,
    pub side: Option<i32>,
    /// Uma pessoa a abriu, e não um inimigo ou uma cena.
    pub person: bool,
}

/// Como uma porta daqui está agora.
#[derive(Clone, Copy, Debug)]
pub struct Seen {
    pub door: u32,
    /// Quanto está aberta, e abaixo de quanto conta como fechada.
    pub value: f32,
    pub shut: f32,
    pub side: i32,
    /// A pessoa daqui está junto dela.
    pub near: bool,
    /// Trancada neste jogo: ninguém daqui a abriria.
    pub locked: bool,
}

/// O que fazer com a porta daqui.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Do {
    /// Abrir para este lado (`None` = o que ela disser) e não a deixar fechar.
    Open(Option<i32>),
    Close,
    /// Deixar de segurá-la: o jogo daqui a fecha toda vez, e a sala não insiste. Vale um aviso no registro.
    GiveUp,
}

#[derive(Clone, Copy, Debug, PartialEq)]
enum State {
    Shut,
    /// Abriu neste jogo. `found` = já estava aberta quando foi vista pela primeira vez; `person` = alguém daqui esteve junto dela aberta.
    Ours {
        found: bool,
        person: bool,
    },
    /// Outro jogo a abriu; o último pedido foi feito neste instante, e já foram tantos.
    Theirs(i64, u8),
    /// Trancada aqui. O que os amigos dizem dela não vale, e nada se diz dela.
    Locked,
    /// O jogo daqui a fechou de novo todas as vezes.
    Refused,
    /// Ele a fechou, e a daqui ainda está se fechando.
    Closing(i64, f32),
}

#[derive(Debug)]
struct Door {
    state: State,
    side: i32,
    /// A ordem em que se abriu.
    turn: u64,
}

#[derive(Debug, Default)]
pub struct Doors {
    all: HashMap<u32, Door>,
    turn: u64,
}

impl Doors {
    /// Uma olhada numa porta. `told` = o que os amigos dizem das deles.
    pub fn look(&mut self, seen: Seen, told: &[Told], now: i64) -> Option<Do> {
        // Um amigo a abriu e outro só a viu aberta: vale o que a abriu.
        let told = (told.iter().filter(|t| t.door == seen.door)).max_by_key(|t| t.person);
        let shut = seen.value < seen.shut;
        let first = match (seen.locked, shut) {
            (true, _) => State::Locked,
            (_, true) => State::Shut,
            _ => State::Ours {
                found: true,
                person: seen.near,
            },
        };
        let new = !self.all.contains_key(&seen.door);
        let door = self.all.entry(seen.door).or_insert(Door {
            state: first,
            side: seen.side,
            turn: 0,
        });
        if seen.locked {
            let was = std::mem::replace(&mut door.state, State::Locked);
            return matches!(was, State::Theirs(..)).then_some(Do::Close);
        }
        if door.state == State::Locked {
            // Destrancada agora: começa como uma porta que se vê pela primeira vez.
            door.state = first;
        }
        if let State::Ours { person, .. } = &mut door.state {
            // Quem passa pela porta que um inimigo abriu também conta.
            *person |= seen.near;
        }
        let (mut state, mut order) = (door.state, None);
        let ours = State::Ours {
            found: false,
            person: seen.near,
        };
        match (state, told) {
            (State::Ours { .. }, None) if shut => state = State::Shut,
            // Os dois a abriram juntos: quem já se afastou a deixa com o outro.
            (
                State::Ours {
                    found: false,
                    person,
                },
                Some(t),
            ) if !seen.near && (t.person || !person) => {
                (state, order) = (State::Theirs(now, 1), Some(Do::Open(Some(seen.side))));
            }
            (State::Ours { .. }, Some(t)) if shut => {
                (state, order) = (State::Theirs(now, 1), Some(Do::Open(t.side)));
            }
            (State::Ours { .. }, _) => {}
            (State::Shut | State::Closing(..), Some(t)) => {
                (state, order) = (State::Theirs(now, 1), Some(Do::Open(t.side)));
            }
            (State::Theirs(since, tries), Some(t)) => {
                if shut && now - since >= AGAIN_MS {
                    (state, order) = match tries < TRIES {
                        true if t.person => (State::Theirs(now, tries + 1), Some(Do::Open(t.side))),
                        // Ninguém passa por ela: uma vez basta.
                        true => (State::Refused, Some(Do::Close)),
                        false => (State::Refused, Some(Do::GiveUp)),
                    };
                }
            }
            (State::Refused, Some(_)) => {}
            (State::Refused, None) => state = first,
            (State::Theirs(..), None) => {
                (state, order) = (State::Closing(now, seen.value), Some(Do::Close));
            }
            (State::Closing(..), None) if shut => state = State::Shut,
            (State::Closing(since, low), None) => {
                // Só quem está junto dela a empurra de volta.
                if seen.near && (seen.value > low + seen.shut || now - since >= AGAIN_MS) {
                    state = ours;
                } else if now - since >= AGAIN_MS {
                    (state, order) = (State::Closing(now, seen.value), Some(Do::Close));
                } else {
                    state = State::Closing(since, low.min(seen.value));
                }
            }
            (State::Shut, None) if !shut => state = ours,
            (State::Shut, None) => {}
            // Já respondido em cima.
            (State::Locked, _) => {}
        }
        let began = |s: State| matches!(s, State::Ours { found: false, .. });
        if began(state) && !began(door.state) && !new {
            self.turn += 1;
            door.turn = self.turn;
        }
        if matches!(state, State::Ours { .. }) {
            door.side = seen.side;
        }
        door.state = state;
        order
    }

    /// As que o jogo tem carregadas agora: das outras nada se diz, e elas começam de novo quando voltarem.
    pub fn only(&mut self, here: &[u32]) {
        self.all.retain(|id, _| here.contains(id));
    }

    /// As que este jogo abriu, para os amigos. `None` = nenhuma.
    pub fn text(&self) -> Option<String> {
        let of = |wanted: bool| {
            let ours = |d: &Door| matches!(d.state, State::Ours { person, .. } if person == wanted);
            let mut all: Vec<_> = self.all.iter().filter(|(_, d)| ours(d)).collect();
            all.sort_unstable_by_key(|(id, d)| (std::cmp::Reverse(d.turn), **id));
            all.truncate(MOST);
            all
        };
        let join = |each: Vec<String>| each.join(".");
        let (people, alone) = (of(true), of(false));
        let mut parts = Vec::new();
        if !people.is_empty() {
            let doors = join(people.iter().map(|(id, _)| id.to_string()).collect());
            let sides = join(people.iter().map(|(_, d)| d.side.to_string()).collect());
            parts.push(format!("{DOORS}{doors} {SIDES}{sides}"));
        }
        if !alone.is_empty() {
            let pair = |(id, d): &(&u32, &Door)| format!("{id}.{}", d.side);
            parts.push(format!("{ALONE}{}", join(alone.iter().map(pair).collect())));
        }
        (!parts.is_empty()).then(|| parts.join(" "))
    }

    /// Fim da sala. Devolve as que ficaram seguras por causa de um amigo.
    pub fn end(&mut self) -> Vec<u32> {
        let held = |(id, d): (u32, Door)| matches!(d.state, State::Theirs(..)).then_some(id);
        std::mem::take(&mut self.all)
            .into_iter()
            .filter_map(held)
            .collect()
    }
}

/// Os portões: aberto por uma pessoa, um fica aberto para a sala, também para quem ainda vai chegar a ele. Só se fecha se a história o trancar.
/// O que dizer deles aos amigos continua com [`Doors`].
#[derive(Debug, Default)]
pub struct Stays {
    /// Os que têm de estar abertos, carregados aqui ou não, e para que lado um amigo abriu cada um.
    open: HashMap<u32, Option<i32>>,
    /// Abertos aqui na última olhada.
    seen: HashSet<u32>,
    /// Os que a sala abriu aqui: quando foi o último pedido, e quantos já foram.
    asked: HashMap<u32, (i64, u8)>,
}

impl Stays {
    /// O que os amigos têm aberto agora. Vêm todas as portas: só os portões passam por [`Self::look`].
    pub fn hear(&mut self, told: &[Told]) {
        for t in told {
            let side = self.open.entry(t.door).or_default();
            *side = t.side.or(*side);
        }
    }

    /// Uma olhada num portão carregado.
    pub fn look(&mut self, seen: Seen, now: i64) -> Option<Do> {
        let (id, shut) = (seen.door, seen.value < seen.shut);
        let was_open = if shut {
            self.seen.remove(&id)
        } else {
            !self.seen.insert(id)
        };
        if seen.locked {
            self.open.remove(&id);
            // O que a própria história abriu, ela mesma fecha.
            return (self.asked.remove(&id).is_some() && !shut).then_some(Do::Close);
        }
        if !shut {
            self.open.entry(id).or_default();
            return None;
        }
        if was_open && !self.asked.contains_key(&id) {
            // Aberto por alguém daqui, e o jogo o fechou mesmo seguro: ele tem motivo. Se um amigo o tiver aberto, volta na próxima.
            self.open.remove(&id);
            return None;
        }
        let side = *self.open.get(&id)?;
        let (at, tries) = self.asked.get(&id).copied().unwrap_or((now - AGAIN_MS, 0));
        if now - at < AGAIN_MS || tries > TRIES {
            return None;
        }
        self.asked.insert(id, (now, tries + 1));
        Some(if tries < TRIES {
            Do::Open(side)
        } else {
            Do::GiveUp
        })
    }

    /// Este fica aberto: quem conta o tempo para se fechar não deve chegar ao fim.
    pub fn holds(&self, id: u32) -> bool {
        self.open.contains_key(&id)
    }

    /// Para que lado um amigo o abriu, se ele já disse.
    pub fn side(&self, id: u32) -> Option<i32> {
        self.open.get(&id).copied().flatten()
    }
}

/// O que um amigo disse. Vem de outro computador: o que não é número não vale.
pub fn read(text: &str) -> Vec<Told> {
    let part = |name, most| {
        let part = text.split(' ').find_map(|p| p.strip_prefix(name));
        part.unwrap_or_default().split('.').take(most)
    };
    let sides = part(SIDES, MOST).map(|s| s.parse().ok());
    let people =
        (part(DOORS, MOST).zip(sides.chain(std::iter::repeat(None)))).filter_map(|(door, side)| {
            Some(Told {
                door: door.parse().ok()?,
                side,
                person: true,
            })
        });
    let alone: Vec<_> = part(ALONE, 2 * MOST).collect();
    let alone = alone.as_chunks::<2>().0.iter().filter_map(|[door, side]| {
        Some(Told {
            door: door.parse().ok()?,
            side: side.parse().ok(),
            person: false,
        })
    });
    people.chain(alone).collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::VecDeque;

    const STEP_MS: i64 = 25;
    const LATE_MS: i64 = 75;
    const PUSH_M: f32 = 1.0;

    /// Um jogo com uma porta em 0, que se abre a quem chega e se fecha sozinha.
    #[derive(Default)]
    struct World {
        doors: Doors,
        value: f32,
        side: i32,
        opening: bool,
        keep: bool,
        me: f32,
        locked: bool,
        /// Algo que a sala não vê a fecha sempre.
        stuck: bool,
        /// Quantas vezes ela mudou de sentido, e quantas ordens a sala deu.
        turns: u32,
        orders: u32,
        heard: VecDeque<(i64, String)>,
        told: String,
    }

    impl World {
        fn step(&mut self, now: i64) -> String {
            while self.heard.front().is_some_and(|(at, _)| *at <= now) {
                self.told = self.heard.pop_front().unwrap().1;
            }
            let near = self.me.abs() <= PUSH_M && !self.locked;
            let was = self.opening;
            if near && !self.opening {
                self.opening = true;
                if self.value < 5.0 {
                    self.side = i32::from(self.me > 0.0);
                }
            } else if !near && !self.keep {
                self.opening = false;
            }
            let seen = Seen {
                door: 7,
                value: self.value,
                shut: 5.0,
                side: self.side,
                near: self.me.abs() <= NEAR_M,
                locked: self.locked,
            };
            match self.doors.look(seen, &read(&self.told), now) {
                Some(Do::Open(side)) => {
                    (self.opening, self.keep) = (true, true);
                    self.side = side.unwrap_or(self.side);
                    self.orders += 1;
                }
                Some(Do::Close | Do::GiveUp) => {
                    (self.opening, self.keep) = (false, false);
                    self.orders += 1;
                }
                None => {}
            }
            if self.stuck {
                self.opening = false;
            }
            self.turns += u32::from(self.opening != was);
            let by = if self.opening { 10.0 } else { -5.0 };
            self.value = (self.value + by).clamp(0.0, 100.0);
            self.doors.text().unwrap_or_default()
        }
    }

    /// Dois jogos ligados um ao outro. `walk` diz onde está cada pessoa.
    fn play(ms: i64, late: i64, walk: impl Fn(i64) -> [f32; 2]) -> [World; 2] {
        play_with(
            [World::default(), World::default()],
            ms,
            late,
            walk,
            |_, _| {},
        )
    }

    /// `change` mexe nos dois jogos antes de cada passo.
    fn play_with(
        mut all: [World; 2],
        ms: i64,
        late: i64,
        walk: impl Fn(i64) -> [f32; 2],
        change: impl Fn(i64, &mut [World; 2]),
    ) -> [World; 2] {
        for now in (0..ms).step_by(STEP_MS as usize) {
            let at = walk(now);
            change(now, &mut all);
            let said: Vec<_> = (0..2)
                .map(|i| {
                    all[i].me = at[i];
                    all[i].step(now)
                })
                .collect();
            for (i, text) in said.into_iter().enumerate() {
                all[1 - i].heard.push_back((now + late, text));
            }
            for w in &all {
                assert!(w.turns <= 6, "a porta não para, aos {now} ms");
            }
        }
        all
    }

    fn passing(now: i64, from: i64) -> f32 {
        ((now - from) as f32 / 1_000.0 * 2.0 - 5.0).clamp(-5.0, 5.0)
    }

    #[test]
    fn what_one_opens_opens_and_closes_once_for_the_other() {
        let all = play(12_000, LATE_MS, |now| [passing(now, 0), 50.0]);
        for w in &all {
            assert_eq!((w.turns, w.value), (2, 0.0));
        }
        assert_eq!((all[0].orders, all[1].orders), (0, 2), "um só decide");
        let open = play(2_800, LATE_MS, |now| [passing(now, 0), 50.0]);
        assert!(open[1].value > 50.0);
        assert_eq!(open[0].side, open[1].side, "o lado é o de quem abriu");
    }

    #[test]
    fn two_people_at_the_same_door_do_not_fight_over_it() {
        for late in [0, LATE_MS, 200] {
            for gap in [0, 50, 300, 1_000, 2_500, 4_000] {
                let walk = |now| [passing(now, 0), -passing(now, gap)];
                let all = play(20_000, late, walk);
                let ends = all.each_ref().map(|w| (w.value, w.doors.text()));
                assert_eq!(ends, [(0.0, None), (0.0, None)], "{late} {gap}");
            }
        }
    }

    #[test]
    fn one_stands_in_the_door_and_the_other_leaves() {
        let walk = |now| [passing(now, 0), if now < 1_000 { -5.0 } else { 0.5 }];
        let all = play(20_000, LATE_MS, walk);
        for w in &all {
            assert_eq!(w.value, 100.0);
        }
        assert!(all.iter().any(|w| w.doors.text().is_some()));
    }

    #[test]
    fn a_door_that_was_already_open_opens_for_the_other() {
        let mut ours = Doors::default();
        let seen = |value: f32| Seen {
            value,
            near: value > 0.0,
            ..open_with(false)
        };
        assert_eq!(ours.look(seen(90.0), &[], 0), None);
        let told = read(&ours.text().unwrap());
        let mut theirs = Doors::default();
        let open = Some(Do::Open(Some(1)));
        assert_eq!(theirs.look(seen(0.0), &told, 0), open);
        // Aberta nos dois desde o começo: ninguém manda no outro.
        assert_eq!(ours.look(seen(90.0), &told, 10), None);
        assert_eq!(theirs.end(), [7]);
        assert_eq!(theirs.text(), None);
    }

    fn open_with(near: bool) -> Seen {
        Seen {
            door: 7,
            value: 90.0,
            shut: 5.0,
            side: 1,
            near,
            locked: false,
        }
    }

    #[test]
    fn what_a_foe_opens_is_not_what_a_person_opened() {
        let mut there = Doors::default();
        there.look(
            Seen {
                value: 0.0,
                ..open_with(false)
            },
            &[],
            0,
        );
        there.look(open_with(false), &[], 100);
        assert_eq!(there.text().unwrap(), "e:7.1");
        // Alguém passa por ela: a partir daí é de uma pessoa, também depois de se afastar.
        there.look(open_with(true), &[], 200);
        there.look(open_with(false), &[], 300);
        assert_eq!(there.text().unwrap(), "d:7 l:1");
    }

    #[test]
    fn a_door_a_foe_opened_is_shown_open_once() {
        let told = read("e:7.1");
        let shut = Seen {
            value: 0.0,
            ..open_with(false)
        };
        let mut here = Doors::default();
        assert_eq!(here.look(shut, &told, 0), Some(Do::Open(Some(1))));
        // O jogo daqui a fechou: ela fica assim, e ninguém a manda abrir de novo.
        let after: Vec<_> = (1..40)
            .filter_map(|i| here.look(shut, &told, i * 500))
            .collect();
        assert_eq!(after, [Do::Close]);
        // Trancada aqui, nem uma vez.
        let locked = Seen {
            locked: true,
            ..shut
        };
        let mut here = Doors::default();
        assert_eq!(here.look(locked, &told, 0), None);
    }

    #[test]
    fn a_door_open_there_and_locked_here_never_moves() {
        // Lá ela fica aberta por um minuto (os inimigos passando); aqui ela está trancada, e a pessoa está junto dela.
        for late in [0, LATE_MS, 200] {
            let start = || {
                let locked = World {
                    locked: true,
                    ..World::default()
                };
                [World::default(), locked]
            };
            let all = play_with(start(), 60_000, late, |_| [0.0, 1.0], |_, _| {});
            assert_eq!(all[0].value, 100.0);
            let here = &all[1];
            assert_eq!((here.turns, here.orders, here.value), (0, 0, 0.0));
            assert_eq!(here.doors.text(), None);
        }
    }

    #[test]
    fn a_locked_door_the_game_opens_is_not_told() {
        let mut doors = Doors::default();
        let seen = |value, locked| Seen {
            door: 7,
            value,
            shut: 5.0,
            side: 1,
            near: true,
            locked,
        };
        assert_eq!(doors.look(seen(0.0, true), &[], 0), None);
        assert_eq!(doors.look(seen(90.0, true), &[], 100), None);
        assert_eq!(doors.text(), None);
        // Destrancou: a partir daí é uma porta como as outras.
        doors.look(seen(90.0, false), &[], 200);
        assert!(doors.text().is_some());
    }

    #[test]
    fn a_door_that_locks_while_a_friend_holds_it_is_let_go_once() {
        let lock = |now, all: &mut [World; 2]| all[1].locked = (3_000..9_000).contains(&now);
        let start = [World::default(), World::default()];
        let all = play_with(start, 20_000, LATE_MS, |_| [0.0, 50.0], lock);
        // Abriu, fechou uma vez ao ser trancada, e abriu de novo ao ser destrancada.
        assert_eq!((all[1].orders, all[1].turns), (3, 3));
        assert_eq!(all[1].value, 100.0);
    }

    #[test]
    fn a_door_the_game_keeps_shut_is_not_asked_forever() {
        let start = [
            World::default(),
            World {
                stuck: true,
                ..World::default()
            },
        ];
        let all = play_with(start, 60_000, LATE_MS, |_| [0.0, 50.0], |_, _| {});
        assert_eq!(all[1].orders, u32::from(TRIES) + 1);
    }

    #[test]
    fn nothing_is_said_of_a_door_that_is_gone() {
        let mut ours = Doors::default();
        let seen = Seen {
            door: 7,
            value: 90.0,
            shut: 5.0,
            side: 1,
            near: true,
            locked: false,
        };
        ours.look(seen, &[], 0);
        ours.only(&[7]);
        assert!(ours.text().is_some());
        ours.only(&[]);
        assert_eq!(ours.text(), None);
    }

    #[test]
    fn it_travels_as_a_text() {
        let told = |door, side| Told {
            door,
            side,
            person: true,
        };
        assert_eq!(
            read("0:1.2 d:7.9 l:0.1"),
            [told(7, Some(0)), told(9, Some(1))]
        );
        assert_eq!(read("d:7"), [told(7, None)], "um conector antigo");
        assert!(read("0:1.2").is_empty() && read("d:x.-1 l:0").is_empty());
        let alone = |door, side| Told {
            person: false,
            ..told(door, side)
        };
        assert_eq!(
            read("d:7 l:1 e:9.0.4.x.8"),
            [told(7, Some(1)), alone(9, Some(0)), alone(4, None)]
        );
    }

    fn gate(open: bool, locked: bool) -> Seen {
        Seen {
            door: 7,
            value: if open { 100.0 } else { 0.0 },
            shut: 5.0,
            side: 0,
            near: false,
            locked,
        }
    }

    /// Relato de 31/12/2026: o amigo abriu o portão e passou; quem hospeda chegou segundos depois e o encontrou fechado.
    #[test]
    fn a_gate_opened_by_a_friend_is_open_for_who_arrives_later() {
        let mut gates = Stays::default();
        gates.hear(&read("d:7 l:1"));
        // O do amigo já se fechou, e só agora o daqui carrega.
        gates.hear(&[]);
        assert_eq!(
            gates.look(gate(false, false), 9_000),
            Some(Do::Open(Some(1))),
            "para o lado do amigo"
        );
        assert_eq!(gates.look(gate(true, false), 9_100), None);
        assert!(gates.holds(7));
        assert_eq!(gates.look(gate(true, false), 60_000), None);
    }

    #[test]
    fn a_gate_opened_here_stays_open_and_one_nobody_opened_stays_shut() {
        let mut gates = Stays::default();
        assert_eq!(gates.look(gate(false, false), 0), None);
        assert!(!gates.holds(7));
        assert_eq!(gates.look(gate(true, false), 100), None);
        assert!(gates.holds(7));
        // O jogo o fecha mesmo assim: ninguém briga com ele.
        assert_eq!(gates.look(gate(false, false), 200), None);
        assert_eq!(gates.look(gate(false, false), 9_000), None);
    }

    #[test]
    fn a_gate_the_story_locks_is_shut_again() {
        let mut gates = Stays::default();
        gates.hear(&read("d:7 l:0"));
        assert_eq!(gates.look(gate(false, true), 0), None, "trancado aqui");
        gates.hear(&read("d:7 l:0"));
        assert_eq!(gates.look(gate(false, false), 100), Some(Do::Open(Some(0))));
        assert_eq!(gates.look(gate(true, false), 200), None);
        assert_eq!(gates.look(gate(true, true), 300), Some(Do::Close));
        assert_eq!(gates.look(gate(true, true), 400), None, "uma vez só");
        assert!(!gates.holds(7));
    }

    #[test]
    fn a_gate_that_never_opens_is_left_alone() {
        let mut gates = Stays::default();
        gates.hear(&read("d:7 l:0"));
        let all: Vec<_> = (0..200)
            .filter_map(|i| gates.look(gate(false, false), i * 100))
            .collect();
        assert_eq!(all.len(), usize::from(TRIES) + 1);
        assert_eq!(all.last(), Some(&Do::GiveUp));
    }
}
