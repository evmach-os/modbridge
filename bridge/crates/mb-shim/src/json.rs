//! JSON ↔ protobuf no mapeamento canônico do proto3 (serde gerado pelo pbjson): nomes em lowerCamelCase,
//! int64/uint64 como string (na entrada também aceita número), oneof pelo nome do campo, enums pelo nome (na entrada
//! também aceita número), `bytes` em base64. Na entrada, nomes em snake_case também valem; campos desconhecidos são
//! erro (pegam erro de digitação no plugin).

use serde::Serialize;
use serde::de::DeserializeOwned;

/// Lê `T` de um JSON. O erro já vem em português, com o nome do tipo.
pub fn from_json<T: DeserializeOwned>(text: &str, what: &str) -> Result<T, String> {
    serde_json::from_str(text)
        .map_err(|e| format!("{what} inválido: {e} (JSON: {})", excerpt(text)))
}

/// Escreve `T` em JSON compacto.
pub fn to_json<T: Serialize>(value: &T) -> String {
    serde_json::to_string(value).unwrap_or_else(|_| "{}".to_string())
}

/// Começo do texto, para mensagens de erro.
pub fn excerpt(text: &str) -> String {
    const MAX: usize = 200;
    if text.len() <= MAX {
        return text.to_string();
    }
    let mut end = MAX;
    while !text.is_char_boundary(end) {
        end -= 1;
    }
    format!("{}…", &text[..end])
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::v1::{
        Command, CommandResult, ControlCompanionRequest, EntityRef, EntityState, Event, ResultCode,
        Side, TickSnapshot, Value, Vec3, command, command_result, control_companion_request, value,
    };
    use serde_json::json;

    fn roundtrip<T>(v: &T) -> T
    where
        T: Serialize + DeserializeOwned + PartialEq + std::fmt::Debug,
    {
        let text = to_json(v);
        let back: T = from_json(&text, "teste").unwrap();
        assert_eq!(&back, v, "ida e volta mudou o valor; JSON: {text}");
        back
    }

    #[test]
    fn command_uses_canonical_mapping() {
        let text = r#"{"requestId":"7","timeoutMs":"1500","controlCompanion":{"companionId":"c1","follow":{"targetId":"p","minDistanceM":2}}}"#;
        let c: Command = from_json(text, "Command").unwrap();
        assert_eq!(c.request_id, 7);
        assert_eq!(c.timeout_ms, 1500);
        match &c.op {
            Some(command::Op::ControlCompanion(ControlCompanionRequest {
                companion_id,
                action,
                ..
            })) => {
                assert_eq!(companion_id, "c1");
                match action {
                    Some(control_companion_request::Action::Follow(f)) => {
                        assert_eq!(f.target_id, "p");
                        assert_eq!(f.min_distance_m, 2.0);
                    }
                    other => panic!("oneof aninhado errado: {other:?}"),
                }
            }
            other => panic!("oneof errado: {other:?}"),
        }
        let out: serde_json::Value = serde_json::from_str(&to_json(&c)).unwrap();
        assert_eq!(out["requestId"], json!("7"), "uint64 sai como string");
        assert_eq!(out["timeoutMs"], json!("1500"), "int64 sai como string");
        assert!(
            out.get("controlCompanion").is_some(),
            "oneof pelo nome do campo em camelCase: {out}"
        );
        roundtrip(&c);

        // Números e snake_case também entram.
        let c2: Command = from_json(r#"{"request_id":7,"timeout_ms":1500,"control_companion":{"companion_id":"c1","follow":{"target_id":"p","min_distance_m":2.0}}}"#, "Command").unwrap();
        assert_eq!(c2, c);
        assert!(from_json::<Command>(r#"{"requestId":"1","naoExiste":true}"#, "Command").is_err());
    }

    #[test]
    fn command_result_with_payload_and_values() {
        let mut data = std::collections::HashMap::new();
        data.insert(
            "ok".to_string(),
            Value {
                kind: Some(value::Kind::BoolValue(true)),
            },
        );
        data.insert(
            "n".to_string(),
            Value {
                kind: Some(value::Kind::IntValue(-5)),
            },
        );
        data.insert(
            "pos".to_string(),
            Value {
                kind: Some(value::Kind::Vec3Value(Vec3 {
                    x: 1.5,
                    y: 2.0,
                    z: -3.0,
                })),
            },
        );
        data.insert(
            "raw".to_string(),
            Value {
                kind: Some(value::Kind::BytesValue(vec![0, 1, 2, 255])),
            },
        );
        let r = CommandResult {
            request_id: 42,
            code: ResultCode::NotFound as i32,
            message: "sumiu".into(),
            payload: Some(command_result::Payload::Reply(crate::v1::CommandReply {
                data,
                ..Default::default()
            })),
        };
        let back = roundtrip(&r);
        let out: serde_json::Value = serde_json::from_str(&to_json(&back)).unwrap();
        assert_eq!(
            out["code"],
            json!("RESULT_CODE_NOT_FOUND"),
            "enum pelo nome"
        );
        assert_eq!(out["reply"]["data"]["n"]["intValue"], json!("-5"));
        assert_eq!(out["reply"]["data"]["ok"]["boolValue"], json!(true));
        assert_eq!(out["reply"]["data"]["raw"]["bytesValue"], json!("AAEC/w=="));

        let r2: CommandResult = from_json(r#"{"requestId":"3","code":"RESULT_CODE_OK","reply":{"data":{"x":{"doubleValue":1.25}}}}"#, "CommandResult").unwrap();
        assert_eq!(r2.code, ResultCode::Ok as i32);
        let r3: CommandResult =
            from_json(r#"{"requestId":"3","code":4}"#, "CommandResult").unwrap();
        assert_eq!(r3.code, ResultCode::InvalidArgument as i32);
    }

    #[test]
    fn snapshot_with_entities_events_and_side() {
        let s = TickSnapshot {
            seq: 3,
            game_time_ms: 123_456_789_012,
            full: true,
            entities: vec![EntityState {
                r#ref: Some(EntityRef {
                    id: "0x00012345".into(),
                    ..Default::default()
                }),
                position: Some(Vec3 {
                    x: 1.0,
                    y: 2.0,
                    z: 3.0,
                }),
                ..Default::default()
            }],
            removed: vec!["0x0000ABCD".into()],
            world: None,
            events: vec![Event {
                r#type: "companion.downed".into(),
                timestamp_ms: 1,
                ..Default::default()
            }],
            side: Side::Both as i32,
            ..Default::default()
        };
        let back = roundtrip(&s);
        let out: serde_json::Value = serde_json::from_str(&to_json(&back)).unwrap();
        assert_eq!(out["gameTimeMs"], json!("123456789012"));
        assert_eq!(out["side"], json!("SIDE_BOTH"));
        assert_eq!(out["events"][0]["type"], json!("companion.downed"));
        assert_eq!(out["entities"][0]["ref"]["id"], json!("0x00012345"));
        assert!(out.get("world").is_none(), "campo vazio não sai");

        let parsed: TickSnapshot = from_json(
            r#"{"full":true,"entities":[{"ref":{"id":"a"}}]}"#,
            "TickSnapshot",
        )
        .unwrap();
        assert!(parsed.full);
        assert_eq!(parsed.entities.len(), 1);
    }

    #[test]
    fn errors_are_readable() {
        let e = from_json::<Command>("{", "Command").unwrap_err();
        assert!(e.starts_with("Command inválido"), "{e}");
        assert!(excerpt(&"é".repeat(300)).ends_with('…'));
    }
}
