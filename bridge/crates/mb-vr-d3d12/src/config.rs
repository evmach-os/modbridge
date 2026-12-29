//! O `vr.toml`. As chaves estão documentadas no README deste crate, o único lugar onde ficam.
//!
//! Tolerante de propósito: valor inválido vira o padrão (ou o limite mais próximo) e um aviso, nunca um erro. Só um
//! arquivo que não é TOML é recusado, e aí quem chama mantém o que já valia.

use mb_vr::Eye;
use toml::{Table, Value};

use crate::pace::Choice;
use crate::wrist::{Look, Place};

#[derive(Debug, Clone, PartialEq)]
pub struct VrConfig {
    /// Como o jogo começa. Depois, os atalhos mandam até o arquivo mudar.
    pub enabled: bool,
    pub mode: Mode,
    pub start: StartConfig,
    pub keys: KeysConfig,
    pub screen: ScreenConfig,
    pub image: ImageConfig,
    pub stereo: StereoConfig,
    pub comfort: ComfortConfig,
    /// O tamanho do HUD na mão, e onde a pessoa quer cada pedaço dele: ver [`crate::wrist::Place`].
    pub hud_scale: f32,
    pub hud_places: Vec<(String, Place)>,
    /// Quantos quadros gerar para cada tantos do jogo.
    pub frames: Choice,
    /// O modo do DLSS. `None` = o do menu do jogo.
    pub dlss: Option<Dlss>,
    /// Quem amplia é o DLSS do ModBridge, e não o do jogo.
    pub own_dlss: bool,
    /// A nitidez posta na imagem do DLSS do mod, de 0 a 1, além da que o jogo já faça.
    pub sharpness: f32,
    /// De quem é a baixa latência, e como.
    pub latency: Latency,
    /// As mesmas escolhas para o jogo no monitor, com o VR desligado.
    pub monitor: MonitorConfig,
}

/// O jogo sem VR. O padrão não muda nada nele.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct MonitorConfig {
    pub frames: MonitorFrames,
    pub dlss: Option<Dlss>,
    pub own_dlss: bool,
    /// A nitidez posta na imagem do DLSS do mod, de 0 a 1. `None` = o costume de cada jogo.
    pub sharpness: Option<f32>,
    pub latency: Latency,
    /// A janela do jogo sem bordas, do tamanho do monitor. Só nos jogos em DirectX 11.
    pub fill: bool,
}

/// Quem faz os quadros entre os do jogo, no monitor.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum MonitorFrames {
    /// Como no menu dele.
    #[default]
    Game,
    /// A geração da NVIDIA, pedida por nós.
    Nvidia,
    /// A do ModBridge.
    Reprojection,
}

impl Default for MonitorConfig {
    fn default() -> Self {
        Self {
            frames: MonitorFrames::Game,
            dlss: None,
            own_dlss: false,
            sharpness: None,
            latency: Latency::Game,
            fill: false,
        }
    }
}

impl MonitorConfig {
    /// Alguma coisa aqui é diferente do que o jogo faria?
    pub fn any(&self) -> bool {
        *self != Self::default()
    }

    /// Precisa acompanhar a imagem do jogo?
    pub fn follows_image(&self) -> bool {
        self.latency != Latency::Game || self.frames != MonitorFrames::Game
    }
}

impl Default for VrConfig {
    fn default() -> Self {
        Self {
            enabled: false,
            mode: Mode::default(),
            start: StartConfig::default(),
            keys: KeysConfig::default(),
            screen: ScreenConfig::default(),
            image: ImageConfig::default(),
            stereo: StereoConfig::default(),
            comfort: ComfortConfig::default(),
            hud_scale: 1.0,
            hud_places: Vec::new(),
            frames: Choice::default(),
            dlss: None,
            own_dlss: true,
            sharpness: 0.0,
            latency: Latency::default(),
            monitor: MonitorConfig::default(),
        }
    }
}

/// A resposta rápida aos comandos.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Latency {
    /// O do ModBridge.
    #[default]
    On,
    /// Ele, com a placa sempre na frequência máxima.
    Boost,
    Off,
    /// O do jogo, como está no menu dele.
    Game,
}

impl Latency {
    /// Na ordem em que o painel passa por elas.
    pub const ALL: [Self; 4] = [Self::On, Self::Boost, Self::Off, Self::Game];

    /// O nome no `vr.toml`.
    pub fn name(self) -> &'static str {
        match self {
            Self::On => "on",
            Self::Boost => "boost",
            Self::Off => "off",
            Self::Game => "game",
        }
    }

    pub fn next(self) -> Self {
        let at = Self::ALL.iter().position(|r| *r == self).unwrap_or(0);
        Self::ALL[(at + 1) % Self::ALL.len()]
    }

    /// `None` = o do jogo.
    #[cfg(windows)]
    pub fn ours(self) -> Option<mb_latency::Mode> {
        match self {
            Self::On => Some(mb_latency::Mode::On),
            Self::Boost => Some(mb_latency::Mode::Boost),
            Self::Off => Some(mb_latency::Mode::Off),
            Self::Game => None,
        }
    }
}

/// Do mais nítido ao mais leve.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Dlss {
    /// No tamanho cheio, sem ampliar.
    Dlaa,
    Quality,
    Balanced,
    Performance,
    Ultra,
}

impl Dlss {
    pub const ALL: [Self; 5] = [
        Self::Dlaa,
        Self::Quality,
        Self::Balanced,
        Self::Performance,
        Self::Ultra,
    ];

