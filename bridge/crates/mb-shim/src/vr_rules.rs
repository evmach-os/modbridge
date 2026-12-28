//! Protocolo 1.14: as regras de gestos no lado do jogo (CONTRACTS §27.6).

use std::collections::HashMap;

use mb_vr_rules::{EVENT, Fired, Rules};

use crate::link::string_value;
use crate::v1::{Capability, Event, Value, ValueList, ValueMap, VrFrame, VrRulesTable, value};
use crate::vr::hand_event;

mb_vr_rules::protocol!(crate::v1);

pub const CAPABILITY: &str = "vr.rules";

/// A capacidade, com o que o jogo sabe fazer: as ações, e os gestos padrão com a ação de cada um.
pub fn capability(actions: &[&str], gestures: &[(&str, &str)]) -> Capability {
    let value = |kind| Value { kind: Some(kind) };
    let list = ValueList {
        values: actions.iter().map(|a| string_value(a)).collect(),
    };
    let map = ValueMap {
        fields: gestures
            .iter()
            .map(|(g, a)| ((*g).to_string(), string_value(a)))
            .collect(),
    };
    Capability {
        name: CAPABILITY.into(),
        version: 1,
        params: HashMap::from([
            ("actions".to_string(), value(value::Kind::ListValue(list))),
            ("gestures".to_string(), value(value::Kind::MapValue(map))),
        ]),
    }
}

/// Confere a tabela contra a capacidade declarada.
pub fn build(capability: &Capability, table_: &VrRulesTable) -> Result<Rules, String> {
    Rules::build(&catalog(capability), &table(table_)?)
}

/// O evento `vr.rule` de uma regra cuja ação é do projeto. Mande com `Link::emit_event`.
pub fn event(rules: &Rules, fired: Fired, frame: &VrFrame, player_id: &str) -> Event {
    let rule = rules.rule(fired.rule);
    let owner = Value {
        kind: Some(value::Kind::IntValue(rule.owner.into())),
    };
    let data = HashMap::from([
        ("rule".to_string(), string_value(&rule.name)),
        ("owner".to_string(), owner),
    ]);
    hand_event(EVENT, data, fired.hand, frame, player_id)
}
