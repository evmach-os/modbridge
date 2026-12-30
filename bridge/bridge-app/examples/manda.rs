//! Para provar um jogo aberto: um bridge que obedece a um arquivo de texto e escreve o que o jogo respondeu e o que aconteceu.
//!
//! ```text
//! cargo run -p modbridge-bridge-app --example manda -- sessao pasta [porta]
//! ```
//!
//! Com `MANDA_BRIDGE` (endereço:porta do Control API), usa um bridge que já está aberto, em vez de abrir o seu.
//!
//! `pasta/ordens.txt` é lido e apagado a cada vez; as respostas vão para `pasta/respostas.txt`. Uma ordem por linha; `-` = quem joga:
//!
//! ```text
//! quem | npcs | mochila | mundo | objetos [raio] | espera 2
//! muda - health=500 ptas=1000        leva - 1 2 3 [ângulo]        arma 2
//! anda ID 1 2 3 | ataca ID [ALVO] | cria TIPO 1 2 3 [ângulo] | some ID | fala - texto
//! ```

use std::path::Path;
use std::time::{Duration, Instant};

use mb_proto::v1::events_client::EventsClient;
use mb_proto::v1::npc_client::NpcClient;
use mb_proto::v1::player_client::PlayerClient;
use mb_proto::v1::world_client::WorldClient;
use mb_proto::v1::{
    AttackTargetRequest, ChatRequest, DespawnRequest, EntityState, GetInventoryRequest,
    GetObjectsRequest, GetPlayersRequest, GetWorldRequest, ListNpcsRequest, MoveToRequest,
    Rotation, SayRequest, SelectSlotRequest, SetEntityParametersRequest, SpawnEntityRequest,
    SubscribeRequest, TeleportRequest, Value, Vec3, value::Kind,
};
use modbridge_bridge_app::{BridgeOptions, start_bridge};
use tonic::transport::{Channel, Endpoint};
use tonic::{Response, Status};

fn number(text: Option<&&str>) -> Result<f64, String> {
    let text = text.ok_or("falta um número")?;
    text.parse().map_err(|e| format!("{text}: {e}"))
}

fn place(words: &[&str]) -> Result<Option<Vec3>, String> {
    let at = |i| number(words.get(i));
    let [x, y, z] = [at(0)?, at(1)?, at(2)?];
    Ok(Some(Vec3 { x, y, z }))
}

fn plain(value: &Value) -> String {
    match &value.kind {
        Some(Kind::StringValue(v)) => v.clone(),
        Some(Kind::IntValue(v)) => v.to_string(),
        Some(Kind::DoubleValue(v)) => format!("{v:.2}"),
        Some(Kind::BoolValue(v)) => v.to_string(),
        other => format!("{other:?}"),
    }
}

fn pairs<'a>(all: impl IntoIterator<Item = (&'a String, &'a Value)>) -> String {
    let mut all: Vec<_> = (all.into_iter())
        .map(|(k, v)| format!("{k}={}", plain(v)))
        .collect();
    all.sort();
    all.join(" ")
}

fn entity(e: &EntityState) -> String {
    let p = e.position.unwrap_or_default();
    format!(
        "{} {} \"{}\" [{:.2} {:.2} {:.2}] {:.0}° vida {}/{} {} {:?} mundo {} {} {}",
        e.r#ref.as_ref().map_or("", |r| &r.id),
        e.r#type,
        e.name,
        p.x,
        p.y,
        p.z,
        e.rotation.map_or(0.0, |r| r.yaw),
        e.health,
        e.max_health,
        if e.alive { "vivo" } else { "morto" },
        e.tags,
        e.world,
        pairs(&e.parameters),
        pairs(&e.extra),
    )
}

fn many(all: &[EntityState]) -> String {
    let all: Vec<_> = all.iter().map(entity).collect();
    format!("{}\n{}", all.len(), all.join("\n"))
}

fn said<T>(answer: Result<Response<T>, Status>) -> Result<T, String> {
    let answer = answer.map(Response::into_inner);
    answer.map_err(|e| format!("{:?}: {}", e.code(), e.message()))
}

