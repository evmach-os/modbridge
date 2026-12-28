//! `Companion`: o "player 2".

use mb_proto::v1::command::Op;
use mb_proto::v1::companion_server::Companion;
use mb_proto::v1::control_companion_request::Action;
use mb_proto::v1::{
    CommandReply, CompanionVoiceChunk, ControlCompanionRequest, DespawnCompanionRequest, EntityRef,
    EntityState, GetCompanionInventoryRequest, InventoryState, ListCompanionsRequest,
    ListCompanionsResponse, SpawnCompanionRequest,
};
use tonic::{Request, Response, Status};

use crate::context::ControlContext;
use crate::payload;
use crate::services::player_task::{PLACE_FACES, optional_position};

/// Maior pedaço de voz (1 s a 24 kHz em IMA ADPCM), protocolo 1.10.
const MAX_VOICE_BYTES: usize = 12_004;
/// Protocolo 1.11: a boca de um pedaço (1 s dá 25; a folga é para taxas menores).
const MAX_MOUTH: usize = 64;

/// Protocolo 1.10: um pedaço de fala tem áudio (ou `end`), ou é um `cancel` sem áudio.
fn validate_voice(v: &CompanionVoiceChunk) -> Result<(), Status> {
    let problem = if v.utterance == 0 {
        "exige `utterance` > 0"
    } else if !(v.volume.is_finite() && (0.0..=1.0).contains(&v.volume)) {
        "`volume` vai de 0 a 1"
    } else if !(v.range_m.is_finite() && v.range_m >= 0.0) {
        "`range_m` deve ser um número finito >= 0"
    } else if v.cancel {
        if v.data.is_empty() {
            return Ok(());
        }
        "`cancel` não leva `data`"
    } else if v.set_volume {
        if v.data.is_empty() && !v.end {
            return Ok(());
        }
        "`set_volume` não leva `data` nem `end`"
    } else if v.data.is_empty() && v.end {
        return Ok(());
    } else if v.data.len() <= 4 || v.data.len() > MAX_VOICE_BYTES {
        "`data` deve ter de 5 a 12004 bytes"
    } else if !(8_000..=24_000).contains(&v.sample_rate) {
        "`sample_rate` vai de 8000 a 24000"
    } else if v.mouth.len() > MAX_MOUTH {
        "`mouth` tem no máximo 64 bytes (um a cada 40 ms)"
    } else {
        return Ok(());
    };
    Err(Status::invalid_argument(format!("`voice`: {problem}")))
}

/// Protocolo 1.8: valida as primitivas (`break_block`, `walk`) e a `face` do `place`. Protocolo
/// 1.9: `wait` (`radius_m` finito >= 0, `position` finita), `interact` (`position` finita),
/// `use_ability` (`ability` obrigatória, `position` finita). As outras ações (inclusive as
/// aposentadas, que o core recusa com `UNIMPLEMENTED`) passam direto; a lista de avatares e de
/// habilidades (`params` das capacidades) é conferida pelo jogo (`unknown_avatar`,
/// `unknown_ability`).
pub(crate) fn validate_action(action: &Action) -> Result<(), Status> {
    match action {
        Action::Wait(w) => {
            if !(w.radius_m.is_finite() && w.radius_m >= 0.0) {
                return Err(Status::invalid_argument(
                    "`wait`: `radius_m` deve ser um número finito >= 0",
                ));
            }
            optional_position(w.position.as_ref(), "position", "wait")
        }
        Action::Voice(v) => validate_voice(v),
        Action::Interact(i) => optional_position(i.position.as_ref(), "position", "interact"),
        Action::UseAbility(u) => {
            if u.ability.trim().is_empty() {
                return Err(Status::invalid_argument("`use_ability` exige `ability`"));
            }
            optional_position(u.position.as_ref(), "position", "use_ability")
        }
        Action::BreakBlock(b) => match b.position.as_ref() {
            None => Err(Status::invalid_argument("`break_block` exige `position`")),
            Some(p) if !p.is_finite() => Err(Status::invalid_argument(
                "`break_block`: `position` com valores não finitos",
            )),
            Some(_) => Ok(()),
        },
        Action::Walk(w) => {
            if w.points.is_empty() {
                return Err(Status::invalid_argument(
                    "`walk` exige ao menos um ponto em `points`",
                ));
            }
            if w.points.iter().any(|p| !p.is_finite()) {
                return Err(Status::invalid_argument(
                    "`walk`: `points` com valores não finitos",
                ));
            }
            for (v, field) in [(w.arrive_m, "arrive_m"), (w.speed, "speed")] {
                if !(v.is_finite() && v >= 0.0) {
                    return Err(Status::invalid_argument(format!(
                        "`walk`: `{field}` deve ser um número finito >= 0"
                    )));
                }
            }
            Ok(())
        }
        Action::Place(p) => {
            let face = p.face.trim().to_ascii_lowercase();
            if face.is_empty() || PLACE_FACES.contains(&face.as_str()) {
                Ok(())
            } else {
                Err(Status::invalid_argument(format!(
                    "`place`: face desconhecida `{}` (use {} ou vazio = a melhor)",
                    p.face,
                    PLACE_FACES.join(", ")
                )))
            }
        }
        _ => Ok(()),
    }
}

