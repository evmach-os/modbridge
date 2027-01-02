//! As escolhas que ficam no `vr.toml`, ditas como dados: onde cada uma fica, o que ela aceita e como a pessoa a lê. Os nomes são os da tela
//! Jogar.

use serde_json::Value as Json;
use toml::{Table, Value};

use crate::code::Key as Code;

/// Uma opção: o nome dela, e o que gravar (chave e valor já no formato do TOML).
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Choice {
    pub name: String,
    pub writes: Vec<(String, String)>,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct Setting {
    pub section: String,
    pub name: String,
    pub hint: String,
    /// A primeira vale quando o arquivo diz algo que não está aqui.
    pub choices: Vec<Choice>,
    /// O que vale para cada chave que não está no arquivo.
    pub usual: Vec<(String, String)>,
    /// Só vale depois de fechar e abrir o jogo.
    pub reopen: bool,
    /// Só aparece se estas chaves da mesma parte forem (`true`) ou não forem (`false`) isto.
    pub needs: Vec<(String, String, bool)>,
    /// No lugar destes valores, que aqui não funcionam, vale outro: o do arquivo e o que vale.
    pub stands: Vec<(String, String)>,
}

fn quoted(v: &str) -> String {
    match v {
        "true" | "false" => v.to_string(),
        n if n.parse::<f64>().is_ok() => v.to_string(),
        _ => format!("\"{v}\""),
    }
}

fn written(v: &Value) -> String {
    match v {
        Value::String(s) => format!("\"{s}\""),
        Value::Float(f) => f.to_string(),
        Value::Integer(i) => i.to_string(),
        Value::Boolean(b) => b.to_string(),
        _ => String::new(),
    }
}

/// O mesmo valor, também com `1` no lugar de `1.0`.
fn same(a: &str, b: &str) -> bool {
    a == b
        || matches!((a.parse::<f64>(), b.parse::<f64>()), (Ok(a), Ok(b)) if (a - b).abs() < 0.005)
}

impl Setting {
    /// Uma chave só. `choices`: valor e nome; o primeiro é o de costume.
    pub(crate) fn one(
        section: &str,
        key: &str,
        name: &str,
        hint: &str,
        choices: &[(&str, &str)],
    ) -> Self {
        let choice = |(value, name): &(&str, &str)| Choice {
            name: (*name).into(),
            writes: vec![(key.into(), quoted(value))],
        };
        Self {
            section: section.into(),
            name: name.into(),
            hint: hint.into(),
            choices: choices.iter().map(choice).collect(),
            usual: vec![(key.into(), quoted(choices[0].0))],
            ..Self::default()
        }
    }

    fn usually(mut self, key: &str, value: &str) -> Self {
        self.usual.retain(|(k, _)| k != key);
        self.usual.push((key.into(), quoted(value)));
        self
    }

    fn only_if(mut self, key: &str, value: &str, is: bool) -> Self {
        self.needs.push((key.into(), quoted(value), is));
        self
    }

    fn writes(&self, section: &str, key: &str) -> bool {
        let here = |c: &Choice| c.writes.iter().any(|(k, _)| k == key);
        self.section == section && self.choices.iter().any(here)
    }

    /// O que vale para esta chave, no arquivo ou por costume.
    fn value(&self, file: &Table, key: &str) -> Option<String> {
        let section = file.get(&self.section).and_then(Value::as_table);
        let usual = || Some(self.usual.iter().find(|(k, _)| k == key)?.1.clone());
        let said = (section.and_then(|s| s.get(key)))
            .map(written)
            .or_else(usual)?;
        let other = self.stands.iter().find(|(from, _)| *from == said);
        Some(other.map_or(said, |(_, to)| to.clone()))
    }

    pub fn shown(&self, file: &Table) -> bool {
        let is = |(key, value, is): &(String, String, bool)| {
            self.value(file, key).is_some_and(|v| same(&v, value)) == *is
        };
        self.needs.iter().all(is)
    }

    /// A escolha de agora. Um número fora da lista fica na mais perto.
    pub fn now(&self, file: &Table) -> usize {
        let is = |(key, value): &(String, String)| {
            self.value(file, key).is_some_and(|v| same(&v, value))
        };
        if let Some(i) = self.choices.iter().position(|c| c.writes.iter().all(is)) {
            return i;
        }
        let number = |c: &Choice| c.writes.first()?.1.parse::<f64>().ok();
        let key = self.choices.first().and_then(|c| c.writes.first());
        let Some(Ok(now)) = key.and_then(|(k, _)| Some(self.value(file, k)?.parse::<f64>())) else {
            return 0;
        };
        let away = |c: &Choice| number(c).map_or(f64::MAX, |n| (n - now).abs());
        let near =
            (self.choices.iter().enumerate()).min_by(|(_, a), (_, b)| away(a).total_cmp(&away(b)));
        near.map_or(0, |(i, _)| i)
    }
}

/// O que a imagem deste jogo oferece.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Image {
    pub dlss: bool,
    pub latency: bool,
    /// O jogo traz DLSS e Reflex próprios, e eles continuam como opção.
    pub own: bool,
    /// O jogo sabe desenhar um olho só, e o outro sai dele.
    pub one_eye: bool,
    /// Quem usa conta as imagens e desenha o painel de desempenho.
    pub panel: bool,
}

