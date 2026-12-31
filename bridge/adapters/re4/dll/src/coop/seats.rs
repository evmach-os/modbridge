//! O canhão e a metralhadora fixa são de um só de cada vez ([`mb_coop::busy`]). O jogo já não deixa usar uma peça cujo uso foi pedido
//! (`_RequestedUse`, olhado pela conta do botão das duas): é isso que se liga aqui enquanto o amigo está nela. A catapulta fica de fora:
//! só os inimigos a usam.

use std::time::{Duration, Instant};

use mb_coop::busy::{self, Busy};
use mb_loader::memory::{Memory, ProcessMemory};
use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::object::{Kinds, Slot};

use super::tell;

/// De quanto em quanto tempo se procuram as peças carregadas.
const LOOK: Duration = Duration::from_secs(1);
/// `GmInstalledMachineGun.UserKind.Player`: um inimigo também a usa.
const PLAYER: u32 = 2;

#[derive(Clone, Copy)]
enum Seat {
    Cannon,
    Gun,
}

pub struct Calls {
    seats: Kinds<Seat>,
    asked: Slot,
    cannon: Slot,
    gun: Slot,
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        const CANNON: &str = "chainsaw.GmCannonV2";
        const GUN: &str = "chainsaw.GmInstalledMachineGun";
        Ok(Self {
            seats: Kinds::of(
                types,
                [(CANNON.into(), Seat::Cannon), (GUN.into(), Seat::Gun)],
            )?,
            asked: Slot::of(types, "chainsaw.GmOMUnitBase", "_RequestedUse")?,
            cannon: Slot::of(types, CANNON, "_User")?,
            gun: Slot::of(types, GUN, "_UserKind")?,
        })
    }

    pub fn is_one(&self, part: Object) -> bool {
        self.seats.find(part).is_some()
    }

    /// A pessoa daqui está nela?
    fn is_used(&self, part: Object) -> bool {
        match self.seats.find(part) {
            Some(Seat::Cannon) => self.cannon.get(part).is_some(),
            Some(Seat::Gun) => {
                self.gun.at(part).and_then(|at| ProcessMemory.u32(at)) == Some(PLAYER)
            }
            None => false,
        }
    }

    fn hold(&self, part: Object, on: bool) {
        if let Some(at) = self.asked.at(part).filter(|_| self.is_one(part)) {
            let at = std::ptr::with_exposed_provenance_mut::<u8>(at as usize);
            // SAFETY: um sim ou não de um objeto vivo do jogo, na etapa em que ele deixa mexer no cenário.
            unsafe { at.write(u8::from(on)) };
        }
    }
}

#[derive(Default)]
pub struct Seats {
    near: Vec<(u32, usize)>,
    looked: Option<Instant>,
    busy: Busy,
    mine: Option<u32>,
}

impl Seats {
    /// Um quadro. `things`: as peças destas que estão carregadas; `friends`: as que os amigos usam.
    pub fn step(
        &mut self,
        calls: &Calls,
        things: impl FnOnce() -> Vec<(u32, Object)>,
        friends: impl IntoIterator<Item = u32>,
    ) {
        let now = Instant::now();
        // Com uma por perto, em todo quadro: a que saiu do cenário já não é de ninguém, e o lugar dela pode ser de outra coisa.
        if !self.near.is_empty() || self.looked.is_none_or(|at| now - at >= LOOK) {
            self.looked = Some(now);
            let all = things().into_iter();
            self.near = all.map(|(n, part)| (n, part.expose_provenance())).collect();
        }
        let mine = (self.near.iter()).find(|(_, part)| calls.is_used(object(*part)));
        let mine = mine.map(|(n, _)| *n);
        if mine != self.mine {
            tell(&format!("peça de um só: {:?} -> {mine:?}", self.mine));
            self.mine = mine;
        }
        let (hold, free) = self.busy.step(mine, friends);
        for (list, on) in [(hold, true), (free, false)] {
            for (_, part) in self.near.iter().filter(|(n, _)| list.contains(n)) {
                calls.hold(object(*part), on);
            }
        }
    }

    pub fn text(&self) -> Option<String> {
        self.mine.map(busy::write)
    }

    pub fn end(&mut self, calls: &Calls) {
        let (_, free) = self.busy.step(None, []);
        for (_, part) in self.near.iter().filter(|(n, _)| free.contains(n)) {
            calls.hold(object(*part), false);
        }
        *self = Self::default();
    }
}

fn object(at: usize) -> Object {
    std::ptr::with_exposed_provenance_mut(at)
}
