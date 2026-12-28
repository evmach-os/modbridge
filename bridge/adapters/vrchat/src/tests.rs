//! Testes de unidade do adaptador do VRChat (sem rede, exceto o servidor HTTP local).

use std::collections::HashMap;
use std::net::{Ipv4Addr, SocketAddr};
use std::time::Duration;

use mb_proto::v1::command::Op;
use mb_proto::v1::command_result::Payload;
use mb_proto::v1::{
    AttackRequest, ChatRequest, GetPlayersRequest, JumpRequest, LookRequest, PlayAnimationRequest,
    ResultCode, Rotation, SetEntityParametersRequest, SetMovementRequest, TeleportRequest,
    UseItemRequest, Value, Vec3, look_request,
};
use rosc::OscType;

use super::*;
use crate::commands::{Ctx, Plan, parse_emote, plan};
use crate::osc::{ParamKind, osc_to_value, value_to_osc};
use crate::oscquery::{handle_request, host_info, parse_vrchat_avatar, root_tree, route};
use crate::state::{AvatarState, TreeParam};

fn ctx<'a>(avatar: &'a AvatarState, config: &'a VrchatConfig) -> Ctx<'a> {
    Ctx {
        avatar,
        config,
        session_id: "vrchat-1",
        osc_active: true,
    }
}

fn run(op: Op) -> Plan {
    let avatar = AvatarState::new();
    let config = VrchatConfig::default();
    plan(op, &ctx(&avatar, &config))
}

fn code(p: &Plan) -> ResultCode {
    ResultCode::try_from(p.result.code).expect("código válido")
}

fn sends(p: &Plan) -> Vec<(&str, Vec<OscType>)> {
    p.sends
        .iter()
        .map(|(a, v)| (a.as_str(), v.clone()))
        .collect()
}

// ----------------------------------------------------------------------
// Capacidades / Hello
// ----------------------------------------------------------------------

#[test]
fn capabilities_follow_contract() {
    let config = VrchatConfig::default();
    let caps = capabilities(&config, None);
    let names: Vec<&str> = caps.iter().map(|c| c.name.as_str()).collect();
    assert_eq!(
        names,
        vec![
            "player.query",
            "player.movement",
            "player.look",
            "player.jump",
            "player.chat",
            "player.use_item",
            "entity.parameters",
            "npc.animation"
        ]
    );
    let look = caps.iter().find(|c| c.name == "player.look").expect("look");
    assert_eq!(
        look.params.get("convention").and_then(Value::as_str),
        Some("relative-only")
    );
    assert_eq!(
        look.params.get("deg_per_sec").and_then(Value::as_f64),
        Some(90.0)
    );
    let params = caps
        .iter()
        .find(|c| c.name == "entity.parameters")
        .expect("params");
    assert!(
        params.params.get("writable").is_none(),
        "sem avatar conhecido, sem lista"
    );

    let writable = vec!["Emote".to_string(), "Wave".to_string()];
    let caps = capabilities(&config, Some(writable.as_slice()));
    let params = caps
        .iter()
        .find(|c| c.name == "entity.parameters")
        .expect("params");
    let list: Vec<&str> = params
        .params
        .get("writable")
        .and_then(Value::as_list)
        .map(|l| l.iter().filter_map(Value::as_str).collect())
        .unwrap_or_default();
    assert_eq!(list, vec!["Emote", "Wave"]);

    let h = hello("vrchat-osc-1", 1234, &config, true);
    assert_eq!(h.game, "vrchat");
    assert_eq!(h.side(), mb_proto::v1::Side::Both);
    assert_eq!(h.process_id, 1234);
    assert_eq!(h.extra.get("oscquery").and_then(Value::as_bool), Some(true));
    assert_eq!(
        h.extra.get("osc_active").and_then(Value::as_bool),
        Some(false)
    );
    assert_eq!(
        h.protocol_version.map(|v| v.minor),
        Some(mb_proto::PROTOCOL_MINOR)
    );
}