const MODES: [(&str, &str); 5] = [
    ("dlaa", "DLAA, o mais nítido"),
    ("quality", "Qualidade"),
    ("balanced", "Equilibrado"),
    ("performance", "Desempenho"),
    ("ultra", "Ultradesempenho"),
];
const FRAMES: &str = "Deixa o movimento mais fluido, com imagens a mais entre as do jogo";
const LATENCY: &str = "Diminui o atraso entre o comando e a imagem";
const SHARP: [&str; 7] = ["0", "0.15", "0.3", "0.45", "0.6", "0.8", "1"];

/// O DLSS e a nitidez. `keys`: a parte do arquivo, a chave de quem amplia e a do modo.
fn dlss(section: &str, [from, mode]: [&str; 2], own: bool, usual: [&str; 2]) -> Vec<Setting> {
    let [usual_from, usual_sharp] = usual;
    let sharp: Vec<_> = (SHARP.iter())
        .map(|v| match *v {
            "0" if own => ("0", "Só a do jogo".to_string()),
            "0" => ("0", "Desligada".to_string()),
            v => (
                v,
                format!("{:.0}%", v.parse::<f32>().unwrap_or(0.0) * 100.0),
            ),
        })
        .collect();
    let sharp: Vec<_> = sharp.iter().map(|(v, n)| (*v, n.as_str())).collect();
    let hint = "Deixa os detalhes mais nítidos";
    let sharp = Setting::one(section, "sharpness", "Nitidez", hint, &sharp)
        .usually("sharpness", usual_sharp)
        .usually(from, usual_from)
        .usually(mode, "game")
        .only_if(from, "mod", true);
    if own {
        let mut whose = [("mod", "Do ModBridge"), ("game", "Do jogo")];
        if usual_from == "game" {
            whose.reverse();
        }
        let mut modes = vec![("game", "O do menu do jogo")];
        modes.extend(MODES);
        return vec![
            Setting::one(
                section,
                from,
                "DLSS usado",
                "Escolha entre o do jogo e o do ModBridge",
                &whose,
            ),
            Setting::one(
                section,
                mode,
                "Modo do DLSS",
                "Escolha entre mais qualidade e mais desempenho",
                &modes,
            ),
            sharp,
        ];
    }
    // Um pedido só para a pessoa: o jogo não tem DLSS, e o do ModBridge está ligado ou não.
    let choice = |name: &str, whose: &str, value: &str| Choice {
        name: name.into(),
        writes: vec![(mode.into(), quoted(value)), (from.into(), quoted(whose))],
    };
    let mut choices = vec![choice("Desligado", "game", "game")];
    choices.extend(MODES.map(|(v, n)| choice(n, "mod", v)));
    let one = Setting {
        section: section.into(),
        name: "DLSS".into(),
        hint:
            "DLSS melhora a imagem e o desempenho. DLAA melhora só a imagem. Precisa de placa RTX"
                .into(),
        choices,
        ..Setting::default()
    }
    .usually(from, usual_from)
    .usually(mode, "game");
    vec![one, sharp.only_if(mode, "game", false)]
}

