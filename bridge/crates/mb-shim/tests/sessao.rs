//! A conversa de dentro do quadro: um jogo de mentira e um servidor Game Link mínimo.

use std::collections::HashMap;
use std::net::TcpListener;
use std::sync::atomic::{AtomicBool, Ordering::*};
use std::time::Duration;

use mb_shim::Link;
use mb_shim::link::{FrameReader, Identity, write_frame};
use mb_shim::session::{Fault, Game, Reply, Session, capability, missing};
use mb_shim::v1::{
    BridgeMessage, Command, CommandResult, DespawnRequest, EntityRef, EntityState,
    GetPlayersRequest, HelloAck, JumpRequest, ProtocolVersion, ResultCode, ShimMessage, Side,
    bridge_message, command::Op, command_result::Payload, shim_message,
};

/// Uma pessoa que perde vida quando pula, e só responde ao pulo no quadro seguinte.
struct Fake {
    health: f64,
    jumped: Vec<u64>,
}

impl Game for Fake {
    fn beings(&mut self) -> Vec<EntityState> {
        vec![EntityState {
            r#ref: Some(EntityRef {
                id: "eu".into(),
                ..EntityRef::default()
            }),
            health: self.health,
            alive: true,
            tags: vec!["player".into(), "local".into()],
            ..EntityState::default()
        }]
    }

    fn act(&mut self, command: &Command, _: &[EntityState]) -> Result<Reply, Fault> {
        match command.op {
            Some(Op::Jump(_)) => {
                self.jumped.push(command.request_id);
                self.health -= 1.0;
                Ok(Reply::Later)
            }
            Some(Op::Despawn(_)) => Err(missing("ninguém")),
            _ => Ok(Reply::Read),
        }
    }

    fn late(&mut self) -> Vec<(u64, Result<Option<Payload>, Fault>)> {
        let all = self.jumped.drain(..);
        all.map(|id| (id, Ok(None))).collect()
    }
}

/// O que o servidor viu: as respostas, se veio um estado inteiro e os eventos.
type Seen = (Vec<CommandResult>, bool, Vec<String>);

fn server(listener: TcpListener) -> Seen {
    let (mut stream, _) = listener.accept().unwrap();
    let wait = Some(Duration::from_secs(5));
    stream.set_read_timeout(wait).unwrap();
    let mut reader = FrameReader::new(stream.try_clone().unwrap());
    let mut send = |msg| write_frame(&mut stream, &BridgeMessage { msg: Some(msg) }).unwrap();
    let hello = reader.read::<ShimMessage>().unwrap().unwrap();
    assert!(matches!(hello.msg, Some(shim_message::Msg::Hello(_))));
    send(bridge_message::Msg::HelloAck(HelloAck {
        accepted: true,
        session_id: "jogo-1".into(),
        protocol_version: Some(ProtocolVersion {
            major: 1,
            minor: 15,
        }),
        heartbeat_interval_ms: 1000,
        link_timeout_ms: 5000,
        ..HelloAck::default()
    }));
    let ops = [
        Op::GetPlayers(GetPlayersRequest::default()),
        Op::Jump(JumpRequest::default()),
        Op::Despawn(DespawnRequest::default()),
    ];
    for (request_id, op) in (1..).zip(ops) {
        send(bridge_message::Msg::Command(Command {
            request_id,
            op: Some(op),
            timeout_ms: 5000,
            ..Command::default()
        }));
    }
    let mut seen = Seen::default();
    while seen.0.len() < 3 || seen.2.is_empty() {
        match reader.read::<ShimMessage>().unwrap().unwrap().msg {
            Some(shim_message::Msg::Result(r)) => seen.0.push(r),
            Some(shim_message::Msg::Snapshot(s)) => {
                seen.1 |= s.full && s.entities.len() == 1;
                seen.2.extend(s.events.into_iter().map(|e| e.r#type));
            }
            _ => {}
        }
    }
    seen
}

#[test]
fn reads_acts_and_tells_inside_the_frame() {
    // O registro detalhado, ligado como o programa liga.
    let home = std::env::temp_dir().join(format!("mb-sessao-{}", std::process::id()));
    std::fs::create_dir_all(&home).unwrap();
    std::fs::write(home.join(mb_detail::FILE), "detalhado").unwrap();
    // SAFETY: o único teste deste programa, antes de qualquer outra thread dele.
    unsafe { std::env::set_var("MODBRIDGE_HOME", &home) };
    let log = home.join("jogo.log");
    mb_shim::log::configure(Some(&log), mb_shim::log::LEVEL_INFO).unwrap();

    let listener = TcpListener::bind("127.0.0.1:0").unwrap();
    let address = listener.local_addr().unwrap().to_string();
    let over = AtomicBool::new(false);
    let seen = std::thread::scope(|s| {
        let server = s.spawn(|| {
            let seen = std::panic::catch_unwind(|| server(listener));
            over.store(true, Release);
            seen
        });
        let id = Identity {
            game: "jogo".into(),
            game_version: "1".into(),
            shim_version: "1".into(),
            instance_id: "jogo-1".into(),
            side: Side::Both,
            process_id: 1,
        };
        let able = vec![capability("player.query", &[])];
        let link = Link::start(id, address, true, able, HashMap::new());
        let mut session = Session::over(link);
        let mut game = Fake {
            health: 10.0,
            jumped: Vec::new(),
        };
        while !over.load(Acquire) {
            session.frame(&mut game);
            std::thread::sleep(Duration::from_millis(5));
        }
        server.join().unwrap().unwrap()
    });
    let (mut results, full, events) = seen;
    results.sort_by_key(|r| r.request_id);
    let codes: Vec<_> = results.iter().map(|r| r.code).collect();
    let [ok, missing] = [ResultCode::Ok, ResultCode::NotFound].map(|c| c as i32);
    assert_eq!(codes, [ok, ok, missing]);
    assert!(matches!(&results[0].payload, Some(Payload::Players(p)) if p.players.len() == 1));
    assert!(matches!(&results[1].payload, Some(Payload::Reply(_))));
    assert!(full);
    assert_eq!(events[0], "entity.damaged");
    let said = std::fs::read_to_string(&log).unwrap();
    for one in [
        "pedido 2: Jump(",
        "resposta 2: feito",
        "resposta 3: NotFound",
        "aviso entity.damaged: ",
    ] {
        assert!(said.contains(one), "falta {one}: {said}");
    }
    assert!(!said.contains("GetPlayers"), "só pergunta: {said}");
    mb_shim::log::configure(None, mb_shim::log::LEVEL_INFO).unwrap();
    _ = std::fs::remove_dir_all(&home);
}
