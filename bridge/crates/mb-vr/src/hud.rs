//! As contas: onde a tela do HUD fica na vista de cada olho. Nada aqui aloca nem espera.
//!
//! ```text
//!  tela do HUD (-1..1) ─► painel parado à frente da cabeça ─► direção vista por cada olho ─► metade da imagem (-1..1)
//! ```
//!
//! Tudo isso é uma escala e uma soma por eixo, então cabe na matriz com que um jogo desenha o HUD.

use crate::lens::{Eyes, Window, tangents};
use crate::math::Fov;

/// O painel do HUD, parado em relação à cabeça.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Panel {
    /// Metros.
    pub distance: f32,
    pub width: f32,
    /// Largura sobre altura da tela do jogo.
    pub aspect: f32,
}

impl Panel {
    /// Perto de 2 m, com as bordas a uns 38° do centro: é o maior que ainda cabe na parte que os dois olhos veem.
    pub const DISTANCE: f32 = 2.0;
    pub const WIDTH: f32 = 3.1;

    pub fn new(aspect: f32) -> Self {
        Self {
            distance: Self::DISTANCE,
            width: Self::WIDTH,
            aspect,
        }
    }

    /// Tangente do centro até a borda, em x e em y.
    pub fn reach(&self) -> [f32; 2] {
        let x = self.width / 2.0 / self.distance;
        [x, x / self.aspect]
    }
}

/// De um ponto da tela do HUD para a imagem de um olho: `ponto * scale + offset`, os dois de -1 a 1 com y para cima.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Map {
    pub scale: [f32; 2],
    pub offset: [f32; 2],
}

/// O mapa do olho esquerdo e o do direito.
pub fn maps(eyes: &Eyes, panel: &Panel) -> [Map; 2] {
    let reach = panel.reach();
    let fovs = eyes.rendered();
    [0, 1].map(|i| {
        let f = fovs[i];
        let (l, r, u, d) = (f.left.tan(), f.right.tan(), f.up.tan(), f.down.tan());
        let per_tangent = [2.0 / (r - l), 2.0 / (u - d)];
        // O painel está à direita do olho esquerdo e à esquerda do direito.
        let side = if i == 0 { 0.5 } else { -0.5 };
        let parallax = side * eyes.separation / panel.distance;
        Map {
            scale: [reach[0] * per_tangent[0], reach[1] * per_tangent[1]],
            offset: [
                parallax * per_tangent[0] + eyes.eye[i].shift_x,
                eyes.eye[i].shift_y,
            ],
        }
    })
}

/// De onde o jogo projeta um ponto do mundo na tela do HUD (de -1 a 1) para onde ele tem de ficar no painel. A conta do
/// jogo usa a câmera do meio, bem mais larga que o painel.
pub fn world_map(eyes: &Eyes, panel: &Panel) -> Map {
    let c = eyes.centre;
    let y = (c.fov.to_radians() / 2.0).tan();
    let reach = panel.reach();
    let scale = [y * c.aspect / reach[0], y / reach[1]];
    Map {
        scale,
        offset: [-c.shift_x * scale[0], -c.shift_y * scale[1]],
    }
}

/// Quanto um marcador anda na imagem de um olho para ficar na distância do seu ponto, e não na do painel.
///
/// O jogo projeta o ponto pela câmera do meio e pela de um olho, e soma a diferença à posição no olho esquerdo e a
/// tira no direito, já na imagem do olho. A lente do olho entraria nessa diferença, que é só do painel.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Depth {
    /// Tamanho de uma tangente na imagem, e o deslocamento da lente: câmera do meio e um olho.
    pub centre: [f32; 2],
    pub eye: [f32; 2],
    /// Paralaxe do painel, em tangente. O olho direito vê o contrário do esquerdo.
    pub panel: f32,
}

impl Depth {
    /// Mais perto que isto, o marcador para: é onde os olhos já cruzam demais.
    const NEAREST: f32 = 0.4;

    /// O do olho esquerdo e o do direito.
    pub fn of(eyes: &Eyes, panel: &Panel) -> [Self; 2] {
        let lens = |w: &Window| {
            let y = (w.fov.to_radians() / 2.0).tan();
            [1.0 / (y * w.aspect), w.shift_x]
        };
        let half = eyes.separation / 2.0 / panel.distance;
        [(0, half), (1, -half)].map(|(i, panel)| Self {
            centre: lens(&eyes.centre),
            eye: lens(&eyes.eye[i]),
            panel,
        })
    }

