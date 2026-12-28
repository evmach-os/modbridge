//! Protocolo 1.14: as regras de gestos de cada projeto, juntas numa tabela só para o jogo (CONTRACTS §27.6).

use std::sync::Arc;
use std::sync::atomic::{AtomicU32, AtomicU64, Ordering};

use mb_proto::v1::command::Op;
use mb_proto::v1::{
    VrDefaultGesture, VrOwnedRule, VrRule, VrRuleState, VrRulesRequest, VrRulesState, VrRulesTable,
};
use mb_vr_rules::{Catalog, PLACES, RuleSpec, Rules};
use tokio::sync::watch;
use tracing::warn;

use super::{Core, vr::require};
use crate::capability::{Requirement, names};
use crate::error::CoreError;

mb_vr_rules::protocol!(mb_proto::v1);

const MAX_ID: usize = 64;

#[derive(Clone)]
struct Owner {
    holder: String,
    name: String,
    id: u32,
    /// Muda a cada tabela: quem segurava a anterior não tira a nova.
    generation: u64,
    rules: Vec<(VrRule, RuleSpec)>,
}

#[derive(Default)]
struct Shared {
    /// Na ordem de chegada. A trava dura até o jogo responder: as tabelas chegam a ele na ordem certa.
    owners: tokio::sync::Mutex<Vec<Owner>>,
    changed: watch::Sender<()>,
}

/// As regras guardadas na sessão. Somem com ela, e quem as segura fica sabendo.
#[derive(Default)]
pub(super) struct VrRules(Arc<Shared>);

/// As regras de um projeto, enquanto alguém as quiser.
#[derive(Debug)]
pub struct VrRulesHold {
    session: String,
    generation: u64,
    changed: watch::Receiver<()>,
}

impl VrRulesHold {
    /// Espera as regras de alguém mudarem. `false` = a sessão, ou o VR dela, foi embora.
    pub async fn changed(&mut self) -> bool {
        self.changed.changed().await.is_ok()
    }
}

impl Core {
    /// Guarda a tabela do projeto (no lugar da anterior dele) e manda a soma ao jogo. Com erro, tudo fica como estava.
    ///
    /// Não cancele no meio: o jogo pode já ter aceitado.
    pub async fn set_vr_rules(&self, request: VrRulesRequest) -> Result<VrRulesHold, CoreError> {
        static IDS: AtomicU32 = AtomicU32::new(1);
        static GENERATIONS: AtomicU64 = AtomicU64::new(1);
        let (session, catalog, shared) = self.vr_rules_of(&request.session)?;
        let holder = request.holder;
        if holder.is_empty() || holder.len() > MAX_ID {
            return Err(CoreError::InvalidArgument(format!(
                "Vr.SetRules exige `holder`, de até {MAX_ID} letras"
            )));
        }
        let rules = request
            .rules
            .into_iter()
            .map(|r| spec(&r).map(|s| (r, s)))
            .collect::<Result<Vec<_>, _>>()
            .map_err(CoreError::InvalidArgument)?;

        let mut owners = shared.owners.lock().await;
        let mut next = owners.clone();
        let generation = GENERATIONS.fetch_add(1, Ordering::Relaxed);
        let mine = Owner {
            id: 0,
            name: request.owner.chars().take(MAX_ID).collect(),
            holder: holder.clone(),
            generation,
            rules,
        };
        match next.iter_mut().find(|o| o.holder == holder) {
            Some(old) => *old = Owner { id: old.id, ..mine },
            None => next.push(Owner {
                id: IDS.fetch_add(1, Ordering::Relaxed),
                ..mine
            }),
        }
        // O jogo confere de novo; aqui o erro sai sem mexer com ele.
        build(&catalog, &next).map_err(CoreError::InvalidArgument)?;
        if let Err(e) = self.execute(&session, table_op(&next)).await {
            if matches!(e, CoreError::Timeout(_)) {
                // Ele pode aceitar tarde: volta à tabela que vale.
                let _ = self.execute(&session, table_op(&owners)).await;
            }
            return Err(e);
        }
        *owners = next;
        shared.changed.send_replace(());
        let mut changed = shared.changed.subscribe();
        changed.mark_unchanged();
        Ok(VrRulesHold {
            session,
            generation,
            changed,
        })
    }

    /// O projeto que segurava foi embora: as regras dele saem, a não ser que ele já tenha mandado outras.
    pub async fn release_vr_rules(&self, hold: &VrRulesHold) {
        // Sessão fechada: não há o que tirar.
        if let Ok((session, _, shared)) = self.vr_rules_of(&hold.session) {
            self.remove_vr_rules(&session, &shared, |o| o.generation == hold.generation)
                .await;
        }
    }

