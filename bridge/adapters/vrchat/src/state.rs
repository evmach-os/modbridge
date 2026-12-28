//! Estado do avatar local: cache dos parâmetros (`/avatar/parameters/*`), tipos conhecidos,
//! mudanças pendentes (evento `entity.parameters_changed`) e o `EntityState` do jogador local.

use std::collections::{BTreeMap, HashMap, HashSet};

use mb_proto::time::now_unix_ms;
use mb_proto::v1::{EntityRef, EntityState, Event, Value, Vec3};

use crate::osc::ParamKind;
use crate::{GAME_ID, LOCAL_PLAYER_ID, PLAYER_TYPE};

/// Tipo do evento de parâmetros (CONTRACTS §14.1).
pub(crate) const PARAMETERS_CHANGED: &str = mb_core::events::ENTITY_PARAMETERS_CHANGED;

/// Parâmetros embutidos do VRChat que são só de leitura (o jogo os calcula). Vão em
/// `EntityState.extra`; os demais (do avatar) vão em `EntityState.parameters`.
pub(crate) const BUILTIN_READONLY: &[&str] = &[
    "IsLocal",
    "PreviewMode",
    "Viseme",
    "Voice",
    "GestureLeft",
    "GestureRight",
    "GestureLeftWeight",
    "GestureRightWeight",
    "AngularY",
    "VelocityX",
    "VelocityY",
    "VelocityZ",
    "VelocityMagnitude",
    "Upright",
    "Grounded",
    "Seated",
    "AFK",
    "TrackingType",
    "VRMode",
    "MuteSelf",
    "InStation",
    "Earmuffs",
    "IsOnFriendsList",
    "AvatarVersion",
    "IsAnimatorEnabled",
    "ScaleModified",
    "ScaleFactor",
    "ScaleFactorInverse",
    "EyeHeightAsMeters",
    "EyeHeightAsPercent",
];

/// Parâmetro lido da árvore OSCQuery do VRChat.
#[derive(Debug, Clone, PartialEq)]
pub(crate) struct TreeParam {
    /// Nome (sem `/avatar/parameters/`).
    pub name: String,
    /// Tipo (`TYPE`), se conhecido.
    pub kind: Option<ParamKind>,
    /// `ACCESS = 1` (só leitura).
    pub readonly: bool,
    /// Valor atual (`VALUE[0]`), se houver.
    pub value: Option<Value>,
}

/// Estado do avatar local.
#[derive(Debug, Default)]
pub(crate) struct AvatarState {
    avatar_id: String,
    values: BTreeMap<String, Value>,
    kinds: HashMap<String, ParamKind>,
    readonly: HashSet<String>,
    pending: BTreeMap<String, Value>,
    pending_avatar: Option<String>,
    dirty: bool,
}

impl AvatarState {
    /// Estado vazio.
    pub(crate) fn new() -> Self {
        Self::default()
    }

    /// ID do avatar atual (vazio = desconhecido).
    pub(crate) fn avatar_id(&self) -> &str {
        &self.avatar_id
    }

    /// `/avatar/change`: novo avatar; esquece os parâmetros e tipos do anterior.
    pub(crate) fn change_avatar(&mut self, avatar_id: &str) {
        self.avatar_id = avatar_id.to_string();
        self.values.clear();
        self.kinds.clear();
        self.readonly.clear();
        self.pending.clear();
        self.pending_avatar = Some(avatar_id.to_string());
        self.dirty = true;
    }

    /// Valor recebido do VRChat (`/avatar/parameters/<nome>`). Devolve `true` se mudou.
    pub(crate) fn apply_incoming(&mut self, name: &str, value: Value, kind: ParamKind) -> bool {
        self.kinds.insert(name.to_string(), kind);
        if self.values.get(name) == Some(&value) {
            return false;
        }
        self.values.insert(name.to_string(), value.clone());
        self.pending.insert(name.to_string(), value);
        self.dirty = true;
        true
    }

    /// Valor enviado pelo bridge (atualização otimista; o eco do VRChat, se vier igual, não gera
    /// outro evento). Devolve `true` se mudou.
    pub(crate) fn apply_local(&mut self, name: &str, value: Value, kind: ParamKind) -> bool {
        self.apply_incoming(name, value, kind)
    }

    /// Árvore OSCQuery do VRChat: tipos, acesso e valores atuais. Valores novos entram no cache
    /// sem gerar evento (não são mudanças, só o estado inicial). Devolve `true` se algo mudou.
    pub(crate) fn learn_tree(&mut self, params: &[TreeParam]) -> bool {
        let mut changed = false;
        for p in params {
            if let Some(kind) = p.kind {
                if self.kinds.insert(p.name.clone(), kind) != Some(kind) {
                    changed = true;
                }
            }
            if p.readonly {
                changed |= self.readonly.insert(p.name.clone());
            }
            if let Some(v) = &p.value {
                if !self.values.contains_key(&p.name) {
                    self.values.insert(p.name.clone(), v.clone());
                    changed = true;
                }
            }
        }
        if changed {
            self.dirty = true;
        }
        changed
    }

    /// Tipo conhecido do parâmetro.
    pub(crate) fn kind_of(&self, name: &str) -> Option<ParamKind> {
        self.kinds.get(name).copied()
    }