    /// Na imagem do olho. `centre` e `eye`: o mesmo ponto na horizontal, de -1 a 1, como o jogo o projeta por cada câmera.
    pub fn shift(&self, centre: f32, eye: f32) -> f32 {
        self.tangent(centre, eye) * self.eye[0]
    }

    /// Idem, em tangente.
    pub fn tangent(&self, centre: f32, eye: f32) -> f32 {
        let tangent = |x: f32, [scale, shift]: [f32; 2]| (x - shift) / scale;
        let own = (tangent(eye, self.eye) - tangent(centre, self.centre)) * self.panel.signum();
        let panel = self.panel.abs();
        let own = own.clamp(0.0, panel * Panel::DISTANCE / Self::NEAREST);
        (own - panel) * self.panel.signum()
    }
}

/// O painel visto com a lente `f`, de `x` metros ao lado do meio da cabeça.
pub fn map_from(f: Fov, x: f32, panel: &Panel) -> Map {
    let [l, r, u, d] = tangents(f);
    let per_tangent = [2.0 / (r - l), 2.0 / (u - d)];
    let reach = panel.reach();
    Map {
        scale: [reach[0] * per_tangent[0], reach[1] * per_tangent[1]],
        offset: [
            -x / panel.distance * per_tangent[0] - (r + l) / (r - l),
            -(u + d) / (u - d),
        ],
    }
}

/// Do painel para onde o jogo projeta os marcadores do mundo quando ele ainda usa a própria lente: `fov` vertical, em graus, e
/// `wide`, a largura sobre a altura.
pub fn marker_map([fov, wide]: [f32; 2], panel: &Panel) -> Map {
    let up = (fov.to_radians() / 2.0).tan();
    let [x, y] = panel.reach();
    Map {
        scale: [x / (up * wide), y / up],
        offset: [0.0; 2],
    }
}

impl Map {
    pub fn apply(&self, p: [f32; 2]) -> [f32; 2] {
        [0, 1].map(|i| p[i] * self.scale[i] + self.offset[i])
    }

    /// O mapa do caminho de volta. Se o HUD é movido numa imagem só, é ele que deixa os marcadores onde estavam.
    pub fn inverse(&self) -> Self {
        Self {
            scale: self.scale.map(|s| 1.0 / s),
            offset: [0, 1].map(|i| -self.offset[i] / self.scale[i]),
        }
    }

    /// O caminho de volta.
    pub fn undo(&self, p: [f32; 2]) -> [f32; 2] {
        [0, 1].map(|i| (p[i] - self.offset[i]) / self.scale[i])
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::fake::quest3_fov;
    use crate::math::{Pose, Vec3};

    fn quest() -> Eyes {
        let eye = |i: usize| {
            let x = [-0.032, 0.032][i];
            (
                Pose::new(Vec3::new(x, 0.0, 0.0), Default::default()),
                quest3_fov(i == 0),
            )
        };
        Eyes::new([eye(0), eye(1)]).unwrap()
    }

    #[test]
    fn os_dois_olhos_veem_o_painel_no_mesmo_lugar() {
        let (eyes, panel) = (quest(), Panel::new(16.0 / 9.0));
        let reach = panel.reach();
        for (i, map) in maps(&eyes, &panel).iter().enumerate() {
            let side = [-0.032, 0.032][i];
            let f = eyes.rendered()[i];
            // As duas contas do mesmo painel concordam.
            let other = map_from(f, side, &panel);
            let [l, r, ..] = tangents(f);
            for x in [-1.0f32, 0.0, 0.7] {
                let at = map.apply([x, 0.3]);
                assert!((at[0] - other.apply([x, 0.3])[0]).abs() < 1e-4);
                assert!((at[1] - other.apply([x, 0.3])[1]).abs() < 1e-4);
                let seen = l + (at[0] + 1.0) / 2.0 * (r - l);
                assert!((seen - (x * reach[0] - side / panel.distance)).abs() < 1e-4);
            }
        }
    }

    #[test]
    fn o_marcador_cai_na_direcao_do_ponto() {
        let panel = Panel::new(16.0 / 9.0);
        // Sem mira e com ela.
        for fov in [59.2f32, 35.0] {
            let up = (fov / 2.0).to_radians().tan();
            let map = marker_map([fov, 1.778], &panel);
            for degrees in [-12.0f32, 0.0, 12.0] {
                let certa = [degrees.to_radians().tan(), 0.2];
                let at = map.undo([certa[0] / (up * 1.778), certa[1] / up]);
                for i in 0..2 {
                    assert!((at[i] * panel.reach()[i] - certa[i]).abs() < 1e-5);
                }
            }
        }
    }
}