/// O vídeo do jogo no monitor.
pub fn monitor(image: Image) -> Vec<Setting> {
    const HERE: &str = "monitor";
    let none = if image.own {
        "Como no menu do jogo"
    } else {
        "Desligados"
    };
    let mut all = Vec::new();
    if image.dlss {
        let sharp = if image.own { "0" } else { "0.3" };
        all.extend(dlss(
            HERE,
            ["dlss_from", "dlss"],
            image.own,
            ["game", sharp],
        ));
    }
    all.push(Setting::one(
        HERE,
        "frames",
        "Quadros gerados",
        FRAMES,
        &[
            ("game", none),
            ("nvidia", "NVIDIA"),
            ("reprojection", "Reprojeção (ModBridge)"),
            ("xess", "XeSS (Intel)"),
        ],
    ));
    if image.latency {
        let first = if image.own {
            "Do jogo (Reflex)"
        } else {
            "Automática"
        };
        all.push(Setting::one(
            HERE,
            "latency",
            "Baixa latência",
            LATENCY,
            &[
                ("game", first),
                ("on", "Do ModBridge"),
                ("boost", "Do ModBridge, com Boost"),
                ("off", "Desligada"),
            ],
        ));
    }
    all.extend(image.panel.then(crate::perf::setting));
    all
}

/// O vídeo em VR.
pub fn headset(image: Image) -> Vec<Setting> {
    let mut all = Vec::new();
    if image.dlss {
        all.extend(dlss("dlss", ["from", "mode"], image.own, ["mod", "0"]));
    }
    if image.one_eye {
        all.push(Setting::one(
            "stereo",
            "mode",
            "Imagem em VR",
            "Qualidade tem a melhor imagem. Desempenho é mais leve",
            &[("full", "Qualidade"), ("depth", "Desempenho")],
        ));
    }
    all.push(Setting::one(
        "frames",
        "ratio",
        "Quadros gerados",
        FRAMES,
        &[
            ("off", "Desligados"),
            ("nvidia", "NVIDIA, 1 para cada 1"),
            ("1:1", "Reprojeção, 1 para cada 1"),
            ("2:3", "Reprojeção, 2 para cada 3"),
            ("1:2", "Reprojeção, 1 para cada 2"),
            ("1:3", "Reprojeção, 1 para cada 3"),
            ("auto", "Reprojeção automática"),
        ],
    ));
    if image.latency {
        let mut choices = vec![
            ("on", "Do ModBridge"),
            ("boost", "Do ModBridge, com Boost"),
            ("off", "Desligada"),
        ];
        if image.own {
            choices.push(("game", "Do jogo (Reflex)"));
        }
        all.push(Setting::one(
            "latency",
            "mode",
            "Baixa latência",
            LATENCY,
            &choices,
        ));
    }
    all.extend(image.panel.then(crate::perf::setting));
    all
}

/// Tira do vídeo o que não funciona nesta placa ou ainda não foi baixado. Onde o arquivo pede um desses, vale a Reprojeção, como na tela.
pub fn limit(all: &mut Vec<Setting>, can: crate::card::Can) {
    let of_dlss = |s: &Setting| {
        let has = |key: &str| s.usual.iter().any(|(k, _)| k == key);
        s.section == "dlss" || (s.section == "monitor" && has("dlss_from"))
    };
    all.retain(|s| can.dlss || !(of_dlss(s) || s.writes("monitor", "dlss")));
    for s in all {
        let ours = if s.writes("monitor", "frames") {
            "reprojection"
        } else if s.writes("frames", "ratio") {
            "1:1"
        } else {
            continue;
        };
        for (name, _) in [("nvidia", can.nvidia), ("xess", can.xess)]
            .into_iter()
            .filter(|(_, ok)| !ok)
        {
            let name = quoted(name);
            s.choices.retain(|c| c.writes.iter().all(|w| w.1 != name));
            s.stands.push((name, quoted(ours)));
        }
    }
}

