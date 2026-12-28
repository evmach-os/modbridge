//! Integração: um servidor Game Link mínimo (só o protocolo do CONTRACTS §6, sem o mb-core) e o mb-shim usado pela
//! API C (`extern "C"`), como o plugin C++ faria.

use std::ffi::{CStr, CString, c_char};
use std::net::{TcpListener, TcpStream};
use std::time::{Duration, Instant};

use mb_shim::link::{FrameReader, write_frame};
use mb_shim::v1::{
    BridgeMessage, Command, CommandResult, Goodbye, HelloAck, LinkPing, ProtocolVersion,
    ResyncRequest, ShimMessage, TickSnapshot, bridge_message, shim_message,
};
use mb_shim::*;

const MB_STATE_CONNECTED: i32 = 2;
const MB_STATE_REJECTED: i32 = 3;

// ------------------------------------------------------------------ servidor de teste

struct Server {
    listener: TcpListener,
}

impl Server {
    fn new() -> Self {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        Self { listener }
    }

    fn address(&self) -> String {
        self.listener.local_addr().unwrap().to_string()
    }

    /// Aceita uma conexão e devolve o Hello recebido.
    fn accept(&self) -> (Conn, mb_shim::v1::Hello) {
        self.listener.set_nonblocking(false).unwrap();
        let (stream, _) = self.listener.accept().unwrap();
        stream
            .set_read_timeout(Some(Duration::from_secs(5)))
            .unwrap();
        let mut conn = Conn {
            reader: FrameReader::new(stream.try_clone().unwrap()),
            stream,
        };
        let first = conn.recv_raw().expect("Hello");
        let Some(shim_message::Msg::Hello(hello)) = first.msg else {
            panic!("a primeira mensagem deveria ser Hello: {first:?}");
        };
        (conn, hello)
    }
}

struct Conn {
    stream: TcpStream,
    reader: FrameReader<TcpStream>,
}

impl Conn {
    fn send(&mut self, m: bridge_message::Msg) {
        write_frame(&mut self.stream, &BridgeMessage { msg: Some(m) }).unwrap();
    }

    fn ack(&mut self, accepted: bool, session: &str) {
        self.send(bridge_message::Msg::HelloAck(HelloAck {
            accepted,
            session_id: session.into(),
            reason: if accepted {
                String::new()
            } else {
                "major diferente".into()
            },
            protocol_version: Some(ProtocolVersion {
                major: 1,
                minor: 14,
            }),
            bridge_version: "teste".into(),
            heartbeat_interval_ms: 1000,
            link_timeout_ms: 5000,
        }));
    }

    fn recv_raw(&mut self) -> Option<ShimMessage> {
        self.reader.read::<ShimMessage>().unwrap()
    }

    /// Próxima mensagem que não seja LinkPing/LinkPong (pings do shim são respondidos).
    fn recv(&mut self) -> Option<shim_message::Msg> {
        loop {
            let m = self.recv_raw()?.msg?;
            match m {
                shim_message::Msg::Ping(LinkPing { nonce, sent_us }) => {
                    self.send(bridge_message::Msg::Pong(mb_shim::v1::LinkPong {
                        nonce,
                        sent_us,
                    }));
                }
                shim_message::Msg::Pong(_) => {}
                other => return Some(other),
            }
        }
    }
}

// ------------------------------------------------------------------ API C

struct Shim(*mut MbShim);

impl Shim {
    fn new(address: &str, extra: &str) -> Self {
        let cfg = format!(
            r#"{{"game":"skyrim","gameVersion":"1.7.104","shimVersion":"0.4.0","instanceId":"inst-1","side":"SIDE_BOTH",
            "address":"{address}","capabilities":[{{"name":"companion.control","version":1}}],
            "helloExtra":{{"world":{{"stringValue":"Tamriel"}}}}{extra}}}"#
        );
        let c = CString::new(cfg).unwrap();
        // SAFETY: string válida.
        let p = unsafe { mb_shim_create(c.as_ptr()) };
        assert!(!p.is_null());
        Shim(p)
    }

    fn state(&self) -> i32 {
        // SAFETY: ponteiro vivo.
        unsafe { mb_shim_state(self.0) }
    }

    fn take(p: *mut c_char) -> Option<String> {
        if p.is_null() {
            return None;
        }
        // SAFETY: veio do mb-shim.
        let s = unsafe { CStr::from_ptr(p) }.to_str().unwrap().to_string();
        unsafe { mb_shim_free(p) };
        Some(s)
    }

    fn session_id(&self) -> String {
        Self::take(unsafe { mb_shim_session_id(self.0) }).unwrap()
    }

    fn poll(&self) -> Option<String> {
        Self::take(unsafe { mb_shim_poll_command(self.0) })
    }

    fn call(&self, f: unsafe extern "C" fn(*mut MbShim, *const c_char), json: &str) {
        let c = CString::new(json).unwrap();
        unsafe { f(self.0, c.as_ptr()) };
    }

    fn take_resync(&self) -> bool {
        unsafe { mb_shim_take_resync(self.0) == 1 }
    }

    fn wait_state(&self, state: i32) {
        wait_until(|| self.state() == state, &format!("estado {state}"));
    }

    fn destroy(mut self) {
        let p = std::mem::replace(&mut self.0, std::ptr::null_mut());
        unsafe { mb_shim_destroy(p) };
    }
}

