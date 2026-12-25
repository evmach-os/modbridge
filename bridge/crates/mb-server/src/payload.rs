//! Extrai a resposta de cada RPC do payload de um `CommandResult`.

use mb_proto::v1::command_result::Payload;
use mb_proto::v1::{
    BlocksResponse, CommandReply, CommandResult, EntityState, GetPlayersResponse, InventoryState,
    ListCompanionsResponse, ListNpcsResponse, ObjectsResponse, PerceptionReport, ResultCode,
    WorldState,
};
use tonic::Status;

fn unexpected(expected: &str, got: &Option<Payload>) -> Status {
    let got = match got {
        None => "nenhum",
        Some(Payload::Reply(_)) => "reply",
        Some(Payload::Players(_)) => "players",
        Some(Payload::Npcs(_)) => "npcs",
        Some(Payload::Entity(_)) => "entity",
        Some(Payload::World(_)) => "world",
        Some(Payload::Perception(_)) => "perception",
        Some(Payload::Companions(_)) => "companions",
        Some(Payload::Inventory(_)) => "inventory",
        Some(Payload::Blocks(_)) => "blocks",
        Some(Payload::Objects(_)) => "objects",
    };
    Status::internal(format!(
        "o jogo respondeu com payload `{got}`, esperado `{expected}`"
    ))
}

/// `CommandReply` (sempre com `code = OK`; o erro já virou status antes).
pub fn reply(result: CommandResult) -> CommandReply {
    let message = result.message;
    match result.payload {
        Some(Payload::Reply(mut r)) => {
            r.code = ResultCode::Ok as i32;
            if r.message.is_empty() {
                r.message = message;
            }
            r
        }
        Some(Payload::Entity(e)) => CommandReply {
            code: ResultCode::Ok as i32,
            message,
            data: Default::default(),
            entity: Some(e),
        },
        _ => CommandReply {
            code: ResultCode::Ok as i32,
            message,
            data: Default::default(),
            entity: None,
        },
    }
}

/// `GetPlayersResponse` (payload vazio = lista vazia).
pub fn players(result: CommandResult) -> Result<GetPlayersResponse, Status> {
    match result.payload {
        Some(Payload::Players(p)) => Ok(p),
        None => Ok(GetPlayersResponse::default()),
        other => Err(unexpected("players", &other)),
    }
}

/// `ListNpcsResponse` (payload vazio = lista vazia).
pub fn npcs(result: CommandResult) -> Result<ListNpcsResponse, Status> {
    match result.payload {
        Some(Payload::Npcs(n)) => Ok(n),
        None => Ok(ListNpcsResponse::default()),
        other => Err(unexpected("npcs", &other)),
    }
}

/// `ListCompanionsResponse` (payload vazio = lista vazia).
pub fn companions(result: CommandResult) -> Result<ListCompanionsResponse, Status> {
    match result.payload {
        Some(Payload::Companions(c)) => Ok(c),
        None => Ok(ListCompanionsResponse::default()),
        other => Err(unexpected("companions", &other)),
    }
}

/// `EntityState` (aceita `entity` ou `reply.entity`).
pub fn entity(result: CommandResult) -> Result<EntityState, Status> {
    match result.payload {
        Some(Payload::Entity(e)) => Ok(e),
        Some(Payload::Reply(CommandReply {
            entity: Some(e), ..
        })) => Ok(e),
        other => Err(unexpected("entity", &other)),
    }
}

/// `WorldState`.
pub fn world(result: CommandResult) -> Result<WorldState, Status> {
    match result.payload {
        Some(Payload::World(w)) => Ok(w),
        other => Err(unexpected("world", &other)),
    }
}

/// `InventoryState` (protocolo 1.3; também o do companheiro, `GetCompanionInventory`, no 1.4).
pub fn inventory(result: CommandResult) -> Result<InventoryState, Status> {
    match result.payload {
        Some(Payload::Inventory(i)) => Ok(i),
        other => Err(unexpected("inventory", &other)),
    }
}