/// Serviço `Companion`.
#[derive(Debug, Clone)]
pub struct CompanionService {
    ctx: ControlContext,
}

impl CompanionService {
    /// Cria o serviço.
    pub fn new(ctx: ControlContext) -> Self {
        Self { ctx }
    }
}

#[tonic::async_trait]
impl Companion for CompanionService {
    async fn spawn_companion(
        &self,
        request: Request<SpawnCompanionRequest>,
    ) -> Result<Response<EntityState>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        let result = self.ctx.run(&session, Op::SpawnCompanion(req)).await?;
        Ok(Response::new(payload::entity(result)?))
    }

    async fn list_companions(
        &self,
        request: Request<ListCompanionsRequest>,
    ) -> Result<Response<ListCompanionsResponse>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        let result = self.ctx.run(&session, Op::ListCompanions(req)).await?;
        Ok(Response::new(payload::companions(result)?))
    }

    async fn control_companion(
        &self,
        request: Request<ControlCompanionRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if req.companion_id.trim().is_empty() {
            return Err(Status::invalid_argument("`companion_id` é obrigatório"));
        }
        let Some(action) = req.action.as_ref() else {
            return Err(Status::invalid_argument(
                "ControlCompanion exige uma ação (move_to, follow, attack, pick_up, give, say, stop, look_at, play_animation, equip, rename, craft, place, expression, break_block, walk, wait, interact, use_ability, appearance, voice)",
            ));
        };
        validate_action(action)?;
        let session = req.session.clone();
        self.ctx.reply(&session, Op::ControlCompanion(req)).await
    }

    async fn despawn_companion(
        &self,
        request: Request<DespawnCompanionRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if req.companion_id.trim().is_empty() {
            return Err(Status::invalid_argument("`companion_id` é obrigatório"));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::DespawnCompanion(req)).await
    }

    /// Protocolo 1.4: o que o companheiro carrega (mesmo `InventoryState` do jogador; `player` é
    /// a referência do companheiro: se o shim não a preencher, vale o `companion_id` pedido, com
    /// jogo e sessão).
    async fn get_companion_inventory(
        &self,
        request: Request<GetCompanionInventoryRequest>,
    ) -> Result<Response<InventoryState>, Status> {
        let req = request.into_inner();
        let companion_id = req.companion_id.trim().to_string();
        if companion_id.is_empty() {
            return Err(Status::invalid_argument("`companion_id` é obrigatório"));
        }
        let session = req.session.clone();
        let result = self
            .ctx
            .run(&session, Op::GetCompanionInventory(req))
            .await?;
        let mut inventory = payload::inventory(result)?;
        if inventory.player.as_ref().is_none_or(|p| p.id.is_empty()) {
            let (game, session_id) = self
                .ctx
                .core
                .session_info(&session)
                .map(|info| (info.game, info.id))
                .unwrap_or_default();
            inventory.player = Some(EntityRef::new(game, session_id, companion_id));
        }
        Ok(Response::new(inventory))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_proto::v1::{
        CompanionAppearance, CompanionBreakBlock, CompanionInteract, CompanionMine, CompanionPlace,
        CompanionUseAbility, CompanionWait, CompanionWalk, Vec3,
    };
    use tonic::Code;

    fn bad(a: Action) -> String {
        let status = validate_action(&a).expect_err("deveria recusar");
        assert_eq!(status.code(), Code::InvalidArgument);
        status.message().to_string()
    }

    #[test]
    fn primitives_validation_protocol_1_8() {
        let p = Vec3::new(10.0, 64.0, 0.0);
        for a in [
            Action::BreakBlock(CompanionBreakBlock {
                position: Some(p),
                collect: true,
                ..Default::default()
            }),
            Action::Walk(CompanionWalk {
                points: vec![p],
                arrive_m: 0.0,
                speed: 1.5,
            }),
            Action::Place(CompanionPlace {
                block: "mock:dirt".into(),
                face: "Up".into(),
                ..Default::default()
            }),
            Action::Place(CompanionPlace::default()),
            // Aposentada: passa daqui (o core responde UNIMPLEMENTED).
            Action::Mine(CompanionMine::default()),
        ] {
            validate_action(&a).unwrap_or_else(|e| panic!("{a:?}: {e}"));
        }
        assert!(bad(Action::BreakBlock(CompanionBreakBlock::default())).contains("position"));
        assert!(
            bad(Action::BreakBlock(CompanionBreakBlock {
                position: Some(Vec3::new(f64::NAN, 0.0, 0.0)),
                collect: false,
                ..Default::default()
            }))
            .contains("não finitos")
        );
        assert!(bad(Action::Walk(CompanionWalk::default())).contains("points"));
        assert!(
            bad(Action::Walk(CompanionWalk {
                points: vec![p, Vec3::new(0.0, f64::INFINITY, 0.0)],
                ..Default::default()
            }))
            .contains("não finitos")
        );
        assert!(
            bad(Action::Walk(CompanionWalk {
                points: vec![p],
                arrive_m: -1.0,
                speed: 1.0,
            }))
            .contains("arrive_m")
        );
        assert!(
            bad(Action::Walk(CompanionWalk {
                points: vec![p],
                arrive_m: 0.5,
                speed: f64::NAN,
            }))
            .contains("speed")
        );
        assert!(
            bad(Action::Place(CompanionPlace {
                block: "mock:dirt".into(),
                face: "diagonal".into(),
                ..Default::default()
            }))
            .contains("face")
        );
    }

    #[test]
    fn voice_validation_protocol_1_10() {
        let good = CompanionVoiceChunk {
            utterance: 1,
            data: vec![0; 2404].into(),
            sample_rate: 24_000,
            volume: 0.8,
            ..Default::default()
        };
        let ok = |v: CompanionVoiceChunk| validate_action(&Action::Voice(v)).expect("válido");
        ok(good.clone());
        ok(CompanionVoiceChunk {
            data: Default::default(),
            end: true,
            ..good.clone()
        });
        ok(CompanionVoiceChunk {
            utterance: 1,
            cancel: true,
            ..Default::default()
        });
        let edit = |f: fn(&mut CompanionVoiceChunk)| {
            let mut v = good.clone();
            f(&mut v);
            bad(Action::Voice(v))
        };
        assert!(edit(|v| v.utterance = 0).contains("utterance"));
        assert!(edit(|v| v.volume = f32::NAN).contains("volume"));
        assert!(edit(|v| v.volume = 1.5).contains("volume"));
        assert!(edit(|v| v.range_m = -1.0).contains("range_m"));
        assert!(edit(|v| v.sample_rate = 48_000).contains("sample_rate"));
        assert!(edit(|v| v.data = vec![0; 12_005].into()).contains("data"));
        assert!(edit(|v| v.data = Default::default()).contains("data"));
        assert!(edit(|v| v.cancel = true).contains("cancel"));
    }

    #[test]
    fn rpg_actions_validation_protocol_1_9() {
        let p = Vec3::new(1.0, 64.0, 2.0);
        for a in [
            Action::Wait(CompanionWait::default()),
            Action::Wait(CompanionWait {
                sandbox: true,
                radius_m: 7.0,
                position: Some(p),
            }),
            Action::Interact(CompanionInteract::default()),
            Action::Interact(CompanionInteract {
                entity_id: "mock:door".into(),
                position: None,
            }),
            Action::UseAbility(CompanionUseAbility {
                ability: "heal".into(),
                ..Default::default()
            }),
            // O bridge não confere a lista de avatares: é o jogo que responde unknown_avatar.
            Action::Appearance(CompanionAppearance {
                avatar: "qualquer".into(),
            }),
            Action::Appearance(CompanionAppearance::default()),
        ] {
            validate_action(&a).unwrap_or_else(|e| panic!("{a:?}: {e}"));
        }
        assert!(
            bad(Action::Wait(CompanionWait {
                radius_m: -1.0,
                ..Default::default()
            }))
            .contains("radius_m")
        );
        assert!(
            bad(Action::Wait(CompanionWait {
                position: Some(Vec3::new(f64::NAN, 0.0, 0.0)),
                ..Default::default()
            }))
            .contains("não finitos")
        );
        assert!(
            bad(Action::Interact(CompanionInteract {
                entity_id: String::new(),
                position: Some(Vec3::new(0.0, f64::INFINITY, 0.0)),
            }))
            .contains("não finitos")
        );
        assert!(bad(Action::UseAbility(CompanionUseAbility::default())).contains("ability"));
    }
}