#[test]
fn adapter_declares_capabilities_and_routes_to_the_only_link() {
    let a = VrchatAdapter;
    assert_eq!(a.game(), "vrchat");
    assert_eq!(a.capabilities(), CAPABILITIES);
    assert_eq!(a.route(&Op::Jump(JumpRequest::default())), RouteTarget::Any);
    for c in CAPABILITIES {
        assert!(
            mb_core::capability::GAME_CAPABILITIES.contains(c),
            "{c} é capacidade de jogo"
        );
    }
}

#[test]
fn config_defaults() {
    let c = VrchatConfig::default();
    assert_eq!(c.osc_send.to_string(), DEFAULT_OSC_SEND);
    assert_eq!(c.osc_listen.to_string(), DEFAULT_OSC_LISTEN);
    assert!(c.oscquery && c.detect_process);
    assert_eq!(c.traffic_timeout, Duration::from_secs(10));
    assert_eq!(c.process_poll, Duration::from_secs(2));
    assert!(c.effective_service_name().starts_with("ModBridge-"));
    let bad = VrchatConfig {
        look_deg_per_sec: -1.0,
        ..VrchatConfig::default()
    };
    assert_eq!(bad.effective_look_deg_per_sec(), DEFAULT_LOOK_DEG_PER_SEC);
}

// ----------------------------------------------------------------------
// OSC ↔ Value
// ----------------------------------------------------------------------

#[test]
fn osc_values_convert_both_ways() {
    assert_eq!(
        osc_to_value(&OscType::Bool(true)),
        Some((Value::bool(true), ParamKind::Bool))
    );
    assert_eq!(
        osc_to_value(&OscType::Int(7)),
        Some((Value::int(7), ParamKind::Int))
    );
    assert_eq!(
        osc_to_value(&OscType::Float(0.5)),
        Some((Value::double(0.5), ParamKind::Float))
    );
    assert_eq!(osc_to_value(&OscType::String("x".into())), None);

    // Sem tipo conhecido: o tipo do valor decide.
    let (osc, v, k) = value_to_osc(&Value::bool(true), None).expect("bool");
    assert_eq!(
        (osc, v, k),
        (OscType::Bool(true), Value::bool(true), ParamKind::Bool)
    );
    let (osc, _, k) = value_to_osc(&Value::int(3), None).expect("int");
    assert_eq!((osc, k), (OscType::Int(3), ParamKind::Int));
    let (osc, _, k) = value_to_osc(&Value::double(0.25), None).expect("double");
    assert_eq!((osc, k), (OscType::Float(0.25), ParamKind::Float));
    assert!(value_to_osc(&Value::string("x"), None).is_err());

    // Tipo conhecido manda: int → float, double inteiro → int, 0/1 → bool.
    let (osc, v, _) = value_to_osc(&Value::int(1), Some(ParamKind::Float)).expect("float");
    assert_eq!(osc, OscType::Float(1.0));
    assert_eq!(v, Value::double(1.0));
    let (osc, _, _) = value_to_osc(&Value::double(4.0), Some(ParamKind::Int)).expect("int");
    assert_eq!(osc, OscType::Int(4));
    assert!(value_to_osc(&Value::double(4.5), Some(ParamKind::Int)).is_err());
    let (osc, _, _) = value_to_osc(&Value::int(1), Some(ParamKind::Bool)).expect("bool");
    assert_eq!(osc, OscType::Bool(true));
    assert!(value_to_osc(&Value::int(2), Some(ParamKind::Bool)).is_err());
    assert!(value_to_osc(&Value::double(f64::NAN), Some(ParamKind::Float)).is_err());
    // Float normalizado para precisão simples (como o VRChat devolve).
    let (_, v, _) = value_to_osc(&Value::double(0.1), Some(ParamKind::Float)).expect("float");
    assert_eq!(v, Value::double(f64::from(0.1f32)));

    assert_eq!(ParamKind::from_type_tag("T"), Some(ParamKind::Bool));
    assert_eq!(ParamKind::from_type_tag("F"), Some(ParamKind::Bool));
    assert_eq!(ParamKind::from_type_tag("i"), Some(ParamKind::Int));
    assert_eq!(ParamKind::from_type_tag("f"), Some(ParamKind::Float));
    assert_eq!(ParamKind::from_type_tag("s"), None);
}

