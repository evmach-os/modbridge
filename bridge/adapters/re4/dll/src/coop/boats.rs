//! O barco do lago com dois dentro. Cada jogo tem o seu barco, com quem joga nele ao leme; o amigo aparece no banco da frente. Quem dirige e
//! onde o barco fica é regra comum ([`mb_coop::ride`]): o de quem não dirige segue o do outro. O arpão fica com quem não dirige.

use std::time::{Duration, Instant};

use mb_coop::Pose;
use mb_coop::ride::{Duty, Place, Rider, Told, Trip};
use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::object::{Four, Kinds, Slot, function, some};

use super::tell;

type Get = extern "system-unwind" fn(Object, Object) -> Object;
type Is = extern "system-unwind" fn(Object, Object) -> bool;
type Do = extern "system-unwind" fn(Object, Object);
type GetFour = extern "system-unwind" fn(*mut Four, Object, Object) -> *mut Four;
type SetFour = extern "system-unwind" fn(Object, Object, *const Four);

/// De quanto em quanto tempo se procuram os barcos carregados.
const LOOK: Duration = Duration::from_millis(200);
/// Quanto à frente do leme fica o primeiro amigo, e cada outro atrás dele.
const BOW_M: f32 = 1.7;
const APART_M: f32 = 0.7;

pub struct Calls {
    boats: Kinds<()>,
    aboard: Is,
    place: GetFour,
    turn: GetFour,
    put: SetFour,
    face: SetFour,
    body: Slot,
    warp: Do,
    /// De onde o jogo parte a cada conta, e não do objeto: ele soma aqui o que o barco andou. É no plano da água, e contado a partir do
    /// ponto dele no barco.
    base: Slot,
    /// Para onde o barco olha: é daqui que sai o giro dele.
    looks: [Slot; 2],
    crew: Get,
    /// "Não atira o arpão", do próprio jogo.
    unarmed: Slot,
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        const BOAT: &str = "chainsaw.GmBoat";
        const SPOT: &str = "via.Transform";
        const BODY: &str = "via.physics.CharacterController";
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                boats: Kinds::of(types, [(BOAT.to_string(), ())])?,
                aboard: function(types, BOAT, "get_IsGetOn", &[])?,
                place: function(types, SPOT, "get_Position", &[])?,
                turn: function(types, SPOT, "get_Rotation", &[])?,
                put: function(types, SPOT, "set_Position", &["via.vec3"])?,
                face: function(types, SPOT, "set_Rotation", &["via.Quaternion"])?,
                body: Slot::of(types, BOAT, "_boatCharacterController")?,
                warp: function(types, BODY, "warp", &[])?,
                base: Slot::of(types, BOAT, "_GameObjectPos")?,
                looks: [
                    Slot::of(types, BOAT, "_LookVec")?,
                    Slot::of(types, BOAT, "_BoatLook")?,
                ],
                crew: function(types, BOAT, "get_CrewPL", &[])?,
                unarmed: Slot::of(types, "chainsaw.BoatCrewPL", "_DisableHarpoon")?,
            })
        }
    }

    fn at(&self, c: Object, spot: Object) -> Place {
        let (mut at, mut turn) = (Four([0.0; 4]), Four([0.0; 4]));
        (self.place)(&mut at, c, spot);
        (self.turn)(&mut turn, c, spot);
        let [x, y, z, _] = at.0;
        Place {
            at: [x, y, z],
            turn: turn.0,
        }
    }

    fn take(&self, c: Object, boat: &Boat, from: Place, to: Place) {
        let [x, y, z] = to.at;
        (self.put)(c, boat.spot, &Four([x, y, z, 0.0]));
        (self.face)(c, boat.spot, &Four(to.turn));
        let change = |slot: &Slot, how: &dyn Fn([f32; 3]) -> [f32; 3]| {
            if let Some(at) = slot.at(boat.part) {
                let at = std::ptr::with_exposed_provenance_mut::<[f32; 3]>(at as usize);
                // SAFETY: três números de um objeto vivo do jogo, na etapa em que ele deixa mexer no cenário.
                unsafe { at.write(how(at.read())) };
            }
        };
        change(&self.base, &|[bx, by, bz]| {
            [bx + x - from.at[0], by, bz + z - from.at[2]]
        });
        if let Some(ahead) = ahead(to.turn) {
            self.looks.iter().for_each(|l| change(l, &|_| ahead));
        }
        // O corpo físico dele não segue sozinho: na conta seguinte o jogo voltaria ao lugar antigo.
        if let Some(body) = self.body.get(boat.part) {
            (self.warp)(c, body);
        }
    }

    /// Troca o "não atira", e diz como estava.
    fn disarm(&self, c: Object, boat: &Boat, on: bool) -> Option<bool> {
        let at = self.unarmed.at(some((self.crew)(c, boat.part))?)?;
        let at = std::ptr::with_exposed_provenance_mut::<u8>(at as usize);
        // SAFETY: um sim ou não de um objeto vivo do jogo, na etapa em que ele deixa mexer no cenário.
        unsafe {
            let before = at.read() != 0;
            at.write(u8::from(on));
            Some(before)
        }
    }
}

