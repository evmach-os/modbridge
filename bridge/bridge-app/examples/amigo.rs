//! Para provar o co-op num jogo aberto: uma sala de verdade entre dois bridges deste computador. De um lado, o jogo; do outro, um amigo
//! simulado, cujas poses atravessam a mesma rede.
//!
//! ```text
//! cargo run -p modbridge-bridge-app --example amigo -- jogo pasta porta [aparência]
//! ```
//!
//! `pasta/ordens.txt` é lido e apagado a cada vez, uma ordem por linha; o que aconteceu vai para `pasta/respostas.txt`. O lugar do amigo é
//! contado a partir de onde a pessoa estava ao começar: metros para a direita, para cima e para a frente dela.
//!
//! ```text
//! vai 1 0 3 [segundos] | olha 180 | mira 1 | atira [golpe] | veste policial-passageiro | corpo ARQUIVO | troca ARQUIVO | some | volta | sala r101
//! segura 1 | morreu 1 | solta [fogueira]
//! termos 1.2 2 [hardcore|-] [1.5 chefe] [alvo 0-2] [1 = difícil] [1.1 dano] | acaba     (a vida dos inimigos com 2 pessoas e a dificuldade de quem hospeda; acaba = o fim da sala)
//! mao wp4000 | imita 1     (o amigo faz o que a pessoa faz)
//! divide ID | vistos     (o que o jogo do amigo recebe da pessoa e do inimigo dela)
//! almas ID 50 | marca CHAVE [antiga]
//! espelha ID | inimigo 2 1 [segundos] | golpe 3000     (com AMIGO_HOSPEDA: o inimigo daqui segue o do amigo)
//! nasce TIPO 1 0 3 | npcs | tira ID 50 | mata ID | espera 2 | fim
//! ```

#[cfg(windows)]
mod room {
    use std::collections::HashMap;
    use std::net::{Ipv4Addr, SocketAddr, UdpSocket};
    use std::path::{Path, PathBuf};
    use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
    use std::time::{Duration, Instant};

    use mb_peer::{Invite, Rough};
    use mb_proto::v1::coop_client::CoopClient;
    use mb_proto::v1::coop_request::Action;
    use mb_proto::v1::coop_update::Update;
    use mb_proto::v1::events_client::EventsClient;
    use mb_proto::v1::npc_client::NpcClient;
    use mb_proto::v1::player_client::PlayerClient;
    use mb_proto::v1::session_client::SessionClient;
    use mb_proto::v1::*;
    use mb_shim::link::{Identity, Link, plain_result};
    use mb_shim::v1 as shim;
    use modbridge_bridge_app::{BridgeOptions, RunningBridge, start_bridge};
    use tonic::transport::{Channel, Endpoint};

    const HOST: u32 = 1 << 24 | 1;
    const GUEST: u32 = 2 << 24 | 1;
    const ENEMY: u32 = 1 << 24 | 0x100;
    const AIMING: u32 = 32;

    /// O amigo simulado, no mundo do jogo de verdade.
    #[derive(Clone, Default)]
    struct Friend {
        at: [f64; 3],
        velocity: [f64; 3],
        yaw: f32,
        aiming: bool,
        world: String,
        enemy: Option<Enemy>,
        /// Faz o que a pessoa faz.
        copies: bool,
        /// O que chegou da pessoa e dos inimigos dela.
        seen: HashMap<u32, shim::CoopPose>,
    }

    /// Um inimigo no jogo de quem hospeda.
    #[derive(Clone, Default)]
    struct Enemy {
        at: [f64; 3],
        velocity: [f64; 3],
        blow: u32,
        blows: u32,
    }

    #[derive(Clone, Default)]
    struct Shared(Arc<Mutex<Friend>>);