#[test]
fn osc_encode_decode_roundtrip_with_bundle() {
    let packet = rosc::OscPacket::Bundle(rosc::OscBundle {
        timetag: rosc::OscTime::from((0u32, 1u32)),
        content: vec![
            osc::message("/avatar/parameters/A", vec![OscType::Int(1)]),
            osc::message("/avatar/parameters/B", vec![OscType::Bool(false)]),
        ],
    });
    let bytes = osc::encode(&packet).expect("codifica");
    let messages = osc::decode(&bytes).expect("decodifica");
    let addrs: Vec<&str> = messages.iter().map(|m| m.addr.as_str()).collect();
    assert_eq!(addrs, vec!["/avatar/parameters/A", "/avatar/parameters/B"]);
    assert!(osc::decode(b"lixo").is_err());
}

// ----------------------------------------------------------------------
// Comandos → OSC
// ----------------------------------------------------------------------

#[test]
fn movement_maps_to_axes_and_releases_after_duration() {
    let p = run(Op::SetMovement(SetMovementRequest {
        forward: 1.0,
        strafe: -0.5,
        sprint: true,
        duration_ms: 300,
        ..Default::default()
    }));
    assert_eq!(code(&p), ResultCode::Ok);
    assert_eq!(
        sends(&p),
        vec![
            ("/input/Vertical", vec![OscType::Float(1.0)]),
            ("/input/Horizontal", vec![OscType::Float(-0.5)]),
            ("/input/Run", vec![OscType::Int(1)]),
        ]
    );
    let timers: Vec<(&str, OscType, Duration)> = p
        .timers
        .iter()
        .map(|(a, v, d)| (a.as_str(), v.clone(), *d))
        .collect();
    assert_eq!(
        timers,
        vec![
            (
                "/input/Vertical",
                OscType::Float(0.0),
                Duration::from_millis(300)
            ),
            (
                "/input/Horizontal",
                OscType::Float(0.0),
                Duration::from_millis(300)
            ),
            ("/input/Run", OscType::Int(0), Duration::from_millis(300)),
        ]
    );

    // Sem duração: mantém até o próximo comando; valores fora do intervalo são limitados.
    let p = run(Op::SetMovement(SetMovementRequest {
        forward: 3.0,
        sneak: true,
        ..Default::default()
    }));
    assert_eq!(sends(&p)[0], ("/input/Vertical", vec![OscType::Float(1.0)]));
    assert!(p.timers.is_empty());
    assert!(p.result.message.contains("sneak"), "{}", p.result.message);

    // Tudo zero solta.
    let p = run(Op::SetMovement(SetMovementRequest::default()));
    assert_eq!(sends(&p)[2], ("/input/Run", vec![OscType::Int(0)]));
    assert!(p.result.message.contains("solto"));

    let p = run(Op::SetMovement(SetMovementRequest {
        forward: f32::NAN,
        ..Default::default()
    }));
    assert_eq!(code(&p), ResultCode::InvalidArgument);
}

#[test]
fn look_delta_uses_calibrated_time_and_absolute_is_rejected() {
    let p = run(Op::Look(LookRequest {
        target: Some(look_request::Target::Delta(Rotation::new(45.0, 0.0))),
        ..Default::default()
    }));
    assert_eq!(code(&p), ResultCode::Ok);
    assert_eq!(
        sends(&p),
        vec![("/input/LookHorizontal", vec![OscType::Float(1.0)])]
    );
    // 45° a 90 °/s = 500 ms.
    assert_eq!(
        p.timers,
        vec![(
            "/input/LookHorizontal".to_string(),
            OscType::Float(0.0),
            Duration::from_millis(500)
        )]
    );

    let p = run(Op::Look(LookRequest {
        target: Some(look_request::Target::Delta(Rotation::new(-90.0, 10.0))),
        ..Default::default()
    }));
    assert_eq!(
        sends(&p),
        vec![("/input/LookHorizontal", vec![OscType::Float(-1.0)])]
    );
    assert_eq!(p.timers[0].2, Duration::from_millis(1000));
    assert!(p.result.message.contains("pitch"), "{}", p.result.message);

    for target in [
        look_request::Target::Rotation(Rotation::new(10.0, 0.0)),
        look_request::Target::Position(Vec3::new(1.0, 2.0, 3.0)),
        look_request::Target::EntityId("x".into()),
    ] {
        let p = run(Op::Look(LookRequest {
            target: Some(target),
            ..Default::default()
        }));
        assert_eq!(code(&p), ResultCode::InvalidArgument);
        assert!(
            p.result.message.contains("relativo"),
            "{}",
            p.result.message
        );
        assert!(p.sends.is_empty());
    }
    let p = run(Op::Look(LookRequest::default()));
    assert_eq!(code(&p), ResultCode::InvalidArgument);

    // Calibração configurável.
    let avatar = AvatarState::new();
    let config = VrchatConfig {
        look_deg_per_sec: 180.0,
        ..VrchatConfig::default()
    };
    let p = plan(
        Op::Look(LookRequest {
            target: Some(look_request::Target::Delta(Rotation::new(90.0, 0.0))),
            ..Default::default()
        }),
        &ctx(&avatar, &config),
    );
    assert_eq!(p.timers[0].2, Duration::from_millis(500));
}

