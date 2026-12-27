//! Do protocolo para [`RuleSpec`](crate::RuleSpec) e [`Catalog`](crate::Catalog).
//!
//! É uma macro porque o bridge e o `mb-shim` geram as mesmas mensagens cada um para si (o `mb-shim` não leva o gRPC).

/// Cria, no módulo de quem chama, `spec(&VrRule)`, `table(&VrRulesTable)` e `catalog(&Capability)`.
#[macro_export]
macro_rules! protocol {
    ($($v1:ident)::+) => {
        /// Uma regra do protocolo. Valor que esta versão não conhece = erro.
        pub fn spec(r: &$($v1)::+::VrRule) -> Result<$crate::RuleSpec, String> {
            use $($v1)::+ as v1;
            let new = |what: &str| format!("regra \"{}\": `{what}` de uma versão mais nova do protocolo", r.name);
            Ok($crate::RuleSpec {
                name: r.name.clone(),
                gesture: r.gesture.clone(),
                action: r.action.clone(),
                priority: r.priority,
                hand: match v1::VrRuleHand::try_from(r.hand).map_err(|_| new("hand"))? {
                    v1::VrRuleHand::Any => $crate::RuleHand::Any,
                    v1::VrRuleHand::Left => $crate::RuleHand::Left,
                    v1::VrRuleHand::Right => $crate::RuleHand::Right,
                    v1::VrRuleHand::Main => $crate::RuleHand::Main,
                    v1::VrRuleHand::Other => $crate::RuleHand::Other,
                },
                button: match v1::VrButton::try_from(r.button)
                    .map_err(|_| format!("regra \"{}\": `button` só pode ser grip, trigger ou stick", r.name))?
                {
                    v1::VrButton::Grip => $crate::Button::Grip,
                    v1::VrButton::Trigger => $crate::Button::Trigger,
                    v1::VrButton::Stick => $crate::Button::Stick,
                },
                when: match v1::VrWhen::try_from(r.when).map_err(|_| new("when"))? {
                    v1::VrWhen::Press => $crate::When::Press,
                    v1::VrWhen::Hold => $crate::When::Hold,
                    v1::VrWhen::Release => $crate::When::Release,
                    v1::VrWhen::Move => $crate::When::Move,
                },
                place: r.place.clone(),
                anchor: match v1::VrAnchor::try_from(r.anchor).map_err(|_| new("anchor"))? {
                    v1::VrAnchor::Body => $crate::Anchor::Body,
                    v1::VrAnchor::Head => $crate::Anchor::Head,
                    v1::VrAnchor::OtherHand => $crate::Anchor::OtherHand,
                },
                at: r.at.as_ref().map(|p| [p.x as f32, p.y as f32, p.z as f32]),
                radius: r.radius,
                hold_ms: r.hold_ms,
                distance: r.distance,
            })
        }

        /// A tabela inteira, com o dono de cada regra.
        pub fn table(t: &$($v1)::+::VrRulesTable) -> Result<Vec<(u32, $crate::RuleSpec)>, String> {
            t.rules
                .iter()
                .map(|o| Ok((o.owner_id, spec(o.rule.as_ref().ok_or("regra vazia")?)?)))
                .collect()
        }

        /// O que o jogo sabe fazer, dos `params` da capacidade `vr.rules`.
        pub fn catalog(c: &$($v1)::+::Capability) -> $crate::Catalog {
            use $($v1)::+::value::Kind;
            let text = |v: &$($v1)::+::Value| match &v.kind {
                Some(Kind::StringValue(s)) => s.clone(),
                _ => String::new(),
            };
            let mut out = $crate::Catalog::default();
            if let Some(Kind::ListValue(l)) = c.params.get("actions").and_then(|v| v.kind.as_ref()) {
                out.actions = l.values.iter().map(text).filter(|s| !s.is_empty()).collect();
            }
            if let Some(Kind::MapValue(m)) = c.params.get("gestures").and_then(|v| v.kind.as_ref()) {
                out.gestures = m.fields.iter().map(|(k, v)| (k.clone(), text(v))).collect();
            }
            out.gestures.sort();
            out
        }
    };
}