    /// Tira as regras de `holder`.
    pub async fn clear_vr_rules(
        &self,
        session: &str,
        holder: &str,
    ) -> Result<VrRulesState, CoreError> {
        let (session, _, shared) = self.vr_rules_of(session)?;
        self.remove_vr_rules(&session, &shared, |o| o.holder == holder)
            .await;
        self.vr_rules(&session).await
    }

    async fn remove_vr_rules(&self, session: &str, shared: &Shared, gone: impl Fn(&Owner) -> bool) {
        let mut owners = shared.owners.lock().await;
        let before = owners.len();
        owners.retain(|o| !gone(o));
        if owners.len() == before {
            return;
        }
        if let Err(e) = self.execute(session, table_op(&owners)).await {
            // Uma vez mais; se o jogo caiu, ele já voltou aos gestos padrão sozinho.
            if let Err(e) = self.execute(session, table_op(&owners)).await {
                warn!(
                    session,
                    "o jogo não confirmou a retirada das regras de VR: {e}"
                );
            }
            warn!(session, "o jogo demorou a tirar as regras de VR: {e}");
        }
        shared.changed.send_replace(());
    }

    /// O que o jogo oferece e as regras de todos.
    pub async fn vr_rules(&self, session: &str) -> Result<VrRulesState, CoreError> {
        let (_, catalog, shared) = self.vr_rules_of(session)?;
        let owners = shared.owners.lock().await;
        Ok(state(&catalog, &owners))
    }

    /// O mesmo, para quem segura uma tabela. `None` = ela foi trocada ou tirada.
    pub async fn held_vr_rules(&self, hold: &VrRulesHold) -> Option<VrRulesState> {
        let (_, catalog, shared) = self.vr_rules_of(&hold.session).ok()?;
        let owners = shared.owners.lock().await;
        let mine = owners.iter().find(|o| o.generation == hold.generation)?;
        Some(VrRulesState {
            owner_id: mine.id,
            ..state(&catalog, &owners)
        })
    }

    fn vr_rules_of(&self, session: &str) -> Result<(String, Catalog, Arc<Shared>), CoreError> {
        let reg = self.registry.read();
        let s = require(reg.resolve(session)?, Requirement::One(names::VR_RULES))?;
        let catalog = s
            .capabilities
            .iter()
            .find(|c| c.name == names::VR_RULES)
            .map(catalog);
        Ok((
            s.id.clone(),
            catalog.unwrap_or_default(),
            s.vr_rules.0.clone(),
        ))
    }
}

fn all(owners: &[Owner]) -> impl Iterator<Item = (&Owner, &VrRule, &RuleSpec)> {
    owners
        .iter()
        .flat_map(|o| o.rules.iter().map(move |(r, s)| (o, r, s)))
}

fn build(catalog: &Catalog, owners: &[Owner]) -> Result<Rules, String> {
    let rules: Vec<_> = all(owners).map(|(o, _, s)| (o.id, s.clone())).collect();
    Rules::build(catalog, &rules)
}

fn table_op(owners: &[Owner]) -> Op {
    Op::VrRules(VrRulesTable {
        rules: all(owners)
            .map(|(o, r, _)| VrOwnedRule {
                rule: Some(r.clone()),
                owner_id: o.id,
            })
            .collect(),
    })
}

fn state(catalog: &Catalog, owners: &[Owner]) -> VrRulesState {
    let built = build(catalog, owners).unwrap_or_default();
    let names: Vec<&str> = all(owners).map(|(o, ..)| o.name.as_str()).collect();
    let blocked = |i: usize| {
        let winner = (!built.is_empty()).then(|| built.blocked_by(i)).flatten();
        winner.map_or(String::new(), |w| match names[w] {
            "" => "outro projeto".into(),
            name => name.into(),
        })
    };
    VrRulesState {
        actions: catalog.actions.clone(),
        gestures: catalog
            .gestures
            .iter()
            .map(|(name, action)| VrDefaultGesture {
                name: name.clone(),
                action: action.clone(),
            })
            .collect(),
        places: PLACES.iter().map(|(name, _)| (*name).to_string()).collect(),
        rules: all(owners)
            .enumerate()
            .map(|(i, (o, r, _))| VrRuleState {
                rule: Some(r.clone()),
                owner: o.name.clone(),
                blocked_by: blocked(i),
            })
            .collect(),
        owner_id: 0,
    }
}
