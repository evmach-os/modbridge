//! O que o co-op faz no jogo: o corpo do amigo é um personagem que o próprio jogo cria aqui, a pedido, e que anda para onde mandamos. Os
//! endereços são da versão 1.15.2 (`games/darksouls3/docs/MARCAS.md`).

use std::collections::{BTreeMap, HashMap, HashSet};
use std::time::{Duration, Instant};

use mb_darksouls3_coop::{Engine, Make, Mark, Someone, Way};
use mb_loader::memory::{Memory, ProcessMemory};

use crate::doors::Doors;
use crate::flags::{self, BOSSES, Flags};
use crate::params::{self, Bonfire};
use crate::walk::{self, Course};
use crate::world::{self, Being};
use crate::{frame, objects, texts};

// Quem cria personagens a pedido: o endereço dele no mundo, o passo em que está e o pedido.
const CREATOR: u64 = 0x3018;
const STEP: u64 = 0x48;
const STEP_NEXT: u64 = 0x4C;
const MADE: u64 = 0x1C8;
const ORDER: u64 = 0x110;
const ORDER_TURN: u64 = 0x10;
const ORDER_THINK: u64 = 0x14;
const ORDER_KIND: u64 = 0x18;
const ORDER_MODEL: u64 = 0x20;
const ORDER_MODEL_SIZE: u64 = 0x30;
const ORDER_EXTRA: u64 = 0x90;
/// O texto do modelo cabe no próprio pedido: sete letras e o zero.
const LETTERS: usize = 7;

/// O corpo de um amigo: um Cavaleiro de Lothric, que o jogo sabe criar em qualquer mapa.
const FRIEND: (&str, u32) = ("c1280", 128_000);
/// O time de quem ajuda.
const ALLY: i32 = 2;
/// O primeiro golpe de quase todo personagem do jogo.
const STRIKE: i32 = 3000;
/// Um golpe dado ou levado há menos que isto é combate.
const FIGHT: Duration = Duration::from_secs(8);
const FIGHT_M: f32 = 25.0;

/// `c1430:143040`: o modelo e o tipo, o bastante para criar outro igual.
fn record(text: &str) -> Option<(&str, u32)> {
    if text.is_empty() {
        return Some(FRIEND);
    }
    let (model, kind) = text.split_once(':')?;
    let digits = model.strip_prefix('c')?;
    let fine = digits.len() == 4 && digits.bytes().all(|b| b.is_ascii_digit());
    // O modelo zero é o de quem joga: sem um rosto escolhido, ele não aparece.
    fine.then_some(())?;
    (digits != "0000").then_some(())?;
    Some((model, kind.parse().ok()?))
}

/// O pedido, na memória do jogo.
fn order(model: &str, kind: u32, think: u32, at: [f32; 3], turn: f32) -> Vec<(u64, Vec<u8>)> {
    let place = [at[0], at[1], at[2], 1.0];
    let mut letters: Vec<u8> = model.encode_utf16().flat_map(u16::to_le_bytes).collect();
    letters.resize((LETTERS + 1) * 2, 0);
    let size = [model.len() as u64, LETTERS as u64];
    vec![
        (ORDER, place.iter().flat_map(|v| v.to_le_bytes()).collect()),
        (ORDER + ORDER_TURN, turn.to_le_bytes().to_vec()),
        (ORDER + ORDER_THINK, think.to_le_bytes().to_vec()),
        (ORDER + ORDER_KIND, kind.to_le_bytes().to_vec()),
        (ORDER + ORDER_MODEL, letters),
        (
            ORDER + ORDER_MODEL_SIZE,
            size.iter().flat_map(|v| v.to_le_bytes()).collect(),
        ),
        (ORDER + ORDER_EXTRA, vec![0; 8]),
        (MADE, vec![0; 8]),
        (STEP_NEXT, 1i32.to_le_bytes().to_vec()),
        (STEP, 1i32.to_le_bytes().to_vec()),
    ]
}