    impl Shared {
        fn get(&self) -> MutexGuard<'_, Friend> {
            self.0.lock().unwrap_or_else(PoisonError::into_inner)
        }
    }

    /// O jogo do amigo: aceita tudo o que a sala pede e manda onde ele está.
    fn play(address: String, game: String, version: String, friend: Shared, key: u32) {
        let id = Identity {
            game,
            game_version: version,
            shim_version: "teste".into(),
            instance_id: "amigo-simulado".into(),
            side: shim::Side::Both,
            process_id: std::process::id(),
        };
        let names = ["player.query", "coop.pose", "coop.puppet", "coop.combat"];
        let all = names.map(|name| shim::Capability {
            name: name.into(),
            version: 1,
            params: HashMap::new(),
        });
        let link = Link::start(id, address, true, all.into(), HashMap::new());
        let began = Instant::now();
        for seq in 1..=u32::MAX {
            while let Some(c) = link.poll_command() {
                link.send_result(plain_result(c.request_id, shim::ResultCode::Ok, ""));
            }
            while let Some(frame) = link.poll_coop_poses() {
                let all = frame.poses.into_iter().map(|p| (p.key, p));
                friend.get().seen.extend(all);
            }
            let f = friend.get().clone();
            if !f.world.is_empty() {
                let [x, y, z] = f.at.map(|v| v as f32);
                let [vx, vy, vz] = f.velocity.map(|v| v as f32);
                let enemy = f.enemy.map(|e| {
                    let ([x, y, z], v) = (e.at.map(|v| v as f32), e.velocity.map(|v| v as f32));
                    shim::CoopPose {
                        key: ENEMY,
                        x,
                        y,
                        z,
                        vx: v[0],
                        vz: v[2],
                        blow: e.blow,
                        blows: e.blows,
                        ..shim::CoopPose::default()
                    }
                });
                link.send_coop_poses(shim::CoopPoseFrame {
                    peer: 0,
                    seq,
                    time_ms: began.elapsed().as_millis() as u32,
                    world: f.world,
                    poses: (enemy.into_iter())
                        .chain([shim::CoopPose {
                            key,
                            x,
                            y,
                            z,
                            yaw: f.yaw,
                            vx,
                            vy,
                            vz,
                            flags: if f.aiming { AIMING } else { 0 },
                            ..shim::CoopPose::default()
                        }])
                        .collect(),
                });
            }
            std::thread::sleep(Duration::from_millis(30));
        }
    }

    struct Side {
        /// `None` = um que já estava aberto.
        bridge: Option<RunningBridge>,
        channel: Channel,
        coop: CoopClient<Channel>,
        session: String,
    }

    impl Side {
        /// O bridge que já está aberto com o jogo, em `AMIGO_BRIDGE` (endereço:porta), ou um próprio.
        async fn of_the_game(gamelink: &str) -> Self {
            match std::env::var("AMIGO_BRIDGE") {
                Ok(open) => Self::joined(None, &open).await,
                Err(_) => Self::open(gamelink).await,
            }
        }

        async fn open(gamelink: &str) -> Self {
            let options = BridgeOptions {
                gamelink: gamelink.parse().expect("a porta"),
                mock: false,
                ..BridgeOptions::for_tests()
            };
            let bridge = start_bridge(options).await.expect("a porta está livre?");
            let to = bridge.control_tcp_addr().expect("Control API em TCP");
            Self::joined(Some(bridge), &to.to_string()).await
        }

        async fn joined(bridge: Option<RunningBridge>, to: &str) -> Self {
            let channel = Endpoint::from_shared(format!("http://{to}")).expect("URI");
            let channel = channel.connect().await.expect("conecta");
            Self {
                bridge,
                coop: CoopClient::new(channel.clone()),
                channel,
                session: String::new(),
            }
        }

        /// Espera o jogo se ligar.
        async fn game(&mut self) -> SessionInfo {
            loop {
                let mut sessions = SessionClient::new(self.channel.clone());
                let all = sessions.list_sessions(ListSessionsRequest {}).await;
                if let Some(s) = all.ok().and_then(|r| r.into_inner().sessions.pop()) {
                    self.session.clone_from(&s.id);
                    return s;
                }
                tokio::time::sleep(Duration::from_millis(100)).await;
            }
        }

        async fn ask(&self, action: Action) -> Result<CommandReply, String> {
            let request = CoopRequest {
                session: self.session.clone(),
                action: Some(action),
            };
            let mut coop = self.coop.clone();
            let said = coop.control(request).await;
            said.map(|r| r.into_inner()).map_err(|e| e.to_string())
        }

        async fn player(&self) -> Option<EntityState> {
            let session = self.session.clone();
            let mut players = PlayerClient::new(self.channel.clone());
            let all = players.get_players(GetPlayersRequest { session }).await;
            all.ok()?.into_inner().players.pop()
        }
    }

    /// Abre a sala do lado `a` e põe `b` nela.
    async fn meet(a: &mut Side, b: &mut Side) {
        let free = UdpSocket::bind((Ipv4Addr::LOCALHOST, 0)).expect("porta livre");
        let port = u32::from(free.local_addr().expect("porta").port());
        drop(free);
        let host = CoopHostRequest {
            session: a.session.clone(),
            player_name: "Host".into(),
            port,
            address: "127.0.0.1".into(),
            max_players: 2,
            ..CoopHostRequest::default()
        };
        let room = a.coop.host(host).await.expect("abre a sala").into_inner();
        let watch = a.coop.watch(CoopWatchRequest {}).await;
        let mut watch = watch.expect("novidades").into_inner();
        let mut host = a.coop.clone();
        let yes = tokio::spawn(async move {
            while let Ok(Some(u)) = watch.message().await {
                if let Some(Update::JoinAsked(j)) = u.update {
                    let answer = CoopApproveRequest {
                        peer: j.peer,
                        accept: true,
                        reason: String::new(),
                    };
                    host.approve(answer).await.expect("aprova");
                    return;
                }
            }
        });
        // A internet entre os dois: AMIGO_PING em ms, 75 se nada for dito; 0 = direto.
        let ping = std::env::var("AMIGO_PING").ok();
        let ping = ping.and_then(|p| p.parse().ok()).unwrap_or(75.0);
        let mut invite = Invite::decode(&room.invite).expect("o convite da sala");
        if ping > 0.0 {
            let host = SocketAddr::new(invite.address.parse().expect("um ip"), invite.port);
            let port = Rough::wired(ping).stand_before(host, 1);
            invite.port = port.expect("porta livre");
        }
        println!("ping simulado: {ping} ms");
        let join = CoopJoinRequest {
            session: b.session.clone(),
            player_name: "Amigo".into(),
            invite: invite.encode(),
            ..CoopJoinRequest::default()
        };
        b.coop.join(join).await.expect("entra");
        yes.await.expect("aprovou");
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

    fn said(e: &Event, name: &str) -> String {
        match e.data.get(name).and_then(|v| v.kind.clone()) {
            Some(value::Kind::StringValue(text)) => text,
            _ => String::new(),
        }
    }

    /// O amigo faz o que a pessoa acabou de fazer.
    async fn copy(coop: &mut CoopClient<Channel>, session: &str, key: u32, e: &Event) {
        let action = match e.r#type.as_str() {
            "coop.action" => Action::PuppetAction(CoopPuppetAction {
                key,
                action: said(e, "action"),
                hand: said(e, "hand"),
            }),
            "coop.equipment" => Action::PuppetEquip(CoopPuppetEquip {
                key,
                main_hand: said(e, "main_hand"),
                ..CoopPuppetEquip::default()
            }),
            _ => return,
        };
        let session = session.into();
        let action = Some(action);
        _ = coop.control(CoopRequest { session, action }).await;
    }

    async fn listen(session: String, channel: Channel, to: PathBuf, friend: Shared, key: u32) {
        let (id, mut coop) = (session.clone(), CoopClient::new(channel.clone()));
        let ask = SubscribeRequest {
            session,
            ..SubscribeRequest::default()
        };
        let Ok(events) = EventsClient::new(channel).subscribe(ask).await else {
            return;
        };
        let mut events = events.into_inner();
        while let Ok(Some(e)) = events.message().await {
            write(&to, &format!("{} {:?} {:?}", e.r#type, e.source, e.data));
            let copies = friend.get().copies;
            if copies {
                copy(&mut coop, &id, key, &e).await;
            }
        }
    }

    struct Room {
        a: Side,
        /// A chave do amigo na sala.
        key: u32,
        friend: Shared,
        /// De onde se conta: o lugar da pessoa, e para onde ela olhava.
        from: ([f64; 3], f64),
        look: String,
        /// O corpo que a pessoa criou, no texto do jogo.
        dressed: String,
        watched: HashMap<String, u32>,
    }

    impl Room {
        fn place(&self, words: &[&str]) -> [f64; 3] {
            let n = |i: usize| words.get(i).and_then(|w| w.parse().ok()).unwrap_or(0.0);
            let ([x, y, z], yaw) = self.from;
            let (sin, cos) = yaw.to_radians().sin_cos();
            // A frente dela é (-sen, cos); a direita, (-cos, -sen).
            [
                x - n(2) * sin - n(0) * cos,
                y + n(1),
                z + n(2) * cos - n(0) * sin,
            ]
        }

        async fn body(&self) -> Result<String, String> {
            let [x, y, z] = self.friend.get().at;
            let spawn = CoopPuppetSpawn {
                key: self.key,
                name: "Amigo".into(),
                appearance: self.look.clone(),
                body: self.dressed.clone(),
                position: Some(Vec3 { x, y, z }),
                ..CoopPuppetSpawn::default()
            };
            let reply = self.a.ask(Action::PuppetSpawn(spawn)).await?;
            Ok(format!("{:?}", reply.data))
        }

        async fn walk(&self, to: [f64; 3], seconds: f64) {
            let from = self.friend.get().at;
            let far: [f64; 3] = std::array::from_fn(|i| to[i] - from[i]);
            let steps = (seconds * 60.0).max(1.0) as u32;
            for i in 1..=steps {
                {
                    let mut f = self.friend.get();
                    f.velocity = far.map(|v| if seconds > 0.0 { v / seconds } else { 0.0 });
                    f.at =
                        std::array::from_fn(|k| from[k] + far[k] * f64::from(i) / f64::from(steps));
                }
                tokio::time::sleep(Duration::from_millis(16)).await;
            }
            self.friend.get().velocity = [0.0; 3];
        }

        /// Um inimigo dividido, como a sala faz com os de quem hospeda.
        async fn life(&mut self, id: &str, damage: f64, dead: bool) -> Result<String, String> {
            let count = self.watched.len() as u32;
            let key = *self.watched.entry(id.into()).or_insert(ENEMY + count);
            let share = CoopShare {
                key,
                entity_id: id.into(),
                every: 1,
                ..CoopShare::default()
            };
            self.a.ask(Action::Share(share)).await?;
            let life = CoopLife {
                entity_id: id.into(),
                damage,
                dead,
                health: 0.0,
                ..CoopLife::default()
            };
            let done = self.a.ask(Action::Life(life)).await?;
            Ok(format!("{:?}", done.code()))
        }

        async fn obey(&mut self, line: &str) -> Result<String, String> {
            let words: Vec<&str> = line.split_whitespace().collect();
            let (order, rest) = words.split_first().ok_or("nada")?;
            let text = |i: usize| rest.get(i).copied().unwrap_or_default().to_string();
            let number = |i: usize| rest.get(i).and_then(|w| w.parse::<f64>().ok());
            match *order {
                "espera" => {
                    let time = Duration::from_secs_f64(number(0).unwrap_or(1.0));
                    tokio::time::sleep(time).await;
                }
                "vai" => {
                    let to = self.place(rest);
                    self.walk(to, number(3).unwrap_or(0.0)).await;
                }
                "olha" => {
                    let yaw = self.from.1 + number(0).unwrap_or(0.0);
                    self.friend.get().yaw = yaw as f32;
                }
                "mira" => self.friend.get().aiming = text(0) == "1",
                // Quem morrer no jogo espera (1) ou volta sozinho (0); o amigo morre ou volta; e a sala solta quem espera, numa fogueira.
                order @ ("segura" | "morreu" | "solta") => {
                    let fallen = if order == "morreu" && text(0) == "1" {
                        vec![self.key]
                    } else {
                        Vec::new()
                    };
                    let respawn = CoopRespawn {
                        hold: order != "segura" || text(0) == "1",
                        release: order == "solta",
                        place: if order == "solta" {
                            text(0)
                        } else {
                            String::new()
                        },
                        fallen,
                    };
                    self.a.ask(Action::Respawn(respawn)).await?;
                }
                "termos" => {
                    let terms = CoopTerms {
                        rank_health: {
                            let all = number(0).unwrap_or(1.0);
                            vec![all, all, all, all, number(3).unwrap_or(all)]
                        },
                        players: number(1).unwrap_or(1.0) as u32,
                        difficulty: text(2).replace('-', ""),
                        target: number(4).unwrap_or(0.0) as i32,
                        hard: number(5).is_some_and(|n| n > 0.0),
                        rank_damage: number(6).map_or(Vec::new(), |n| vec![n; 5]),
                        ..CoopTerms::default()
                    };
                    self.a.ask(Action::Terms(terms)).await?;
                }
                "acaba" => {
                    self.a.ask(Action::Reset(CoopReset {})).await?;
                }
                // O que o amigo pede ao corpo, no nome do jogo; vazio = solta.
                "pede" => {
                    let act = CoopPuppetAction {
                        key: self.key,
                        action: "ask".into(),
                        hand: rest.join(" "),
                    };
                    self.a.ask(Action::PuppetAction(act)).await?;
                }
                // A câmera da pessoa acompanha o amigo por uns segundos, com ele um pouco ao lado.
                "filma" => {
                    let (session, channel) = (self.a.session.clone(), self.a.channel.clone());
                    let (friend, from) = (self.friend.clone(), self.from.0);
                    let until = Instant::now() + Duration::from_secs_f64(number(0).unwrap_or(10.0));
                    let side = number(1).unwrap_or(1.3);
                    tokio::spawn(async move {
                        let mut players = PlayerClient::new(channel);
                        while Instant::now() < until {
                            let at = friend.get().at;
                            let (dx, dz) = (at[0] - from[0], at[2] - from[2]);
                            let far = dx.hypot(dz).max(0.1);
                            let to = Vec3 {
                                x: at[0] - dz / far * side,
                                y: at[1] + 0.9,
                                z: at[2] + dx / far * side,
                            };
                            let ask = LookRequest {
                                session: session.clone(),
                                target: Some(look_request::Target::Position(to)),
                                ..LookRequest::default()
                            };
                            _ = players.look(ask).await;
                            tokio::time::sleep(Duration::from_millis(60)).await;
                        }
                    });
                }
                // O movimento, como o jogo dele o manda; vazio = acabou.
                "cena" => {
                    let act = CoopPuppetAction {
                        key: self.key,
                        action: "scene".into(),
                        hand: rest.join(" "),
                    };
                    self.a.ask(Action::PuppetAction(act)).await?;
                }
                "atira" => {
                    let act = CoopPuppetAction {
                        key: self.key,
                        action: "attack".into(),
                        // O golpe, como o jogo o conhece.
                        hand: text(0),
                    };
                    self.a.ask(Action::PuppetAction(act)).await?;
                }
                "veste" => {
                    self.look = text(0);
                    return self.body().await;
                }
                // Um arquivo com o corpo: vale para o próximo `volta`, ou já, com `troca`.
                "corpo" | "troca" => {
                    let body = std::fs::read_to_string(text(0)).map_err(|e| e.to_string())?;
                    self.dressed = body.trim().into();
                    if *order == "troca" {
                        let equip = CoopPuppetEquip {
                            key: self.key,
                            body: self.dressed.clone(),
                            ..CoopPuppetEquip::default()
                        };
                        let reply = self.a.ask(Action::PuppetEquip(equip)).await?;
                        return Ok(format!("{:?}", reply.code()));
                    }
                }
                // O inimigo da pessoa passa a ser dividido; `vistos` = o que o jogo do amigo recebeu.
                "divide" => {
                    let share = CoopShare {
                        key: ENEMY,
                        entity_id: text(0),
                        every: 1,
                        ..CoopShare::default()
                    };
                    self.a.ask(Action::Share(share)).await?;
                }
                "vistos" => {
                    let seen = self.friend.get().seen.clone();
                    let one = |p: &shim::CoopPose| {
                        format!(
                            "{:x} [{:.2} {:.2} {:.2}] giro {:.0} golpe {:x} n {} sinais {}",
                            p.key, p.x, p.y, p.z, p.yaw, p.blow, p.blows, p.flags
                        )
                    };
                    return Ok(seen.values().map(one).collect::<Vec<_>>().join("\n"));
                }
                "imita" => self.friend.get().copies = text(0) == "1",
                "mao" => {
                    let equip = CoopPuppetEquip {
                        key: self.key,
                        main_hand: text(0),
                        ..CoopPuppetEquip::default()
                    };
                    let reply = self.a.ask(Action::PuppetEquip(equip)).await?;
                    return Ok(format!("{:?}", reply.code()));
                }
                "volta" => return self.body().await,
                // Um inimigo de quem hospeda que não existe aqui.
                "nasce" => {
                    let [x, y, z] = self.place(&rest[1.min(rest.len())..]);
                    let spawn = CoopPuppetSpawn {
                        key: ENEMY + 0x40,
                        base: text(0),
                        position: Some(Vec3 { x, y, z }),
                        ..CoopPuppetSpawn::default()
                    };
                    let reply = self.a.ask(Action::PuppetSpawn(spawn)).await?;
                    return Ok(format!("{:?}", reply.data));
                }
                "some" => {
                    let remove = CoopPuppetRemove { key: self.key };
                    self.a.ask(Action::PuppetRemove(remove)).await?;
                }
                // A pessoa daqui, e não o amigo.
                "leva" => {
                    let [x, y, z] = self.place(rest);
                    let ask = TeleportRequest {
                        session: self.a.session.clone(),
                        position: Some(Vec3 { x, y, z }),
                        keep_rotation: true,
                        ..TeleportRequest::default()
                    };
                    let mut players = PlayerClient::new(self.a.channel.clone());
                    let said = players.teleport(ask).await;
                    said.map_err(|e| e.to_string())?;
                }
                "onde" => {
                    let me = self.a.player().await.ok_or("não há partida aberta")?;
                    let p = me.position.unwrap_or_default();
                    let f = self.friend.get().at;
                    let far = (p.x - f[0]).hypot(p.z - f[2]);
                    let life = format!("{}/{}", me.health, me.max_health);
                    return Ok(format!(
                        "[{:.2} {:.2} {:.2}] {}, vida {life}, a {far:.2} m do amigo",
                        p.x, p.y, p.z, me.world
                    ));
                }
                "sala" => self.friend.get().world = text(0),
                "aqui" => {
                    let me = self.a.player().await.ok_or("não há partida aberta")?;
                    let p = me.position.unwrap_or_default();
                    let yaw = me.rotation.map_or(0.0, |r| f64::from(r.yaw));
                    self.from = ([p.x, p.y, p.z], yaw);
                    self.friend.get().world.clone_from(&me.world);
                    return Ok(format!("{:?} {yaw:.0}° {}", self.from.0, me.world));
                }
                "npcs" => {
                    let ask = ListNpcsRequest {
                        session: self.a.session.clone(),
                        ..ListNpcsRequest::default()
                    };
                    let all = NpcClient::new(self.a.channel.clone()).list_npcs(ask).await;
                    let all = all.map_err(|e| e.to_string())?.into_inner().npcs;
                    let one = |e: &EntityState| {
                        let p = e.position.unwrap_or_default();
                        let id = e.r#ref.as_ref().map_or("", |r| &r.id);
                        let life = format!("{}/{}", e.health, e.max_health);
                        format!(
                            "{id} {} {life} [{:.1} {:.1} {:.1}]",
                            e.r#type, p.x, p.y, p.z
                        )
                    };
                    return Ok(all.iter().map(one).collect::<Vec<_>>().join("\n"));
                }
                "espelha" => {
                    let ask = ListNpcsRequest {
                        session: self.a.session.clone(),
                        ..ListNpcsRequest::default()
                    };
                    let all = NpcClient::new(self.a.channel.clone()).list_npcs(ask).await;
                    let all = all.map_err(|e| e.to_string())?.into_inner().npcs;
                    let id = text(0);
                    let mine = |e: &&EntityState| e.r#ref.as_ref().is_some_and(|r| r.id == id);
                    let p = all.iter().find(mine).and_then(|e| e.position);
                    let p = p.ok_or("não está por perto")?;
                    self.friend.get().enemy = Some(Enemy {
                        at: [p.x, p.y, p.z],
                        ..Enemy::default()
                    });
                    let entity_id = id;
                    self.a
                        .ask(Action::PuppetBind(CoopPuppetBind {
                            key: ENEMY,
                            entity_id: entity_id.clone(),
                        }))
                        .await?;
                    let guard = CoopGuard {
                        entity_id,
                        enabled: true,
                    };
                    self.a.ask(Action::Guard(guard)).await?;
                }
                "inimigo" => {
                    let from = self.friend.get().enemy.clone().ok_or("falta `espelha`")?.at;
                    let far = [number(0).unwrap_or(0.0), 0.0, number(1).unwrap_or(0.0)];
                    let seconds = number(2).unwrap_or(1.0).max(0.1);
                    let steps = (seconds * 60.0) as u32;
                    for i in 1..=steps {
                        if let Some(e) = &mut self.friend.get().enemy {
                            let k = f64::from(i) / f64::from(steps);
                            e.at = std::array::from_fn(|n| from[n] + far[n] * k);
                            e.velocity = if i < steps {
                                far.map(|v| v / seconds)
                            } else {
                                [0.0; 3]
                            };
                        }
                        tokio::time::sleep(Duration::from_millis(16)).await;
                    }
                }
                "golpe" => {
                    if let Some(e) = &mut self.friend.get().enemy {
                        e.blow = number(0).unwrap_or(3000.0) as u32;
                        e.blows += 1;
                    }
                }
                "tira" => {
                    let damage = number(1).unwrap_or(1.0);
                    return self.life(&text(0), damage, false).await;
                }
                // A sala manda pagar por um inimigo; e diz que isto do mundo já aconteceu.
                "almas" => {
                    let experience = CoopExperience {
                        entity_id: text(0),
                        amount: number(1).unwrap_or(1.0),
                    };
                    let done = self.a.ask(Action::Experience(experience)).await?;
                    return Ok(format!("{:?}", done.code()));
                }
                "marca" => {
                    let watch = CoopProgressWatch { enabled: true };
                    self.a.ask(Action::ProgressWatch(watch)).await?;
                    tokio::time::sleep(Duration::from_secs(1)).await;
                    let mark = CoopProgressMark {
                        key: text(0),
                        state: 1,
                        old: text(1) == "antiga",
                        ..Default::default()
                    };
                    let apply = CoopProgressApply { marks: vec![mark] };
                    let done = self.a.ask(Action::ProgressApply(apply)).await?;
                    return Ok(format!("{done:?}"));
                }
                "mata" => return self.life(&text(0), 0.0, true).await,
                other => return Err(format!("não conheço {other}")),
            }
            Ok("feito".into())
        }
    }

    pub async fn main() {
        let mut args = std::env::args().skip(1);
        let usage = "diga o jogo, a pasta e a porta";
        let game = args.next().expect(usage);
        let dir = PathBuf::from(args.next().expect(usage));
        let port = args.next().expect(usage);
        let look = args.next().unwrap_or_default();
        let (orders, answers) = (dir.join("ordens.txt"), dir.join("respostas.txt"));
        let mut a = Side::of_the_game(&format!("127.0.0.1:{port}")).await;
        let mut b = Side::open("127.0.0.1:0").await;
        let real = a.game().await;
        assert_eq!(real.game, game, "é outro jogo");
        let me = loop {
            // Sem mapa, o jogo ainda está carregando.
            if let Some(me) = a.player().await.filter(|me| !me.world.is_empty()) {
                break me;
            }
            tokio::time::sleep(Duration::from_millis(100)).await;
        };
        let friend = Shared::default();
        let own = b.bridge.as_ref().expect("o lado do amigo abre o seu");
        let (link, to) = (own.gamelink_addr().to_string(), friend.clone());
        let version = real.game_version.clone();
        // Quem hospeda é o amigo: o jogo de verdade é que entra na sala dele.
        let hosts = std::env::var_os("AMIGO_HOSPEDA").is_some();
        let (key, mine) = if hosts { (HOST, GUEST) } else { (GUEST, HOST) };
        std::thread::spawn(move || play(link, game, version, to, key));
        b.game().await;
        if hosts {
            meet(&mut b, &mut a).await;
        } else {
            meet(&mut a, &mut b).await;
        }
        tokio::spawn(listen(
            a.session.clone(),
            a.channel.clone(),
            dir.join("eventos.txt"),
            friend.clone(),
            key,
        ));
        let p = me.position.unwrap_or_default();
        let yaw = me.rotation.map_or(0.0, |r| f64::from(r.yaw));
        let mut room = Room {
            a,
            key,
            friend,
            from: ([p.x, p.y, p.z], yaw),
            look,
            dressed: String::new(),
            watched: HashMap::new(),
        };
        // O que o host C# faz ao começar.
        let begin = [
            Action::Reset(CoopReset {}),
            Action::Stream(CoopStream {
                enabled: true,
                period_ms: 30,
                ..CoopStream::default()
            }),
            Action::Share(CoopShare {
                key: mine,
                every: 1,
                ..CoopShare::default()
            }),
        ];
        for action in begin {
            if let Err(why) = room.a.ask(action).await {
                write(&answers, &format!("ERRO ao começar: {why}"));
            }
        }
        {
            // Com `AMIGO_COMECA`, um lugar do mapa: x y z.
            let start = std::env::var("AMIGO_COMECA").unwrap_or_default();
            let n: Vec<f64> = (start.split_whitespace())
                .filter_map(|n| n.parse().ok())
                .collect();
            let at = <[f64; 3]>::try_from(n).unwrap_or_else(|_| room.place(&["0", "0", "2.5"]));
            let mut f = room.friend.get();
            (f.at, f.yaw, f.world) = (at, (yaw + 180.0) as f32, me.world);
        }
        let born = room.body().await;
        write(&answers, &format!("sala aberta; corpo: {born:?}\n--"));
        loop {
            let text = std::fs::read_to_string(&orders).unwrap_or_default();
            if text.is_empty() {
                tokio::time::sleep(Duration::from_millis(50)).await;
                continue;
            }
            _ = std::fs::remove_file(&orders);
            for line in text.lines().map(str::trim).filter(|l| !l.is_empty()) {
                if line == "fim" {
                    for bridge in [room.a.bridge, b.bridge].into_iter().flatten() {
                        bridge.shutdown("fim").await;
                    }
                    return;
                }
                let said = room.obey(line).await;
                let said = said.unwrap_or_else(|e| format!("ERRO {e}"));
                write(&answers, &format!("> {line}: {said}"));
            }
            write(&answers, "--");
        }
    }
}

#[cfg(windows)]
#[tokio::main]
async fn main() {
    room::main().await;
}

#[cfg(not(windows))]
fn main() {}