#[test]
fn jump_chat_and_use_item() {
    let p = run(Op::Jump(JumpRequest::default()));
    assert_eq!(sends(&p), vec![("/input/Jump", vec![OscType::Int(1)])]);
    assert_eq!(
        p.timers,
        vec![(
            "/input/Jump".to_string(),
            OscType::Int(0),
            Duration::from_millis(100)
        )]
    );

    let p = run(Op::Chat(ChatRequest {
        message: "olá".into(),
        ..Default::default()
    }));
    assert_eq!(
        sends(&p),
        vec![(
            "/chatbox/input",
            vec![
                OscType::String("olá".into()),
                OscType::Bool(true),
                OscType::Bool(false)
            ]
        )]
    );
    let long: String = "x".repeat(200);
    let p = run(Op::Chat(ChatRequest {
        message: long,
        ..Default::default()
    }));
    assert_eq!(code(&p), ResultCode::Ok);
    match &p.sends[0].1[0] {
        OscType::String(s) => assert_eq!(s.chars().count(), CHATBOX_MAX_CHARS),
        other => panic!("esperava texto, veio {other:?}"),
    }
    assert!(p.result.message.contains("cortado"), "{}", p.result.message);
    let p = run(Op::Chat(ChatRequest::default()));
    assert_eq!(code(&p), ResultCode::InvalidArgument);

    let p = run(Op::UseItem(UseItemRequest {
        hand: "off".into(),
        hold_ms: 750,
        ..Default::default()
    }));
    assert_eq!(sends(&p), vec![("/input/UseLeft", vec![OscType::Int(1)])]);
    assert_eq!(p.timers[0].2, Duration::from_millis(750));
    let p = run(Op::UseItem(UseItemRequest::default()));
    assert_eq!(sends(&p), vec![("/input/UseRight", vec![OscType::Int(1)])]);
    let p = run(Op::UseItem(UseItemRequest {
        hand: "pé".into(),
        ..Default::default()
    }));
    assert_eq!(code(&p), ResultCode::InvalidArgument);
}

#[test]
fn other_players_are_not_found_and_other_ops_unsupported() {
    let p = run(Op::Jump(JumpRequest {
        player_id: "outro".into(),
        ..Default::default()
    }));
    assert_eq!(code(&p), ResultCode::NotFound);
    let p = run(Op::Jump(JumpRequest {
        player_id: LOCAL_PLAYER_ID.into(),
        ..Default::default()
    }));
    assert_eq!(code(&p), ResultCode::Ok);
    for op in [
        Op::Teleport(TeleportRequest::default()),
        Op::Attack(AttackRequest::default()),
        Op::GetWorld(Default::default()),
        Op::ListNpcs(Default::default()),
        // Protocolo 1.3: o VRChat não tem inventário.
        Op::GetInventory(Default::default()),
        Op::SelectSlot(Default::default()),
        Op::SwapHands(Default::default()),
        // Protocolo 1.4: nem companheiro.
        Op::GetCompanionInventory(Default::default()),
    ] {
        let p = run(op);
        assert_eq!(code(&p), ResultCode::Unsupported);
        assert!(p.sends.is_empty());
    }
}