    /// No `vr.toml`.
    pub fn name(self) -> &'static str {
        match self {
            Self::Dlaa => "dlaa",
            Self::Quality => "quality",
            Self::Balanced => "balanced",
            Self::Performance => "performance",
            Self::Ultra => "ultra",
        }
    }

    /// Depois do último, de volta ao do menu do jogo.
    pub fn next(now: Option<Self>) -> Option<Self> {
        match now {
            None => Some(Self::ALL[0]),
            Some(d) => Self::ALL.iter().skip_while(|o| **o != d).nth(1).copied(),
        }
    }
}

/// O que acontece ao abrir o jogo com o VR ligado no arquivo.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct StartConfig {
    /// Abrir o último save sozinho, se o jogo souber. A pessoa tem uns segundos para escolher outro.
    pub continue_last: bool,
    /// O headset só liga dentro da partida; até lá, o menu fica no monitor.
    pub only_world: bool,
    /// Mudar o número liga o VR de novo, com o jogo aberto.
    pub enter: i64,
}

impl Default for StartConfig {
    fn default() -> Self {
        Self {
            continue_last: true,
            only_world: false,
            enter: 0,
        }
    }
}

/// Quem diz para onde é "em frente" no analógico de andar.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Walk {
    /// Para onde a pessoa olha.
    #[default]
    Head,
    /// Para onde aponta a mão do analógico: dá para andar para um lado olhando para outro.
    Hand,
}

impl Walk {
    /// Como no `vr.toml`.
    pub fn name(self) -> &'static str {
        match self {
            Self::Head => "head",
            Self::Hand => "hand",
        }
    }
}

/// Como a pistola é recarregada com as mãos.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Reload {
    /// Tirar o carregador, pôr outro e puxar o ferrolho.
    #[default]
    Manual,
    /// Levar a mão do quadril à arma.
    Simple,
}

impl Reload {
    /// Como no `vr.toml`.
    pub fn name(self) -> &'static str {
        match self {
            Self::Manual => "manual",
            Self::Simple => "simple",
        }
    }
}

/// O HUD do jogo: na mão sem arma, ou na tela.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Hud {
    /// Na mão, com a aparência que o jogo escolheu.
    #[default]
    Wrist,
    Hologram,
    Watch,
    Screen,
}

impl Hud {
    pub const ALL: [Self; 4] = [Self::Wrist, Self::Hologram, Self::Watch, Self::Screen];

    pub fn name(self) -> &'static str {
        match self {
            Self::Wrist => "wrist",
            Self::Hologram => "hologram",
            Self::Watch => "watch",
            Self::Screen => "screen",
        }
    }

    pub fn next(self) -> Self {
        let at = Self::ALL.iter().position(|h| *h == self).unwrap_or(0);
        Self::ALL[(at + 1) % Self::ALL.len()]
    }

    /// `None` = na tela.
    pub fn look(self, of_the_game: Look) -> Option<Look> {
        match self {
            Self::Wrist => Some(of_the_game),
            Self::Hologram => Some(Look::Hologram),
            Self::Watch => Some(Look::Watch),
            Self::Screen => None,
        }
    }
}

/// Como abre o holograma na palma da mão.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Palm {
    /// Olhar para a palma com o botão de cima da mesma mão seguro. Soltou, fecha.
    #[default]
    Button,
    /// Só olhar, com a mão parada e perto do rosto.
    Look,
}

impl Palm {
    pub fn name(self) -> &'static str {
        match self {
            Self::Button => "button",
            Self::Look => "look",
        }
    }
}

/// Quando a arma na mão volta para o lugar dela no corpo. A regra é [`mb_vr_hands::hold`](../../mb-vr-hands/src/hold.rs).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum HoldWeapon {
    /// Ao soltar o lateral, de qualquer ponto. O padrão de todo jogo.
    #[default]
    Grip,
    /// Só ao ser levada ao lugar dela.
    Keep,
}

impl HoldWeapon {
    pub fn name(self) -> &'static str {
        match self {
            Self::Grip => "grip",
            Self::Keep => "keep",
        }
    }
}

/// O corpo e as preferências de quem joga. O jogo recebe por `Options::on_comfort`.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct ComfortConfig {
    /// Graus por toque do analógico. 0 = giro suave.
    pub turn_step: f32,
    pub weapon_hand: Eye,
    pub walk: Walk,
    pub reload: Reload,
    /// Onde ficam vida, minimapa, munição e atalhos.
    pub hud: Hud,
    pub palm: Palm,
    pub hold_weapon: HoldWeapon,
    pub seated: bool,
    /// Multiplicam as medidas de um corpo comum.
    pub body_height: f32,
    pub body_width: f32,
    /// Quanto a ponta do dedo que toca as telas fica além da calculada, em metros.
    pub finger_ahead: f32,
    /// Quanto escurecer as bordas quando o jogo gira ou anda. 0 = nada.
    pub vignette: f32,
    /// Largar a arma no chão por gesto. É perda de item: só para quem pedir.
    pub drop_weapon: bool,
    /// Usar o corpo que o headset ou rastreadores veem, quando houver um.
    pub body_tracking: bool,
    /// Um ponto onde a arma aponta. Desligado, a mira é a do modelo: alça e massa.
    pub laser: bool,
    /// O que está guardado (armas, faca, granadas, munição) aparece no corpo. Escondido, a mão pega do mesmo jeito.
    /// `None` = o padrão do jogo ([`crate::Options::body_items`]); quem recebe por `on_comfort` já o recebe resolvido.
    pub body_items: Option<bool>,
}

