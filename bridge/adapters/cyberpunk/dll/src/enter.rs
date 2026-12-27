//! Só na compilação de desenvolvimento, com o headset simulado: abre o último save sem passar pelo menu e diz em que
//! ponto o jogo está. Nada aqui salva, apaga, importa ou começa um jogo.

use std::cell::RefCell;
use std::fmt::Write;
use std::mem::ManuallyDrop;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering::SeqCst};

use mb_cyberpunk_call::{Arg, Held, Inside, Reply};
use mb_cyberpunk_rtti::names::cname;

const GAME: &str = "ScriptGameInstance";
/// O save foi pedido e o mundo de antes ainda está de pé.
static ASKED: AtomicBool = AtomicBool::new(false);
/// Quem chama repete enquanto a resposta começar assim.
const NOT_YET: &str = "ainda";

#[derive(Default)]
struct Saves {
    /// Onde o jogo escreve os dados do save que ele abriria.
    info: Option<Held>,
    /// O save conferido no menu. Dentro da partida o jogo não conta qual é, e nenhum novo aparece com o bloqueio.
    checked: String,
}

thread_local! {
    /// Nunca é solto, como as variáveis do console: a thread do jogo só termina quando ele fecha.
    static SAVES: RefCell<ManuallyDrop<Saves>> = RefCell::default();
}

/// O que o jogo guarda ao lado de um save.
struct Save {
    name: String,
    text: String,
}

impl Save {
    fn number(&self, field: &str) -> Option<f64> {
        let after = self.text.split_once(&format!("\"{field}\":"))?.1;
        let end = after.find([',', '}', '\n']).unwrap_or(after.len());
        after[..end].trim().parse().ok()
    }
}

/// O save gravado por último na pasta do usuário.
fn newest() -> Result<Save, String> {
    let home = std::env::var_os("USERPROFILE").ok_or("sem a pasta do usuário")?;
    let dir = PathBuf::from(home).join(r"Saved Games\CD Projekt Red\Cyberpunk 2077");
    let all = std::fs::read_dir(&dir).map_err(|e| format!("{}: {e}", dir.display()))?;
    let last = all
        .flatten()
        .filter_map(|e| {
            let file = e.path().join("metadata.9.json");
            let when = file.metadata().ok()?.modified().ok()?;
            Some((when, e.file_name().to_string_lossy().into_owned(), file))
        })
        .max()
        .ok_or("nenhum save na pasta")?;
    let text = std::fs::read_to_string(&last.2).map_err(|e| e.to_string())?;
    Ok(Save { name: last.1, text })
}

/// O objeto dos menus que fala com o jogo.
fn menus(inside: &Inside) -> Result<Held, String> {
    let scenario = inside.create("inkMenuScenario")?;
    let scenario = scenario.object().ok_or("sem o menu")?;
    inside
        .call(scenario, "GetSystemRequestsHandler", &[])?
        .value()
}

fn asked(reply: Reply) -> Result<bool, String> {
    reply.value().map(|v| v.is_true())
}

/// Abre o save do CONTINUAR, no menu principal ou por cima da partida. Só se for mesmo o mais novo da pasta.
pub fn load(inside: &Inside) -> Result<String, String> {
    SAVES.with_borrow_mut(|saves| load_with(inside, saves))
}