fn set_params(avatar: &AvatarState, pairs: &[(&str, Value)]) -> Plan {
    let config = VrchatConfig::default();
    plan(
        Op::SetEntityParameters(SetEntityParametersRequest {
            session: String::new(),
            entity_id: String::new(),
            parameters: pairs
                .iter()
                .map(|(k, v)| ((*k).to_string(), v.clone()))
                .collect(),
        }),
        &ctx(avatar, &config),
    )
}

#[test]
fn set_entity_parameters_uses_known_types_and_rejects_readonly() {
    let mut avatar = AvatarState::new();
    // Sem tipos conhecidos: o tipo do valor decide.
    let p = set_params(
        &avatar,
        &[("Wave", Value::bool(true)), ("Emote", Value::int(2))],
    );
    assert_eq!(code(&p), ResultCode::Ok);
    assert_eq!(
        sends(&p),
        vec![
            ("/avatar/parameters/Emote", vec![OscType::Int(2)]),
            ("/avatar/parameters/Wave", vec![OscType::Bool(true)]),
        ]
    );
    assert!(p.reply_with_player);
    assert_eq!(p.params.len(), 2);

    // Tipo aprendido do VRChat (float) prevalece sobre o do valor (int).
    avatar.apply_incoming("Color", Value::double(0.0), ParamKind::Float);
    let p = set_params(&avatar, &[("Color", Value::int(1))]);
    assert_eq!(
        sends(&p),
        vec![("/avatar/parameters/Color", vec![OscType::Float(1.0)])]
    );

    // Parâmetros só de leitura (embutidos ou ACCESS = 1 no OSCQuery).
    let p = set_params(&avatar, &[("VelocityX", Value::double(1.0))]);
    assert_eq!(code(&p), ResultCode::InvalidArgument);
    avatar.learn_tree(&[TreeParam {
        name: "Locked".into(),
        kind: Some(ParamKind::Bool),
        readonly: true,
        value: None,
    }]);
    let p = set_params(&avatar, &[("Locked", Value::bool(true))]);
    assert_eq!(code(&p), ResultCode::InvalidArgument);

    // Nome desconhecido do avatar: envia, mas avisa.
    let p = set_params(&avatar, &[("Nope", Value::bool(true))]);
    assert_eq!(code(&p), ResultCode::Ok);
    assert!(p.result.message.contains("Nope"), "{}", p.result.message);

    // Nome inválido, valor sem tipo, pedido vazio, outra entidade.
    let p = set_params(&avatar, &[("a b", Value::bool(true))]);
    assert_eq!(code(&p), ResultCode::InvalidArgument);
    let p = set_params(&avatar, &[("S", Value::string("x"))]);
    assert_eq!(code(&p), ResultCode::InvalidArgument);
    let p = set_params(&avatar, &[]);
    assert_eq!(code(&p), ResultCode::InvalidArgument);
    let config = VrchatConfig::default();
    let p = plan(
        Op::SetEntityParameters(SetEntityParametersRequest {
            entity_id: "npc-1".into(),
            parameters: [("A".to_string(), Value::bool(true))].into_iter().collect(),
            ..Default::default()
        }),
        &ctx(&avatar, &config),
    );
    assert_eq!(code(&p), ResultCode::NotFound);
}

#[test]
fn play_animation_emote_maps_to_vrcemote() {
    assert_eq!(parse_emote("emote:3"), Some(3));
    assert_eq!(parse_emote(" Emote : 8 "), Some(8));
    assert_eq!(parse_emote("emote:256"), None);
    assert_eq!(parse_emote("wave"), None);

    let p = run(Op::PlayAnimation(PlayAnimationRequest {
        animation: "emote:2".into(),
        duration_ms: 1500,
        ..Default::default()
    }));
    assert_eq!(code(&p), ResultCode::Ok);
    assert_eq!(
        sends(&p),
        vec![("/avatar/parameters/VRCEmote", vec![OscType::Int(2)])]
    );
    assert_eq!(
        p.timers,
        vec![(
            "/avatar/parameters/VRCEmote".to_string(),
            OscType::Int(0),
            Duration::from_millis(1500)
        )]
    );
    // Sem duração: volta a 0 depois de `emote_reset`; com loop: fica.
    let p = run(Op::PlayAnimation(PlayAnimationRequest {
        animation: "emote:1".into(),
        ..Default::default()
    }));
    assert_eq!(p.timers[0].2, VrchatConfig::default().emote_reset);
    let p = run(Op::PlayAnimation(PlayAnimationRequest {
        animation: "emote:1".into(),
        r#loop: true,
        ..Default::default()
    }));
    assert!(p.timers.is_empty());
    let p = run(Op::PlayAnimation(PlayAnimationRequest {
        animation: "dance".into(),
        ..Default::default()
    }));
    assert_eq!(code(&p), ResultCode::InvalidArgument);
    let p = run(Op::PlayAnimation(PlayAnimationRequest {
        npc_id: "npc-1".into(),
        animation: "emote:1".into(),
        ..Default::default()
    }));
    assert_eq!(code(&p), ResultCode::NotFound);
}