/// O conforto em VR. `body_items`: o padrão do jogo; `None` = ele não mostra equipamentos no corpo. `palm`: o padrão do jogo, `button` ou
/// `look`.
pub fn comfort(laser: bool, body_items: Option<bool>, palm: &str) -> Vec<Setting> {
    let one = |key, name, hint, choices: &[(&str, &str)]| {
        Setting::one("comfort", key, name, hint, choices)
    };
    let mut all = Vec::new();
    if laser {
        let hint = "Mostra para onde a arma aponta";
        let choices = [("false", "Desligado"), ("true", "Ligado")];
        all.push(one("laser", "Laser na arma", hint, &choices));
    }
    if let Some(usual) = body_items {
        let hint = "Mostra no seu corpo as armas e os itens que você pode pegar";
        let choices = [("true", "Sim"), ("false", "Não")];
        let usual = if usual { "true" } else { "false" };
        let name = "Mostrar equipamentos no corpo";
        all.push(one("body_items", name, hint, &choices).usually("body_items", usual));
    }
    all.extend([
        one(
            "hold_weapon",
            "Segurar a arma",
            "Escolha se precisa manter o botão apertado",
            &[("grip", "Enquanto aperto"), ("keep", "Até eu guardar")],
        ),
        one(
            "turn_step",
            "Giro",
            "Virar aos poucos, a cada toque, ajuda contra enjoo",
            &[
                ("0", "Suave"),
                ("30", "30° por toque"),
                ("45", "45° por toque"),
            ],
        ),
        one(
            "walk",
            "Direção ao andar",
            "O que decide para que lado é a frente",
            &[("head", "Você olha"), ("hand", "A mão aponta")],
        ),
        one(
            "reload",
            "Recarga das armas",
            "Escolha entre os passos de cada arma e um gesto só",
            &[("manual", "Manual"), ("simple", "Gesto simples")],
        ),
        one(
            "body_tracking",
            "Acompanhar seu corpo",
            "O corpo do personagem se move como o seu",
            &[("true", "Sim"), ("false", "Não")],
        ),
        one(
            "hud",
            "Vida, munição e mapa",
            "Veja tudo ao virar a mão, ou sempre na tela",
            &[
                ("wrist", "Na mão"),
                ("hologram", "Na mão, em holograma"),
                ("watch", "Na mão, como relógio"),
                ("screen", "Sempre à vista"),
            ],
        ),
        one(
            "palm",
            "Abrir o painel da palma",
            "Escolha se precisa segurar o botão para abrir",
            &[("button", "Segurando o botão"), ("look", "Só olhar")],
        )
        .usually("palm", palm),
        one(
            "vignette",
            "Bordas ao andar",
            "Escurecer as bordas ajuda contra enjoo",
            &[
                ("0", "Normais"),
                ("0.5", "Um pouco escuras"),
                ("1", "Escuras"),
            ],
        ),
        one(
            "posture",
            "Posição",
            "Sentado, os itens do corpo ficam mais fáceis de alcançar",
            &[("standing", "Em pé"), ("seated", "Sentado")],
        ),
    ]);
    all
}