#[derive(Clone, Copy)]
struct Boat {
    code: u32,
    part: Object,
    spot: Object,
}

// SAFETY: são só endereços; quem os usa é a etapa do jogo, que confere antes se o barco ainda existe.
unsafe impl Send for Boat {}

#[derive(Default)]
pub struct Boats {
    trip: Trip,
    near: Vec<Boat>,
    looked: Option<Instant>,
    last: Option<Instant>,
    /// O que se diz aos amigos.
    said: String,
    /// O barco em que a pessoa está, e o lugar dela nele.
    mine: Option<(u32, Place, [f32; 3])>,
    duty: Option<Duty>,
    /// Como o jogo daqui tinha deixado o arpão, antes de ele passar ao amigo.
    before: Option<bool>,
}

/// O que um amigo disse do veículo em que está.
pub type Other = (Rider, Option<Told>);

impl Boats {
    /// Um quadro. `me` = o lugar da pessoa e para onde ela olha, no sentido do motor; `tie` desempata quem entra junto.
    #[allow(clippy::too_many_arguments)]
    pub fn step(
        &mut self,
        c: Object,
        calls: &Calls,
        things: impl FnOnce() -> Vec<(u32, Object, Object)>,
        me: ([f32; 3], f32),
        tie: u32,
        others: &[Other],
        ms: i64,
    ) {
        let now = Instant::now();
        let passed = self
            .last
            .replace(now)
            .map_or(0.0, |at| (now - at).as_secs_f32());
        if self.looked.is_none_or(|at| now - at >= LOOK) {
            self.looked = Some(now);
            let all = things().into_iter();
            self.near = all
                .map(|(code, part, spot)| Boat { code, part, spot })
                .collect();
        }
        let alive = |b: &&Boat| calls.boats.find(b.part).is_some() && (calls.aboard)(c, b.part);
        let boat = self.near.iter().find(alive).copied();
        let here = boat.map(|b| (b.code, calls.at(c, b.spot)));
        let duty = self.trip.step(here, tie, others, passed, ms);
        if self.duty.map(name) != Some(name(duty)) {
            if self.duty.is_some() || duty != Duty::Out {
                tell(&format!("barco {:?}: {}", here.map(|h| h.0), name(duty)));
            }
            self.duty = Some(duty);
        }
        let (Some(boat), Some((code, mut place))) = (boat, here) else {
            (self.mine, self.before) = (None, None);
            self.said.clear();
            return;
        };
        let seat = place.inside(me.0, 0.0).0;
        if let Duty::Follows(Some(to)) = duty {
            calls.take(c, &boat, place, to);
            place = to;
        }
        // Com alguém para atirar, quem dirige só dirige. Sozinho, volta a ser como o jogo deixou.
        if duty == (Duty::Drives { alone: false }) {
            let was = calls.disarm(c, &boat, true);
            self.before = self.before.or(was);
        } else if let Some(was) = self.before.take() {
            calls.disarm(c, &boat, was);
        }
        self.mine = Some((code, place, seat));
        let rider = self.trip.rider(place, place.outside(seat, 0.0).0, me.1);
        let told = matches!(duty, Duty::Drives { .. }).then_some(Told {
            vehicle: code,
            place,
        });
        self.said = rider.map_or_else(String::new, |r| r.write());
        if let Some(told) = told {
            self.said = format!("{} {}", self.said, told.write());
        }
    }

