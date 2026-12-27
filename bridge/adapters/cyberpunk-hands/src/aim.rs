//! O tiro do jogador sai pela mão direita.
//!
//! O jogo decide onde a bala acerta com um raio: posição, direção e alcance ficam num quadro de dados do disparo, e a
//! função do raio só lê dali. Antes de ela rodar, a posição vira a da mão, e a direção gira do meio da tela para onde a
//! mão aponta. Cada chumbinho mantém o seu desvio, então a abertura da arma continua a do jogo.

use mb_vr::hands::WorldView;
use mb_vr::math::{Pose, Quat, Vec3};

/// Nome no formato do jogo (FNV-1a de 64 bits).
pub const fn name(text: &str) -> u64 {
    let bytes = text.as_bytes();
    let mut hash = 0xCBF2_9CE4_8422_2325u64;
    let mut i = 0;
    while i < bytes.len() {
        hash = (hash ^ bytes[i] as u64).wrapping_mul(0x100_0000_01B3);
        i += 1;
    }
    hash
}

const PLAYER_OWNED: u64 = name("playerOwnedWeapon");
const WEAPON: u64 = name("weaponItemRecord");
const POSITION: u64 = name("position");
const FORWARD: u64 = name("forward");

/// O tiro sai da câmera do jogo. Mais longe que isto é outro raio: ricochete, ou uma arma presa num veículo.
const FROM_CAMERA: f32 = 1.0;
/// Mais longe que isto da cabeça não é uma mão.
const ARM: f32 = 1.5;

/// Quadro de dados de um efeito: nomes em `+0x48`, quantidade em `+0x54` e valores em `+0x58`.
#[repr(C)]
struct Board {
    _head: [u8; 0x48],
    names: *const u64,
    _capacity: u32,
    count: u32,
    values: *mut Entry,
}

/// Um valor: o tipo, e o conteúdo ali mesmo (bit 0 ligado) ou um ponteiro para ele.
#[repr(C)]
struct Entry {
    kind: usize,
    inline: [usize; 2],
}

const _: () = assert!(size_of::<Entry>() == 24 && std::mem::offset_of!(Board, values) == 0x58);

impl Entry {
    fn data(&mut self) -> *mut u8 {
        if self.kind & 1 != 0 {
            self.inline.as_mut_ptr().cast()
        } else {
            std::ptr::with_exposed_provenance_mut(self.inline[0])
        }
    }
}

/// A posição e a direção de um tiro do jogador, no próprio quadro do jogo.
pub struct Shot {
    position: *mut [f32; 4],
    forward: *mut [f32; 4],
}

impl Shot {
    /// O tiro em `board`, ou `None` se o raio for de outra pessoa ou de outra coisa.
    ///
    /// # Safety
    /// `board` é nulo ou um quadro de dados vivo do jogo, que nenhuma outra thread muda enquanto o [`Shot`] existir.
    pub unsafe fn find(board: *mut u8) -> Option<Self> {
        if board.is_null() {
            return None;
        }
        // SAFETY: contrato desta função.
        let board = unsafe { &*board.cast::<Board>() };
        // O disparo tem uns 24 valores; o limite é só contra lixo.
        if board.names.is_null() || board.values.is_null() || !(4..=256).contains(&board.count) {
            return None;
        }
        // SAFETY: os vetores têm `count` itens.
        let names = unsafe { std::slice::from_raw_parts(board.names, board.count as usize) };
        let entry = |name: u64| {
            let i = names.iter().position(|n| *n == name)?;
            // SAFETY: `i` está dentro dos dois vetores.
            let e = unsafe { &mut *board.values.add(i) };
            let data = e.data();
            (e.kind & !1 != 0 && !data.is_null()).then_some((e.kind & !1, data))
        };
        let (_, mine) = entry(PLAYER_OWNED)?;
        entry(WEAPON)?;
        // SAFETY: um booleano do jogo tem 1 byte.
        if unsafe { mine.read() } != 1 {
            return None;
        }
        let ((a, position), (b, forward)) = (entry(POSITION)?, entry(FORWARD)?);
        (a == b).then_some(Self {
            position: position.cast(),
            forward: forward.cast(),
        })
    }

    pub fn read(&self) -> Ray {
        // SAFETY: contrato de `find`: os dois são vetores de 4 números.
        let (p, f) = unsafe {
            (
                self.position.read_unaligned(),
                self.forward.read_unaligned(),
            )
        };
        Ray {
            position: Vec3::new(p[0], p[1], p[2]),
            forward: Vec3::new(f[0], f[1], f[2]),
        }
    }