impl Default for ComfortConfig {
    fn default() -> Self {
        Self {
            turn_step: 0.0,
            weapon_hand: Eye::Right,
            walk: Walk::Head,
            reload: Reload::Manual,
            hud: Hud::Wrist,
            palm: Palm::Button,
            hold_weapon: HoldWeapon::Grip,
            seated: false,
            body_height: 1.0,
            body_width: 1.0,
            finger_ahead: 0.0,
            vignette: 0.0,
            drop_weapon: false,
            body_tracking: true,
            laser: false,
            body_items: None,
        }
    }
}

/// Como os dois olhos recebem o jogo, no modo VR.
#[derive(Debug, Clone, PartialEq)]
pub struct StereoConfig {
    /// `None` = o padrão do jogo (`Options::default_stereo`).
    pub mode: Option<StereoMode>,
    /// O olho que recebe a imagem do jogo no modo `depth`.
    pub main_eye: Eye,
    /// Maior imagem por olho, em relação ao tamanho que o headset sugere.
    pub scale: f32,
    /// O jogo desenha na resolução do headset, e não na do monitor. Só na abertura, e se o jogo souber.
    pub sharp: bool,
}

/// A imagem de cada olho, na tela do Quest 3. Um jogo cria o vídeo antes de haver headset para perguntar.
pub const EYE_SIZE: [u32; 2] = [2064, 2208];

impl VrConfig {
    /// O jogo vai abrir em VR, desenhando os dois olhos, na resolução do headset? No monitor a janela fica do tamanho dele.
    /// Só para um jogo cujo padrão é o modo `full`.
    pub fn opens_sharp(&self) -> bool {
        let full = matches!(self.stereo.mode, None | Some(StereoMode::Full));
        self.enabled && self.stereo.sharp && full
    }
}

impl Default for StereoConfig {
    fn default() -> Self {
        Self {
            mode: None,
            main_eye: Eye::Right,
            scale: 1.0,
            sharp: true,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum StereoMode {
    /// A mesma imagem nos dois olhos.
    #[default]
    Mono,
    /// O jogo desenha os dois.
    Full,
    /// O jogo desenha um, e o outro sai dele e da profundidade.
    Depth,
}

impl StereoMode {
    /// O nome no `vr.toml`.
    pub fn name(self) -> &'static str {
        match self {
            Self::Mono => "mono",
            Self::Full => "full",
            Self::Depth => "depth",
        }
    }
}

/// O que ligar.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Mode {
    /// O jogo numa tela parada.
    Screen,
    /// A câmera do jogo segue a cabeça.
    #[default]
    Vr,
}

/// Atalhos: segurar `hold` e apertar uma das outras. `None` = sem o atalho.
#[derive(Debug, Clone, PartialEq)]
pub struct KeysConfig {
    /// Um toque nela, sozinha, recentraliza.
    pub hold: Option<Key>,
    pub screen: Option<Key>,
    pub vr: Option<Key>,
    /// Troca o modo de 3D: `full` ou `depth`.
    pub stereo: Option<Key>,
    /// O teste do olho principal: começa e alterna; escolhe o que está valendo.
    pub eye: Option<Key>,
    pub pick: Option<Key>,
    /// Passa para a próxima proporção de quadros gerados.
    pub frames: Option<Key>,
}

impl Default for KeysConfig {
    fn default() -> Self {
        Self {
            hold: Key::parse("F8"),
            screen: Key::parse("T"),
            vr: Key::parse("V"),
            stereo: Key::parse("D"),
            eye: Key::parse("O"),
            pick: Key::parse("P"),
            frames: Key::parse("G"),
        }
    }
}

/// A tela virtual, em metros.
#[derive(Debug, Clone, PartialEq)]
pub struct ScreenConfig {
    pub width: f32,
    pub distance: f32,
    /// Centro da tela acima (ou abaixo) da altura dos olhos.
    pub height: f32,
    /// 0 = plana; 1 = curva em volta de quem olha.
    pub curvature: f32,
    /// Mudar o número recentraliza.
    pub recenter: i64,
}

impl Default for ScreenConfig {
    fn default() -> Self {
        Self {
            width: 3.2,
            distance: 2.4,
            height: 0.0,
            curvature: 0.0,
            recenter: 0,
        }
    }
}

#[derive(Debug, Clone, PartialEq)]
pub struct ImageConfig {
    /// Pixels. Acima disto a imagem é reduzida.
    pub max_width: u32,
    pub hdr: HdrMode,
    /// Brilho do jogo em HDR que vira o branco do headset.
    pub white_nits: f32,
}

impl Default for ImageConfig {
    fn default() -> Self {
        Self {
            max_width: 3840,
            hdr: HdrMode::Auto,
            white_nits: 200.0,
        }
    }
}

/// Como ler a cor do jogo.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum HdrMode {
    /// Pelo que o jogo declara; se já declarou antes de entrarmos, pelo formato e pelo monitor.
    #[default]
    Auto,
    Sdr,
    Hdr10,
    ScRgb,
}

/// Tecla de atalho: o código virtual do Windows.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Key(pub u16);

impl Key {
    /// `A` a `Z`, `F1` a `F24`, `Home`, `End`, `Insert`, `Delete`, `PageUp` ou `PageDown`.
    pub fn parse(name: &str) -> Option<Self> {
        let name = name.trim().to_ascii_lowercase();
        let code = match name.as_str() {
            "pageup" => 0x21,
            "pagedown" => 0x22,
            "end" => 0x23,
            "home" => 0x24,
            "insert" => 0x2D,
            "delete" => 0x2E,
            l if l.len() == 1 && l.as_bytes()[0].is_ascii_lowercase() => {
                l.as_bytes()[0].to_ascii_uppercase() as u16
            }
            f => match f.strip_prefix('f')?.parse::<u16>().ok()? {
                n @ 1..=24 => 0x6F + n,
                _ => return None,
            },
        };
        Some(Self(code))
    }
}

