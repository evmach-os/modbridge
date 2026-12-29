//! Onde alguém pode ficar de pé: ao lado de quem hospeda, sem parede, carro, beirada, inimigo ou outro jogador no lugar. O jogo só
//! responde onde uma linha reta bate ([`Ground`]); metros, altura no Y.

type At = [f32; 3];

/// O chão, as paredes e os objetos sólidos do lugar de agora.
pub trait Ground {
    /// Onde a linha bate primeiro; `None` = passa livre.
    fn hit(&self, from: At, to: At) -> Option<At>;
}

/// Alguém no lugar, e a que distância dele não se fica.
pub type Busy = (At, f32);

/// O corpo: metade da largura, e as alturas em que ele bate nas coisas.
const HALF: f32 = 0.35;
const HEIGHTS: [f32; 3] = [0.5, 1.0, 1.5];
const KNEE: f32 = 0.3;
const HEAD: f32 = 1.7;
/// O que se sobe ou desce num passo.
const STEP: f32 = 0.35;
const PACE: f32 = 0.4;
/// Primeiro atrás e dos lados; na frente, só se não houver outro.
const TURNS: [f32; 8] = [180.0, 90.0, -90.0, 135.0, -135.0, 45.0, -45.0, 0.0];
const FAR: [f32; 3] = [1.4, 1.1, 1.9];
/// Fechado por todos os lados até esta distância: dentro de um carro ou de um objeto oco.
const WALLS_M: f32 = 2.5;
const WALLS: usize = 7;
/// Sem chão até aqui, é fora do mapa.
const DEEP_M: f32 = 30.0;
/// Quem já está a esta distância de outro não está em cima dele.
pub const APART_M: f32 = 0.8;

fn up(at: At, by: f32) -> At {
    [at[0], at[1] + by, at[2]]
}

/// A frente do giro 0 é +Z, e o giro cresce para -X, como no contrato.
fn ahead(at: At, yaw: f32, by: f32) -> At {
    let (sin, cos) = yaw.to_radians().sin_cos();
    [at[0] - sin * by, at[1], at[2] + cos * by]
}

pub fn flat(a: At, b: At) -> f32 {
    (a[0] - b[0]).hypot(a[2] - b[2])
}

/// Uma face pode só existir de um lado: vale nos dois sentidos.
fn clear(ground: &dyn Ground, a: At, b: At) -> bool {
    ground.hit(a, b).is_none() && ground.hit(b, a).is_none()
}

fn floor(ground: &dyn Ground, at: At) -> Option<f32> {
    ground.hit(up(at, STEP), up(at, -STEP)).map(|hit| hit[1])
}

fn around(at: At, by: f32) -> impl Iterator<Item = At> {
    (0..8).map(move |i| ahead(at, i as f32 * 45.0, by))
}

/// O corpo cabe aqui, com chão debaixo dele inteiro? Devolve o lugar, já na altura do chão.
fn stands(ground: &dyn Ground, at: At) -> Option<At> {
    let at = [at[0], floor(ground, at)?, at[2]];
    let whole = around(at, HALF).all(|rim| floor(ground, rim).is_some());
    let fits = clear(ground, up(at, KNEE), up(at, HEAD))
        && HEIGHTS.iter().all(|h| {
            let middle = up(at, *h);
            around(middle, HALF).all(|rim| clear(ground, middle, rim))
        });
    (whole && fits).then_some(at)
}

fn enclosed(ground: &dyn Ground, at: At) -> bool {
    let middle = up(at, 0.9);
    let walls = around(middle, WALLS_M).filter(|far| !clear(ground, middle, *far));
    walls.count() >= WALLS
}

fn taken(at: At, busy: &[Busy]) -> bool {
    let on = |(who, by): &Busy| flat(at, *who) < *by && (at[1] - who[1]).abs() < HEAD;
    busy.iter().any(on)
}

/// Dá para ir andando em linha reta de um ao outro?
fn walkable(ground: &dyn Ground, from: At, to: At) -> bool {
    let far = flat(from, to);
    let across = [
        -(to[2] - from[2]) / far * HALF,
        (to[0] - from[0]) / far * HALF,
    ];
    let open = [-0.7, 0.0, 0.7].iter().all(|side| {
        HEIGHTS.iter().all(|h| {
            let aside = |at: At| {
                [
                    at[0] + across[0] * side,
                    at[1] + h,
                    at[2] + across[1] * side,
                ]
            };
            clear(ground, aside(from), aside(to))
        })
    });
    let steps = (far / PACE).ceil().max(1.0) as u32;
    let mut level = from[1];
    open && (1..=steps).all(|i| {
        let k = i as f32 / steps as f32;
        let at = [
            from[0] + (to[0] - from[0]) * k,
            level,
            from[2] + (to[2] - from[2]) * k,
        ];
        floor(ground, at).map(|y| level = y).is_some()
    })
}