    pub fn text(&self) -> Option<&str> {
        Some(self.said.as_str()).filter(|s| !s.is_empty())
    }

    /// Onde fica aqui o corpo do amigo número `n` a bordo do mesmo barco: à frente de quem joga, olhando para onde ele olha.
    pub fn seat(&self, rider: &Rider, n: usize, pose: &Pose) -> Option<Pose> {
        let (code, place, tiller) = self.mine?;
        let at = bow(tiller, n);
        let (at, yaw) = place.outside(at, rider.yaw);
        (code == rider.vehicle).then_some(Pose {
            at,
            // Na sala o giro cresce para o outro lado.
            yaw: -yaw,
            ..*pose
        })
    }

    /// Trocar quem dirige.
    pub fn swap(&mut self, others: &[Other]) {
        self.trip.swap(others);
    }

    pub fn end(&mut self, c: Object, calls: &Calls) {
        let boat = |code| self.near.iter().find(|b| b.code == code).copied();
        if let (Some(was), Some((code, ..))) = (self.before, self.mine)
            && let Some(boat) = boat(code).filter(|b| calls.boats.find(b.part).is_some())
        {
            calls.disarm(c, &boat, was);
        }
        *self = Self::default();
    }
}

fn bow([x, y, z]: [f32; 3], n: usize) -> [f32; 3] {
    [x, y, z + BOW_M - APART_M * n as f32]
}

/// Para onde aponta quem tem este giro, no plano da água. `None` = para cima ou para baixo.
fn ahead([x, y, z, w]: [f32; 4]) -> Option<[f32; 3]> {
    let (side, front) = (2.0 * (x * z + w * y), 1.0 - 2.0 * (x * x + y * y));
    let long = side.hypot(front);
    (long > 0.01).then(|| [side / long, 0.0, front / long])
}

fn name(duty: Duty) -> &'static str {
    match duty {
        Duty::Out => "ninguém daqui nele",
        Duty::Drives { alone: true } => "dirigindo, sem mais ninguém",
        Duty::Drives { alone: false } => "dirigindo, com um amigo a bordo",
        Duty::Follows(_) => "a bordo, e um amigo dirige",
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn nobody_sits_on_the_one_at_the_tiller() {
        let me = [0.1, 0.4, -1.2];
        let far = |n| bow(me, n)[2] - me[2];
        assert!(far(0) > 1.0 && far(1) > 0.5 && far(0) - far(1) > 0.5);
    }

    #[test]
    fn the_turn_gives_the_way_the_game_notes() {
        // Lidos no jogo, no mesmo instante: o giro do barco e o `_BoatLook`.
        let [x, _, z] = ahead([0.0, 0.990_829_4, 0.0, -0.135_118_74]).unwrap();
        assert!((x + 0.267_79).abs() < 0.001 && (z + 0.963_48).abs() < 0.001);
        // As ondas o inclinam, e ele continua a olhar para o mesmo lado, no plano.
        let [x, y, z] = ahead([0.05, 0.990_829_4, 0.02, -0.135_118_74]).unwrap();
        assert!(y == 0.0 && (x.hypot(z) - 1.0).abs() < 0.001 && z < -0.9);
        let up = std::f32::consts::FRAC_1_SQRT_2;
        assert_eq!(ahead([-up, 0.0, 0.0, up]), None);
    }
}