/// O arquivo diz qual é o olho principal?
pub fn has_main_eye(text: &str) -> bool {
    text.trim_start_matches('\u{feff}')
        .parse::<Table>()
        .is_ok_and(|t| t.get("stereo").is_some_and(|s| s.get("main_eye").is_some()))
}

/// O mesmo texto com `stereo.main_eye` trocado. O resto do arquivo, com os comentários, fica como está.
pub fn with_main_eye(text: &str, eye: Eye) -> String {
    let value = match eye {
        Eye::Left => "\"left\"",
        Eye::Right => "\"right\"",
    };
    with_value(text, "stereo", "main_eye", value)
}

/// O mesmo texto com uma chave trocada. `value` já no formato do TOML. O resto do arquivo fica como está.
pub fn with_value(text: &str, section: &str, name: &str, value: &str) -> String {
    let line = format!("{name} = {value}");
    let title = format!("[{section}]");
    let mut lines: Vec<&str> = text.lines().collect();
    let header = |l: &str| l.trim_start().starts_with('[');
    let section = lines
        .iter()
        .position(|l| l.split('#').next().is_some_and(|l| l.trim() == title));
    match section {
        Some(at) => {
            let end = (at + 1..lines.len())
                .find(|i| header(lines[*i]))
                .unwrap_or(lines.len());
            let key = |l: &str| l.split('=').next().is_some_and(|k| k.trim() == name);
            match (at + 1..end).find(|i| key(lines[*i])) {
                Some(i) => lines[i] = &line,
                None => lines.insert(at + 1, &line),
            }
        }
        None => lines.extend([title.as_str(), &line]),
    }
    lines.join("\n") + "\n"
}

struct Reader<'a> {
    table: &'a Table,
    warnings: Vec<String>,
}

impl Reader<'_> {
    fn value(&self, section: &str, key: &str) -> Option<&Value> {
        match section {
            "" => self.table.get(key),
            s => self.table.get(s)?.as_table()?.get(key),
        }
    }

    /// Lê com `read`; valor presente mas inválido vira aviso.
    fn get<T>(&mut self, path: (&str, &str), read: impl Fn(&Value) -> Option<T>) -> Option<T> {
        let value = self.value(path.0, path.1)?;
        let found = read(value);
        if found.is_none() {
            let warning = format!("{} = {} não vale; usando o padrão", name(path), show(value));
            self.warnings.push(warning);
        }
        found
    }

    /// De 0 a 1, se estiver no arquivo.
    fn strength(&mut self, path: (&str, &str)) -> Option<f32> {
        let n = self.number(path, -1.0, 0.0, 1.0);
        (n >= 0.0).then_some(n)
    }

    fn number(&mut self, path: (&str, &str), default: f32, min: f32, max: f32) -> f32 {
        let read = |v: &Value| {
            v.as_float()
                .or(v.as_integer().map(|i| i as f64))
                .filter(|f| f.is_finite())
        };
        let Some(n) = self.get(path, read) else {
            return default;
        };
        let n = n as f32;
        if !(min..=max).contains(&n) {
            let warning = format!("{} = {n} fica entre {min} e {max}", name(path));
            self.warnings.push(warning);
        }
        n.clamp(min, max)
    }

    /// `[hud.places]`: um pedaço do HUD por linha, `nome = [x, y, largura]` ou `nome = false`.
    fn places(&mut self) -> Vec<(String, Place)> {
        let number = |v: &Value| Some(v.as_float().or(v.as_integer().map(|i| i as f64))? as f32);
        let read = |v: &Value| -> Option<Place> {
            if v.as_bool() == Some(false) {
                return Some(None);
            }
            let all: Vec<f32> = v.as_array()?.iter().filter_map(number).collect();
            let [x, y, width] = all[..] else { return None };
            let fits = x >= 0.0 && (0.0..1.0).contains(&y) && width > 0.05 && x + width <= 1.0;
            fits.then_some(Some([x, y, width]))
        };
        let table = self.table;
        let all = (table.get("hud"))
            .and_then(|h| h.get("places"))
            .and_then(Value::as_table);
        let mut places = Vec::new();
        for (name, value) in all.into_iter().flatten() {
            match read(value) {
                Some(place) => places.push((name.clone(), place)),
                None => self.warnings.push(format!(
                    "hud.places.{name} não vale; use [x, y, largura], de 0 a 1, ou false"
                )),
            }
        }
        places
    }
}

fn show(value: &Value) -> String {
    match value {
        Value::String(s) => format!("{s:?}"),
        Value::Integer(i) => i.to_string(),
        Value::Float(f) => f.to_string(),
        Value::Boolean(b) => b.to_string(),
        other => format!("({})", other.type_str()),
    }
}

fn name((section, key): (&str, &str)) -> String {
    if section.is_empty() {
        key.into()
    } else {
        format!("{section}.{key}")
    }
}