fn write(all: impl IntoIterator<Item = world::Write>) -> bool {
    all.into_iter()
        .fold(true, |fine, (at, b)| ProcessMemory.write(at, &b) && fine)
}

fn creator() -> Option<u64> {
    ProcessMemory.ptr(objects::get(objects::WORLD)? + CREATOR)
}

/// Roda dentro de um quadro do jogo.
fn in_frame<T: Send + 'static>(work: impl FnOnce() -> T + Send + 'static) -> Result<T, String> {
    let table = objects::creator().ok_or("não achei quem cria personagens nesta versão do jogo")?;
    frame::run(table, work)
}

/// Tira do mundo um personagem que criamos, pelo caminho do jogo.
fn remove(id: u32) {
    type Remove = unsafe extern "system" fn(usize, usize);
    let work = move || {
        let world = objects::get(objects::WORLD)?;
        let chr = world::made(&ProcessMemory, world, id)?;
        let at = objects::remover()?;
        // SAFETY: a função foi achada pelo próprio código dela; o personagem está agora na lista dos criados, e isto é um quadro do jogo.
        unsafe {
            let f = std::mem::transmute::<usize, Remove>(at as usize);
            f(world as usize, chr as usize);
        }
        Some(())
    };
    if let Err(e) = in_frame(work) {
        // Carregando, o jogo já apagou o corpo.
        tracing::debug!("corpo {id:x} não removido: {e}");
    }
}

/// O que o progresso divide, com o nome de cada coisa.
#[derive(Default)]
struct Deeds {
    fires: Vec<Bonfire>,
    doors: Doors,
    names: HashMap<u32, String>,
}

impl Deeds {
    fn read(&mut self) -> Option<Vec<Mark>> {
        let m = &ProcessMemory;
        let text = objects::get(objects::TEXTS)?;
        if self.fires.is_empty() {
            self.fires = params::bonfires(m, objects::get(objects::PARAMS)?)?;
        }
        if let Some(maps) = objects::get(objects::MAPS) {
            self.doors.look(m, maps);
        }
        let flags = Flags::open(
            m,
            objects::get(objects::FLAGS)?,
            objects::get(objects::FIELD)?,
        )?;
        let named = |tables, id| texts::find(m, text, tables, id).unwrap_or_default();
        let mut all = BTreeMap::new();
        for (id, name) in BOSSES {
            all.insert(id, (true, texts::PEOPLE, name));
        }
        for f in &self.fires {
            all.insert(f.flag, (true, texts::BONFIRES, f.name));
        }
        for id in &self.doors.all {
            all.insert(*id, (false, texts::PLACES, *id));
        }
        // Sem o mapa (uma expansão que a pessoa não tem), a marca não existe.
        let known = all
            .into_iter()
            .filter_map(|(id, about)| Some((id, about, flags.get(id)?)));
        let marks = known.map(|(id, (milestone, tables, name), on)| {
            let name = self.names.entry(id).or_insert_with(|| {
                if milestone {
                    return named(tables, name).trim().into();
                }
                let place = world::place_name(m, text, id / 100_000 % 100, id / 10_000 % 10);
                match place.unwrap_or_default().trim() {
                    "" => "Porta".into(),
                    place => format!("Porta ({place})"),
                }
            });
            Mark {
                id,
                milestone,
                name: name.clone(),
                on,
            }
        });
        Some(marks.collect())
    }
}

/// Quem está lutando: quem perdeu vida há pouco, e a pessoa, se for ela ou alguém perto dela.
#[derive(Default)]
pub struct Fights(HashMap<u32, (i32, Option<Instant>)>);