/// Um ponto livre ao lado de alguém, de 1 a 2 metros, com caminho até ele. Sem nenhum, o último por onde ele andou.
pub fn beside(ground: &dyn Ground, who: At, yaw: f32, trail: &[At], busy: &[Busy]) -> At {
    let near = TURNS.iter().flat_map(|t| FAR.map(|by| (*t, by)));
    let mut free = near.filter_map(|(turn, by)| {
        let at = stands(ground, ahead(who, yaw + turn, by))?;
        let good = !taken(at, busy) && walkable(ground, who, at);
        good.then_some(at)
    });
    let walked = || {
        let past = |far: f32| {
            let mut all = trail.iter().rev();
            all.find(|at| flat(**at, who) >= far && !taken(**at, busy))
        };
        past(APART_M).or_else(|| past(0.0)).copied()
    };
    free.next().or_else(walked).unwrap_or(who)
}

/// Há chão debaixo dele? Sem isso é fora do mapa, ou um lugar que o jogo ainda não carregou.
pub fn loaded(ground: &dyn Ground, at: At) -> bool {
    ground.hit(up(at, KNEE), up(at, -DEEP_M)).is_some()
}

/// O ponto está dentro de algo sólido, ou fora do mapa?
pub fn inside(ground: &dyn Ground, at: At) -> bool {
    !clear(ground, up(at, KNEE), up(at, HEAD)) || !loaded(ground, at) || enclosed(ground, at)
}

/// Onde o corpo de um amigo é desenhado: o lugar que ele mandou, ou o último que valia.
#[derive(Default)]
pub struct Shown {
    last: Option<At>,
    lost_ms: Option<i64>,
}

/// Longe demais para ter ido andando: foi levado.
const TAKEN_M: f32 = 6.0;
/// Sem caminho até ele por este tempo: os pacotes do meio se perderam.
const LOST_MS: i64 = 1_000;

impl Shown {
    pub fn at(&mut self, ground: &dyn Ground, goal: At, now: i64) -> At {
        let Some(last) = self.last else {
            // O primeiro: não há de onde ele veio.
            let at = if inside(ground, goal) {
                out(ground, goal)
            } else {
                goal
            };
            self.last = Some(at);
            return at;
        };
        let way = clear(ground, up(last, 1.0), up(goal, 1.0));
        let column = clear(ground, up(goal, KNEE), up(goal, HEAD));
        if way && column {
            (self.last, self.lost_ms) = (Some(goal), None);
            return goal;
        }
        let since = *self.lost_ms.get_or_insert(now);
        let far = flat(last, goal) > TAKEN_M || now - since >= LOST_MS;
        if far && !inside(ground, goal) {
            (self.last, self.lost_ms) = (Some(goal), None);
            return goal;
        }
        last
    }
}

/// O ponto livre mais perto, para fora do que é sólido.
fn out(ground: &dyn Ground, at: At) -> At {
    let rings = (2..=10).flat_map(|i| around(at, i as f32 * 0.4));
    let mut free = rings.filter_map(|p| stands(ground, p).filter(|p| !enclosed(ground, *p)));
    free.next().unwrap_or(at)
}

#[cfg(test)]
pub mod tests {
    use super::*;

    /// Um mapa de caixas: do canto menor ao maior.
    #[derive(Default)]
    pub struct Map(pub Vec<[At; 2]>);

    impl Ground for Map {
        fn hit(&self, from: At, to: At) -> Option<At> {
            let one = |[low, high]: &[At; 2]| {
                let (mut enter, mut leave) = (0f32, 1f32);
                let mut came_in = false;
                for i in 0..3 {
                    let by = to[i] - from[i];
                    if by.abs() < 1e-6 {
                        if from[i] < low[i] || from[i] > high[i] {
                            return None;
                        }
                        continue;
                    }
                    let (a, b) = ((low[i] - from[i]) / by, (high[i] - from[i]) / by);
                    if a.min(b) > enter {
                        enter = a.min(b);
                        came_in = true;
                    }
                    leave = leave.min(a.max(b));
                }
                // Oca, como nos jogos: de dentro, bate na parede ao sair.
                let at = if came_in { enter } else { leave };
                (enter <= leave && (came_in || leave < 1.0)).then_some(at)
            };
            let first = self.0.iter().filter_map(one).min_by(f32::total_cmp)?;
            Some(std::array::from_fn(|i| from[i] + (to[i] - from[i]) * first))
        }
    }

    pub fn field() -> Map {
        Map(vec![[[-50.0, -1.0, -50.0], [50.0, 0.0, 50.0]]])
    }

    const CAR: [At; 2] = [[-0.9, 0.0, -4.0], [0.9, 1.5, -0.6]];

