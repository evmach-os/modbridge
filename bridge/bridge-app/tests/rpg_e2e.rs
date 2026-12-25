//! Protocolo 1.9 de ponta a ponta (CONTRACTS §22): as ações novas da companheira (`wait`,
//! `interact`, `use_ability`, `appearance`), o `activate` do jogador, a regra de controle e os
//! eventos de diálogo, missão, lugar e queda, pelo gRPC, com o bridge completo em processo
//! (sessão `mock-1`). Complemento do 1.9: `World.GetObjects`, `items` no fim do `interact`, o veio
//! de minério, `unlock`/`light_torch` e a estação no `craft`.

use std::time::Duration;

use mb_proto::v1::companion_client::CompanionClient;
use mb_proto::v1::control_companion_request::Action;
use mb_proto::v1::events_client::EventsClient;
use mb_proto::v1::player_client::PlayerClient;
use mb_proto::v1::player_task_request::Action as TaskAction;
use mb_proto::v1::session_client::SessionClient;
use mb_proto::v1::world_client::WorldClient;
use mb_proto::v1::{
    ChatRequest, CompanionAppearance, CompanionCraft, CompanionInteract, CompanionPickUp,
    CompanionStop, CompanionUseAbility, CompanionWait, ControlCompanionRequest, Event,
    GetCapabilitiesRequest, GetObjectsRequest, ListCompanionsRequest, PlayerActivate,
    PlayerTaskRequest, SpawnCompanionRequest, SpawnEntityRequest, SubscribeRequest, Value, Vec3,
};
use modbridge_bridge_app::{BridgeOptions, RunningBridge, start_bridge};
use tonic::Code;
use tonic::transport::{Channel, Endpoint};

const MOCK: &str = "mock-1";

async fn start() -> (RunningBridge, Channel) {
    let bridge = start_bridge(BridgeOptions::for_tests())
        .await
        .expect("o bridge inicia");
    let addr = bridge.control_tcp_addr().expect("Control API em TCP");
    let channel = Endpoint::from_shared(format!("http://{addr}"))
        .expect("URI")
        .connect()
        .await
        .expect("cliente conecta");
    (bridge, channel)
}

/// Próximo evento que satisfaz `pred` (até 10 s).
async fn next_event(
    stream: &mut tonic::Streaming<Event>,
    what: &str,
    pred: impl Fn(&Event) -> bool,
) -> Event {
    tokio::time::timeout(Duration::from_secs(10), async {
        loop {
            let ev = stream
                .message()
                .await
                .expect("stream sem erro")
                .expect("stream aberto");
            if pred(&ev) {
                return ev;
            }
        }
    })
    .await
    .unwrap_or_else(|_| panic!("{what}: nada em 10 s"))
}

fn of_type<'a>(ty: &'a str) -> impl Fn(&Event) -> bool + 'a {
    move |e| e.r#type == ty
}

fn finished<'a>(ty: &'a str, action: &'a str) -> impl Fn(&Event) -> bool + 'a {
    move |e| e.r#type == ty && e.data.get("action").and_then(Value::as_str) == Some(action)
}

fn s(e: &Event, key: &str) -> String {
    e.data
        .get(key)
        .and_then(Value::as_str)
        .unwrap_or_default()
        .to_string()
}

fn control(id: &str, action: Action) -> ControlCompanionRequest {
    ControlCompanionRequest {
        session: MOCK.into(),
        companion_id: id.into(),
        action: Some(action),
    }
}

