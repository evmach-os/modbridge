//! Protocolo 1.7: validação do `Player.Task` (piloto automático do protagonista, CONTRACTS §20).
//!
//! Só o que vale para qualquer jogo: a ação existe, posições presentes e finitas, números finitos
//! e não negativos, textos obrigatórios e a face do `place`. O resto (alcance, receita, ferramenta,
//! se o caminho existe) é do jogo, que responde com `ResultCode` ou com o evento
//! `player.task_finished`.

use mb_proto::v1::player_task_request::Action;
use mb_proto::v1::{PlayerTaskRequest, Vec3};
use tonic::Status;

/// Faces aceitas pelo `place` (vazio = a melhor).
pub(crate) const PLACE_FACES: &[&str] = &["up", "down", "north", "south", "east", "west"];

/// Ações do `Player.Task`, para a mensagem de erro.
const ACTIONS: &str = "path, walk, mine_block, place, eat, collect, craft, smelt, activate, stop";

fn position(v: Option<&Vec3>, field: &str, action: &str) -> Result<(), Status> {
    match v {
        None => Err(Status::invalid_argument(format!(
            "`{action}` exige `{field}`"
        ))),
        Some(p) if !p.is_finite() => Err(Status::invalid_argument(format!(
            "`{action}`: `{field}` com valores não finitos"
        ))),
        Some(_) => Ok(()),
    }
}

/// Posição opcional: se vier, finita.
pub(crate) fn optional_position(v: Option<&Vec3>, field: &str, action: &str) -> Result<(), Status> {
    match v {
        Some(p) if !p.is_finite() => Err(Status::invalid_argument(format!(
            "`{action}`: `{field}` com valores não finitos"
        ))),
        _ => Ok(()),
    }
}

fn distance(v: f64, field: &str, action: &str) -> Result<(), Status> {
    if v.is_finite() && v >= 0.0 {
        Ok(())
    } else {
        Err(Status::invalid_argument(format!(
            "`{action}`: `{field}` deve ser um número finito >= 0"
        )))
    }
}

fn count(v: i32, action: &str) -> Result<(), Status> {
    if v >= 0 {
        Ok(())
    } else {
        Err(Status::invalid_argument(format!(
            "`{action}`: `count` deve ser >= 0 (0 = 1)"
        )))
    }
}

fn text(v: &str, field: &str, action: &str) -> Result<(), Status> {
    if v.trim().is_empty() {
        Err(Status::invalid_argument(format!(
            "`{action}` exige `{field}`"
        )))
    } else {
        Ok(())
    }
}