    fn whole(map: &Map, at: At) {
        let fits = stands(map, at).is_some() && !enclosed(map, at);
        assert!(fits, "não cabe em {at:?}");
    }

    #[test]
    fn in_the_open_it_is_right_behind() {
        let at = beside(&field(), [0.0; 3], 0.0, &[], &[]);
        assert!((at[2] + 1.4).abs() < 1e-3 && at[0].abs() < 1e-3, "{at:?}");
        // De costas para +X (giro 90 olha para -X).
        let at = beside(&field(), [0.0; 3], 90.0, &[], &[]);
        assert!((at[0] - 1.4).abs() < 1e-3, "{at:?}");
    }

    #[test]
    fn never_in_the_car_nor_behind_a_wall() {
        let mut map = field();
        map.0.push(CAR);
        let at = beside(&map, [0.0; 3], 0.0, &[], &[]);
        assert!(at[0].abs() > 1.0, "{at:?}");
        whole(&map, at);
        // Uma parede fina de cada lado: atrás dela cabe, mas não há caminho.
        map.0.push([[0.8, 0.0, -9.0], [0.85, 3.0, 9.0]]);
        map.0.push([[-0.85, 0.0, -9.0], [-0.8, 3.0, 9.0]]);
        let at = beside(&map, [0.0; 3], 0.0, &[], &[]);
        assert!(at[0].abs() < 0.5 && at[2] >= 1.0, "{at:?}");
    }

    #[test]
    fn never_over_an_edge_nor_on_another_level() {
        // Uma laje estreita: só há chão para a frente.
        let map = Map(vec![[[-0.6, -9.0, -0.6], [0.6, 0.0, 9.0]]]);
        let at = beside(&map, [0.0; 3], 0.0, &[], &[]);
        assert!(at[0].abs() < 0.1 && at[2] >= 1.0, "{at:?}");
        // Um degrau alto atrás.
        let mut map = field();
        map.0.push([[-9.0, 0.0, -9.0], [9.0, 0.8, -0.5]]);
        assert_eq!(beside(&map, [0.0; 3], 0.0, &[], &[])[1], 0.0);
    }

    #[test]
    fn a_crowded_or_tight_place_uses_where_the_host_walked() {
        let ring: Vec<Busy> = around([0.0; 3], 1.5).map(|at| (at, 1.5)).collect();
        let trail = [[0.0, 0.0, 6.0], [0.0, 0.0, 4.0], [0.0, 0.0, 0.2]];
        let at = beside(&field(), [0.0; 3], 0.0, &trail, &ring);
        assert_eq!(at, trail[1]);
        let mut map = field();
        for [a, b] in [[-0.6, -0.5], [0.5, 0.6]] {
            map.0.push([[a, 0.0, -0.6], [b, 3.0, 9.0]]);
        }
        map.0.push([[-0.6, 0.0, -0.6], [0.6, 3.0, -0.5]]);
        map.0.push([[-0.6, 0.0, 0.5], [0.6, 3.0, 0.6]]);
        assert_eq!(beside(&map, [0.0; 3], 0.0, &trail, &[]), trail[1]);
        assert_eq!(beside(&map, [0.0; 3], 0.0, &[], &[]), [0.0; 3]);
    }

    #[test]
    fn the_body_waits_outside_what_is_solid() {
        let mut map = field();
        map.0.push(CAR);
        let mut s = Shown::default();
        // Nasceu dentro do carro: aparece do lado.
        let first = s.at(&map, [0.0, 0.0, -2.0], 0);
        whole(&map, first);
        let mut s = Shown::default();
        assert_eq!(s.at(&map, [2.0, 0.0, -2.0], 0), [2.0, 0.0, -2.0]);
        assert_eq!(s.at(&map, [0.0, 0.0, -2.0], 30), [2.0, 0.0, -2.0]);
        assert_eq!(s.at(&map, [0.0, 0.0, -2.0], 5_000), [2.0, 0.0, -2.0]);
        // Saiu pelo outro lado: não atravessa na hora, mas logo está lá.
        assert_eq!(s.at(&map, [-2.0, 0.0, -2.0], 5_030), [-2.0, 0.0, -2.0]);
        let mut s = Shown::default();
        s.at(&map, [2.0, 0.0, -2.0], 0);
        assert_eq!(s.at(&map, [-2.0, 0.0, -2.0], 30), [2.0, 0.0, -2.0]);
        assert_eq!(s.at(&map, [-2.0, 0.0, -2.0], 1_100), [-2.0, 0.0, -2.0]);
        // Levado para longe: vai junto.
        assert_eq!(s.at(&map, [20.0, 0.0, 9.0], 1_130), [20.0, 0.0, 9.0]);
        assert!(inside(&map, [80.0, 0.0, 0.0]), "fora do mapa");
    }
}
