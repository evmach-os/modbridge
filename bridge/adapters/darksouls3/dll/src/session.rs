//! A conversa com o ModBridge: publica quem está no mundo, conta o que aconteceu e faz o que os scripts pedem.

use std::collections::HashMap;
use std::path::Path;
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use mb_loader::memory::ProcessMemory;
use mb_shim::link::{Identity, Link, STATE_CONNECTED, plain_result, string_value};
use mb_shim::reading::{self, Tracker};
use mb_shim::v1::{
    Capability, Command, CommandResult, EntityState, ResultCode, Side, Value, ValueList,
    command::Op, command_result::Payload, value::Kind,
};
use mb_shim::{config, log};

use crate::world::{self, Being, GAME_ID, Write};
use crate::{objects, pad};

const TICK: Duration = Duration::from_millis(50);

/// O que esta DLL faz. A mesma lista do adaptador no bridge.
const NAMES: [&str; 11] = [
    "player.query",
    "player.inventory",
    "player.movement",
    "player.jump",
    "player.attack",
    "player.use_item",
    "player.teleport",
    "npc.query",
    "world.query",
    "entity.parameters",
    "events.entity",
];

fn capabilities() -> Vec<Capability> {
    let writable = ["health", "focus", "souls"].map(string_value).to_vec();
    let list = Value {
        kind: Some(Kind::ListValue(ValueList { values: writable })),
    };
    let params = |name: &str| match name {
        "player.query" | "npc.query" => HashMap::from([("up_axis".into(), string_value("y"))]),
        "entity.parameters" => HashMap::from([("writable".into(), list.clone())]),
        _ => HashMap::new(),
    };
    NAMES
        .iter()
        .map(|name| Capability {
            name: (*name).into(),
            version: 1,
            params: params(name),
        })
        .collect()
}

fn unix_us() -> i64 {
    let now = SystemTime::now().duration_since(UNIX_EPOCH);
    now.map_or(0, |d| d.as_micros() as i64)
}

pub fn start(dir: &Path, version: &'static str) -> Result<(), String> {
    let settings = config::resolve(
        &config::CreateConfig {
            game: GAME_ID.into(),
            game_version: String::new(),
            shim_version: String::new(),
            instance_id: String::new(),
            side: None,
            address: None,
            config_path: Some(dir.join("modbridge.toml"))
                .filter(|p| p.is_file())
                .map(|p| p.display().to_string()),
            log_path: Some(dir.join("modbridge-darksouls3.log").display().to_string()),
            capabilities: Vec::new(),
            hello_extra: HashMap::new(),
        },
        std::env::var(config::ENV_ADDRESS).ok(),
    );
    let run = move || {
        if let Err(e) = log::configure(settings.log_path.as_deref(), settings.log_level) {
            tracing::warn!("sem arquivo de log: {e}");
        }
        settings.warnings.iter().for_each(|w| tracing::warn!("{w}"));
        let id = Identity {
            game: GAME_ID.into(),
            game_version: version.into(),
            shim_version: env!("CARGO_PKG_VERSION").into(),
            instance_id: format!("{GAME_ID}-{}-{}", std::process::id(), unix_us()),
            side: Side::Both,
            process_id: std::process::id(),
        };
        let link = Link::start(
            id,
            settings.address,
            settings.enabled,
            capabilities(),
            HashMap::new(),
        );
        // Um pânico aqui não pode derrubar o jogo.
        if std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| publish(&link))).is_err() {
            pad::release();
            tracing::error!("a leitura do jogo parou por um erro interno");
        }
    };
    std::thread::Builder::new()
        .name("modbridge-leitura".into())
        .spawn(run)
        .map(drop)
        .map_err(|e| format!("não criei a thread de leitura: {e}"))
}

pub fn beings() -> Vec<Being> {
    objects::get(objects::WORLD).map_or_else(Vec::new, |w| world::read(&ProcessMemory, w))
}

fn publish(link: &Link) {
    let mut tracker = Tracker::default();
    let mut before = Vec::new();
    let mut connected = false;
    loop {
        let captured_us = unix_us();
        let beings = beings();
        let now: Vec<_> = beings.iter().map(world::state).collect();
        let was = std::mem::replace(&mut connected, link.state() == STATE_CONNECTED);
        if was && !connected {
            pad::release();
        }
        while let Some(command) = link.poll_command() {
            link.send_result(answer(&command, &beings, &now));
        }
        if connected {
            // Entrar numa partida não é "apareceu todo mundo", nem sair é "sumiu todo mundo".
            if !before.is_empty() && !now.is_empty() {
                for event in reading::events(&before, &now) {
                    link.emit_event(event);
                }
            }
            before.clone_from(&now);
            match tracker.diff(now, link.take_resync()) {
                Some(mut s) => {
                    s.captured_us = captured_us;
                    link.send_snapshot(s);
                }
                None => link.state_unchanged(captured_us),
            }
        }
        std::thread::sleep(TICK);
    }
}

