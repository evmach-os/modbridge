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

/// O corpo está atravessado por algo sólido, ou fora do mapa?
pub fn buried(ground: &dyn Ground, at: At) -> bool {
    !clear(ground, up(at, KNEE), up(at, HEAD)) || !loaded(ground, at)
}

/// O ponto está dentro de algo sólido, ou fora do mapa? Um corredor estreito também parece: só serve para onde a sala põe alguém.
pub fn inside(ground: &dyn Ground, at: At) -> bool {
    buried(ground, at) || enclosed(ground, at)
}

/// Quem não saiu disto está no mesmo lugar.
const STILL_M: f32 = 0.05;
/// Parado, olha de novo só depois disto: com as direções, uma por quadro, a resposta sai em menos de um segundo.
const AGAIN_MS: i64 = 750;

/// [`inside`] repartida: uma direção por quadro. Inteira são até 19 linhas, e num jogo cada uma pode custar 75 µs.
#[derive(Default)]
pub struct Slowly {
    /// De onde se olha, para que lado agora, e quantos lados já se viram abertos.
    going: Option<((At, f32), usize, usize)>,
    /// O último lugar olhado, se com as paredes, e quando.
    last: Option<(At, bool, i64)>,
}

impl Slowly {
    /// Um pedaço. Devolve, quando acaba, o lugar olhado e se ele é ruim. `walls` = conta também estar fechado por todos os lados.
    pub fn step(
        &mut self,
        ground: &dyn Ground,
        me: (At, f32),
        walls: bool,
        now: i64,
    ) -> Option<((At, f32), bool)> {
        let Some((from, turn, open)) = &mut self.going else {
            let same = |(at, with, when): (At, bool, i64)| {
                with == walls && is_same(at, me.0, STILL_M) && now - when < AGAIN_MS
            };
            if self.last.is_some_and(same) {
                return None;
            }
            self.last = Some((me.0, walls, now));
            let bad = buried(ground, me.0);
            if !bad && walls {
                self.going = Some((me, 0, 0));
                return None;
            }
            return Some((me, bad));
        };
        let (from, middle) = (*from, up(from.0, 0.9));
        let far = ahead(middle, *turn as f32 * 45.0, WALLS_M);
        *open += usize::from(clear(ground, middle, far));
        *turn += 1;
        let bad = *open <= 8 - WALLS;
        if bad && *turn < 8 {
            return None;
        }
        self.going = None;
        Some((from, bad))
    }
}

fn is_same(a: At, b: At, by: f32) -> bool {
    flat(a, b) < by && (a[1] - b[1]).abs() < by
}

/// Onde o corpo de um amigo é desenhado: o lugar que ele mandou, ou o último que valia.
#[derive(Default)]
pub struct Shown {
    last: Option<At>,
    /// O último lugar que ele mandou, valendo ou não.
    goal: Option<At>,
    lost_ms: Option<i64>,
}

/// Longe demais para ter ido andando: foi levado.
const TAKEN_M: f32 = 6.0;
/// Sem caminho até ele por este tempo: os pacotes do meio se perderam.
const LOST_MS: i64 = 1_000;
/// Um passo de cada vez, sem pacote perdido: ele pulou o muro, a cerca ou a janela, ou passou por onde aqui está fechado.
const HOP_MS: i64 = 150;
const HOP_M: f32 = 0.5;
/// Aqui o lugar dele parece sólido, mas uma pessoa só está onde o jogo dela deixou: um móvel em outra posição, um elevador, um vão
/// estreito. Depois disto o corpo vai para lá assim mesmo: encostado em algo é melhor do que num lugar onde ele não está.
const TRUST_MS: i64 = 2_000;