impl Fights {
    pub fn see(&mut self, all: &mut [Being], now: Instant) {
        let me = all.first().map(|b| b.position).unwrap_or_default();
        let mut close = false;
        for b in &mut *all {
            let (health, hurt) = self.0.entry(b.handle).or_insert((b.health[0], None));
            if b.health[0] < *health {
                *hurt = Some(now);
            }
            *health = b.health[0];
            b.fighting = hurt.is_some_and(|at| now - at < FIGHT);
            let near = world::distance(b.position, me) < FIGHT_M;
            close |= b.fighting && near && (b.player || b.hostile());
        }
        if let Some(me) = all.first_mut() {
            me.fighting = close;
        }
        let here: HashSet<u32> = all.iter().map(|b| b.handle).collect();
        self.0.retain(|id, _| here.contains(id));
    }
}

#[derive(Default)]
pub struct Friends {
    beings: Vec<Being>,
    deeds: Deeds,
}

pub fn someone(b: &Being) -> Someone {
    Someone {
        id: b.handle,
        player: b.player,
        at: b.position,
        yaw: world::turned(b.yaw.to_degrees()),
        health: b.health,
        striking: b.player && world::is_strike(b.doing),
    }
}

impl Friends {
    /// Quem está no mundo agora. Uma vez por passo, antes do resto.
    pub fn see(&mut self, beings: &[Being]) {
        self.beings.clear();
        self.beings.extend_from_slice(beings);
    }

    fn find(&self, id: u32) -> Option<&Being> {
        self.beings.iter().find(|b| b.handle == id)
    }
}

impl Engine for Friends {
    fn make(&mut self, make: &Make) -> Result<(), String> {
        let (model, kind) = record(&make.record).ok_or("não sei criar esse personagem")?;
        let params = objects::get(objects::PARAMS).ok_or("o jogo ainda está abrindo")?;
        let think = params::mind(&ProcessMemory, params, kind).ok_or("o jogo não tem esse tipo")?;
        let turn = world::turned(make.yaw).to_radians();
        let order = order(model, kind, think, make.at, turn);
        in_frame(move || {
            let at = creator().ok_or("sem partida aberta")?;
            let step = ProcessMemory.u32(at + STEP).unwrap_or(1);
            if step != 0 {
                return Err("o jogo ainda está criando outro personagem");
            }
            let fine = write(order.into_iter().map(|(off, b)| (at + off, b)));
            fine.then_some(()).ok_or("o jogo não aceitou o pedido")
        })?
        .map_err(String::from)
    }

    fn made(&mut self) -> Option<u32> {
        let m = &ProcessMemory;
        let chr = m.ptr(creator()? + MADE)?;
        let id = m.u32(chr + world::CHR_HANDLE)?;
        // Só vale depois de entrar na lista do mundo.
        world::made(m, objects::get(objects::WORLD)?, id).filter(|at| *at == chr)?;
        let being = world::being(m, chr)?;
        self.beings.push(being);
        Some(id)
    }

    fn befriend(&mut self, id: u32) {
        if let Some(b) = self.find(id) {
            write(world::ally(&ProcessMemory, b, ALLY));
        }
    }

    fn remove(&mut self, id: u32) {
        remove(id);
    }

    fn steer(&mut self, id: u32, way: Way) {
        let Some((b, mover)) = self.find(id).and_then(|b| Some((b, b.mover?))) else {
            return;
        };
        let Some(Ok(())) = objects::mover().map(walk::start) else {
            return;
        };
        let yaw = world::turned(way.yaw).to_radians();
        let turn = yaw - b.yaw;
        walk::steer(
            mover,
            Course {
                ahead: way.ahead,
                yaw,
                turn: turn.sin().atan2(turn.cos()),
                calm: true,
            },
        );
    }

    fn place(&mut self, id: u32, at: [f32; 3], yaw: f32) {
        let to = self
            .find(id)
            .map(|b| world::place(b, at.map(f64::from), Some(yaw)));
        if let Some(Ok(all)) = to {
            write(all);
        }
    }

    fn strike(&mut self, id: u32) {
        write(self.find(id).and_then(|b| world::animate(b, STRIKE)));
    }