async fn obey(line: &str, session: String, channel: &Channel) -> Result<String, String> {
    let words: Vec<&str> = line.split_whitespace().collect();
    let (order, rest) = words.split_first().ok_or("nada")?;
    let mut players = PlayerClient::new(channel.clone());
    let mut world = WorldClient::new(channel.clone());
    let mut npcs = NpcClient::new(channel.clone());
    let who = |i: usize| {
        let id = rest.get(i).copied().unwrap_or("-");
        if id == "-" {
            String::new()
        } else {
            id.to_string()
        }
    };
    let ok = |_| "feito".to_string();
    match *order {
        "espera" => {
            let time = Duration::from_secs_f64(number(rest.first())?);
            tokio::time::sleep(time).await;
            Ok(String::new())
        }
        "quem" => {
            said(players.get_players(GetPlayersRequest { session }).await).map(|r| many(&r.players))
        }
        "npcs" => {
            let ask = ListNpcsRequest {
                session,
                ..ListNpcsRequest::default()
            };
            said(npcs.list_npcs(ask).await).map(|r| many(&r.npcs))
        }
        "mochila" => {
            let ask = GetInventoryRequest {
                session,
                ..GetInventoryRequest::default()
            };
            let all = said(players.get_inventory(ask).await)?;
            let mut text = format!("na mão: {} {}", all.selected_slot, pairs(&all.extra));
            for i in all.hotbar.iter().chain(&all.backpack) {
                text += &format!(
                    "\n{} {} \"{}\" {}/{} {:?} gasto {}/{} {}",
                    i.slot,
                    i.id,
                    i.name,
                    i.count,
                    i.max_count,
                    i.kinds,
                    i.durability,
                    i.max_durability,
                    pairs(&i.extra)
                );
            }
            Ok(text)
        }
        "mundo" => said(
            world
                .get_world(GetWorldRequest {
                    session,
                    ..GetWorldRequest::default()
                })
                .await,
        )
        .map(|w| format!("{} {}", w.world, pairs(&w.extra))),
        "objetos" => {
            let me = GetPlayersRequest {
                session: session.clone(),
            };
            let me = said(players.get_players(me).await)?.players;
            let ask = GetObjectsRequest {
                session,
                center: me.first().and_then(|p| p.position),
                radius_m: number(rest.first()).unwrap_or(30.0),
                ..GetObjectsRequest::default()
            };
            let all = said(world.get_objects(ask).await)?.objects;
            let all = all.iter().map(|o| {
                let p = o.position.unwrap_or_default();
                format!(
                    "{} {} \"{}\" {} [{:.2} {:.2} {:.2}] {:.1} m {} {}",
                    o.id,
                    o.kind,
                    o.name,
                    o.base,
                    p.x,
                    p.y,
                    p.z,
                    o.distance_m,
                    o.state,
                    pairs(&o.extra)
                )
            });
            Ok(all.collect::<Vec<_>>().join("\n"))
        }
        "muda" => {
            let mut parameters = std::collections::HashMap::new();
            for pair in rest.get(1..).unwrap_or_default() {
                let (name, value) = pair.split_once('=').ok_or("diga nome=valor")?;
                let kind = Some(Kind::DoubleValue(number(Some(&value))?));
                parameters.insert(name.to_string(), Value { kind });
            }
            let ask = SetEntityParametersRequest {
                session,
                entity_id: who(0),
                parameters,
            };
            said(world.set_entity_parameters(ask).await).map(ok)
        }
        "leva" => {
            let yaw = number(rest.get(4)).ok().map(|yaw| Rotation {
                yaw: yaw as f32,
                ..Rotation::default()
            });
            let ask = TeleportRequest {
                session,
                entity_id: who(0),
                position: place(rest.get(1..).unwrap_or_default())?,
                keep_rotation: yaw.is_none(),
                rotation: yaw,
                ..TeleportRequest::default()
            };
            said(players.teleport(ask).await).map(ok)
        }
        "arma" => {
            let ask = SelectSlotRequest {
                session,
                slot: number(rest.first())? as i32,
                ..SelectSlotRequest::default()
            };
            said(players.select_slot(ask).await).map(ok)
        }
        "anda" => {
            let ask = MoveToRequest {
                session,
                npc_id: who(0),
                position: place(rest.get(1..).unwrap_or_default())?,
                ..MoveToRequest::default()
            };
            said(npcs.move_to(ask).await).map(ok)
        }
        "ataca" => {
            let ask = AttackTargetRequest {
                session,
                npc_id: who(0),
                target_id: who(1),
            };
            said(npcs.attack_target(ask).await).map(ok)
        }
        "cria" => {
            let ask = SpawnEntityRequest {
                session,
                r#type: who(0),
                position: place(rest.get(1..).unwrap_or_default())?,
                rotation: number(rest.get(4)).ok().map(|yaw| Rotation {
                    yaw: yaw as f32,
                    ..Rotation::default()
                }),
                ..SpawnEntityRequest::default()
            };
            said(world.spawn_entity(ask).await).map(|e| entity(&e))
        }
        "some" => {
            let entity_id = who(0);
            said(world.despawn(DespawnRequest { session, entity_id }).await).map(ok)
        }
        "fala" => {
            let text = rest.get(1..).unwrap_or_default().join(" ");
            if who(0).is_empty() {
                let ask = ChatRequest {
                    session,
                    message: text,
                    ..ChatRequest::default()
                };
                return said(players.chat(ask).await).map(ok);
            }
            let ask = SayRequest {
                session,
                npc_id: who(0),
                text,
                ..SayRequest::default()
            };
            said(npcs.say(ask).await).map(ok)
        }
        other => Err(format!("não conheço {other}")),
    }
}