fn load_with(inside: &Inside, saves: &mut Saves) -> Result<String, String> {
    if std::env::var_os("MODBRIDGE_SIM_DIR").is_none() {
        return Err("só com o headset simulado".into());
    }
    let menus = menus(inside)?;
    let to = menus.object().ok_or("sem quem carrega o save")?;
    let menu = asked(inside.call(to, "IsPreGame", &[])?)?;
    if !menu && !reasons(inside)?.iter().any(|r| r == "Script") {
        return Err("a partida está sem o bloqueio de saves".into());
    }
    if !asked(inside.call(to, "HasLastCheckpoint", &[])?)? {
        return Err(format!("{NOT_YET} sem um save para continuar"));
    }
    let save = newest()?;
    let event = Arg::Id(cname("OnSaveMetadataReady"));
    let copy = Arg::Id(cname("CopySaveMetaData"));
    let Some(info) = &saves.info else {
        // Sem este pedido o jogo ignora o de carregar. A resposta chega em alguns quadros.
        let info = inside.create("SaveGroupInfo")?;
        if menu {
            inside.call(to, "RegisterToCallback", &[event, Arg::Held(&info), copy])?;
        }
        inside.call(to, "RequestSavesForLoad", &[])?;
        saves.info = Some(info);
        return Err(format!("{NOT_YET} lendo a lista de saves"));
    };
    if menu {
        let at = info.object().ok_or("os dados do save sumiram")?;
        for field in ["playTime", "playthroughTime"] {
            let game = inside.get(at, field)?.float();
            let file = save.number(field).ok_or("não entendi o save")?;
            if game == 0.0 {
                return Err(format!("{NOT_YET} lendo os dados do save"));
            }
            if (game - file).abs() > 0.01 {
                return Err(format!(
                    "CONTINUAR abriria outro save: {field} {game}, e em {} é {file}",
                    save.name
                ));
            }
        }
        inside.call(
            to,
            "UnregisterFromCallback",
            &[event, Arg::Held(info), copy],
        )?;
        saves.checked.clone_from(&save.name);
    } else if saves.checked != save.name {
        return Err(format!(
            "o save desta sessão era {:?}, e o mais novo da pasta é {}",
            saves.checked, save.name
        ));
    }
    saves.info = None;
    ASKED.store(true, SeqCst);
    inside.call(to, "LoadLastCheckpoint", &[Arg::Bool(false)])?;
    let place = ["X", "Y", "Z"].map(|f| save.number(f).unwrap_or_default());
    Ok(format!(
        "carregando {} de {}; lugar {:.2} {:.2} {:.2}",
        save.name,
        if menu { "o menu" } else { "a partida" },
        place[0],
        place[1],
        place[2]
    ))
}

/// Fecha o jogo pela função do botão "Sair do jogo".
pub fn leave(inside: &Inside) -> Result<String, String> {
    if std::env::var_os("MODBRIDGE_SIM_DIR").is_none() {
        return Err("só com o headset simulado".into());
    }
    if !reasons(inside)?.iter().any(|r| r == "Script") {
        return Err("a partida está sem o bloqueio de saves".into());
    }
    let menus = menus(inside)?;
    let to = menus.object().ok_or("sem quem fecha o jogo")?;
    inside.call(to, "ExitGame", &[])?;
    Ok("saindo".into())
}

/// Por que o jogo não salva agora. Vazio = ele pode salvar.
pub fn reasons(inside: &Inside) -> Result<Vec<String>, String> {
    let reply = inside.call_static(GAME, "IsSavingLocked", &[])?;
    let locks = reply.outs.first().map(Held::items).unwrap_or_default();
    let name = |lock: &Held| {
        let reason = inside.field(lock, "reason").ok()?;
        inside.enum_name(&reason)
    };
    Ok(locks.iter().filter_map(name).collect())
}

/// Uma linha: `menu`, `pedido`, `carregando`, `tela` (a de carregamento, com o jogador já no lugar) ou `mundo`; depois o
/// lugar do jogador, o que impede o save e o VR.
pub fn state(inside: &Inside) -> String {
    // Entre um mundo e outro não há partida, e as funções do jogo não respondem.
    let menu = menus(inside)
        .and_then(|m| asked(inside.call(m.object().ok_or("sem o menu")?, "IsPreGame", &[])?))
        .unwrap_or(false);
    let locks = reasons(inside).unwrap_or_default();
    let loading = locks.iter().any(|l| l == "LoadingScreen");
    let place = inside.player().and_then(|p| {
        let at = inside.call(p, "GetWorldPosition", &[]).ok()?.value().ok()?;
        let of = |f| inside.field(&at, f).ok().map(|v| v.float());
        Some([of("X")?, of("Y")?, of("Z")?])
    });
    if place.is_none() || (loading && !menu) {
        ASKED.store(false, SeqCst);
    }
    let mut out = String::from(match (place, loading) {
        _ if ASKED.load(SeqCst) => "pedido",
        (None, _) => "carregando",
        _ if menu => "menu",
        (_, true) => "tela",
        (_, false) => "mundo",
    });
    if let Some([x, y, z]) = place {
        let _ = write!(out, " em {x:.2} {y:.2} {z:.2}");
    }
    let vr = crate::vr_api::VR.get().map(|v| v.status());
    let _ = write!(out, " travas={} vr={vr:?}", locks.join(","));
    out
}
