//! Protocolo 1.14 de ponta a ponta (CONTRACTS §27.6): as regras de gestos dos projetos, com o jogador de VR simulado.

use std::time::Duration;

use mb_proto::v1::events_client::EventsClient;
use mb_proto::v1::player_client::PlayerClient;
use mb_proto::v1::vr_client::VrClient;
use mb_proto::v1::{
    ChatRequest, Event, SubscribeRequest, VrFrameRequest, VrRule, VrRulesClearRequest,
    VrRulesQuery, VrRulesRequest, VrRulesState, VrWhen,
};
use modbridge_bridge_app::{BridgeOptions, RunningBridge, start_bridge};
use tonic::transport::{Channel, Endpoint};
use tonic::{Code, Status, Streaming};

struct Game {
    bridge: RunningBridge,
    vr: VrClient<Channel>,
    player: PlayerClient<Channel>,
    events: Streaming<Event>,
}

impl Game {
    async fn start() -> Game {
        let bridge = start_bridge(BridgeOptions::for_tests())
            .await
            .expect("o bridge inicia");
        let addr = bridge.control_tcp_addr().expect("Control API em TCP");
        let endpoint = Endpoint::from_shared(format!("http://{addr}")).expect("URI");
        let channel = endpoint.connect().await.expect("conecta");
        let wanted = SubscribeRequest {
            types: vec!["vr.rule".into()],
            ..Default::default()
        };
        let events = EventsClient::new(channel.clone())
            .subscribe(wanted)
            .await
            .expect("assinatura");
        Game {
            bridge,
            vr: VrClient::new(channel.clone()),
            player: PlayerClient::new(channel),
            events: events.into_inner(),
        }
    }

    async fn set(&mut self, holder: &str, rules: Vec<VrRule>) -> Result<Rules, Status> {
        let owner = format!("projeto {holder}");
        let request = VrRulesRequest {
            holder: holder.into(),
            owner,
            rules,
            ..Default::default()
        };
        let mut stream = self.vr.set_rules(request).await?.into_inner();
        let first = stream.message().await?.expect("o estado");
        Ok((stream, first))
    }

    async fn rules(&mut self) -> Vec<(String, String)> {
        let state = self
            .vr
            .get_rules(VrRulesQuery::default())
            .await
            .expect("regras")
            .into_inner();
        state
            .rules
            .into_iter()
            .map(|r| (r.rule.expect("regra").name, r.blocked_by))
            .collect()
    }

    /// A mão vai ao lugar, aperta e volta.
    async fn hand(&mut self, what: &str) {
        let message = format!("/mb vr at {what}");
        self.player
            .chat(ChatRequest {
                message,
                ..Default::default()
            })
            .await
            .expect("chat");
        tokio::time::sleep(Duration::from_millis(900)).await;
    }

    async fn event(&mut self) -> (String, i64) {
        let next = tokio::time::timeout(Duration::from_secs(3), self.events.message());
        let e = next
            .await
            .expect("vr.rule a tempo")
            .expect("sem erro")
            .expect("aberto");
        assert!(e.data.contains_key("hand") && e.data.contains_key("position"));
        let name = e.data["rule"].as_str().expect("nome").to_string();
        (name, e.data["owner"].as_i64().expect("dono"))
    }

    async fn quiet(&mut self) {
        let next = tokio::time::timeout(Duration::from_millis(200), self.events.message());
        assert!(next.await.is_err(), "evento a mais");
    }

    /// O gesto padrão do jogo simulado: lateral no quadril saca ou guarda a arma.
    async fn armed(&mut self) -> bool {
        let frame = self
            .vr
            .get_frame(VrFrameRequest::default())
            .await
            .expect("quadro");
        frame.into_inner().right.expect("mão").holding
    }

    async fn count(&mut self, wanted: usize) {
        for _ in 0..100 {
            if self.rules().await.len() == wanted {
                return;
            }
            tokio::time::sleep(Duration::from_millis(20)).await;
        }
        panic!("ficaram {:?}", self.rules().await);
    }
}

type Rules = (Streaming<VrRulesState>, VrRulesState);

fn at(place: &str, name: &str) -> VrRule {
    VrRule {
        place: place.into(),
        name: name.into(),
        ..Default::default()
    }
}