impl Drop for Shim {
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe { mb_shim_destroy(self.0) };
        }
    }
}

fn wait_until(mut f: impl FnMut() -> bool, what: &str) {
    let deadline = Instant::now() + Duration::from_secs(10);
    while !f() {
        assert!(Instant::now() < deadline, "esperando {what}");
        std::thread::sleep(Duration::from_millis(5));
    }
}

fn poll_until(shim: &Shim) -> String {
    let mut got = None;
    wait_until(
        || {
            got = shim.poll();
            got.is_some()
        },
        "comando",
    );
    got.unwrap()
}

// ------------------------------------------------------------------ testes

#[test]
fn hello_command_result_snapshot_events_and_goodbye() {
    let server = Server::new();
    let shim = Shim::new(&server.address(), "");
    let (mut conn, hello) = server.accept();
    assert_eq!(hello.game, "skyrim");
    assert_eq!(hello.game_version, "1.7.104");
    assert_eq!(hello.instance_id, "inst-1");
    assert_eq!(hello.side, mb_shim::v1::Side::Both as i32);
    assert_eq!(
        hello.protocol_version,
        Some(ProtocolVersion {
            major: 1,
            minor: 14
        })
    );
    assert_eq!(hello.capabilities[0].name, "companion.control");
    assert!(hello.extra.contains_key("world"));
    assert!(hello.extra.contains_key("mb_shim"));
    assert_eq!(hello.process_id, std::process::id());

    conn.ack(true, "skyrim-1");
    shim.wait_state(MB_STATE_CONNECTED);
    assert_eq!(shim.session_id(), "skyrim-1");
    assert!(shim.take_resync(), "conectar pede snapshot completo");
    assert!(!shim.take_resync());

    // Comando chega em JSON canônico.
    conn.send(bridge_message::Msg::Command(Command {
        request_id: 7,
        timeout_ms: 5000,
        op: Some(mb_shim::v1::command::Op::GetWorld(Default::default())),
    }));
    let cmd = poll_until(&shim);
    let v: serde_json::Value = serde_json::from_str(&cmd).unwrap();
    assert_eq!(v["requestId"], "7");
    assert!(v.get("getWorld").is_some(), "{cmd}");
    assert!(shim.poll().is_none());

    // Resultado volta.
    shim.call(
        mb_shim_send_result,
        r#"{"requestId":"7","code":"RESULT_CODE_OK","reply":{"data":{"x":{"intValue":"3"}}}}"#,
    );
    match conn.recv() {
        Some(shim_message::Msg::Result(CommandResult {
            request_id: 7,
            code: 0,
            payload: Some(_),
            ..
        })) => {}
        other => panic!("esperava o resultado 7: {other:?}"),
    }
    // Resultado de um comando que não existe é descartado (não chega ao bridge).
    shim.call(
        mb_shim_send_result,
        r#"{"requestId":"99","code":"RESULT_CODE_OK"}"#,
    );

    // Snapshot completo: seq e side preenchidos pelo mb-shim, evento pendente junto.
    shim.call(
        mb_shim_emit_event,
        r#"{"type":"location.changed","data":{"to":{"stringValue":"Whiterun"}}}"#,
    );
    shim.call(
        mb_shim_send_snapshot,
        r#"{"seq":"500","gameTimeMs":"1000","full":true,"entities":[{"ref":{"id":"0x14"}}]}"#,
    );
    let snap = match conn.recv() {
        Some(shim_message::Msg::Snapshot(s)) => s,
        other => panic!("esperava snapshot: {other:?}"),
    };
    assert_eq!(snap.seq, 1, "o mb-shim numera os snapshots por conexão");
    assert!(snap.full);
    assert_eq!(snap.side, mb_shim::v1::Side::Both as i32);
    assert_eq!(snap.events.len(), 1);
    assert_eq!(snap.events[0].r#type, "location.changed");
    assert!(snap.events[0].timestamp_ms > 0, "timestamp preenchido");

    // Evento sem snapshot sai sozinho em ~50 ms, num snapshot só com eventos.
    let t0 = Instant::now();
    shim.call(mb_shim_emit_event, r#"{"type":"companion.downed"}"#);
    shim.call(mb_shim_emit_event, r#"{"type":"companion.recovered"}"#);
    let snap: TickSnapshot = match conn.recv() {
        Some(shim_message::Msg::Snapshot(s)) => s,
        other => panic!("esperava snapshot de eventos: {other:?}"),
    };
    let waited = t0.elapsed();
    assert!(
        waited >= Duration::from_millis(45),
        "saiu cedo demais: {waited:?}"
    );
    assert!(waited < Duration::from_millis(1000), "demorou: {waited:?}");
    assert_eq!(snap.seq, 2);
    assert!(!snap.full);
    assert_eq!(snap.game_time_ms, 1000, "usa o último game_time_ms do jogo");
    assert!(snap.entities.is_empty());
    let types: Vec<_> = snap.events.iter().map(|e| e.r#type.as_str()).collect();
    assert_eq!(types, ["companion.downed", "companion.recovered"]);

    // Troca de capacidades com conexão viva → CapabilitiesUpdate.
    let reason = CString::new("entrou no mundo").unwrap();
    let caps = CString::new(
        r#"[{"name":"companion.control","version":1},{"name":"events.companion","version":1}]"#,
    )
    .unwrap();
    unsafe { mb_shim_set_capabilities(shim.0, caps.as_ptr(), reason.as_ptr()) };
    match conn.recv() {
        Some(shim_message::Msg::Capabilities(u)) => {
            assert_eq!(u.capabilities.len(), 2);
            assert_eq!(u.reason, "entrou no mundo");
        }
        other => panic!("esperava CapabilitiesUpdate: {other:?}"),
    }

    // ResyncRequest do bridge.
    conn.send(bridge_message::Msg::Resync(ResyncRequest {}));
    wait_until(|| shim.take_resync(), "resync");

    // JSON inválido é ignorado (vai para o log), não derruba nada.
    shim.call(mb_shim_send_snapshot, r#"{"naoExiste":1}"#);

    // Destroy manda Goodbye.
    let t0 = Instant::now();
    let closer = std::thread::spawn(move || {
        let got = conn.recv();
        drop(conn); // o bridge fecha ao receber o Goodbye
        got
    });
    shim.destroy();
    assert!(t0.elapsed() < Duration::from_millis(1600));
    match closer.join().unwrap() {
        Some(shim_message::Msg::Goodbye(Goodbye { reason })) => {
            assert!(reason.contains("mb_shim_destroy"), "{reason}")
        }
        other => panic!("esperava Goodbye: {other:?}"),
    }
}

#[test]
fn reconnects_after_drop_and_asks_for_full_snapshot() {
    let server = Server::new();
    let shim = Shim::new(&server.address(), "");
    let (mut conn, _) = server.accept();
    conn.ack(true, "skyrim-1");
    shim.wait_state(MB_STATE_CONNECTED);
    assert!(shim.take_resync());
    shim.call(mb_shim_send_snapshot, r#"{"full":true}"#);
    assert!(matches!(conn.recv(), Some(shim_message::Msg::Snapshot(s)) if s.seq == 1));

    // Um comando fica na fila e a conexão cai: o comando velho é descartado.
    conn.send(bridge_message::Msg::Command(Command {
        request_id: 1,
        timeout_ms: 5000,
        op: None,
    }));
    std::thread::sleep(Duration::from_millis(100));
    drop(conn);
    wait_until(|| shim.state() != MB_STATE_CONNECTED, "desconectar");
    assert_eq!(shim.session_id(), "");
    assert!(
        shim.poll().is_none(),
        "comandos da conexão anterior são descartados"
    );
    // Desconectado: snapshot é descartado e marca resync; evento fica guardado.
    shim.call(mb_shim_send_snapshot, r#"{"full":false}"#);
    shim.call(mb_shim_emit_event, r#"{"type":"quest.updated"}"#);

    // Reconecta sozinho (backoff de 0,5 s).
    let t0 = Instant::now();
    let (mut conn, hello) = server.accept();
    assert!(t0.elapsed() < Duration::from_secs(3));
    assert_eq!(
        hello.instance_id, "inst-1",
        "mesma instância → mesma sessão no bridge"
    );
    conn.ack(true, "skyrim-1");
    shim.wait_state(MB_STATE_CONNECTED);
    assert!(
        shim.take_resync(),
        "depois de reconectar, o jogo manda snapshot completo"
    );
    shim.call(mb_shim_send_snapshot, r#"{"full":true,"gameTimeMs":"5"}"#);
    let snap = match conn.recv() {
        Some(shim_message::Msg::Snapshot(s)) => s,
        other => panic!("esperava snapshot: {other:?}"),
    };
    assert_eq!(snap.seq, 1, "seq recomeça por conexão");
    assert!(snap.full);
    assert_eq!(
        snap.events.len(),
        1,
        "o evento guardado sai no primeiro snapshot"
    );

    // Resultado do comando antigo (de antes da reconexão) não chega ao bridge; o próximo ping sim.
    shim.call(
        mb_shim_send_result,
        r#"{"requestId":"1","code":"RESULT_CODE_OK"}"#,
    );
    // Goodbye do bridge também derruba e reconecta.
    conn.send(bridge_message::Msg::Goodbye(Goodbye {
        reason: "bridge encerrando".into(),
    }));
    let (mut conn, _) = server.accept();
    conn.ack(true, "skyrim-2");
    shim.wait_state(MB_STATE_CONNECTED);
    wait_until(|| shim.session_id() == "skyrim-2", "sessão nova");
}

#[test]
fn rejected_hello_reports_state_and_retries() {
    let server = Server::new();
    let shim = Shim::new(&server.address(), "");
    let (mut conn, _) = server.accept();
    conn.ack(false, "");
    shim.wait_state(MB_STATE_REJECTED);
    drop(conn);
    // Tenta de novo depois do backoff.
    let (mut conn, _) = server.accept();
    conn.ack(true, "skyrim-1");
    shim.wait_state(MB_STATE_CONNECTED);
}

#[test]
fn expired_commands_are_answered_with_timeout() {
    let server = Server::new();
    let shim = Shim::new(&server.address(), "");
    let (mut conn, _) = server.accept();
    conn.ack(true, "skyrim-1");
    shim.wait_state(MB_STATE_CONNECTED);
    conn.send(bridge_message::Msg::Command(Command {
        request_id: 5,
        timeout_ms: 20,
        op: None,
    }));
    std::thread::sleep(Duration::from_millis(150));
    assert!(shim.poll().is_none(), "comando vencido não vai ao jogo");
    match conn.recv() {
        Some(shim_message::Msg::Result(r)) => {
            assert_eq!(r.request_id, 5);
            assert_eq!(r.code, mb_shim::v1::ResultCode::Timeout as i32);
        }
        other => panic!("esperava TIMEOUT: {other:?}"),
    }
}

#[test]
fn ping_is_answered_and_destroy_without_bridge_is_quick() {
    let server = Server::new();
    let shim = Shim::new(&server.address(), "");
    let (mut conn, _) = server.accept();
    conn.ack(true, "skyrim-1");
    shim.wait_state(MB_STATE_CONNECTED);
    conn.send(bridge_message::Msg::Ping(LinkPing {
        nonce: 77,
        sent_us: 1,
    }));
    loop {
        match conn.recv_raw().and_then(|m| m.msg) {
            Some(shim_message::Msg::Pong(p)) => {
                assert_eq!(p.nonce, 77);
                break;
            }
            Some(shim_message::Msg::Ping(_)) => {}
            other => panic!("esperava LinkPong: {other:?}"),
        }
    }
    drop(conn);
    drop(server); // ninguém escutando: o shim fica tentando
    std::thread::sleep(Duration::from_millis(100));
    let t0 = Instant::now();
    shim.destroy();
    assert!(
        t0.elapsed() < Duration::from_millis(500),
        "destroy sem bridge: {:?}",
        t0.elapsed()
    );
}

#[test]
fn disabled_in_toml_never_connects() {
    let server = Server::new();
    let dir = std::env::temp_dir().join(format!("mb-shim-it-{}", std::process::id()));
    std::fs::create_dir_all(&dir).unwrap();
    let toml_path = dir.join("modbridge.toml");
    std::fs::write(
        &toml_path,
        "[link]\nenabled = false\n[log]\nlevel = \"debug\"\npath = \"mb.log\"\n",
    )
    .unwrap();
    let extra = format!(
        r#","configPath":{}"#,
        serde_json::to_string(&toml_path.display().to_string()).unwrap()
    );
    let shim = Shim::new(&server.address(), &extra);
    server.listener.set_nonblocking(true).unwrap();
    std::thread::sleep(Duration::from_millis(300));
    assert!(server.listener.accept().is_err(), "não deveria conectar");
    assert_eq!(shim.state(), 0);
    let msg = CString::new("linha do jogo").unwrap();
    unsafe { mb_shim_log(shim.0, 3, msg.as_ptr()) };
    shim.destroy();
    let _ = std::fs::remove_dir_all(&dir);
}

#[test]
fn vr_frames_are_paced_resent_on_reconnect_and_become_gestures() {
    let server = Server::new();
    let shim = Shim::new(&server.address(), "");
    // Antes de conectar: o motivo do VR não ter ligado não se perde.
    shim.call(
        mb_shim_send_vr_frame,
        r#"{"status":{"active":false,"failure":"sem headset"}}"#,
    );
    let (mut conn, _) = server.accept();
    conn.ack(true, "skyrim-1");
    shim.wait_state(MB_STATE_CONNECTED);
    let Some(shim_message::Msg::VrFrame(first)) = conn.recv() else {
        panic!("esperava o quadro guardado")
    };
    assert_eq!(first.status.unwrap().failure, "sem headset");
    assert!(first.captured_us > 0, "o mb-shim carimba");

    let c = CString::new("0x14").unwrap();
    // SAFETY: ponteiros vivos.
    unsafe { mb_shim_set_vr_gestures(shim.0, c.as_ptr()) };
    // 1 s a 100 quadros por segundo com a mão em "pare" e um aperto curto no meio.
    let stop =
        mb_gesture::motion::gesture(mb_gesture::Gesture::Stop, mb_gesture::Hand::Right, 0.0, 0.0);
    let pose = |p: mb_gesture::Pose| {
        let ([x, y, z], [qx, qy, qz, qw]) = (p.position, p.rotation);
        format!(
            r#"{{"tracked":true,"position":{{"x":{x},"y":{y},"z":{z}}},"rotation":{{"x":{qx},"y":{qy},"z":{qz},"w":{qw}}},"worldPosition":{{"x":10}}}}"#
        )
    };
    let (head, right) = (pose(stop.head.unwrap()), pose(stop.right.pose.unwrap()));
    for i in 0..100_i64 {
        let captured = 1_000_000 + i * 10_000;
        let primary = i == 50;
        shim.call(
            mb_shim_send_vr_frame,
            &format!(
                r#"{{"capturedUs":"{captured}","status":{{"active":true}},"head":{head},"right":{{"pose":{right},"input":{{"primary":{primary}}}}}}}"#
            ),
        );
        std::thread::sleep(Duration::from_millis(10));
    }
    shim.destroy();
    let (mut frames, mut pressed, mut gestures) = (0, 0, Vec::new());
    while let Some(m) = conn.recv() {
        match m {
            shim_message::Msg::VrFrame(f) => {
                frames += 1;
                pressed += i32::from(f.right.unwrap().input.unwrap().primary);
            }
            shim_message::Msg::Snapshot(s) => gestures.extend(s.events),
            shim_message::Msg::Goodbye(_) => break,
            other => panic!("inesperado: {other:?}"),
        }
    }
    assert!((10..45).contains(&frames), "{frames} quadros de 100");
    assert_eq!(pressed, 1, "o aperto de um quadro só chega");
    assert_eq!(gestures.len(), 1, "{gestures:?}");
    let e = &gestures[0];
    assert_eq!(
        (e.r#type.as_str(), e.source.as_ref().unwrap().id.as_str()),
        ("vr.gesture", "0x14")
    );
    let text = |k: &str| match &e.data[k].kind {
        Some(mb_shim::v1::value::Kind::StringValue(s)) => s.clone(),
        other => panic!("{other:?}"),
    };
    assert_eq!(
        (text("gesture"), text("hand")),
        ("stop".into(), "right".into())
    );
    assert!(e.data.contains_key("position"));
}

#[test]
fn vr_haptics_reach_the_game_as_json() {
    let server = Server::new();
    let shim = Shim::new(&server.address(), "");
    let (mut conn, _) = server.accept();
    conn.ack(true, "skyrim-1");
    conn.send(bridge_message::Msg::Command(Command {
        request_id: 3,
        timeout_ms: 5000,
        op: Some(mb_shim::v1::command::Op::VrHaptics(
            mb_shim::v1::VrHapticsRequest {
                hand: mb_shim::v1::VrHand::Left as i32,
                strength: 0.5,
                duration_ms: 80,
                ..Default::default()
            },
        )),
    }));
    let v: serde_json::Value = serde_json::from_str(&poll_until(&shim)).unwrap();
    assert_eq!(v["vrHaptics"]["hand"], "VR_HAND_LEFT");
    assert_eq!(
        (
            v["vrHaptics"]["strength"].as_f64(),
            v["vrHaptics"]["durationMs"].as_u64()
        ),
        (Some(0.5), Some(80))
    );
}

/// O link confere, guarda e responde sozinho; ao cair, voltam os gestos padrão.
#[test]
fn vr_rules_wait_in_the_slot_until_the_link_falls() {
    use mb_shim::v1::{Side, VrOwnedRule, VrRule, VrRulesTable, command::Op, value::Kind};
    use mb_vr_rules::{Action, Fired, Follow, Hand};
    let server = Server::new();
    let id = link::Identity {
        game: "jogo".into(),
        game_version: String::new(),
        shim_version: String::new(),
        instance_id: format!("regras-{}", std::process::id()),
        side: Side::Both,
        process_id: 0,
    };
    let declared = vec![vr_rules::capability(
        &["weapon.draw", "jump"],
        &[("draw", "weapon.draw")],
    )];
    let link = link::Link::start(id, server.address(), true, declared, Default::default());
    let (mut conn, hello) = server.accept();
    assert!(hello.capabilities[0].params.contains_key("gestures"));
    conn.ack(true, "jogo-1");
    let mut send = |request_id, rules: Vec<VrRule>| {
        let rules = rules
            .into_iter()
            .map(|r| VrOwnedRule {
                rule: Some(r),
                owner_id: 7,
            })
            .collect();
        let op = Some(Op::VrRules(VrRulesTable { rules }));
        conn.send(bridge_message::Msg::Command(Command {
            request_id,
            timeout_ms: 1000,
            op,
        }));
        loop {
            match conn.recv().expect("resposta") {
                shim_message::Msg::Result(r) => break r,
                _ => continue,
            }
        }
    };
    let (slot, mut follow) = (link.vr_rules(), Follow::default());
    let call = VrRule {
        name: "chamar".into(),
        place: "back".into(),
        ..Default::default()
    };
    let jump = VrRule {
        gesture: "draw".into(),
        action: "jump".into(),
        ..Default::default()
    };
    assert_eq!(send(1, vec![call, jump]).code, 0);
    let rules = follow.get(&slot);
    assert_eq!(
        rules.gesture(0).map(|r| rules.rule(r).action),
        Some(Action::Game(1))
    );
    let e = vr_rules::event(
        rules,
        Fired {
            rule: 0,
            hand: Hand::Left,
        },
        &Default::default(),
        "p1",
    );
    let kind = |k: &str| e.data[k].kind.clone().unwrap();
    assert_eq!(
        (e.r#type.as_str(), kind("owner")),
        ("vr.rule", Kind::IntValue(7))
    );
    assert_eq!(
        (kind("rule"), kind("hand")),
        (
            Kind::StringValue("chamar".into()),
            Kind::StringValue("left".into())
        )
    );

    // Recusada: a anterior continua.
    let bad = send(
        2,
        vec![VrRule {
            gesture: "voar".into(),
            ..Default::default()
        }],
    );
    assert!(
        bad.code == 4 && bad.message.contains("tem: draw"),
        "{bad:?}"
    );
    assert!(!follow.get(&slot).is_empty());
    let newer = send(
        3,
        vec![VrRule {
            name: "x".into(),
            place: "hip".into(),
            when: 99,
            ..Default::default()
        }],
    );
    assert!(newer.message.contains("mais nova"), "{newer:?}");

    conn.stream.shutdown(std::net::Shutdown::Both).unwrap();
    let limit = Instant::now() + Duration::from_secs(5);
    while !follow.get(&slot).is_empty() {
        assert!(Instant::now() < limit, "as regras ficaram depois da queda");
        std::thread::sleep(Duration::from_millis(10));
    }
}