    /// O avatar tem algum parâmetro conhecido?
    pub(crate) fn knows_parameters(&self) -> bool {
        !self.kinds.is_empty() || !self.values.is_empty()
    }

    /// O nome é conhecido (recebido ou lido do OSCQuery)?
    pub(crate) fn knows(&self, name: &str) -> bool {
        self.kinds.contains_key(name) || self.values.contains_key(name)
    }

    /// O parâmetro é só de leitura (embutido do VRChat ou `ACCESS = 1` no OSCQuery)?
    pub(crate) fn is_readonly(&self, name: &str) -> bool {
        BUILTIN_READONLY.contains(&name) || self.readonly.contains(name)
    }

    /// Valor atual.
    pub(crate) fn value(&self, name: &str) -> Option<&Value> {
        self.values.get(name)
    }

    /// Nomes graváveis conhecidos, em ordem.
    pub(crate) fn writable_names(&self) -> Vec<String> {
        let mut names: Vec<String> = self
            .kinds
            .keys()
            .chain(self.values.keys())
            .filter(|n| !self.is_readonly(n))
            .cloned()
            .collect();
        names.sort_unstable();
        names.dedup();
        names
    }

    /// Marca o jogador como alterado (ex.: `osc_active` mudou).
    pub(crate) fn mark_dirty(&mut self) {
        self.dirty = true;
    }

    /// Há mudança para mandar num snapshot? (zera a marca)
    pub(crate) fn take_dirty(&mut self) -> bool {
        std::mem::take(&mut self.dirty)
    }

    /// Esquece mudanças pendentes (sessão fechou).
    pub(crate) fn clear_pending(&mut self) {
        self.pending.clear();
        self.pending_avatar = None;
    }

    /// Evento `entity.parameters_changed` com o que mudou desde o último tick (agrupado), se
    /// houver. data: `changed` (mapa nome → valor) e, na troca de avatar, `avatar_id` e
    /// `avatar_changed = true`.
    pub(crate) fn take_event(&mut self, session_id: &str) -> Option<Event> {
        let avatar = self.pending_avatar.take();
        if avatar.is_none() && self.pending.is_empty() {
            return None;
        }
        let changed: HashMap<String, Value> =
            std::mem::take(&mut self.pending).into_iter().collect();
        let mut data: HashMap<String, Value> = HashMap::new();
        data.insert("changed".to_string(), Value::map(changed));
        if let Some(id) = avatar {
            data.insert("avatar_id".to_string(), Value::string(id));
            data.insert("avatar_changed".to_string(), Value::bool(true));
        }
        Some(Event {
            r#type: PARAMETERS_CHANGED.to_string(),
            session: session_id.to_string(),
            timestamp_ms: now_unix_ms(),
            source: Some(EntityRef::new(GAME_ID, session_id, LOCAL_PLAYER_ID)),
            target: None,
            data,
            payload: None,
        })
    }

    fn bool_param(&self, name: &str) -> Option<bool> {
        self.value(name)
            .and_then(|v| v.as_bool().or_else(|| v.as_f64().map(|f| f != 0.0)))
    }

    fn float_param(&self, name: &str) -> Option<f64> {
        self.value(name).and_then(Value::as_f64)
    }

    /// Pose genérica a partir de `AFK`, `Seated`, `Grounded` e `Upright`.
    pub(crate) fn pose(&self) -> &'static str {
        if self.bool_param("AFK") == Some(true) {
            "afk"
        } else if self.bool_param("Seated") == Some(true) {
            "sitting"
        } else if self.bool_param("Grounded") == Some(false) {
            "airborne"
        } else {
            match self.float_param("Upright") {
                Some(u) if u < 0.45 => "prone",
                Some(u) if u < 0.75 => "crouching",
                _ => "standing",
            }
        }
    }

    /// Velocidade (m/s, espaço local do avatar) de `VelocityX/Y/Z`.
    pub(crate) fn velocity(&self) -> Vec3 {
        Vec3::new(
            self.float_param("VelocityX").unwrap_or(0.0),
            self.float_param("VelocityY").unwrap_or(0.0),
            self.float_param("VelocityZ").unwrap_or(0.0),
        )
    }

    /// `EntityState` do jogador local: `parameters` = graváveis conhecidos; `extra` = os de
    /// leitura + `avatar_id` (+ `osc_active`). Sem posição (o OSC do VRChat não a expõe).
    pub(crate) fn player_state(&self, session_id: &str, osc_active: bool) -> EntityState {
        let mut parameters: HashMap<String, Value> = HashMap::new();
        let mut extra: HashMap<String, Value> = HashMap::new();
        for (name, value) in &self.values {
            if self.is_readonly(name) {
                extra.insert(name.clone(), value.clone());
            } else {
                parameters.insert(name.clone(), value.clone());
            }
        }
        extra.insert(
            "avatar_id".to_string(),
            Value::string(self.avatar_id.clone()),
        );
        extra.insert("osc_active".to_string(), Value::bool(osc_active));
        EntityState {
            r#ref: Some(EntityRef::new(GAME_ID, session_id, LOCAL_PLAYER_ID)),
            r#type: PLAYER_TYPE.to_string(),
            name: "Jogador local".to_string(),
            velocity: Some(self.velocity()),
            alive: true,
            tags: vec!["player".to_string(), "local".to_string()],
            pose: self.pose().to_string(),
            extra,
            parameters,
            ..Default::default()
        }
    }
}
