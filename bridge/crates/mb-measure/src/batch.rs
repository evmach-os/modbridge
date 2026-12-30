//! Os quadros de um segundo, com o que estava ligado: é o evento [`EVENT`], da DLL para o bridge e de lá para quem mede.
//!
//! Aqui só há nomes e valores. Quem manda e quem recebe os põem na mensagem do protocolo.

use crate::ring::Frame;

/// O tipo do evento. Só recebe quem pede por este nome: ninguém mais quer um aviso por segundo.
pub const EVENT: &str = "performance.frames";

/// Um valor do evento.
#[derive(Debug, Clone, PartialEq)]
pub enum Field {
    Text(String),
    Int(i64),
    Yes(bool),
    Bytes(Vec<u8>),
}

/// O que estava ligado. Texto vazio e zero = não sei.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Scene {
    /// O tamanho da imagem que o jogo mostra; em VR, a de um olho.
    pub width: u32,
    pub height: u32,
    /// `não`, ou como os olhos são feitos.
    pub vr: String,
    pub upscaler: String,
    pub generated: String,
    /// A qualidade escolhida, quando o jogo deixa ler.
    pub quality: String,
    /// Outra janela está na frente.
    pub background: bool,
}

/// Os quadros de uma vez.
#[derive(Debug, Clone, Default, PartialEq)]
pub struct Batch {
    pub scene: Scene,
    /// A versão da DLL.
    pub connector: String,
    /// Os nomes que [`Frame::hook`] aponta.
    pub hooks: Vec<String>,
    pub frames: Vec<Frame>,
    /// Quantos se perderam antes de serem lidos.
    pub missed: u64,
}

const MARK: char = '\n';

impl Batch {
    pub fn fields(&self) -> Vec<(&'static str, Field)> {
        let s = &self.scene;
        let text = |t: &String| Field::Text(t.clone());
        let bytes = self.frames.iter().flat_map(|f| f.pack().to_le_bytes());
        vec![
            ("frames", Field::Bytes(bytes.collect())),
            ("hooks", Field::Text(self.hooks.join(&MARK.to_string()))),
            ("connector", text(&self.connector)),
            ("missed", Field::Int(self.missed as i64)),
            ("width", Field::Int(s.width.into())),
            ("height", Field::Int(s.height.into())),
            ("vr", text(&s.vr)),
            ("upscaler", text(&s.upscaler)),
            ("generated", text(&s.generated)),
            ("quality", text(&s.quality)),
            ("background", Field::Yes(s.background)),
        ]
    }

    /// O contrário. `get` busca um valor pelo nome; o que faltar fica vazio, e um tamanho errado não vale.
    pub fn read(get: impl Fn(&str) -> Option<Field>) -> Option<Self> {
        let Some(Field::Bytes(bytes)) = get("frames") else {
            return None;
        };
        let (frames, []) = bytes.as_chunks::<8>() else {
            return None;
        };
        let text = |name: &str| match get(name) {
            Some(Field::Text(text)) => text,
            _ => String::new(),
        };
        let int = |name: &str| match get(name) {
            Some(Field::Int(n)) => n,
            _ => 0,
        };
        let size = |name| u32::try_from(int(name)).unwrap_or(0);
        let hooks = text("hooks");
        Some(Self {
            scene: Scene {
                width: size("width"),
                height: size("height"),
                vr: text("vr"),
                upscaler: text("upscaler"),
                generated: text("generated"),
                quality: text("quality"),
                background: get("background") == Some(Field::Yes(true)),
            },
            connector: text("connector"),
            hooks: (hooks.split(MARK).filter(|h| !h.is_empty()))
                .map(str::to_string)
                .collect(),
            frames: frames
                .iter()
                .map(|f| Frame::unpack(u64::from_le_bytes(*f)))
                .collect(),
            missed: u64::try_from(int("missed")).unwrap_or(0),
        })
    }

    /// O trecho do conector que mais gastou neste quadro.
    pub fn hook(&self, frame: &Frame) -> &str {
        let name = frame.hook.and_then(|i| self.hooks.get(usize::from(i)));
        name.map_or("", String::as_str)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_batch_arrives_as_it_left() {
        let batch = Batch {
            scene: Scene {
                width: 2064,
                height: 2208,
                vr: "full".into(),
                generated: "não".into(),
                background: true,
                ..Scene::default()
            },
            connector: "1.2".into(),
            hooks: vec!["desenho".into(), "mods".into()],
            frames: vec![
                Frame {
                    wait_us: 16_100,
                    ours_us: Some(90),
                    hook: Some(1),
                    aside: false,
                },
                Frame::default(),
            ],
            missed: 3,
        };
        let fields = batch.fields();
        let get = |name: &str| {
            let one = fields.iter().find(|(n, _)| *n == name);
            one.map(|(_, f)| f.clone())
        };
        let read = Batch::read(get).unwrap();
        assert_eq!(read, batch);
        assert_eq!(read.hook(&read.frames[0]), "mods");
        assert_eq!(read.hook(&read.frames[1]), "");
    }

    #[test]
    fn what_is_missing_is_empty_and_what_is_broken_is_refused() {
        assert_eq!(Batch::read(|_| None), None);
        let only = |bytes: usize| {
            Batch::read(move |name| (name == "frames").then(|| Field::Bytes(vec![0; bytes])))
        };
        assert_eq!(only(7), None);
        let read = only(16).unwrap();
        assert_eq!((read.frames.len(), read.scene), (2, Scene::default()));
    }
}