fn write(to: &Path, text: &str) {
    use std::io::Write;
    let file = std::fs::OpenOptions::new()
        .create(true)
        .append(true)
        .open(to);
    let done = file.and_then(|mut f| writeln!(f, "{text}"));
    done.expect("a pasta das respostas");
}

async fn listen(session: String, channel: Channel, to: std::path::PathBuf) {
    let began = Instant::now();
    loop {
        let ask = SubscribeRequest {
            session: session.clone(),
            ..SubscribeRequest::default()
        };
        if let Ok(events) = EventsClient::new(channel.clone()).subscribe(ask).await {
            let mut events = events.into_inner();
            while let Ok(Some(e)) = events.message().await {
                let who = e.source.map(|s| s.id).unwrap_or_default();
                let at = began.elapsed().as_secs_f32();
                write(
                    &to,
                    &format!("{at:.1}s {} {who} {}", e.r#type, pairs(&e.data)),
                );
            }
        }
        tokio::time::sleep(Duration::from_millis(300)).await;
    }
}

#[tokio::main]
async fn main() {
    let mut args = std::env::args().skip(1);
    let usage = "diga a sessão e a pasta";
    let session = args.next().expect(usage);
    let dir = std::path::PathBuf::from(args.next().expect(usage));
    let port = args.next().unwrap_or_else(|| "59999".into());
    let gamelink = format!("127.0.0.1:{port}").parse().expect("a porta");
    let options = BridgeOptions {
        gamelink,
        mock: false,
        ..BridgeOptions::for_tests()
    };
    let (bridge, to) = if let Ok(open) = std::env::var("MANDA_BRIDGE") {
        (None, open)
    } else {
        let own = start_bridge(options).await.expect("a porta está livre?");
        let to = own.control_tcp_addr().expect("Control API em TCP");
        (Some(own), to.to_string())
    };
    let channel = Endpoint::from_shared(format!("http://{to}"))
        .expect("URI")
        .connect()
        .await
        .expect("conecta");
    tokio::spawn(listen(
        session.clone(),
        channel.clone(),
        dir.join("eventos.txt"),
    ));
    let (orders, answers) = (dir.join("ordens.txt"), dir.join("respostas.txt"));
    loop {
        let text = std::fs::read_to_string(&orders).unwrap_or_default();
        if text.is_empty() {
            tokio::time::sleep(Duration::from_millis(50)).await;
            continue;
        }
        _ = std::fs::remove_file(&orders);
        for line in text.lines().map(str::trim).filter(|l| !l.is_empty()) {
            if line == "fim" {
                if let Some(own) = bridge {
                    own.shutdown("fim").await;
                }
                return;
            }
            let began = Instant::now();
            let said = obey(line, session.clone(), &channel).await;
            let ms = began.elapsed().as_millis();
            let said = said.unwrap_or_else(|e| format!("ERRO {e}"));
            write(&answers, &format!("> {line} ({ms} ms) {said}"));
        }
        write(&answers, "--");
    }
}
