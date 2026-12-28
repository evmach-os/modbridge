//! Percepção simulada: visão (campo de visão + alcance + linha de visada pelos blocos)
//! e audição (sons recentes, atenuação linear pela distância, abafados por blocos).

use std::collections::BTreeSet;

use mb_proto::data;
use mb_proto::time::now_unix_ms;
use mb_proto::v1::{HeardSound, PerceptionParams, PerceptionReport, SeenEntity, Value, event};

use crate::world::{Kind, MockWorld, PerceptionMemory, look_vector};

/// Resultado interno da percepção de um observador.
pub(crate) struct Perceived {
    pub report: PerceptionReport,
    /// Entidades vistas com linha de visada.
    pub seen_ids: BTreeSet<String>,
    /// Sons ouvidos mais novos que o instante pedido.
    pub new_sounds: Vec<String>,
    /// Instante (tempo de jogo) do som ouvido mais novo.
    pub newest_sound_ms: i64,
}

/// Valida parâmetros de percepção.
pub(crate) fn validate_params(p: &PerceptionParams) -> Result<(), String> {
    if !p.fov_deg.is_finite() || p.fov_deg <= 0.0 || p.fov_deg > 360.0 {
        return Err("fov_deg deve estar em (0, 360]".to_string());
    }
    if !p.vision_range_m.is_finite() || p.vision_range_m < 0.0 {
        return Err("vision_range_m deve ser >= 0".to_string());
    }
    if !p.hearing_range_m.is_finite() || p.hearing_range_m < 0.0 {
        return Err("hearing_range_m deve ser >= 0".to_string());
    }
    if !p.hearing_threshold.is_finite() || !(0.0..=1.0).contains(&p.hearing_threshold) {
        return Err("hearing_threshold deve estar em [0, 1]".to_string());
    }
    Ok(())
}

impl MockWorld {
    /// Parâmetros efetivos de um observador.
    pub(crate) fn params_for(&self, observer_id: &str) -> PerceptionParams {
        self.observer_params
            .get(observer_id)
            .cloned()
            .unwrap_or_else(|| self.default_params.clone())
    }

    /// Relatório de percepção de um observador (`None` se ele não existe).
    pub fn perception(&self, observer_id: &str) -> Option<PerceptionReport> {
        self.perceive(observer_id, i64::MIN).map(|p| p.report)
    }

    pub(crate) fn perceive(&self, observer_id: &str, since_game_ms: i64) -> Option<Perceived> {
        let observer = self.entities.get(observer_id)?;
        let params = self.params_for(observer_id);
        let eye = observer.eye();
        let look = look_vector(observer.yaw, observer.pitch);
        let half_fov = f64::from(params.fov_deg) / 2.0;

        let mut seen = Vec::new();
        let mut seen_ids = BTreeSet::new();
        for (id, other) in &self.entities {
            if id == observer_id || !other.alive {
                continue;
            }
            let center = other.center();
            let to = center.minus(&eye);
            let distance = to.length();
            if distance > params.vision_range_m {
                continue;
            }
            let angle = if distance < 1e-6 {
                0.0
            } else {
                look.angle_deg(&to)
            };
            if angle > half_fov {
                continue;
            }
            let line_of_sight = !self.segment_blocked(&eye, &center);
            if params.occlusion && !line_of_sight {
                continue;
            }
            if line_of_sight {
                seen_ids.insert(id.clone());
            }
            seen.push(SeenEntity {
                entity: Some(self.entity_ref(id)),
                distance,
                angle_deg: angle as f32,
                line_of_sight,
                position: Some(other.pos.clone()),
                r#type: other.type_name.clone(),
            });
        }
        seen.sort_by(|a, b| a.distance.total_cmp(&b.distance));

        let mut heard = Vec::new();
        let mut new_sounds = Vec::new();
        let mut newest = since_game_ms;
        for sound in &self.sounds {
            if sound.source.as_deref() == Some(observer_id) {
                continue;
            }
            let distance = sound.pos.distance(&eye);
            if params.hearing_range_m <= 0.0 || distance > params.hearing_range_m {
                continue;
            }
            let occluded = params.occlusion && self.segment_blocked(&eye, &sound.pos);
            let attenuation = (1.0 - distance / params.hearing_range_m).clamp(0.0, 1.0);
            let occlusion_factor = if occluded { 0.5 } else { 1.0 };
            let volume = (f64::from(sound.volume.min(1.0)) * attenuation * occlusion_factor) as f32;
            if volume < params.hearing_threshold {
                continue;
            }
            if sound.game_ms > since_game_ms {
                new_sounds.push(sound.name.clone());
                newest = newest.max(sound.game_ms);
            }
            heard.push(HeardSound {
                sound: sound.name.clone(),
                position: Some(sound.pos.clone()),
                distance,
                volume,
                source_volume: sound.volume,
                source: sound.source.as_deref().map(|id| self.entity_ref(id)),
                timestamp_ms: sound.unix_ms,
                occluded,
                category: sound.category.clone(),
            });
        }

        let report = PerceptionReport {
            observer: Some(self.entity_ref(observer_id)),
            seen,
            heard,
            params: Some(params),
            timestamp_ms: now_unix_ms(),
        };
        Some(Perceived {
            report,
            seen_ids,
            new_sounds,
            newest_sound_ms: newest,
        })
    }

    /// Calcula a percepção de NPCs e companheiros e publica `perception.changed`
    /// quando alguém passou a ver/deixou de ver uma entidade ou ouviu um som novo.
    pub(crate) fn update_perception_events(&mut self) {
        let observers: Vec<String> = self
            .entities
            .values()
            .filter(|e| e.alive && matches!(e.kind, Kind::Npc | Kind::Companion))
            .map(|e| e.id.clone())
            .collect();
        for id in observers {
            let (previous, since) = match self.memory.get(&id) {
                Some(m) => (m.seen.clone(), m.last_sound_ms),
                None => (BTreeSet::new(), i64::MIN),
            };
            let Some(perceived) = self.perceive(&id, since) else {
                continue;
            };
            let gained: Vec<String> = perceived.seen_ids.difference(&previous).cloned().collect();
            let lost: Vec<String> = previous.difference(&perceived.seen_ids).cloned().collect();
            self.memory.insert(
                id.clone(),
                PerceptionMemory {
                    seen: perceived.seen_ids.clone(),
                    last_sound_ms: perceived.newest_sound_ms,
                },
            );
            if gained.is_empty() && lost.is_empty() && perceived.new_sounds.is_empty() {
                continue;
            }
            let d = data([
                ("gained_seen", Value::from(gained)),
                ("lost_seen", Value::from(lost)),
                ("heard", Value::from(perceived.new_sounds)),
            ]);
            self.push_event(
                "perception.changed",
                Some(&id),
                None,
                d,
                Some(event::Payload::Perception(perceived.report)),
            );
        }
    }
}