    pub fn write(&self, ray: Ray) {
        let (p, f) = (ray.position, ray.forward);
        // SAFETY: idem.
        unsafe {
            self.position.write_unaligned([p.x, p.y, p.z, 1.0]);
            self.forward.write_unaligned([f.x, f.y, f.z, 0.0]);
        }
    }
}

/// Um raio no mundo do jogo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Ray {
    pub position: Vec3,
    pub forward: Vec3,
}

/// Para onde a mão aponta: a frente é +Y no jogo.
pub fn pointing(hand: Pose) -> Ray {
    Ray {
        position: hand.position,
        forward: hand.rotation.rotate(Vec3::new(0.0, 1.0, 0.0)),
    }
}

/// Com a outra mão firmando a arma, a mira é a linha entre as duas. Fora dela (a mão largou sem soltar o botão), vale a mão.
pub fn steady(aim: Pose, armed: Vec3, free: Vec3) -> Pose {
    let front = aim.rotation.rotate(Vec3::FORWARD);
    match (free - armed).normalized() {
        Some(line) if dot(front, line) > 0.7 => Pose::new(
            aim.position,
            (between(front, line) * aim.rotation).normalized(),
        ),
        _ => aim,
    }
}

/// O raio do jogo saindo pela mão (`hand` no mundo). `None` deixa o tiro como está.
pub fn from_hand(raw: Ray, view: &WorldView, hand: Pose) -> Option<Ray> {
    let length = raw.forward.length();
    if !raw.position.is_finite() || !(0.5..1.5).contains(&length) {
        return None;
    }
    let far = |a: Vec3, b: Vec3, limit: f32| {
        let d = (a - b).length();
        !d.is_finite() || d > limit
    };
    if far(raw.position, view.camera.position, FROM_CAMERA + ARM)
        || far(hand.position, view.camera.position, ARM)
    {
        return None;
    }
    let center = view.aim.rotate(Vec3::new(0.0, 1.0, 0.0));
    let forward = raw.forward * (1.0 / length);
    // Um raio que já não vinha do meio da tela não é um tiro mirado.
    if dot(forward, center) < 0.5 {
        return None;
    }
    let hand = pointing(hand);
    let turned = between(center, hand.forward).rotate(forward);
    turned.is_finite().then_some(Ray {
        position: hand.position,
        forward: turned,
    })
}

fn dot(a: Vec3, b: Vec3) -> f32 {
    a.x * b.x + a.y * b.y + a.z * b.z
}

/// O menor giro que leva `a` até `b` (os dois com tamanho 1).
pub(crate) fn between(a: Vec3, b: Vec3) -> Quat {
    let d = dot(a, b);
    if d < -0.9999 {
        // Opostos: qualquer eixo perpendicular serve.
        let axis = if a.x.abs() < 0.9 {
            Vec3::new(1.0, 0.0, 0.0)
        } else {
            Vec3::new(0.0, 1.0, 0.0)
        };
        let c = cross(a, axis);
        return Quat::new(c.x, c.y, c.z, 0.0).normalized();
    }
    let c = cross(a, b);
    Quat::new(c.x, c.y, c.z, 1.0 + d).normalized()
}