impl Shown {
    pub fn at(&mut self, ground: &dyn Ground, goal: At, now: i64) -> At {
        let before = self.goal.replace(goal);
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
        if is_same(last, goal, 0.005) {
            // Parado onde já valia: nada a perguntar ao jogo.
            self.lost_ms = None;
            return last;
        }
        // Mais para cima (ou para baixo) do que para a frente: ninguém anda assim. É o jogo dele que o leva por uma escada de mão, um
        // muro ou uma queda, colado no que aqui é sólido.
        if before.is_some_and(|b| (goal[1] - b[1]).abs() > flat(b, goal)) {
            (self.last, self.lost_ms) = (Some(goal), None);
            return goal;
        }
        let way = clear(ground, up(last, 1.0), up(goal, 1.0));
        let column = clear(ground, up(goal, KNEE), up(goal, HEAD));
        if way && column {
            (self.last, self.lost_ms) = (Some(goal), None);
            return goal;
        }
        let since = *self.lost_ms.get_or_insert(now);
        let near = before.is_some_and(|b| is_same(b, goal, HOP_M));
        let wait = if near { HOP_MS } else { LOST_MS };
        let far = flat(last, goal) > TAKEN_M || now - since >= wait;
        let trust = now - since >= TRUST_MS && loaded(ground, goal);
        if trust || far && !inside(ground, goal) {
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
    fn looking_slowly_says_the_same_a_few_lines_at_a_time() {
        struct Counted(Map, std::cell::Cell<u32>);
        impl Ground for Counted {
            fn hit(&self, from: At, to: At) -> Option<At> {
                self.1.set(self.1.get() + 1);
                self.0.hit(from, to)
            }
        }
        let mut map = field();
        map.0.push(CAR);
        // Um quarto fechado, de 3 m de lado, em volta de [9.55, 0, 0].
        map.0.push([[8.0, 0.0, -1.6], [8.1, 3.0, 1.6]]);
        map.0.push([[11.0, 0.0, -1.6], [11.1, 3.0, 1.6]]);
        map.0.push([[8.0, 0.0, -1.6], [11.1, 3.0, -1.5]]);
        map.0.push([[8.0, 0.0, 1.5], [11.1, 3.0, 1.6]]);
        let map = Counted(map, Default::default());
        for (at, closed) in [
            ([5.0, 0.0, 9.0], false),
            ([0.0, 0.0, -2.0], true),
            ([9.55, 0.0, 0.0], true),
            ([80.0; 3], true),
        ] {
            assert_eq!(inside(&map, at), closed, "{at:?}");
            for walls in [true, false] {
                let (mut slow, mut said) = (Slowly::default(), None);
                for frame in 0..9 {
                    map.1.set(0);
                    said = said.or(slow.step(&map, (at, 7.0), walls, frame));
                    assert!(map.1.get() <= 3);
                }
                let whole = if walls { closed } else { buried(&map, at) };
                assert_eq!(said, Some(((at, 7.0), whole)), "{at:?} {walls}");
            }
        }
        // Parada, não pergunta nada; depois de um segundo, sim.
        let mut slow = Slowly::default();
        let mut look = |now| {
            map.1.set(0);
            slow.step(&map, ([5.0, 0.0, 9.0], 0.0), false, now);
            map.1.get()
        };
        assert_eq!([look(0), look(16), look(1_100)], [3, 0, 3]);
        // Parada, e o lugar se fecha em volta dela, ou algo a atravessa: percebe em até um segundo.
        for solid in [
            [[-1.5, 0.0, -1.5], [1.5, 3.0, 1.5]],
            [[-0.1, 1.0, -0.1], [0.1, 1.2, 0.1]],
        ] {
            let (free, mut shut, me) = (field(), field(), ([0.0; 3], 0.0));
            shut.0.push(solid);
            let mut slow = Slowly::default();
            let mut told = |map: &Map, from: i64, to: i64| {
                let mut frames = (from..to).step_by(16);
                frames.find_map(|now| slow.step(map, me, true, now).filter(|(_, bad)| *bad))
            };
            assert!(told(&free, 0, 5_000).is_none());
            assert!(told(&shut, 5_000, 6_000).is_some());
        }
    }

    #[test]
    fn a_friend_on_a_ladder_rises_with_the_rungs() {
        // Um galpão apertado, com a escada encostada numa parede grossa e o assoalho de cima no caminho da cabeça.
        let map = Map(vec![
            [[-9.0, -0.2, -9.0], [9.0, 0.0, 9.0]],
            [[-2.0, 0.0, 0.1], [2.0, 9.0, 0.6]],
            [[-2.0, 0.0, -2.0], [2.0, 9.0, -1.8]],
            [[-2.0, 0.0, -2.0], [-1.8, 9.0, 0.6]],
            [[1.8, 0.0, -2.0], [2.0, 9.0, 0.6]],
            [[-2.0, 2.9, -0.2], [2.0, 3.0, 0.6]],
        ]);
        let mut s = Shown::default();
        s.at(&map, [0.0, 0.0, -1.0], 0);
        s.at(&map, [0.0, 0.0, 0.15], 16);
        for i in 1..200 {
            let goal = [0.0, i as f32 * 0.025, 0.15];
            let at = s.at(&map, goal, 16 + i * 16);
            assert!((at[1] - goal[1]).abs() < 0.03, "{goal:?}: {at:?}");
        }
    }

    /// Um caminho em passos de um quadro. Devolve o maior atraso do corpo, em metros, e onde ele acabou.
    fn walks(map: &Map, path: &[At]) -> (f32, At) {
        let (mut s, mut now, mut worst, mut at) = (Shown::default(), 0, 0f32, path[0]);
        for leg in path.windows(2) {
            let steps = 60;
            for i in 0..steps {
                let k = i as f32 / steps as f32;
                let goal = std::array::from_fn(|n| leg[0][n] + (leg[1][n] - leg[0][n]) * k);
                at = s.at(map, goal, now);
                now += 16;
                worst = worst.max(flat(at, goal).max((at[1] - goal[1]).abs()));
                assert!(!buried(map, at), "dentro de algo em {goal:?}: {at:?}");
            }
        }
        (worst, at)
    }

    #[test]
    fn a_friend_over_a_wall_or_down_a_line_is_not_left_behind() {
        let ground = [[-30.0, -0.2, -30.0], [30.0, 0.0, 30.0]];
        // Um muro baixo, pulado em um segundo sem o corpo mudar de altura.
        let map = Map(vec![ground, [[-9.0, 0.0, 0.0], [9.0, 1.3, 0.2]]]);
        let (worst, at) = walks(&map, &[[0.0, 0.0, -1.0], [0.0, 0.0, 1.0]]);
        assert!(worst < 0.8 && at[2] > 0.9, "muro: {worst} {at:?}");
        // Uma janela: parapeito, vão e verga.
        let map = Map(vec![
            ground,
            [[-9.0, 0.0, 0.0], [9.0, 0.9, 0.2]],
            [[-9.0, 2.2, 0.0], [9.0, 4.0, 0.2]],
        ]);
        let (worst, at) = walks(&map, &[[0.0, 0.0, -1.0], [0.0, 0.0, 1.0]]);
        assert!(worst < 0.8 && at[2] > 0.9, "janela: {worst} {at:?}");
        // Uma corda: dez metros para baixo e trinta para a frente em um segundo, depois reto para baixo.
        let map = Map(vec![ground]);
        let (worst, _) = walks(
            &map,
            &[[0.0, 14.0, -15.0], [0.0, 4.0, 15.0], [0.0, 0.0, 15.0]],
        );
        assert!(worst < 0.01, "corda: {worst}");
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
        assert_eq!(s.at(&map, [0.0, 0.0, -2.0], 1_900), [2.0, 0.0, -2.0]);
        // Saiu pelo outro lado: não atravessa na hora, mas logo está lá.
        assert_eq!(s.at(&map, [-2.0, 0.0, -2.0], 1_930), [-2.0, 0.0, -2.0]);
        let mut s = Shown::default();
        s.at(&map, [2.0, 0.0, -2.0], 0);
        assert_eq!(s.at(&map, [-2.0, 0.0, -2.0], 30), [2.0, 0.0, -2.0]);
        assert_eq!(s.at(&map, [-2.0, 0.0, -2.0], 1_100), [-2.0, 0.0, -2.0]);
        // Levado para longe: vai junto.
        assert_eq!(s.at(&map, [20.0, 0.0, 9.0], 1_130), [20.0, 0.0, 9.0]);
        assert!(inside(&map, [80.0, 0.0, 0.0]), "fora do mapa");
    }

    #[test]
    fn a_friend_who_really_is_in_what_is_solid_here_is_shown_there() {
        let mut map = field();
        map.0.push(CAR);
        let there = [0.0, 0.0, -2.0];
        // Perto, e levado de longe: os dois esperam o mesmo prazo.
        for from in [[2.0, 0.0, -2.0], [20.0, 0.0, 9.0]] {
            let mut s = Shown::default();
            s.at(&map, from, 0);
            assert_eq!(s.at(&map, there, 30), from);
            assert_eq!(s.at(&map, there, 2_000), from);
            assert_eq!(s.at(&map, there, 2_030), there);
            // Lá ele fica, e dali sai andando.
            assert_eq!(s.at(&map, there, 9_000), there);
            let out = [-2.0, 0.0, -2.0];
            s.at(&map, out, 9_030);
            assert_eq!(s.at(&map, out, 10_100), out);
        }
        // Com o caminho fechado e sem chão aqui, por não estar carregado, o corpo não cai no vazio.
        let mut s = Shown::default();
        s.at(&map, [2.0, 0.0, -2.0], 0);
        s.at(&map, [-80.0, 0.0, -2.0], 30);
        assert_eq!(s.at(&map, [-80.0, 0.0, -2.0], 9_000), [2.0, 0.0, -2.0]);
    }
}