pub fn answer(command: &Command, beings: &[Being], now: &[EntityState]) -> CommandResult {
    match act(command, beings) {
        Some(Ok(payload)) => CommandResult {
            payload,
            ..plain_result(command.request_id, ResultCode::Ok, "")
        },
        Some(Err((code, why))) => plain_result(command.request_id, code, &why),
        None => reading::answer(command, now),
    }
}

type Answer = Result<Option<Payload>, (ResultCode, String)>;

fn write(all: impl IntoIterator<Item = Write>) -> Answer {
    let done = all.into_iter().all(|(at, b)| ProcessMemory.write(at, &b));
    done.then_some(None).ok_or_else(|| {
        let why = "o jogo não aceitou a mudança".to_string();
        (ResultCode::Error, why)
    })
}

/// `None` = é só uma pergunta sobre quem está no mundo.
fn act(command: &Command, all: &[Being]) -> Option<Answer> {
    let find = |id: &str| {
        let found = all.iter().find(|b| {
            if id.is_empty() {
                b.player
            } else {
                world::entity_id(b.handle) == id
            }
        });
        found.ok_or_else(|| {
            (
                ResultCode::NotFound,
                "essa entidade não está por perto".into(),
            )
        })
    };
    let wrong = |why| (ResultCode::InvalidArgument, why);
    let press = |buttons, sticks, time| {
        find("")?;
        pad::press(buttons, sticks, time);
        Ok(None)
    };
    let millis = |ms: i64| Duration::from_millis(ms.max(0) as u64);
    Some(match command.op.as_ref()? {
        Op::SetMovement(m) => {
            let still = m.forward == 0.0 && m.strafe == 0.0;
            let run = if m.sprint && !still { pad::RUN } else { 0 };
            // Sem duração, anda até outra ordem (ou o teto do controle).
            let time = if still {
                pad::TAP
            } else if m.duration_ms > 0 {
                millis(m.duration_ms)
            } else {
                Duration::MAX
            };
            press(run, Some([m.strafe, m.forward, 0.0, 0.0]), time)
        }
        Op::Jump(_) => press(pad::JUMP, None, pad::TAP),
        Op::Attack(_) => press(pad::ATTACK, None, pad::TAP),
        Op::UseItem(u) if u.hand == "off" => {
            press(pad::BLOCK, None, millis(u.hold_ms).max(pad::TAP))
        }
        Op::UseItem(u) => press(pad::USE, None, millis(u.hold_ms).max(pad::TAP)),
        Op::Teleport(t) => find(&t.entity_id).and_then(|b| {
            let to = t.position.as_ref();
            let to = to.ok_or_else(|| wrong("falta a posição".into()))?;
            let yaw = t.rotation.as_ref().filter(|_| !t.keep_rotation);
            let all = world::place(b, [to.x, to.y, to.z], yaw.map(|r| r.yaw));
            write(all.map_err(wrong)?)
        }),
        Op::SetEntityParameters(s) => find(&s.entity_id).and_then(|b| {
            let all: Result<Vec<_>, _> = s
                .parameters
                .iter()
                .map(|(name, v)| {
                    let v = match v.kind {
                        Some(Kind::IntValue(v)) => v as f64,
                        Some(Kind::DoubleValue(v)) => v,
                        _ => return Err(format!("{name}: precisa ser um número")),
                    };
                    world::set(b, name, v)
                })
                .collect();
            write(all.map_err(wrong)?)
        }),
        Op::GetWorld(_) => find("").map(|b| {
            let game = objects::get(objects::GAME_DATA);
            let here = objects::get(objects::WORLD);
            Some(Payload::World(world::about(
                &ProcessMemory,
                here,
                game,
                objects::get(objects::TEXTS),
                b,
            )))
        }),
        Op::GetInventory(_) => find("").and_then(|b| {
            let bag = world::inventory(&ProcessMemory, objects::get(objects::TEXTS), b);
            let bag = bag.ok_or((ResultCode::Error, "não li o inventário".into()))?;
            Ok(Some(Payload::Inventory(bag)))
        }),
        _ => return None,
    })
}