/// `BlocksResponse` (protocolo 1.8, `World.GetBlocks`).
pub fn blocks(result: CommandResult) -> Result<BlocksResponse, Status> {
    match result.payload {
        Some(Payload::Blocks(b)) => Ok(b),
        other => Err(unexpected("blocks", &other)),
    }
}

/// `ObjectsResponse` (protocolo 1.9, complemento: `World.GetObjects`; payload vazio = lista vazia).
pub fn objects(result: CommandResult) -> Result<ObjectsResponse, Status> {
    match result.payload {
        Some(Payload::Objects(o)) => Ok(o),
        None => Ok(ObjectsResponse::default()),
        other => Err(unexpected("objects", &other)),
    }
}

/// `PerceptionReport`.
pub fn perception(result: CommandResult) -> Result<PerceptionReport, Status> {
    match result.payload {
        Some(Payload::Perception(p)) => Ok(p),
        other => Err(unexpected("perception", &other)),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_proto::v1::EntityRef;

    fn result(payload: Option<Payload>) -> CommandResult {
        CommandResult {
            request_id: 1,
            code: ResultCode::Ok as i32,
            message: "ok".into(),
            payload,
        }
    }

    #[test]
    fn reply_from_any_payload() {
        let r = reply(result(None));
        assert_eq!(r.message, "ok");
        let e = EntityState {
            r#ref: Some(EntityRef::new("g", "g-1", "e")),
            ..Default::default()
        };
        let r = reply(result(Some(Payload::Entity(e.clone()))));
        assert_eq!(r.entity, Some(e));
    }

    #[test]
    fn entity_from_reply() {
        let e = EntityState::default();
        let r = result(Some(Payload::Reply(CommandReply {
            entity: Some(e.clone()),
            ..Default::default()
        })));
        assert_eq!(entity(r).ok(), Some(e));
        assert!(entity(result(None)).is_err());
    }

    #[test]
    fn lists_accept_empty_payload() {
        assert!(players(result(None)).expect("vazio").players.is_empty());
        assert!(npcs(result(None)).expect("vazio").npcs.is_empty());
        assert!(world(result(None)).is_err());
        assert!(perception(result(Some(Payload::Npcs(Default::default())))).is_err());
    }

    #[test]
    fn inventory_requires_inventory_payload() {
        let inv = InventoryState {
            selected_slot: 2,
            max_food: 20.0,
            ..Default::default()
        };
        assert_eq!(
            inventory(result(Some(Payload::Inventory(inv.clone())))).ok(),
            Some(inv)
        );
        assert!(inventory(result(None)).is_err());
        let err = inventory(result(Some(Payload::Reply(CommandReply::default())))).unwrap_err();
        assert!(err.message().contains("inventory"), "{}", err.message());
    }

    #[test]
    fn objects_accepts_empty_and_requires_objects_payload() {
        assert!(objects(result(None)).expect("vazio").objects.is_empty());
        let o = ObjectsResponse {
            world: "w".into(),
            objects: vec![Default::default()],
            truncated: false,
        };
        assert_eq!(
            objects(result(Some(Payload::Objects(o.clone())))).ok(),
            Some(o)
        );
        let err = objects(result(Some(Payload::Npcs(Default::default())))).unwrap_err();
        assert!(
            err.message().contains("`npcs`, esperado `objects`"),
            "{}",
            err.message()
        );
    }

    #[test]
    fn blocks_requires_blocks_payload() {
        let b = BlocksResponse {
            size_x: 1,
            size_y: 1,
            size_z: 1,
            palette: vec!["minecraft:air".into()],
            cells: vec![0],
            ..Default::default()
        };
        assert_eq!(
            blocks(result(Some(Payload::Blocks(b.clone())))).ok(),
            Some(b)
        );
        assert!(blocks(result(None)).is_err());
        let err = blocks(result(Some(Payload::World(Default::default())))).unwrap_err();
        assert!(
            err.message().contains("`world`, esperado `blocks`"),
            "{}",
            err.message()
        );
    }
}