// ----------------------------------------------------------------------
// Estado do avatar
// ----------------------------------------------------------------------

#[test]
fn avatar_state_splits_parameters_and_readonly_and_batches_events() {
    let mut a = AvatarState::new();
    a.change_avatar("avtr_1");
    assert!(a.apply_incoming("Wave", Value::bool(true), ParamKind::Bool));
    assert!(
        !a.apply_incoming("Wave", Value::bool(true), ParamKind::Bool),
        "mesmo valor"
    );
    a.apply_incoming("VelocityX", Value::double(1.5), ParamKind::Float);
    a.apply_incoming("VelocityZ", Value::double(-2.0), ParamKind::Float);
    a.apply_incoming("Grounded", Value::bool(true), ParamKind::Bool);
    a.apply_incoming("Upright", Value::double(0.6), ParamKind::Float);

    let p = a.player_state("vrchat-1", true);
    assert_eq!(
        p.r#ref.as_ref().map(|r| r.id.as_str()),
        Some(LOCAL_PLAYER_ID)
    );
    assert_eq!(p.r#ref.as_ref().map(|r| r.game.as_str()), Some("vrchat"));
    assert_eq!(p.parameters.get("Wave"), Some(&Value::bool(true)));
    assert!(
        !p.parameters.contains_key("VelocityX"),
        "só leitura vai em extra"
    );
    assert_eq!(p.extra.get("VelocityX"), Some(&Value::double(1.5)));
    assert_eq!(
        p.extra.get("avatar_id").and_then(Value::as_str),
        Some("avtr_1")
    );
    assert_eq!(p.velocity.as_ref().map(|v| (v.x, v.z)), Some((1.5, -2.0)));
    assert!(p.position.is_none(), "o OSC do VRChat não expõe posição");
    assert_eq!(p.pose, "crouching");
    assert!(p.tags.iter().any(|t| t == "local"));

    let ev = a.take_event("vrchat-1").expect("evento agrupado");
    assert_eq!(ev.r#type, "entity.parameters_changed");
    assert_eq!(
        ev.data.get("avatar_id").and_then(Value::as_str),
        Some("avtr_1")
    );
    let changed = ev
        .data
        .get("changed")
        .and_then(Value::as_map)
        .expect("changed");
    assert_eq!(changed.len(), 5);
    assert!(a.take_event("vrchat-1").is_none(), "nada pendente");
    assert!(a.take_dirty());
    assert!(!a.take_dirty());

    assert_eq!(a.writable_names(), vec!["Wave".to_string()]);

    // Poses.
    a.apply_incoming("Upright", Value::double(1.0), ParamKind::Float);
    assert_eq!(a.pose(), "standing");
    a.apply_incoming("Upright", Value::double(0.3), ParamKind::Float);
    assert_eq!(a.pose(), "prone");
    a.apply_incoming("Grounded", Value::bool(false), ParamKind::Bool);
    assert_eq!(a.pose(), "airborne");
    a.apply_incoming("Seated", Value::bool(true), ParamKind::Bool);
    assert_eq!(a.pose(), "sitting");
    a.apply_incoming("AFK", Value::bool(true), ParamKind::Bool);
    assert_eq!(a.pose(), "afk");

    // Troca de avatar esquece os parâmetros.
    a.change_avatar("avtr_2");
    assert!(a.player_state("vrchat-1", false).parameters.is_empty());
    assert!(a.writable_names().is_empty());
}

#[test]
fn learn_tree_sets_types_readonly_and_initial_values_without_events() {
    let mut a = AvatarState::new();
    let changed = a.learn_tree(&[
        TreeParam {
            name: "Go/Float".into(),
            kind: Some(ParamKind::Float),
            readonly: false,
            value: Some(Value::double(0.5)),
        },
        TreeParam {
            name: "IsLocal".into(),
            kind: Some(ParamKind::Bool),
            readonly: true,
            value: Some(Value::bool(true)),
        },
    ]);
    assert!(changed);
    assert_eq!(a.kind_of("Go/Float"), Some(ParamKind::Float));
    assert!(a.is_readonly("IsLocal"));
    assert_eq!(a.value("Go/Float"), Some(&Value::double(0.5)));
    assert!(a.take_event("s").is_none(), "estado inicial não é mudança");
    assert_eq!(a.writable_names(), vec!["Go/Float".to_string()]);
}

// ----------------------------------------------------------------------
// OSCQuery
// ----------------------------------------------------------------------

#[test]
fn oscquery_routes_tree_and_host_info() {
    let tree = root_tree();
    let info = host_info(
        "ModBridge-1",
        std::net::IpAddr::V4(Ipv4Addr::LOCALHOST),
        12345,
    );

    let r = route("/", &tree, &info);
    assert_eq!(r.status, 200);
    let json: serde_json::Value = serde_json::from_str(&r.body).expect("JSON");
    assert_eq!(json["FULL_PATH"], "/");
    assert_eq!(json["CONTENTS"]["avatar"]["FULL_PATH"], "/avatar");
    assert_eq!(
        json["CONTENTS"]["avatar"]["CONTENTS"]["change"]["TYPE"],
        "s"
    );

    let r = route("/?HOST_INFO", &tree, &info);
    let json: serde_json::Value = serde_json::from_str(&r.body).expect("JSON");
    assert_eq!(json["NAME"], "ModBridge-1");
    assert_eq!(json["OSC_PORT"], 12345);
    assert_eq!(json["OSC_IP"], "127.0.0.1");
    assert_eq!(json["OSC_TRANSPORT"], "UDP");
    assert_eq!(json["EXTENSIONS"]["ACCESS"], true);

    let r = route("/avatar/change?TYPE", &tree, &info);
    assert_eq!(r.status, 200);
    assert_eq!(r.body, r#"{"TYPE":"s"}"#);
    let r = route("/avatar?VALUE", &tree, &info);
    assert_eq!(r.status, 204);
    let r = route("/nada", &tree, &info);
    assert_eq!(r.status, 404);
    let r = route("http://127.0.0.1:1/avatar", &tree, &info);
    assert_eq!(r.status, 200);

    let r = handle_request("POST / HTTP/1.1\r\nHost: x\r\n\r\n", &tree, &info);
    assert_eq!(r.status, 405);
    let r = handle_request("HEAD / HTTP/1.1\r\n\r\n", &tree, &info);
    assert!(r.head_only);
    let bytes = r.to_bytes();
    let text = String::from_utf8(bytes).expect("utf-8");
    assert!(text.starts_with("HTTP/1.1 200 OK\r\n"));
    assert!(text.ends_with("\r\n\r\n"), "HEAD sem corpo");
}

#[test]
fn parses_vrchat_avatar_tree() {
    let json: serde_json::Value = serde_json::from_str(
        r#"{
          "FULL_PATH": "/avatar", "ACCESS": 0,
          "CONTENTS": {
            "change": {"FULL_PATH": "/avatar/change", "TYPE": "s", "ACCESS": 3, "VALUE": ["avtr_abc"]},
            "parameters": {
              "FULL_PATH": "/avatar/parameters", "ACCESS": 0,
              "CONTENTS": {
                "VRCEmote": {"FULL_PATH": "/avatar/parameters/VRCEmote", "TYPE": "i", "ACCESS": 3, "VALUE": [0]},
                "Wave": {"FULL_PATH": "/avatar/parameters/Wave", "TYPE": "T", "ACCESS": 3, "VALUE": [false]},
                "VelocityX": {"FULL_PATH": "/avatar/parameters/VelocityX", "TYPE": "f", "ACCESS": 1, "VALUE": [0.25]},
                "Go": {"FULL_PATH": "/avatar/parameters/Go", "ACCESS": 0, "CONTENTS": {
                  "Float": {"FULL_PATH": "/avatar/parameters/Go/Float", "TYPE": "f", "ACCESS": 3, "VALUE": [0.5]}
                }}
              }
            }
          }
        }"#,
    )
    .expect("JSON de teste");
    let (avatar, params) = parse_vrchat_avatar(&json);
    assert_eq!(avatar.as_deref(), Some("avtr_abc"));
    let names: Vec<&str> = params.iter().map(|p| p.name.as_str()).collect();
    assert_eq!(names, vec!["Go/Float", "VRCEmote", "VelocityX", "Wave"]);
    let vx = params
        .iter()
        .find(|p| p.name == "VelocityX")
        .expect("VelocityX");
    assert!(vx.readonly);
    assert_eq!(vx.kind, Some(ParamKind::Float));
    assert_eq!(vx.value, Some(Value::double(0.25)));
    let wave = params.iter().find(|p| p.name == "Wave").expect("Wave");
    assert_eq!(wave.kind, Some(ParamKind::Bool));
    assert_eq!(wave.value, Some(Value::bool(false)));
    let emote = params
        .iter()
        .find(|p| p.name == "VRCEmote")
        .expect("VRCEmote");
    assert_eq!(emote.value, Some(Value::int(0)));
}

#[tokio::test]
async fn oscquery_http_server_answers_over_tcp() {
    let osc_addr = SocketAddr::from((Ipv4Addr::UNSPECIFIED, 4321));
    let server = oscquery::OscQueryHttp::start(
        SocketAddr::from((Ipv4Addr::LOCALHOST, 0)),
        "ModBridge-teste",
        osc_addr,
    )
    .await
    .expect("servidor HTTP");
    let addr = server.local_addr();

    let (status, body) = oscquery::http_get(addr, "/?HOST_INFO", Duration::from_secs(2))
        .await
        .expect("HOST_INFO");
    assert_eq!(status, 200);
    let json: serde_json::Value = serde_json::from_str(&body).expect("JSON");
    assert_eq!(json["NAME"], "ModBridge-teste");
    assert_eq!(json["OSC_PORT"], 4321);
    assert_eq!(
        json["OSC_IP"], "127.0.0.1",
        "IP não especificado vira localhost"
    );

    let (status, body) = oscquery::http_get(addr, "/", Duration::from_secs(2))
        .await
        .expect("árvore");
    assert_eq!(status, 200);
    let json: serde_json::Value = serde_json::from_str(&body).expect("JSON");
    assert_eq!(json["CONTENTS"]["avatar"]["FULL_PATH"], "/avatar");

    let (status, _) = oscquery::http_get(addr, "/nao/existe", Duration::from_secs(2))
        .await
        .expect("404");
    assert_eq!(status, 404);
    server.stop().await;
}

#[test]
fn reply_with_player_attaches_entity_shape() {
    // O runtime põe o jogador em CommandReply.entity quando reply_with_player = true; aqui só
    // conferimos que o plano de SetEntityParameters devolve um CommandReply.
    let avatar = AvatarState::new();
    let p = set_params(&avatar, &[("A", Value::bool(true))]);
    let data: HashMap<String, Value> = match &p.result.payload {
        Some(Payload::Reply(r)) => r.data.clone(),
        other => panic!("esperava reply, veio {other:?}"),
    };
    assert_eq!(data.get("sent").and_then(Value::as_i64), Some(1));
}

#[test]
fn get_players_returns_local_player() {
    let mut avatar = AvatarState::new();
    avatar.apply_incoming("Wave", Value::bool(true), ParamKind::Bool);
    let config = VrchatConfig::default();
    let p = plan(
        Op::GetPlayers(GetPlayersRequest::default()),
        &ctx(&avatar, &config),
    );
    match p.result.payload {
        Some(Payload::Players(r)) => {
            assert_eq!(r.players.len(), 1);
            assert_eq!(
                r.players[0].parameters.get("Wave"),
                Some(&Value::bool(true))
            );
        }
        other => panic!("esperava players, veio {other:?}"),
    }
}