/// Valida o pedido antes de mandar ao jogo (`INVALID_ARGUMENT` com o motivo).
pub(crate) fn validate(req: &PlayerTaskRequest) -> Result<(), Status> {
    let Some(action) = req.action.as_ref() else {
        return Err(Status::invalid_argument(format!(
            "Task exige uma ação ({ACTIONS})"
        )));
    };
    match action {
        Action::Path(p) => {
            position(p.target.as_ref(), "target", "path")?;
            distance(p.arrive_m, "arrive_m", "path")
        }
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
            distance(w.arrive_m, "arrive_m", "walk")
        }
        Action::MineBlock(m) => position(m.position.as_ref(), "position", "mine_block"),
        Action::Place(p) => {
            position(p.position.as_ref(), "position", "place")?;
            text(&p.block, "block", "place")?;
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
        Action::Eat(_) | Action::Stop(_) => Ok(()),
        Action::Collect(c) => distance(c.radius_m, "radius_m", "collect"),
        Action::Craft(c) => {
            text(&c.item, "item", "craft")?;
            count(c.count, "craft")
        }
        Action::Smelt(s) => {
            text(&s.item, "item", "smelt")?;
            count(s.count, "smelt")
        }
        // Protocolo 1.8: aposentada; o core responde UNIMPLEMENTED com a dica (não valida aqui
        // para o erro ser sempre o mesmo).
        Action::Scan(_) => Ok(()),
        // Protocolo 1.9: entity_id OU position; os dois vazios = o que está na mira.
        Action::Activate(a) => optional_position(a.position.as_ref(), "position", "activate"),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_proto::v1::{
        CompanionCraft, PlayerActivate, PlayerCollect, PlayerEat, PlayerMineBlock, PlayerPath,
        PlayerPlace, PlayerScan, PlayerSmelt, PlayerStop, PlayerWalk,
    };
    use tonic::Code;

    fn req(action: Action) -> PlayerTaskRequest {
        PlayerTaskRequest {
            action: Some(action),
            ..Default::default()
        }
    }

    fn bad(r: PlayerTaskRequest) -> String {
        let status = validate(&r).expect_err("deveria recusar");
        assert_eq!(status.code(), Code::InvalidArgument);
        status.message().to_string()
    }

    #[test]
    fn accepts_valid_actions() {
        let p = Vec3::new(1.0, 64.0, 2.0);
        for r in [
            req(Action::Path(PlayerPath {
                target: Some(p.clone()),
                arrive_m: 1.5,
                allow_build: true,
                allow_dig: false,
            })),
            req(Action::Walk(PlayerWalk {
                points: vec![p.clone(), Vec3::new(3.0, 64.0, 2.0)],
                arrive_m: 0.0,
                sprint: true,
            })),
            req(Action::MineBlock(PlayerMineBlock {
                position: Some(p.clone()),
                collect: true,
            })),
            req(Action::Place(PlayerPlace {
                position: Some(p.clone()),
                block: "minecraft:torch".into(),
                face: "North".into(),
            })),
            req(Action::Place(PlayerPlace {
                position: Some(p.clone()),
                block: "minecraft:cobblestone".into(),
                face: String::new(),
            })),
            req(Action::Eat(PlayerEat::default())),
            req(Action::Collect(PlayerCollect { radius_m: 8.0 })),
            req(Action::Craft(CompanionCraft {
                item: "minecraft:stick".into(),
                count: 0,
                station: String::new(),
            })),
            req(Action::Smelt(PlayerSmelt {
                item: "raw_iron".into(),
                count: 3,
            })),
            // Aposentada (1.8): passa daqui e o core responde UNIMPLEMENTED.
            req(Action::Scan(PlayerScan::default())),
            req(Action::Stop(PlayerStop {})),
            // Protocolo 1.9: vazio = o que está na mira.
            req(Action::Activate(PlayerActivate::default())),
            req(Action::Activate(PlayerActivate {
                entity_id: "mock:door".into(),
                position: None,
            })),
            req(Action::Activate(PlayerActivate {
                entity_id: String::new(),
                position: Some(p.clone()),
            })),
        ] {
            validate(&r).unwrap_or_else(|e| panic!("{r:?}: {e}"));
        }
    }

    #[test]
    fn rejects_invalid_arguments() {
        assert!(bad(PlayerTaskRequest::default()).contains("stop"));
        assert!(bad(req(Action::Path(PlayerPath::default()))).contains("target"));
        assert!(
            bad(req(Action::Path(PlayerPath {
                target: Some(Vec3::new(f64::NAN, 0.0, 0.0)),
                ..Default::default()
            })))
            .contains("não finitos")
        );
        assert!(
            bad(req(Action::Path(PlayerPath {
                target: Some(Vec3::new(0.0, 0.0, 0.0)),
                arrive_m: -1.0,
                ..Default::default()
            })))
            .contains("arrive_m")
        );
        assert!(bad(req(Action::Walk(PlayerWalk::default()))).contains("points"));
        assert!(
            bad(req(Action::Walk(PlayerWalk {
                points: vec![Vec3::new(0.0, f64::INFINITY, 0.0)],
                ..Default::default()
            })))
            .contains("não finitos")
        );
        assert!(bad(req(Action::MineBlock(PlayerMineBlock::default()))).contains("position"));
        assert!(
            bad(req(Action::Place(PlayerPlace {
                position: Some(Vec3::new(0.0, 64.0, 0.0)),
                block: String::new(),
                face: String::new(),
            })))
            .contains("block")
        );
        assert!(
            bad(req(Action::Place(PlayerPlace {
                position: Some(Vec3::new(0.0, 64.0, 0.0)),
                block: "minecraft:dirt".into(),
                face: "diagonal".into(),
            })))
            .contains("face")
        );
        assert!(
            bad(req(Action::Collect(PlayerCollect { radius_m: f64::NAN }))).contains("radius_m")
        );
        assert!(bad(req(Action::Craft(CompanionCraft::default()))).contains("item"));
        assert!(
            bad(req(Action::Activate(PlayerActivate {
                entity_id: String::new(),
                position: Some(Vec3::new(f64::NAN, 64.0, 0.0)),
            })))
            .contains("não finitos")
        );
        assert!(
            bad(req(Action::Smelt(PlayerSmelt {
                item: "raw_iron".into(),
                count: -2,
            })))
            .contains("count")
        );
    }
}