/// As escolhas que só este jogo tem, do `choices` do `manifest.json` do conector. As que são uma tecla ficam na tela Jogar, e as que já
/// estão em `known` não se repetem.
pub fn of_manifest(manifest: &str, known: &[Setting]) -> Vec<Setting> {
    let manifest: Json = serde_json::from_str(manifest).unwrap_or_default();
    let text = |c: &Json, key: &str| c[key].as_str().unwrap_or_default().to_string();
    let read = |c: &Json| -> Option<Setting> {
        let key = c["key"].as_str()?;
        let section = c["section"].as_str().unwrap_or("game");
        let values: Vec<_> = (c["values"].as_array()?.iter())
            .filter_map(|v| {
                let value = v.as_str().or_else(|| v["value"].as_str())?;
                Some((value, v["name"].as_str().unwrap_or(value)))
            })
            .collect();
        let here = |s: &Setting| s.section == section && s.usual.iter().any(|(k, _)| k == key);
        if values.is_empty() || known.iter().any(here) {
            return None;
        }
        // Na dica ou no grupo, com a mesma frase do menu.
        let later = "reabrir o jogo";
        let hint = text(c, "hint");
        let reopen = hint.contains(later) || text(c, "group").contains(later);
        let kept = hint.trim_end_matches('.').split(". ");
        let kept: Vec<_> = kept.filter(|s| !s.contains(later)).collect();
        let mut made = Setting::one(section, key, &text(c, "name"), &kept.join(". "), &values);
        made.reopen = reopen;
        Some(made)
    };
    let all = manifest["choices"].as_array().into_iter().flatten();
    all.filter_map(read).collect()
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

/// Lê, muda e troca o arquivo de uma vez: ninguém lê pela metade.
pub fn rewrite(path: &std::path::Path, change: impl FnOnce(&str) -> String) -> std::io::Result<()> {
    match std::fs::read_to_string(path) {
        Err(e) if e.kind() != std::io::ErrorKind::NotFound => Err(e),
        text => {
            let new = path.with_extension("novo");
            std::fs::write(&new, change(&text.unwrap_or_default()))
                .and_then(|()| std::fs::rename(&new, path))
        }
    }
}

/// O arquivo como tabela. O que não é TOML vale como vazio.
pub fn table(text: &str) -> Table {
    text.trim_start_matches('\u{feff}')
        .parse()
        .unwrap_or_default()
}

/// A tecla deste nome em `[keys]`. Vazia no arquivo = nenhuma.
pub fn key(file: &Table, name: &str, usual: Option<Code>) -> Option<Code> {
    let keys = file.get("keys").and_then(Value::as_table);
    match keys.and_then(|k| k.get(name)?.as_str()) {
        Some("") => None,
        Some(said) => Code::parse(said).or(usual),
        None => usual,
    }
}

/// A que abre o menu e, segurada, troca entre o monitor e o VR.
pub fn menu_key(file: &Table) -> Option<Code> {
    key(file, "hold", Code::parse("F8"))
}

#[cfg(test)]
mod tests {
    use super::*;

    const ALL: Image = Image {
        dlss: true,
        latency: true,
        own: false,
        one_eye: false,
        panel: true,
    };

    fn say(all: &[Setting], file: &str) -> Vec<(String, String)> {
        let file = table(file);
        let shown = all.iter().filter(|s| s.shown(&file));
        shown
            .map(|s| (s.name.clone(), s.choices[s.now(&file)].name.clone()))
            .collect()
    }

    fn value(all: &[Setting], file: &str, name: &str) -> Option<String> {
        let said = say(all, file);
        said.into_iter().find(|(n, _)| n == name).map(|(_, v)| v)
    }

    #[test]
    fn a_game_without_its_own_dlss_has_one_row_for_it() {
        let all = monitor(ALL);
        assert_eq!(value(&all, "", "DLSS").as_deref(), Some("Desligado"));
        assert_eq!(value(&all, "", "Nitidez"), None);
        let on = "[monitor]\ndlss = \"quality\"\ndlss_from = \"mod\"\n";
        assert_eq!(value(&all, on, "DLSS").as_deref(), Some("Qualidade"));
        assert_eq!(value(&all, on, "Nitidez").as_deref(), Some("30%"));
        assert_eq!(all[0].choices[2].writes.len(), 2, "o modo e de quem é");
        // Em VR o do ModBridge já é o de costume: só o modo basta.
        let vr = headset(ALL);
        let on = "[dlss]\nmode = \"dlaa\"\n";
        assert_eq!(
            value(&vr, on, "DLSS").as_deref(),
            Some("DLAA, o mais nítido")
        );
        assert_eq!(value(&vr, "", "DLSS").as_deref(), Some("Desligado"));
    }

    #[test]
    fn a_game_with_its_own_keeps_both() {
        let own = Image {
            own: true,
            one_eye: true,
            panel: true,
            ..ALL
        };
        let vr = headset(own);
        assert_eq!(
            value(&vr, "", "DLSS usado").as_deref(),
            Some("Do ModBridge")
        );
        assert_eq!(value(&vr, "[dlss]\nfrom = \"game\"\n", "Nitidez"), None);
        assert_eq!(value(&vr, "", "Imagem em VR").as_deref(), Some("Qualidade"));
        assert_eq!(
            value(&monitor(own), "", "DLSS usado").as_deref(),
            Some("Do jogo")
        );
        // A mesma ordem nos dois lugares.
        for all in [monitor(own), monitor(ALL), headset(own), headset(ALL)] {
            assert!(all[0].name.starts_with("DLSS"), "{}", all[0].name);
        }
        // O que o jogo não tem não aparece.
        assert_eq!(monitor(Image::default()).len(), 1);
    }

    #[test]
    fn what_cannot_work_here_is_not_offered() {
        let can = |dlss, nvidia, xess| crate::card::Can { dlss, nvidia, xess };
        let names = |all: &[Setting], name: &str| -> Vec<String> {
            let of = all.iter().find(|s| s.name == name);
            of.map_or(Vec::new(), |s| {
                s.choices.iter().map(|c| c.name.clone()).collect()
            })
        };
        let mut all = monitor(ALL);
        limit(&mut all, can(true, false, false));
        let frames = ["Desligados", "Reprojeção (ModBridge)"];
        assert_eq!(names(&all, "Quadros gerados"), frames);
        for asked in ["nvidia", "xess"] {
            let file = format!("[monitor]\nframes = \"{asked}\"\n");
            let said = value(&all, &file, "Quadros gerados");
            assert_eq!(said.as_deref(), Some(frames[1]));
        }
        assert!(all[0].name == "DLSS");
        let mut vr = headset(ALL);
        limit(&mut vr, can(true, false, true));
        let file = "[frames]\nratio = \"nvidia\"\n";
        let said = value(&vr, file, "Quadros gerados");
        assert_eq!(said.as_deref(), Some("Reprojeção, 1 para cada 1"));
        // Sem DLSS saem só as linhas dele.
        for own in [false, true] {
            let image = Image { own, ..ALL };
            for mut all in [monitor(image), headset(image)] {
                limit(&mut all, can(false, true, true));
                let left: Vec<_> = all.iter().take(2).map(|s| s.name.as_str()).collect();
                assert_eq!(left, ["Quadros gerados", "Baixa latência"]);
            }
        }
        let mut same = monitor(ALL);
        limit(&mut same, can(true, true, true));
        assert_eq!(same, monitor(ALL));
    }

    #[test]
    fn odd_values_fall_on_the_nearest_or_the_first() {
        let all = comfort(true, Some(false), "button");
        let said = |file: &str, name: &str| value(&all, file, name).unwrap();
        assert_eq!(said("", "Mostrar equipamentos no corpo"), "Não");
        assert_eq!(said("[comfort]\nturn_step = 40\n", "Giro"), "45° por toque");
        assert_eq!(
            said("[comfort]\nturn_step = 30.0\n", "Giro"),
            "30° por toque"
        );
        assert_eq!(
            said("[comfort]\nwalk = \"nada\"\n", "Direção ao andar"),
            "Você olha"
        );
        assert_eq!(said("[comfort]\nlaser = true\n", "Laser na arma"), "Ligado");
        assert_eq!(comfort(false, None, "button").len(), all.len() - 2);
    }

    #[test]
    fn the_manifest_brings_the_rest() {
        let manifest = r#"{"choices": [
            {"key": "scenes", "name": "Cenas", "hint": "Em 3D. Ou não. Precisa reabrir o jogo",
             "values": [{"value": "3d", "name": "Em volta"}, "screen"]},
            {"key": "laser", "name": "Laser", "section": "comfort", "values": ["false", "true"]},
            {"key": "key_knife", "name": "Faca", "usualKey": 70}]}"#;
        let all = of_manifest(manifest, &comfort(true, None, "button"));
        assert_eq!(
            all.len(),
            1,
            "o laser já está no conforto, e a tecla fica na tela Jogar"
        );
        assert!(all[0].reopen && all[0].hint == "Em 3D. Ou não" && all[0].section == "game");
        assert_eq!(
            value(&all, "[game]\nscenes = \"screen\"\n", "Cenas").as_deref(),
            Some("screen")
        );
        assert_eq!(of_manifest(manifest, &[]).len(), 2);
        assert!(of_manifest("isto não é JSON", &[]).is_empty());
    }

    #[test]
    fn the_menu_key_is_the_one_the_person_chose() {
        let said = |file: &str| menu_key(&table(file)).map(Code::name);
        for (file, name) in [
            ("", "F8"),
            ("[keys]\nhold = \"pageup\"\n", "Page Up"),
            ("[keys]\nhold = \"m\"\n", "M"),
            ("[keys]\nhold = \"nada\"\n", "F8"),
        ] {
            assert_eq!(said(file).as_deref(), Some(name));
        }
        assert_eq!(said("[keys]\nhold = \"\"\n"), None);
    }

    #[test]
    fn every_connector_can_be_read() {
        let all =
            std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("../../../host/tests/conectores");
        let mut seen = 0;
        for dir in std::fs::read_dir(all).unwrap() {
            let text = std::fs::read_to_string(dir.unwrap().path().join("manifest.json"));
            let Ok(text) = text else { continue };
            let json: Json = serde_json::from_str(&text).unwrap();
            let choices = json["choices"].as_array().cloned().unwrap_or_default();
            let keys = choices.iter().filter(|c| c["values"].is_null()).count();
            assert_eq!(of_manifest(&text, &[]).len(), choices.len() - keys);
            seen += 1;
        }
        assert!(seen >= 2);
    }
}