fn cross(a: Vec3, b: Vec3) -> Vec3 {
    Vec3::new(
        a.y * b.z - a.z * b.y,
        a.z * b.x - a.x * b.z,
        a.x * b.y - a.y * b.x,
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    const UP: Vec3 = Vec3::new(0.0, 0.0, 1.0);

    /// A câmera olha para +Y.
    fn view() -> WorldView {
        WorldView {
            camera: Pose::new(Vec3::new(100.0, 200.0, 30.0), Quat::IDENTITY),
            aim: Quat::IDENTITY,
            head: Pose::IDENTITY,
        }
    }

    fn near(a: Vec3, b: Vec3) -> bool {
        (a - b).length() < 1e-4
    }

    #[test]
    fn names_are_the_games() {
        assert_eq!(PLAYER_OWNED, 0x8CB4_C089_1BD2_55ED);
        assert_eq!(FORWARD, 0x1E65_942E_132F_4F7A);
    }

    #[test]
    fn a_centered_shot_goes_exactly_where_the_hand_points() {
        let v = view();
        let raw = Ray {
            position: v.camera.position,
            forward: Vec3::new(0.0, 1.0, 0.0),
        };
        for turn in [0.0, 0.7, -2.0, std::f32::consts::PI] {
            let hand = Pose::new(
                v.camera.position + Vec3::new(0.2, 0.4, -0.3),
                Quat::from_axis_angle(UP, turn),
            );
            let shot = from_hand(raw, &v, hand).unwrap();
            assert!(near(shot.position, hand.position));
            assert!(
                near(shot.forward, Vec3::new(-turn.sin(), turn.cos(), 0.0)),
                "{turn}: {shot:?}"
            );
        }
    }

    #[test]
    fn pellets_keep_their_spread() {
        let v = view();
        let hand = Pose::new(v.camera.position, Quat::from_axis_angle(UP, 1.0));
        let center = pointing(hand).forward;
        for (x, z) in [(0.02, 0.0), (0.0, -0.03), (-0.01, 0.01)] {
            let forward = Vec3::new(x, 1.0, z);
            let raw = Ray {
                position: v.camera.position,
                forward: forward * (1.0 / forward.length()),
            };
            let shot = from_hand(raw, &v, hand).unwrap();
            assert!((dot(shot.forward, center) - raw.forward.y).abs() < 1e-5);
        }
    }

    #[test]
    fn two_hands_aim_along_the_line_between_them() {
        let aim = Pose::new(Vec3::new(0.2, 1.4, -0.4), Quat::from_yaw(0.2));
        let front = |p: Pose| p.rotation.rotate(Vec3::FORWARD);
        let armed = Vec3::new(0.2, 1.4, -0.4);
        let steadied = steady(aim, armed, armed + Vec3::new(0.0, 0.1, -0.4));
        assert!(near(
            front(steadied),
            Vec3::new(0.0, 0.1, -0.4).normalized().unwrap()
        ));
        assert_eq!(steadied.position, aim.position);
        assert_eq!(steady(aim, armed, armed + Vec3::new(0.0, 0.0, 0.4)), aim);
        assert_eq!(steady(aim, armed, armed), aim);
    }

    #[test]
    fn strange_rays_are_left_alone() {
        let v = view();
        let hand = Pose::new(v.camera.position, Quat::IDENTITY);
        let good = Ray {
            position: v.camera.position,
            forward: Vec3::new(0.0, 1.0, 0.0),
        };
        assert!(from_hand(good, &v, hand).is_some());
        let far = Vec3::new(9.0, 0.0, 0.0);
        let bad = [
            Ray {
                position: v.camera.position + far,
                ..good
            },
            Ray {
                forward: Vec3::ZERO,
                ..good
            },
            Ray {
                forward: Vec3::new(f32::NAN, 0.0, 0.0),
                ..good
            },
            Ray {
                forward: UP * -1.0,
                ..good
            },
        ];
        assert!(bad.iter().all(|r| from_hand(*r, &v, hand).is_none()));
        assert!(from_hand(good, &v, Pose::new(far, Quat::IDENTITY)).is_none());
    }

    #[test]
    fn only_the_players_weapon_is_found() {
        let mut mine = 1u64;
        let mut vectors = [[1.0f32, 2.0, 3.0, 1.0], [0.0, 1.0, 0.0, 0.0]];
        let [position, forward] = vectors
            .each_mut()
            .map(|v| v.as_mut_ptr().expose_provenance());
        let names = [name("range"), PLAYER_OWNED, FORWARD, WEAPON, POSITION];
        let entry = |kind: usize, value: usize| Entry {
            kind,
            inline: [value, 0],
        };
        let mut values = [
            entry(0x101, 5),
            entry(0x200, (&raw mut mine).expose_provenance()),
            entry(0x300, forward),
            entry(0x401, 7),
            entry(0x300, position),
        ];
        let mut board = Board {
            _head: [0; 0x48],
            names: names.as_ptr(),
            _capacity: 5,
            count: 5,
            values: values.as_mut_ptr(),
        };
        // SAFETY: o quadro acima tem o formato certo e só esta thread o usa.
        let find = |b: &mut Board| unsafe { Shot::find((&raw mut *b).cast()) };
        let shot = find(&mut board).unwrap();
        let ray = shot.read();
        assert_eq!(ray.position, Vec3::new(1.0, 2.0, 3.0));
        shot.write(Ray {
            position: ray.forward,
            forward: ray.position,
        });
        assert_eq!(shot.read().forward, Vec3::new(1.0, 2.0, 3.0));
        mine = 0;
        std::hint::black_box(&mut mine);
        assert!(find(&mut board).is_none(), "tiro de outra pessoa");
        board.count = 4;
        assert!(find(&mut board).is_none(), "sem posição");
        board.count = 1000;
        assert!(find(&mut board).is_none());
        // SAFETY: nulo é aceito.
        assert!(unsafe { Shot::find(std::ptr::null_mut()) }.is_none());
    }
}