fn chat(text: &str) -> ChatRequest {
    ChatRequest {
        session: MOCK.into(),
        message: text.into(),
        ..Default::default()
    }
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn companion_rpg_actions_control_rule_and_events() {
    let (bridge, channel) = start().await;
    let mut companion = CompanionClient::new(channel.clone());
    let mut player = PlayerClient::new(channel.clone());
    let mut session = SessionClient::new(channel.clone());
    let mut events = EventsClient::new(channel);
    let mut stream = events
        .subscribe(SubscribeRequest {
            session: MOCK.into(),
            types: vec![
                "companion.*".into(),
                "player.task_finished".into(),
                "dialogue.*".into(),
                "quest.*".into(),
                "location.*".into(),
            ],
            ..Default::default()
        })
        .await
        .expect("assinatura")
        .into_inner();

    // As capacidades novas, com as listas nos params.
    let caps = session
        .get_capabilities(GetCapabilitiesRequest {
            session: MOCK.into(),
        })
        .await
        .expect("capacidades")
        .into_inner()
        .capabilities;
    let list = |name: &str, key: &str| -> Vec<String> {
        caps.iter()
            .find(|c| c.name == name)
            .and_then(|c| c.params.get(key))
            .and_then(Value::as_list)
            .map(|l| {
                l.iter()
                    .filter_map(|v| v.as_str().map(str::to_string))
                    .collect()
            })
            .unwrap_or_default()
    };
    assert_eq!(
        list("companion.abilities", "list"),
        vec!["heal", "flames", "unlock", "light_torch"]
    );
    assert_eq!(
        list("companion.appearance", "avatars"),
        vec!["default", "red", "blue"]
    );
    for name in [
        "companion.interact",
        "events.dialogue",
        "events.quest",
        "events.location",
    ] {
        assert!(caps.iter().any(|c| c.name == name), "{name}");
    }

    let spawned = companion
        .spawn_companion(SpawnCompanionRequest {
            session: MOCK.into(),
            ..Default::default()
        })
        .await
        .expect("spawn")
        .into_inner();
    let cid = spawned.r#ref.expect("ref").id;

    // wait: resposta imediata com o modo.
    let r = companion
        .control_companion(control(&cid, Action::Wait(CompanionWait::default())))
        .await
        .expect("wait")
        .into_inner();
    assert_eq!(r.data["mode"].as_str(), Some("stay"));
    let err = companion
        .control_companion(control(
            &cid,
            Action::Wait(CompanionWait {
                radius_m: -2.0,
                ..Default::default()
            }),
        ))
        .await
        .expect_err("raio negativo");
    assert_eq!(err.code(), Code::InvalidArgument);

    // interact com o baú: aceita na hora, fim no evento com kind/state.
    let r = companion
        .control_companion(control(
            &cid,
            Action::Interact(CompanionInteract {
                entity_id: "mock:chest".into(),
                position: None,
            }),
        ))
        .await
        .expect("interact")
        .into_inner();
    assert_eq!(r.data["accepted"].as_bool(), Some(true));
    let fin = next_event(
        &mut stream,
        "interact",
        finished("companion.action_finished", "interact"),
    )
    .await;
    assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
    assert_eq!(s(&fin, "kind"), "container");
    assert_eq!(s(&fin, "state"), "open");

    // use_ability heal (nela mesma).
    companion
        .control_companion(control(
            &cid,
            Action::UseAbility(CompanionUseAbility {
                ability: "heal".into(),
                ..Default::default()
            }),
        ))
        .await
        .expect("heal");
    let fin = next_event(
        &mut stream,
        "use_ability",
        finished("companion.action_finished", "use_ability"),
    )
    .await;
    assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
    assert_eq!(s(&fin, "ability"), "heal");
    let err = companion
        .control_companion(control(
            &cid,
            Action::UseAbility(CompanionUseAbility::default()),
        ))
        .await
        .expect_err("sem ability");
    assert_eq!(err.code(), Code::InvalidArgument);

    // appearance: aceita os nomes declarados; outro → INVALID_ARGUMENT unknown_avatar.
    let r = companion
        .control_companion(control(
            &cid,
            Action::Appearance(CompanionAppearance {
                avatar: "blue".into(),
            }),
        ))
        .await
        .expect("appearance")
        .into_inner();
    assert_eq!(r.data["avatar"].as_str(), Some("blue"));
    let err = companion
        .control_companion(control(
            &cid,
            Action::Appearance(CompanionAppearance {
                avatar: "dourado".into(),
            }),
        ))
        .await
        .expect_err("avatar desconhecido");
    assert_eq!(err.code(), Code::InvalidArgument);
    assert!(
        err.message().contains("unknown_avatar"),
        "{}",
        err.message()
    );

    // activate do jogador: o baú (aberto pela companheira) fecha.
    let r = player
        .task(PlayerTaskRequest {
            session: MOCK.into(),
            action: Some(TaskAction::Activate(PlayerActivate {
                entity_id: String::new(),
                position: Some(Vec3::new(2.0, 64.0, -3.0)),
            })),
            ..Default::default()
        })
        .await
        .expect("activate")
        .into_inner();
    assert_eq!(r.data["accepted"].as_bool(), Some(true));
    let fin = next_event(
        &mut stream,
        "activate",
        finished("player.task_finished", "activate"),
    )
    .await;
    assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
    assert_eq!(s(&fin, "target"), "mock:chest");
    assert_eq!(s(&fin, "state"), "closed");

    // Regra de controle: o diálogo segura a companheira; ordens → UNAVAILABLE com a causa.
    player
        .chat(chat("/mb dialogue Que dia bonito"))
        .await
        .expect("dialogue");
    let line = next_event(&mut stream, "dialogue.line", of_type("dialogue.line")).await;
    assert_eq!(s(&line, "text"), "Que dia bonito");
    let rel = next_event(
        &mut stream,
        "released",
        of_type("companion.control_released"),
    )
    .await;
    assert_eq!(s(&rel, "cause"), "dialogue");
    let err = companion
        .control_companion(control(&cid, Action::Stop(CompanionStop::default())))
        .await
        .expect_err("o jogo segura a companheira");
    assert_eq!(err.code(), Code::Unavailable);
    assert!(err.message().contains("(dialogue)"), "{}", err.message());
    let listed = companion
        .list_companions(ListCompanionsRequest {
            session: MOCK.into(),
        })
        .await
        .expect("list")
        .into_inner()
        .companions;
    assert_eq!(listed[0].extra["control"].as_str(), Some("game"));
    let back = next_event(
        &mut stream,
        "restored",
        of_type("companion.control_restored"),
    )
    .await;
    assert_eq!(s(&back, "cause"), "dialogue");
    companion
        .control_companion(control(&cid, Action::Stop(CompanionStop::default())))
        .await
        .expect("de volta ao host");

    // Queda: downed → recovered (2 s).
    player.chat(chat("/mb downed")).await.expect("downed");
    let down = next_event(&mut stream, "downed", of_type("companion.downed")).await;
    assert_eq!(s(&down, "cause"), "damage");
    next_event(&mut stream, "recovered", of_type("companion.recovered")).await;

    // Missão e lugar.
    player
        .chat(chat("/mb quest mock:q 100"))
        .await
        .expect("quest");
    let q = next_event(&mut stream, "quest", of_type("quest.updated")).await;
    assert_eq!(s(&q, "state"), "completed");
    player
        .chat(chat("/mb location mock:inn interior"))
        .await
        .expect("location");
    let l = next_event(&mut stream, "location", of_type("location.changed")).await;
    assert_eq!(s(&l, "location"), "mock:inn");
    assert_eq!(s(&l, "kind"), "interior");
    assert_eq!(s(&l, "previous"), "mock:town");

    bridge.shutdown("fim do teste").await;
}

fn items(e: &Event) -> Vec<String> {
    e.data
        .get("items")
        .and_then(Value::as_list)
        .map(|l| {
            l.iter()
                .filter_map(|v| v.as_str().map(str::to_string))
                .collect()
        })
        .unwrap_or_default()
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn world_objects_items_station_unlock_and_torch() {
    let (bridge, channel) = start().await;
    let mut companion = CompanionClient::new(channel.clone());
    let mut world = WorldClient::new(channel.clone());
    let mut events = EventsClient::new(channel);
    let mut stream = events
        .subscribe(SubscribeRequest {
            session: MOCK.into(),
            types: vec!["companion.*".into()],
            ..Default::default()
        })
        .await
        .expect("assinatura")
        .into_inner();

    // GetObjects: do mais perto para o mais longe, com kinds/estação/fechadura.
    let all = world
        .get_objects(GetObjectsRequest {
            session: MOCK.into(),
            ..Default::default()
        })
        .await
        .expect("get_objects")
        .into_inner();
    let by_id = |id: &str| all.objects.iter().find(|o| o.id == id).cloned();
    let forge = by_id("mock:forge").expect("forja");
    assert_eq!(forge.kind, "station");
    assert_eq!(forge.extra["station"].as_str(), Some("forge"));
    assert_eq!(by_id("mock:ore_vein").expect("veio").kind, "ore_vein");
    let strongbox = by_id("mock:strongbox").expect("cofre");
    assert!(strongbox.locked);
    assert_eq!(strongbox.lock_level, "adept");
    let d: Vec<f64> = all.objects.iter().map(|o| o.distance_m).collect();
    assert!(d.windows(2).all(|p| p[0] <= p[1]), "{d:?}");
    let doors = world
        .get_objects(GetObjectsRequest {
            session: MOCK.into(),
            kinds: vec!["door".into()],
            limit: 1,
            ..Default::default()
        })
        .await
        .expect("só portas")
        .into_inner();
    assert_eq!(doors.objects.len(), 1);
    assert_eq!(doors.objects[0].kind, "door");
    assert!(doors.truncated);
    // Validação no bridge.
    for bad in [
        GetObjectsRequest {
            session: MOCK.into(),
            radius_m: 100.0,
            ..Default::default()
        },
        GetObjectsRequest {
            session: MOCK.into(),
            limit: 1000,
            ..Default::default()
        },
    ] {
        let err = world.get_objects(bad).await.expect_err("inválido");
        assert_eq!(err.code(), Code::InvalidArgument);
    }

    let spawned = companion
        .spawn_companion(SpawnCompanionRequest {
            session: MOCK.into(),
            ..Default::default()
        })
        .await
        .expect("spawn")
        .into_inner();
    let cid = spawned.r#ref.expect("ref").id;
    let pos = spawned.position.expect("posição");

    // Veio sem picareta → missing_tool.
    companion
        .control_companion(control(
            &cid,
            Action::Interact(CompanionInteract {
                entity_id: "mock:ore_vein".into(),
                position: None,
            }),
        ))
        .await
        .expect("interact veio");
    let fin = next_event(
        &mut stream,
        "veio",
        finished("companion.action_finished", "interact"),
    )
    .await;
    assert_eq!(s(&fin, "reason"), "missing_tool", "{fin:?}");

    // Ela pega uma picareta e uma gazua do chão.
    for item in ["mock:item/iron_pickaxe", "mock:item/lockpick"] {
        let ground = world
            .spawn_entity(SpawnEntityRequest {
                session: MOCK.into(),
                r#type: item.into(),
                position: Some(Vec3::new(pos.x + 1.0, pos.y, pos.z)),
                ..Default::default()
            })
            .await
            .expect("item no chão")
            .into_inner();
        companion
            .control_companion(control(
                &cid,
                Action::PickUp(CompanionPickUp {
                    entity_id: ground.r#ref.expect("ref").id,
                    ..Default::default()
                }),
            ))
            .await
            .expect("pick_up");
        let done = next_event(
            &mut stream,
            "pick_up",
            finished("companion.action_finished", "pick_up"),
        )
        .await;
        assert_eq!(done.data["success"].as_bool(), Some(true), "{item}");
    }

    // Minerar = interagir: o fim diz o que ela obteve.
    companion
        .control_companion(control(
            &cid,
            Action::Interact(CompanionInteract {
                entity_id: "mock:ore_vein".into(),
                position: None,
            }),
        ))
        .await
        .expect("minerar");
    let fin = next_event(
        &mut stream,
        "minerar",
        finished("companion.action_finished", "interact"),
    )
    .await;
    assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
    assert_eq!(items(&fin), vec!["mock:ore x1"]);

    // Fabricar na forja (station vazio = a mais perto que serve).
    companion
        .control_companion(control(
            &cid,
            Action::Craft(CompanionCraft {
                item: "iron_dagger".into(),
                count: 1,
                station: String::new(),
            }),
        ))
        .await
        .expect("craft");
    let fin = next_event(
        &mut stream,
        "craft",
        finished("companion.action_finished", "craft"),
    )
    .await;
    assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
    assert_eq!(s(&fin, "station"), "forge");

    // Destrancar o cofre e saquear.
    companion
        .control_companion(control(
            &cid,
            Action::UseAbility(CompanionUseAbility {
                ability: "unlock".into(),
                target_id: "mock:strongbox".into(),
                position: None,
            }),
        ))
        .await
        .expect("unlock");
    let fin = next_event(
        &mut stream,
        "unlock",
        finished("companion.action_finished", "use_ability"),
    )
    .await;
    assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
    companion
        .control_companion(control(
            &cid,
            Action::Interact(CompanionInteract {
                entity_id: "mock:strongbox".into(),
                position: None,
            }),
        ))
        .await
        .expect("abrir cofre");
    let fin = next_event(
        &mut stream,
        "cofre",
        finished("companion.action_finished", "interact"),
    )
    .await;
    assert_eq!(items(&fin), vec!["mock:gold x3"], "{fin:?}");

    // Tocha na mão.
    companion
        .control_companion(control(
            &cid,
            Action::UseAbility(CompanionUseAbility {
                ability: "light_torch".into(),
                ..Default::default()
            }),
        ))
        .await
        .expect("tocha");
    let fin = next_event(
        &mut stream,
        "tocha",
        finished("companion.action_finished", "use_ability"),
    )
    .await;
    assert_eq!(s(&fin, "state"), "lit", "{fin:?}");

    bridge.shutdown("fim do teste").await;
}