impl VrConfig {
    /// Lê o texto do arquivo. Devolve também os avisos. `Err` só se não for TOML.
    pub fn parse(text: &str) -> Result<(Self, Vec<String>), String> {
        // O Bloco de Notas pode gravar um BOM.
        let table: Table = text
            .trim_start_matches('\u{feff}')
            .parse()
            .map_err(|e: toml::de::Error| e.message().to_string())?;
        let mut r = Reader {
            table: &table,
            warnings: Vec::new(),
        };
        let key = |v: &Value| match v.as_str()? {
            "" => Some(None),
            k => Key::parse(k).map(Some),
        };
        let k = KeysConfig::default();
        let (s, i) = (ScreenConfig::default(), ImageConfig::default());
        let (stereo, comfort) = (StereoConfig::default(), ComfortConfig::default());
        let start = StartConfig::default();
        let side = |v: &Value| match v.as_str()? {
            "left" => Some(Eye::Left),
            "right" => Some(Eye::Right),
            _ => None,
        };
        let config = Self {
            enabled: r.get(("", "enabled"), Value::as_bool).unwrap_or(false),
            mode: r
                .get(("", "mode"), |v| match v.as_str()? {
                    "screen" => Some(Mode::Screen),
                    "vr" => Some(Mode::Vr),
                    _ => None,
                })
                .unwrap_or_default(),
            start: StartConfig {
                continue_last: r
                    .get(("start", "continue_last"), Value::as_bool)
                    .unwrap_or(start.continue_last),
                only_world: r
                    .get(("start", "menu"), |v| match v.as_str()? {
                        "headset" => Some(false),
                        "monitor" => Some(true),
                        _ => None,
                    })
                    .unwrap_or(start.only_world),
                enter: r
                    .get(("start", "enter"), Value::as_integer)
                    .unwrap_or(start.enter),
            },
            keys: KeysConfig {
                hold: r.get(("keys", "hold"), key).unwrap_or(k.hold),
                screen: r.get(("keys", "screen"), key).unwrap_or(k.screen),
                vr: r.get(("keys", "vr"), key).unwrap_or(k.vr),
                stereo: r.get(("keys", "stereo"), key).unwrap_or(k.stereo),
                eye: r.get(("keys", "eye"), key).unwrap_or(k.eye),
                pick: r.get(("keys", "pick"), key).unwrap_or(k.pick),
                frames: r.get(("keys", "frames"), key).unwrap_or(k.frames),
            },
            screen: ScreenConfig {
                width: r.number(("screen", "width"), s.width, 0.5, 20.0),
                distance: r.number(("screen", "distance"), s.distance, 0.5, 20.0),
                height: r.number(("screen", "height"), s.height, -5.0, 5.0),
                curvature: r.number(("screen", "curvature"), s.curvature, 0.0, 1.0),
                recenter: r
                    .get(("screen", "recenter"), Value::as_integer)
                    .unwrap_or(s.recenter),
            },
            image: ImageConfig {
                max_width: r.number(("image", "max_width"), i.max_width as f32, 640.0, 7680.0)
                    as u32,
                hdr: r
                    .get(("image", "hdr"), |v| {
                        Some(match v.as_str()? {
                            "auto" => HdrMode::Auto,
                            "sdr" => HdrMode::Sdr,
                            "hdr10" => HdrMode::Hdr10,
                            "scrgb" => HdrMode::ScRgb,
                            _ => return None,
                        })
                    })
                    .unwrap_or(i.hdr),
                white_nits: r.number(("image", "white_nits"), i.white_nits, 80.0, 1000.0),
            },
            stereo: StereoConfig {
                mode: r.get(("stereo", "mode"), |v| {
                    let name = v.as_str()?;
                    [StereoMode::Mono, StereoMode::Full, StereoMode::Depth]
                        .into_iter()
                        .find(|m| m.name() == name)
                }),
                main_eye: r
                    .get(("stereo", "main_eye"), |v| match v.as_str()? {
                        "left" => Some(Eye::Left),
                        "right" => Some(Eye::Right),
                        _ => None,
                    })
                    .unwrap_or(stereo.main_eye),
                scale: r.number(("stereo", "scale"), stereo.scale, 0.3, 2.0),
                sharp: r
                    .get(("stereo", "resolution"), |v| match v.as_str()? {
                        "headset" => Some(true),
                        "monitor" => Some(false),
                        _ => None,
                    })
                    .unwrap_or(stereo.sharp),
            },
            frames: r
                .get(("frames", "ratio"), |v| {
                    let name = v.as_str()?;
                    Choice::ALL.into_iter().find(|c| c.name() == name)
                })
                .unwrap_or_default(),
            dlss: r
                .get(("dlss", "mode"), |v| match v.as_str()? {
                    "game" => Some(None),
                    name => Dlss::ALL.into_iter().find(|d| d.name() == name).map(Some),
                })
                .unwrap_or_default(),
            own_dlss: r
                .get(("dlss", "from"), |v| match v.as_str()? {
                    "mod" => Some(true),
                    "game" => Some(false),
                    _ => None,
                })
                .unwrap_or(true),
            sharpness: r.strength(("dlss", "sharpness")).unwrap_or(0.0),
            latency: r
                .get(("latency", "mode"), |v| {
                    let name = v.as_str()?;
                    Latency::ALL.into_iter().find(|m| m.name() == name)
                })
                .unwrap_or_default(),
            monitor: MonitorConfig {
                frames: r
                    .get(("monitor", "frames"), |v| match v.as_str()? {
                        "game" => Some(MonitorFrames::Game),
                        "nvidia" => Some(MonitorFrames::Nvidia),
                        "reprojection" => Some(MonitorFrames::Reprojection),
                        _ => None,
                    })
                    .unwrap_or_default(),
                dlss: r
                    .get(("monitor", "dlss"), |v| match v.as_str()? {
                        "game" => Some(None),
                        name => Dlss::ALL.into_iter().find(|d| d.name() == name).map(Some),
                    })
                    .unwrap_or_default(),
                own_dlss: r
                    .get(("monitor", "dlss_from"), |v| match v.as_str()? {
                        "mod" => Some(true),
                        "game" => Some(false),
                        _ => None,
                    })
                    .unwrap_or(false),
                sharpness: r.strength(("monitor", "sharpness")),
                latency: r
                    .get(("monitor", "latency"), |v| {
                        let name = v.as_str()?;
                        Latency::ALL.into_iter().find(|m| m.name() == name)
                    })
                    .unwrap_or(Latency::Game),
                fill: r
                    .get(("monitor", "window"), |v| match v.as_str()? {
                        "fill" => Some(true),
                        "game" => Some(false),
                        _ => None,
                    })
                    .unwrap_or(false),
            },
            hud_scale: r.number(("hud", "size"), 1.0, 0.6, 1.6),
            hud_places: r.places(),
            comfort: ComfortConfig {
                turn_step: r.number(("comfort", "turn_step"), comfort.turn_step, 0.0, 90.0),
                weapon_hand: r
                    .get(("comfort", "weapon_hand"), side)
                    .unwrap_or(comfort.weapon_hand),
                walk: r
                    .get(("comfort", "walk"), |v| {
                        let name = v.as_str()?;
                        [Walk::Head, Walk::Hand]
                            .into_iter()
                            .find(|w| w.name() == name)
                    })
                    .unwrap_or(comfort.walk),
                reload: r
                    .get(("comfort", "reload"), |v| {
                        let name = v.as_str()?;
                        [Reload::Manual, Reload::Simple]
                            .into_iter()
                            .find(|r| r.name() == name)
                    })
                    .unwrap_or(comfort.reload),
                hud: r
                    .get(("comfort", "hud"), |v| {
                        let name = v.as_str()?;
                        Hud::ALL.into_iter().find(|h| h.name() == name)
                    })
                    .unwrap_or(comfort.hud),
                palm: r
                    .get(("comfort", "palm"), |v| {
                        let name = v.as_str()?;
                        [Palm::Button, Palm::Look]
                            .into_iter()
                            .find(|p| p.name() == name)
                    })
                    .unwrap_or(comfort.palm),
                hold_weapon: r
                    .get(("comfort", "hold_weapon"), |v| {
                        let name = v.as_str()?;
                        [HoldWeapon::Grip, HoldWeapon::Keep]
                            .into_iter()
                            .find(|h| h.name() == name)
                    })
                    .unwrap_or(comfort.hold_weapon),
                seated: r
                    .get(("comfort", "posture"), |v| match v.as_str()? {
                        "standing" => Some(false),
                        "seated" => Some(true),
                        _ => None,
                    })
                    .unwrap_or(comfort.seated),
                body_height: r.number(("comfort", "body_height"), comfort.body_height, 0.5, 1.5),
                body_width: r.number(("comfort", "body_width"), comfort.body_width, 0.5, 1.5),
                finger_ahead: r.number(
                    ("comfort", "finger_ahead"),
                    comfort.finger_ahead,
                    -0.1,
                    0.1,
                ),
                vignette: r.number(("comfort", "vignette"), comfort.vignette, 0.0, 1.0),
                drop_weapon: r
                    .get(("comfort", "drop_weapon"), Value::as_bool)
                    .unwrap_or(comfort.drop_weapon),
                body_tracking: r
                    .get(("comfort", "body_tracking"), Value::as_bool)
                    .unwrap_or(comfort.body_tracking),
                laser: r
                    .get(("comfort", "laser"), Value::as_bool)
                    .unwrap_or(comfort.laser),
                body_items: r
                    .get(("comfort", "body_items"), Value::as_bool)
                    .or(comfort.body_items),
            },
        };
        Ok((config, r.warnings))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn vazio_e_desligado() {
        let (c, avisos) = VrConfig::parse("").unwrap();
        assert_eq!(c, VrConfig::default());
        assert!(!c.enabled && avisos.is_empty());
        // Sem arquivo: destro, em pé e giro suave.
        assert_eq!(
            (c.comfort.weapon_hand, c.comfort.seated),
            (Eye::Right, false)
        );
        assert_eq!(c.comfort.turn_step, 0.0);
        assert!(!c.comfort.drop_weapon);
        assert!(c.comfort.body_tracking);
    }

    #[test]
    fn le_tudo() {
        let (c, avisos) = VrConfig::parse(
            "\u{feff}enabled = true\nmode = \"screen\"\n[keys]\nhold = \"f9\"\nscreen = \"home\"\n[screen]\nwidth = 5\ndistance = 3.5\nheight = -0.2\ncurvature = 0.5\n\
             recenter = 7\n[image]\nmax_width = 2560\nhdr = \"hdr10\"\nwhite_nits = 300\n\
             [stereo]\nmode = \"depth\"\nmain_eye = \"left\"\nscale = 0.8\nresolution = \"monitor\"\n",
        )
        .unwrap();
        assert!(avisos.is_empty(), "{avisos:?}");
        assert!(c.enabled);
        assert_eq!(c.mode, Mode::Screen);
        assert_eq!(
            c.keys,
            KeysConfig {
                hold: Some(Key(0x78)),
                screen: Some(Key(0x24)),
                vr: Some(Key(0x56)),
                stereo: Some(Key(0x44)),
                eye: Some(Key(0x4F)),
                pick: Some(Key(0x50)),
                frames: Some(Key(0x47)),
            }
        );
        assert_eq!(
            c.screen,
            ScreenConfig {
                width: 5.0,
                distance: 3.5,
                height: -0.2,
                curvature: 0.5,
                recenter: 7,
            }
        );
        assert_eq!(
            c.image,
            ImageConfig {
                max_width: 2560,
                hdr: HdrMode::Hdr10,
                white_nits: 300.0
            }
        );
        assert_eq!(
            c.stereo,
            StereoConfig {
                mode: Some(StereoMode::Depth),
                main_eye: Eye::Left,
                scale: 0.8,
                sharp: false,
            }
        );
    }

    #[test]
    fn troca_so_o_olho_principal() {
        for (antes, depois) in [
            ("", "[stereo]\nmain_eye = \"left\"\n"),
            (
                "enabled = true # meu\n[stereo] # 3D\nmode = \"depth\"\nmain_eye = \"right\"\n[image]\nhdr = \"sdr\"\n",
                "enabled = true # meu\n[stereo] # 3D\nmode = \"depth\"\nmain_eye = \"left\"\n[image]\nhdr = \"sdr\"\n",
            ),
            (
                "[stereo]\nmode = \"depth\"\n[keys]\n",
                "[stereo]\nmain_eye = \"left\"\nmode = \"depth\"\n[keys]\n",
            ),
        ] {
            let novo = with_main_eye(antes, Eye::Left);
            assert_eq!(novo, depois);
            assert_eq!(VrConfig::parse(&novo).unwrap().0.stereo.main_eye, Eye::Left);
        }
    }

    #[test]
    fn o_comeco_e_lido_e_uma_chave_muda_sem_mexer_no_resto() {
        let texto =
            "enabled = true\n[start]\ncontinue_last = false\nmenu = \"monitor\"\nenter = 3\n";
        let (c, avisos) = VrConfig::parse(texto).unwrap();
        assert!(avisos.is_empty(), "{avisos:?}");
        let certo = StartConfig {
            continue_last: false,
            only_world: true,
            enter: 3,
        };
        assert_eq!(c.start, certo);
        assert_eq!(VrConfig::parse("").unwrap().0.start, StartConfig::default());
        assert_eq!(
            VrConfig::parse("[start]\nmenu = \"tv\"\n").unwrap().1.len(),
            1
        );

        let antes = "enabled = true # meu\n[comfort] # corpo\nvignette = 0.5\n[keys]\nvr = \"V\"\n";
        let novo = with_value(antes, "comfort", "turn_step", "30");
        assert_eq!(
            novo,
            "enabled = true # meu\n[comfort] # corpo\nturn_step = 30\nvignette = 0.5\n[keys]\nvr = \"V\"\n"
        );
        assert_eq!(
            with_value(&novo, "comfort", "turn_step", "45"),
            novo.replace("30", "45")
        );
    }

    #[test]
    fn valor_ruim_vira_aviso_e_nunca_liga_sozinho() {
        let (c, avisos) = VrConfig::parse(
            "enabled = \"sim\"\nfuturo = 1\n[screen]\nwidth = 900\ndistance = nan\n[keys]\nvr = \"\"\n\
             [image]\nhdr = \"x\"\n[stereo]\nmode = \"3d\"\nmain_eye = \"both\"\n",
        )
        .unwrap();
        assert!(!c.enabled);
        assert_eq!(c.screen.width, 20.0);
        assert_eq!(c.screen.distance, 2.4);
        assert_eq!(c.keys.vr, None);
        assert_eq!(c.image.hdr, HdrMode::Auto);
        assert_eq!(c.stereo.mode, None);
        assert_eq!(avisos.len(), 6, "{avisos:?}");
        assert!(VrConfig::parse("enabled = ").is_err());
        assert!(VrConfig::parse("screen = 3").unwrap().1.is_empty());
    }

    #[test]
    fn teclas() {
        assert_eq!(Key::parse("t"), Some(Key(0x54)));
        assert_eq!(Key::parse("F1"), Some(Key(0x70)));
        assert_eq!(Key::parse(" f12 "), Some(Key(0x7B)));
        for ruim in ["F0", "F25", "Ctrl", "é", "1", ""] {
            assert_eq!(Key::parse(ruim), None, "{ruim}");
        }
    }

    #[test]
    fn conforto() {
        let ler = |t: &str| {
            let (c, avisos) = VrConfig::parse(t).unwrap();
            (c.comfort, avisos.len())
        };
        let c = ComfortConfig {
            turn_step: 45.0,
            weapon_hand: Eye::Left,
            walk: Walk::Hand,
            reload: Reload::Simple,
            hud: Hud::Screen,
            palm: Palm::Look,
            hold_weapon: HoldWeapon::Keep,
            seated: true,
            body_height: 0.9,
            body_width: 1.2,
            finger_ahead: -0.02,
            vignette: 0.6,
            drop_weapon: true,
            body_tracking: false,
            laser: true,
            body_items: Some(true),
        };
        let texto = "[comfort]\nturn_step = 45\nweapon_hand = \"left\"\nwalk = \"hand\"\nreload = \"simple\"\nhud = \"screen\"\npalm = \"look\"\nhold_weapon = \"keep\"\nposture = \"seated\"\n\
                     body_height = 0.9\nbody_width = 1.2\nfinger_ahead = -0.02\nvignette = 0.6\n\
                     drop_weapon = true\nbody_tracking = false\nlaser = true\nbody_items = true\n";
        assert_eq!(ler(texto), (c, 0));
        let ruim = "[comfort]\nturn_step = 200\nweapon_hand = \"both\"\nwalk = \"feet\"\nreload = 1\nhud = 2\npalm = \"nada\"\nhold_weapon = 1\nposture = 1\nbody_tracking = \"sim\"\n";
        let limite = ComfortConfig {
            turn_step: 90.0,
            ..Default::default()
        };
        assert_eq!(ler(ruim), (limite, 9));
    }

    #[test]
    fn the_hud_goes_where_the_person_wants() {
        let read = |t: &str| {
            let (c, warnings) = VrConfig::parse(t).unwrap();
            (c.comfort.hud, c.hud_scale, c.hud_places, warnings.len())
        };
        assert_eq!(read(""), (Hud::Wrist, 1.0, vec![], 0));
        for hud in Hud::ALL {
            let text = format!("[comfort]\nhud = \"{}\"\n", hud.name());
            assert_eq!(read(&text).0, hud);
        }
        let text = "[hud]\nsize = 1.2\n[hud.places]\nlife = false\nmap = [0, 0.5, 0.4]\nweapon = [0.8, 0, 0.5]\n";
        let places = vec![
            ("life".to_string(), None),
            ("map".to_string(), Some([0.0, 0.5, 0.4])),
        ];
        assert_eq!(read(text), (Hud::Wrist, 1.2, places, 1));
        assert_eq!(Hud::Wrist.look(Look::Hologram), Some(Look::Hologram));
        assert_eq!(Hud::Screen.look(Look::Watch), None);
    }

    /// O exemplo do README é o que o usuário copia: tem de ser válido e igual aos padrões.
    #[test]
    fn exemplo_do_readme_e_o_padrao() {
        let readme = include_str!("../README.md").replace("\r\n", "\n");
        let (_, resto) = readme.split_once("```toml\n").unwrap();
        let (exemplo, _) = resto.split_once("```").unwrap();
        let (c, avisos) = VrConfig::parse(exemplo).unwrap();
        assert!(avisos.is_empty(), "{avisos:?}");
        assert_eq!(c, VrConfig::default());
        for chave in [
            "enabled",
            "width",
            "distance",
            "height",
            "curvature",
            "recenter",
            "mode",
            "hold",
            "screen",
            "vr",
            "max_width",
            "hdr",
            "white_nits",
            "scale",
            "main_eye",
            "turn_step",
            "weapon_hand",
            "walk",
            "reload",
            "hud",
            "palm",
            "hold_weapon",
            "posture",
            "body_height",
            "body_width",
            "drop_weapon",
            "body_tracking",
            "laser",
            "body_items",
            "finger_ahead",
        ] {
            assert!(exemplo.contains(&format!("{chave} = ")), "falta {chave}");
        }
    }

    #[test]
    fn quadros_e_dlss_saem_do_arquivo() {
        let read = |text: &str| {
            let c = VrConfig::parse(text).unwrap().0;
            (c.frames, c.dlss)
        };
        assert_eq!(read(""), (Choice::Off, None));
        for choice in Choice::ALL {
            let text = format!("[frames]\nratio = \"{}\"\n", choice.name());
            assert_eq!(read(&text).0, choice);
        }
        let mut now = None;
        for dlss in Dlss::ALL {
            now = Dlss::next(now);
            assert_eq!(now, Some(dlss));
            assert_eq!(
                read(&format!("[dlss]\nmode = \"{}\"\n", dlss.name())).1,
                now
            );
        }
        assert_eq!(Dlss::next(now), None);
        assert_eq!(read("[dlss]\nmode = \"game\"\n").1, None);
        let own = |text: &str| VrConfig::parse(text).unwrap().0.own_dlss;
        assert!(own(""));
        assert!(own("[dlss]\nfrom = \"mod\"\n"));
        assert!(!own("[dlss]\nfrom = \"game\"\n"));
    }

    #[test]
    fn sem_vr_nada_muda_sem_ser_pedido() {
        let read = |text: &str| VrConfig::parse(text).unwrap().0.monitor;
        assert!(!read("").any());
        // As escolhas do VR não valem no monitor.
        assert!(!read("[dlss]\nmode = \"quality\"\n[latency]\nmode = \"boost\"\n").any());
        let m = read("[monitor]\ndlss = \"quality\"\ndlss_from = \"mod\"\nlatency = \"on\"\n");
        assert_eq!((m.dlss, m.own_dlss), (Some(Dlss::Quality), true));
        assert!(m.latency == Latency::On && m.follows_image());
        assert!(!read("[monitor]\ndlss = \"dlaa\"\n").follows_image());
        let m = read("[monitor]\nframes = \"reprojection\"\n");
        assert!(m.frames == MonitorFrames::Reprojection && m.follows_image());
        assert!(!read("[monitor]\nframes = \"outro\"\n").any());
        assert!(read("[monitor]\nwindow = \"fill\"\n").fill);
        assert_eq!(read("").sharpness, None);
        assert_eq!(read("[monitor]\nsharpness = 0\n").sharpness, Some(0.0));
        assert_eq!(read("[monitor]\nsharpness = 0.45\n").sharpness, Some(0.45));
        let vr = |text: &str| VrConfig::parse(text).unwrap().0.sharpness;
        assert_eq!((vr(""), vr("[dlss]\nsharpness = 0.6\n")), (0.0, 0.6));
    }

    #[test]
    fn a_baixa_latencia_tem_quatro_escolhas_e_o_padrao_e_o_nosso() {
        let read = |text: &str| VrConfig::parse(text).unwrap().0.latency;
        assert_eq!(read(""), Latency::On);
        assert_eq!(read("[latency]\nmode = \"outro\"\n"), Latency::On);
        let mut now = Latency::On;
        for _ in Latency::ALL {
            assert_eq!(
                read(&format!("[latency]\nmode = \"{}\"\n", now.name())),
                now
            );
            now = now.next();
        }
        assert_eq!(now, Latency::On);
    }

    #[test]
    fn so_quem_abre_em_vr_com_dois_olhos_muda_o_tamanho() {
        let sharp = |text: &str| VrConfig::parse(text).unwrap().0.opens_sharp();
        assert!(sharp("enabled = true\n"));
        assert!(!sharp(""));
        assert!(!sharp("enabled = true\n[stereo]\nmode = \"depth\"\n"));
        assert!(!sharp(
            "enabled = true\n[stereo]\nresolution = \"monitor\"\n"
        ));
    }
}
