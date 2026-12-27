//! `modbridge status`: conecta ao Control API e mostra sessões e capacidades.

use std::time::Instant;

use mb_proto::time::now_unix_us;
use mb_proto::v1::input_client::InputClient;
use mb_proto::v1::session_client::SessionClient;
use mb_proto::v1::{
    Capability, GetCapabilitiesRequest, GetInputStatusRequest, ListSessionsRequest, PingRequest,
    Side,
};
use tonic::Code;

use crate::client;

fn capability_names(caps: &[Capability]) -> String {
    if caps.is_empty() {
        return "(nenhuma)".to_string();
    }
    caps.iter()
        .map(|c| c.name.as_str())
        .collect::<Vec<_>>()
        .join(", ")
}

fn side_names(sides: &[i32]) -> String {
    sides
        .iter()
        .map(|s| match Side::try_from(*s) {
            Ok(Side::Client) => "cliente",
            Ok(Side::Server) => "servidor",
            Ok(Side::Both) => "ambos",
            Ok(Side::Unspecified) => "não especificado",
            Err(_) => "?",
        })
        .collect::<Vec<_>>()
        .join(", ")
}

/// Executa `modbridge status [--control <alvo>]`.
pub async fn run_status(control: Option<String>) -> anyhow::Result<()> {
    let (target, channel) = client::connect_default(control.as_deref()).await?;
    let mut session = SessionClient::new(channel.clone());

    let started = Instant::now();
    session
        .ping(PingRequest {
            session: String::new(),
            client_time_us: now_unix_us(),
            payload: Vec::new(),
        })
        .await?;
    let rtt = started.elapsed();

    println!("ModBridge — bridge em {target}");
    println!("  ping (host ↔ bridge): {} µs", rtt.as_micros());

    let sessions = session
        .list_sessions(ListSessionsRequest {})
        .await?
        .into_inner()
        .sessions;
    if sessions.is_empty() {
        println!("  sessões: nenhuma (nenhum jogo conectado)");
        let caps = session
            .get_capabilities(GetCapabilitiesRequest {
                session: String::new(),
            })
            .await?
            .into_inner();
        println!(
            "  capacidades do bridge: {}",
            capability_names(&caps.capabilities)
        );
    } else {
        println!("  sessões: {}", sessions.len());
    }
    for info in &sessions {
        println!();
        println!(
            "  [{}] jogo={} versão={}",
            info.id, info.game, info.game_version
        );
        println!("    lados: {}", side_names(&info.sides));
        println!(
            "    instância: {}  pid: {}",
            info.instance_id, info.process_id
        );
        let caps = session
            .get_capabilities(GetCapabilitiesRequest {
                session: info.id.clone(),
            })
            .await?
            .into_inner();
        println!("    capacidades: {}", capability_names(&caps.capabilities));
        match session
            .ping(PingRequest {
                session: info.id.clone(),
                client_time_us: now_unix_us(),
                payload: Vec::new(),
            })
            .await
        {
            Ok(p) => println!(
                "    ping (bridge ↔ jogo): {} µs",
                p.into_inner().link_rtt_us
            ),
            Err(e) => println!("    ping (bridge ↔ jogo): falhou ({})", e.message()),
        }
    }

    println!();
    let mut input = InputClient::new(channel);
    match input.get_input_status(GetInputStatusRequest {}).await {
        Ok(status) => {
            let s = status.into_inner();
            println!(
                "  input: teclado={} mouse={} controle={}{}",
                s.keyboard,
                s.mouse,
                s.gamepad,
                if s.gamepad {
                    format!(" (ViGEmBus {})", s.gamepad_driver_version)
                } else if s.gamepad_reason.is_empty() {
                    String::new()
                } else {
                    format!(" ({})", s.gamepad_reason)
                }
            );
        }
        Err(e) if e.code() == Code::Unavailable => {
            println!("  input/mídia: desativados (bridge com --no-media)");
        }
        Err(e) => println!("  input: erro ({})", e.message()),
    }
    Ok(())
}