    fn set_health(&mut self, id: u32, health: i32) {
        write(self.find(id).map(|b| world::health(b, health)));
    }

    fn add_health(&mut self, id: u32, by: i32) {
        // A vida deste instante, e não a da última leitura.
        let now = self.find(id).and_then(|b| {
            let now = world::health_now(&ProcessMemory, b)?;
            (now > 0).then(|| world::health(b, (now + by).clamp(0, b.health[1])))
        });
        write(now);
    }

    fn marks(&mut self) -> Option<Vec<Mark>> {
        (!self.beings.is_empty()).then(|| self.deeds.read())?
    }

    fn raise(&mut self, ids: &[u32]) -> Result<Vec<(u32, bool)>, String> {
        let ids = ids.to_vec();
        in_frame(move || {
            let m = &ProcessMemory;
            let open = objects::get(objects::FLAGS).zip(objects::get(objects::FIELD));
            let flags = open.and_then(|(man, field)| Flags::open(m, man, field));
            let flags = flags.ok_or("o jogo está carregando")?;
            let one = |id: u32| {
                let spot = flags.find(id);
                if let Some(spot) = spot {
                    // SAFETY: achado agora, neste processo e neste quadro, com a partida aberta.
                    unsafe { flags::set(spot, true) };
                }
                (id, spot.is_some())
            };
            Ok::<_, &str>(ids.into_iter().map(one).collect())
        })?
        .map_err(String::from)
    }

    fn saves(&self) -> Option<String> {
        let dir = std::path::PathBuf::from(std::env::var_os("APPDATA")?).join("DarkSoulsIII");
        dir.is_dir().then(|| dir.display().to_string())
    }

    fn say(&mut self, text: &str) {
        mb_d3d11::notice::say(text);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::world::tests::someone_at;

    #[test]
    fn a_record_makes_another_like_it() {
        assert_eq!(record(""), Some(FRIEND));
        assert_eq!(record("c1430:143040"), Some(("c1430", 143_040)));
        for bad in ["c0000:100", "c14300:1", "143040", "c1430:x", "../x:1"] {
            assert_eq!(record(bad), None, "{bad}");
        }
        let all = order("c1280", 128_000, 7, [1.0, 2.0, 3.0], 0.5);
        let at = |off| &all.iter().find(|(o, _)| *o == off).unwrap().1;
        assert_eq!(at(ORDER)[4..8], 2.0f32.to_le_bytes());
        assert_eq!(at(ORDER + ORDER_MODEL).len(), 16);
        assert_eq!(at(ORDER + ORDER_MODEL_SIZE)[..8], 5u64.to_le_bytes());
        // Primeiro o pedido inteiro, depois a ordem de começar.
        assert_eq!(all.last().unwrap().0, STEP);
    }

    #[test]
    fn losing_health_is_a_fight_for_a_while() {
        let start = Instant::now();
        let mut me = someone_at([0.0; 3]);
        (me.player, me.handle) = (true, 1);
        let mut all = [me, someone_at([3.0, 0.0, 0.0])];
        (all[1].team, all[1].thinks) = (6, true);
        let mut fights = Fights::default();
        fights.see(&mut all, start);
        assert!(!all[0].fighting);
        all[1].health[0] -= 5;
        fights.see(&mut all, start);
        assert!(all[0].fighting && all[1].fighting);
        fights.see(&mut all, start + FIGHT);
        assert!(!all[0].fighting && !all[1].fighting);
    }

    #[test]
    fn who_goes_out_to_the_room() {
        let mut b = someone_at([1.0, 2.0, 3.0]);
        b.yaw = 0.0;
        let s = someone(&b);
        assert_eq!((s.id, s.at, s.player), (b.handle, [1.0, 2.0, 3.0], false));
        assert!((s.yaw.abs() - 180.0).abs() < 1e-3);
    }
}