fn change(gesture: &str, action: &str) -> VrRule {
    VrRule {
        gesture: gesture.into(),
        action: action.into(),
        ..Default::default()
    }
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn a_project_changes_gestures_and_the_defaults_come_back_when_it_falls() {
    let mut g = Game::start().await;
    g.hand("hip").await;
    assert!(g.armed().await, "sem regra, o quadril saca");

    let (stream, state) = g
        .set("a", vec![at("back", "chamar"), change("draw", "none")])
        .await
        .expect("aceita");
    assert_eq!(state.actions, ["weapon.draw", "jump"]);
    assert_eq!(
        (
            state.gestures[0].name.as_str(),
            state.gestures[0].action.as_str()
        ),
        ("draw", "weapon.draw")
    );
    assert!(state.places.contains(&"back".to_string()) && state.owner_id > 0);
    g.hand("back").await;
    assert_eq!(
        g.event().await,
        ("chamar".into(), i64::from(state.owner_id))
    );
    g.hand("hip").await;
    assert!(g.armed().await, "desligado");

    // Regra errada: diz por quê, e a tabela de antes continua.
    let err = g
        .set("a", vec![change("voar", "none")])
        .await
        .expect_err("não existe");
    assert_eq!(err.code(), Code::InvalidArgument);
    assert!(err.message().contains("tem: draw"), "{}", err.message());
    assert_eq!(g.rules().await.len(), 2);
    // B, menu e os outros do polegar são do jogador: nem com um número inventado.
    for button in [3, 4, 99, -1] {
        let err = g
            .set(
                "a",
                vec![VrRule {
                    button,
                    ..at("hip", "x")
                }],
            )
            .await
            .expect_err("não é da regra");
        assert!(
            err.message().contains("grip, trigger ou stick"),
            "{}",
            err.message()
        );
    }

    // Troca inteira: a chamada antiga termina e não leva a nova junto.
    let hold = VrRule {
        when: VrWhen::Hold as i32,
        ..at("hip", "segurou")
    };
    let (new, again) = g.set("a", vec![hold]).await.expect("aceita");
    assert_eq!(again.owner_id, state.owner_id, "o mesmo dono");
    let mut old = stream;
    while old.message().await.expect("fim sem erro").is_some() {}
    drop(old);
    g.hand("hip right hold").await;
    assert_eq!(g.event().await.0, "segurou");
    assert!(g.armed().await, "a regra pegou o botão do gesto padrão");
    tokio::time::sleep(Duration::from_millis(800)).await;

    // O projeto caiu.
    drop(new);
    g.count(0).await;
    g.hand("hip").await;
    assert!(!g.armed().await, "o padrão voltou, e guardou");
    g.quiet().await;
    g.bridge.shutdown("fim do teste").await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn between_two_projects_the_first_wins_until_it_leaves() {
    let mut g = Game::start().await;
    let (_a, a) = g.set("a", vec![at("back", "de a")]).await.expect("aceita");
    let (mut b_stream, b) = g
        .set("b", vec![at("back", "de b"), at("chest", "só b")])
        .await
        .expect("aceita");
    assert_ne!(a.owner_id, b.owner_id);
    let blocked =
        |list: &[(String, String)]| list.iter().map(|(_, by)| by.clone()).collect::<Vec<_>>();
    assert_eq!(blocked(&g.rules().await), ["", "projeto a", ""]);
    g.hand("back").await;
    assert_eq!(g.event().await, ("de a".into(), i64::from(a.owner_id)));

    // A vez passa sozinha, e quem esperava fica sabendo.
    let request = VrRulesClearRequest {
        holder: "a".into(),
        ..Default::default()
    };
    let left = g.vr.clear_rules(request).await.expect("tira").into_inner();
    assert_eq!(left.rules.len(), 2);
    let told = tokio::time::timeout(Duration::from_secs(3), b_stream.message()).await;
    let told = told.expect("a tempo").expect("sem erro").expect("aberto");
    assert!(told.rules.iter().all(|r| r.blocked_by.is_empty()) && told.owner_id == b.owner_id);
    g.hand("back left").await;
    assert_eq!(g.event().await, ("de b".into(), i64::from(b.owner_id)));

    // Prioridade maior ganha, mesmo de quem chegou antes.
    let (_c, _) = g
        .set(
            "c",
            vec![VrRule {
                priority: 1,
                ..at("back", "de c")
            }],
        )
        .await
        .expect("aceita");
    assert_eq!(blocked(&g.rules().await), ["projeto c", "", ""]);
    let err = g.set("", vec![]).await.expect_err("sem holder");
    assert!(err.message().contains("holder"), "{}", err.message());

    // A sessão do jogo fechou: a chamada termina.
    g.bridge.shutdown("fim do teste").await;
    let end = async { while let Ok(Some(_)) = b_stream.message().await {} };
    tokio::time::timeout(Duration::from_secs(5), end)
        .await
        .expect("a chamada termina");
}
