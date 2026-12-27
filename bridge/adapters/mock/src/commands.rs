//! Aplicação dos `Command` no mundo simulado.

use std::collections::HashMap;

use mb_proto::data;
use mb_proto::math::wrap_degrees;
use mb_proto::v1::command::Op;
use mb_proto::v1::command_result::Payload;
use mb_proto::v1::control_companion_request::Action;
use mb_proto::v1::{
    AttackRequest, AttackTargetRequest, ChatRequest, Command, CommandReply, CommandResult,
    CompanionPickUp, CompanionVoiceChunk, ControlCompanionRequest, DespawnCompanionRequest, DespawnRequest, EntityState,
    FollowRequest, GetCompanionInventoryRequest, GetInventoryRequest, GetNpcRequest,
    GetPerceptionRequest, GetPlayersResponse, GetWorldRequest, JumpRequest, ListCompanionsResponse,
    ListNpcsRequest, ListNpcsResponse, LookAtRequest, LookRequest, MoveToRequest,
    PlayAnimationRequest, ResultCode, SayRequest, SelectSlotRequest, SetBlockRequest,
    SetEntityParametersRequest, SetMovementRequest, SetPerceptionParamsRequest, SetTimeRequest,
    SetWeatherRequest, SpawnCompanionRequest, SpawnEntityRequest, SwapHandsRequest,
    TeleportRequest, UseItemRequest, Value, Vec3, companion_look_at, look_at_request, look_request,
    value,
};

use crate::gear::{CompanionGear, EquipError};
use crate::perception::validate_params;
use crate::world::{
    Animation, Behavior, COMPANION_TYPE, DAY_LENGTH_MS, EAT_HOLD_MS, Entity, GROUND_Y,
    HOTBAR_SLOTS, JUMP_SPEED, Kind, MockWorld, Movement, PLAYER_ID, PlayerInventory, WORLDS,
    block_key, item_id, look_vector, yaw_pitch_towards,
};

/// `Ok` = resposta de sucesso; `Err` = resposta de erro (ambas são `CommandResult`).
type Outcome = Result<CommandResult, CommandResult>;

/// Protocolo 1.5: tamanho máximo do nome do companheiro (`rename`), em caracteres.
pub(crate) const COMPANION_NAME_MAX_CHARS: usize = 32;

/// Sucesso com `CommandReply`.
pub(crate) fn ok_reply(
    message: impl Into<String>,
    data: HashMap<String, Value>,
    entity: Option<EntityState>,
) -> CommandResult {
    let message = message.into();
    CommandResult {
        request_id: 0,
        code: ResultCode::Ok as i32,
        message: message.clone(),
        payload: Some(Payload::Reply(CommandReply {
            code: ResultCode::Ok as i32,
            message,
            data,
            entity,
        })),
    }
}

/// Sucesso com payload específico.
pub(crate) fn ok_payload(payload: Payload) -> CommandResult {
    CommandResult {
        request_id: 0,
        code: ResultCode::Ok as i32,
        message: String::new(),
        payload: Some(payload),
    }
}

/// Falha.
pub(crate) fn fail(code: ResultCode, message: impl Into<String>) -> CommandResult {
    CommandResult {
        request_id: 0,
        code: code as i32,
        message: message.into(),
        payload: None,
    }
}

fn invalid(message: impl Into<String>) -> CommandResult {
    fail(ResultCode::InvalidArgument, message)
}

/// Protocolo 1.8: ação aposentada (o core já recusa antes; resposta por garantia).
fn retired(hint: &str) -> CommandResult {
    fail(
        ResultCode::Unsupported,
        format!("ação aposentada no protocolo 1.8: {hint}"),
    )
}

fn not_found(what: &str, id: &str) -> CommandResult {
    fail(ResultCode::NotFound, format!("{what} não encontrado: {id}"))
}

fn finite(v: &Vec3) -> Result<(), CommandResult> {
    if v.is_finite() {
        Ok(())
    } else {
        Err(invalid("posição com valores não finitos"))
    }
}

/// Converte `wanted` para o tipo de `current` (protocolo 1.2, parâmetros do jogador simulado).
fn convert_parameter(current: &Value, wanted: &Value) -> Option<Value> {
    match current.kind.as_ref()? {
        value::Kind::IntValue(_) => wanted.as_i64().map(Value::int),
        value::Kind::BoolValue(_) => wanted.as_bool().map(Value::bool),
        value::Kind::DoubleValue(_) => wanted.as_f64().filter(|v| v.is_finite()).map(Value::double),
        _ => None,
    }
}

/// Nome do tipo de um valor, para mensagens.
fn value_type_name(v: &Value) -> &'static str {
    match v.kind {
        Some(value::Kind::IntValue(_)) => "int",
        Some(value::Kind::BoolValue(_)) => "bool",
        Some(value::Kind::DoubleValue(_)) => "double",
        Some(value::Kind::StringValue(_)) => "string",
        _ => "outro",
    }
}

/// Protocolo 1.3: o jogador não tem inventário simulado.
fn no_inventory(id: &str) -> CommandResult {
    fail(
        ResultCode::Unsupported,
        format!("{id} não tem inventário no jogo simulado"),
    )
}

/// Protocolo 1.3: efeito de `use_item` com o item da mão (`off` = secundária) do inventário do
/// jogador simulado, segurando "usar" por `hold_ms`. Comida segurada por pelo menos
/// [`EAT_HOLD_MS`] é comida (fome + nutrição, 1 a menos na pilha); arco gasta 1 flecha
/// (`shot`); escudo bloqueia pelo tempo segurado (`blocking`). Devolve os dados da resposta.
fn use_held_item(inv: &mut PlayerInventory, off: bool, hold_ms: i64) -> HashMap<String, Value> {
    let Some(item) = inv.hand(off).cloned() else {
        return data([("item", "")]);
    };
    let mut d = data([("item", item.id.as_str())]);
    if item.food.is_some() {
        // Segurou pouco: não come (e não gasta nada).
        let eaten = if hold_ms >= EAT_HOLD_MS {
            inv.eat(off)
        } else {
            None
        };
        match eaten {
            Some((_, nutrition)) => {
                d.insert("eaten".into(), Value::from(true));
                d.insert("nutrition".into(), Value::from(nutrition));
                d.insert("food".into(), Value::from(inv.food));
                d.insert(
                    "count".into(),
                    Value::from(inv.hand(off).map_or(0, |i| i.count)),
                );
            }
            None => {
                d.insert("eaten".into(), Value::from(false));
            }
        }
    } else if item.is("bow") {
        let shot = inv.consume_arrow();
        d.insert("shot".into(), Value::from(shot));
        d.insert("arrows".into(), Value::from(inv.count_of("arrow")));
    } else if item.is("shield") {
        d.insert("blocking".into(), Value::from(true));
        d.insert("blocking_ms".into(), Value::from(hold_ms));
    }
    d
}

fn animation_duration(duration_ms: i64, looped: bool) -> Option<i64> {
    if duration_ms > 0 {
        Some(duration_ms)
    } else if looped {
        None
    } else {
        Some(1000)
    }
}

impl MockWorld {
    /// Aplica um comando e devolve o resultado (com o mesmo `request_id`).
    pub fn apply(&mut self, command: Command) -> CommandResult {
        let request_id = command.request_id;
        let mut result = match command.op {
            None => invalid("comando sem operação"),
            Some(op) => match self.apply_op(op) {
                Ok(r) | Err(r) => r,
            },
        };
        result.request_id = request_id;
        result
    }

    fn apply_op(&mut self, op: Op) -> Outcome {
        match op {
            Op::GetPlayers(_) => {
                let players = self
                    .entities
                    .values()
                    .filter(|e| e.kind == Kind::Player)
                    .map(|e| self.state_of(e, false))
                    .collect();
                Ok(ok_payload(Payload::Players(GetPlayersResponse { players })))
            }
            Op::SetMovement(r) => self.cmd_set_movement(r),
            Op::Look(r) => self.cmd_look(r),
            Op::Jump(r) => self.cmd_jump(r),
            Op::Teleport(r) => self.cmd_teleport(r),
            Op::UseItem(r) => self.cmd_use_item(r),
            Op::Attack(r) => self.cmd_attack(r),
            Op::Chat(r) => self.cmd_chat(r),
            Op::GetInventory(r) => self.cmd_get_inventory(r),
            Op::SelectSlot(r) => self.cmd_select_slot(r),
            Op::SwapHands(r) => self.cmd_swap_hands(r),
            // Protocolo 1.7: piloto automático do protagonista (módulo `player_tasks`).
            Op::PlayerTask(r) => self.cmd_player_task(r),
            Op::GetWorld(r) => self.cmd_get_world(r),
            Op::SetTime(r) => self.cmd_set_time(r),
            Op::SetWeather(r) => self.cmd_set_weather(r),
            Op::SetBlock(r) => self.cmd_set_block(r),
            // Protocolo 1.8: leitura de blocos (módulo `blocks`).
            Op::GetBlocks(r) => self.cmd_get_blocks(r),
            // Protocolo 1.9 (complemento): objetos por perto (módulo `rpg`).
            Op::GetObjects(r) => self.cmd_get_objects(r),
            Op::SpawnEntity(r) => self.cmd_spawn_entity(r),
            Op::Despawn(r) => self.cmd_despawn(r),
            Op::SetEntityParameters(r) => self.cmd_set_entity_parameters(r),
            Op::ListNpcs(r) => self.cmd_list_npcs(r),
            Op::GetNpc(r) => self.cmd_get_npc(r),
            Op::MoveTo(r) => self.cmd_move_to(r),
            Op::Follow(r) => self.cmd_follow(r),
            Op::AttackTarget(r) => self.cmd_attack_target(r),
            Op::LookAt(r) => self.cmd_look_at(r),
            Op::PlayAnimation(r) => self.cmd_play_animation(r),
            Op::Say(r) => self.cmd_say(r),
            Op::SpawnCompanion(r) => self.cmd_spawn_companion(r),
            Op::ListCompanions(_) => {
                let companions = self
                    .entities
                    .values()
                    .filter(|e| e.kind == Kind::Companion)
                    .map(|e| self.state_of(e, false))
                    .collect();
                Ok(ok_payload(Payload::Companions(ListCompanionsResponse {
                    companions,
                })))
            }
            Op::ControlCompanion(r) => self.cmd_control_companion(r),
            Op::DespawnCompanion(r) => self.cmd_despawn_companion(r),
            Op::GetCompanionInventory(r) => self.cmd_get_companion_inventory(r),
            Op::GetPerception(r) => self.cmd_get_perception(r),
            Op::SetPerceptionParams(r) => self.cmd_set_perception_params(r),
            // Protocolo 1.11: o jogo simulado não declara `coop.*`; o core recusa antes de chegar aqui.
            Op::Coop(_) => Err(fail(
                ResultCode::Unsupported,
                "o jogo simulado não tem co-op",
            )),
            Op::VrHaptics(r) => self.cmd_vr_haptics(r),
            Op::VrRules(r) => self.cmd_vr_rules(r),
        }
    }

    // ------------------------------------------------------------------
    // Resolução de IDs
    // ------------------------------------------------------------------

    fn player_id(&self, requested: &str) -> Result<String, CommandResult> {
        let id = if requested.trim().is_empty() {
            PLAYER_ID
        } else {
            requested.trim()
        };
        match self.entities.get(id) {
            Some(e) if e.kind == Kind::Player => Ok(id.to_string()),
            Some(_) => Err(invalid(format!("{id} não é um jogador"))),
            None => Err(not_found("jogador", id)),
        }
    }

    fn existing(&self, id: &str) -> Result<String, CommandResult> {
        let id = id.trim();
        if id.is_empty() {
            return Err(invalid("ID de entidade vazio"));
        }
        if self.entities.contains_key(id) {
            Ok(id.to_string())
        } else {
            Err(not_found("entidade", id))
        }
    }

    fn npc_id(&self, id: &str) -> Result<String, CommandResult> {
        let id = id.trim();
        match self.entities.get(id) {
            Some(e) if matches!(e.kind, Kind::Npc | Kind::Companion) => Ok(id.to_string()),
            Some(_) => Err(invalid(format!("{id} não é um NPC"))),
            None => Err(not_found("NPC", id)),
        }
    }

    fn companion_id(&self, id: &str) -> Result<String, CommandResult> {
        let id = id.trim();
        match self.entities.get(id) {
            Some(e) if e.kind == Kind::Companion => Ok(id.to_string()),
            Some(_) => Err(invalid(format!("{id} não é um companheiro"))),
            None => Err(not_found("companheiro", id)),
        }
    }

    fn eye_of(&self, id: &str) -> Result<Vec3, CommandResult> {
        self.entities
            .get(id)
            .map(Entity::eye)
            .ok_or_else(|| not_found("entidade", id))
    }

    /// Entidade na mira do `viewer_id` até `range` metros.
    fn crosshair_entity(&self, viewer_id: &str, range: f64) -> Option<String> {
        let viewer = self.entities.get(viewer_id)?;
        let eye = viewer.eye();
        let look = look_vector(viewer.yaw, viewer.pitch);
        self.entities
            .iter()
            .filter(|(id, e)| id.as_str() != viewer_id && e.alive)
            .filter_map(|(id, e)| {
                let center = e.center();
                let to = center.minus(&eye);
                let d = to.length();
                if d > range {
                    return None;
                }
                let tolerance = 0.6f64.atan2(d.max(0.3)).to_degrees().max(8.0);
                let visible =
                    look.angle_deg(&to) <= tolerance && !self.segment_blocked(&eye, &center);
                visible.then(|| (id.clone(), d))
            })
            .min_by(|a, b| a.1.total_cmp(&b.1))
            .map(|(id, _)| id)
    }

    // ------------------------------------------------------------------
    // Player
    // ------------------------------------------------------------------

    fn cmd_set_movement(&mut self, r: SetMovementRequest) -> Outcome {
        let id = self.player_id(&r.player_id)?;
        if !r.forward.is_finite() || !r.strafe.is_finite() {
            return Err(invalid("forward/strafe devem ser finitos"));
        }
        let forward = r.forward.clamp(-1.0, 1.0);
        let strafe = r.strafe.clamp(-1.0, 1.0);
        let release = forward == 0.0 && strafe == 0.0 && !r.sprint && !r.sneak;
        let remaining_ms = (r.duration_ms > 0).then_some(r.duration_ms);
        let (sprint, sneak) = (r.sprint, r.sneak);
        self.with_entity(&id, |_, e| {
            if release {
                e.movement = None;
                e.pose = "standing".to_string();
                e.vel = Vec3::new(0.0, e.vy, 0.0);
            } else {
                e.movement = Some(Movement {
                    forward,
                    strafe,
                    sprint,
                    sneak,
                    remaining_ms,
                });
                if sneak {
                    e.pose = "crouching".to_string();
                }
            }
        });
        Ok(ok_reply(
            if release {
                "movimento solto"
            } else {
                "movimento aplicado"
            },
            data([("forward", forward), ("strafe", strafe)]),
            None,
        ))
    }

    fn cmd_look(&mut self, r: LookRequest) -> Outcome {
        let id = self.player_id(&r.player_id)?;
        let Some(target) = r.target else {
            return Err(invalid(
                "Look exige um alvo: rotation, delta, position ou entity_id",
            ));
        };
        let (yaw, pitch) = {
            let e = self
                .entities
                .get(&id)
                .ok_or_else(|| not_found("jogador", &id))?;
            match target {
                look_request::Target::Rotation(rot) => {
                    (wrap_degrees(rot.yaw), rot.pitch.clamp(-90.0, 90.0))
                }
                look_request::Target::Delta(d) => (
                    wrap_degrees(e.yaw + d.yaw),
                    (e.pitch + d.pitch).clamp(-90.0, 90.0),
                ),
                look_request::Target::Position(p) => {
                    finite(&p)?;
                    yaw_pitch_towards(&e.eye(), &p)
                }
                look_request::Target::EntityId(tid) => {
                    let teye = self.eye_of(tid.trim())?;
                    yaw_pitch_towards(&e.eye(), &teye)
                }
            }
        };
        if !yaw.is_finite() || !pitch.is_finite() {
            return Err(invalid("rotação inválida"));
        }
        self.with_entity(&id, |_, e| {
            e.yaw = yaw;
            e.pitch = pitch;
        });
        // Protocolo 1.3: o mock gira na hora (aceita `duration_ms`, mas o giro dura 0 ms).
        Ok(ok_reply(
            "olhar aplicado",
            data([
                ("yaw", Value::from(yaw)),
                ("pitch", Value::from(pitch)),
                ("duration_ms", Value::from(0i64)),
            ]),
            None,
        ))
    }

    pub(crate) fn cmd_jump(&mut self, r: JumpRequest) -> Outcome {
        let id = self.player_id(&r.player_id)?;
        let jumped = self
            .with_entity(&id, |_, e| {
                if e.on_ground {
                    e.vy = JUMP_SPEED;
                    e.on_ground = false;
                    true
                } else {
                    false
                }
            })
            .unwrap_or(false);
        Ok(ok_reply(
            if jumped { "pulo" } else { "já está no ar" },
            data([("jumped", jumped)]),
            None,
        ))
    }

    fn cmd_teleport(&mut self, r: TeleportRequest) -> Outcome {
        let id = if r.entity_id.trim().is_empty() {
            PLAYER_ID.to_string()
        } else {
            self.existing(&r.entity_id)?
        };
        let Some(pos) = r.position else {
            return Err(invalid("Teleport exige `position`"));
        };
        finite(&pos)?;
        if !r.world.is_empty() && !WORLDS.contains(&r.world.as_str()) {
            return Err(not_found("mundo", &r.world));
        }
        let rotation = if r.keep_rotation { None } else { r.rotation };
        let world = r.world;
        let state = self.with_entity(&id, |w, e| {
            e.pos = pos;
            e.vy = 0.0;
            e.on_ground = e.pos.y <= GROUND_Y + 1e-6;
            if let Some(rot) = rotation {
                e.yaw = wrap_degrees(rot.yaw);
                e.pitch = rot.pitch.clamp(-90.0, 90.0);
            }
            if !world.is_empty() {
                e.world = world;
            }
            if matches!(e.kind, Kind::Npc | Kind::Companion) {
                e.home = e.pos.clone();
            }
            w.state_of(e, false)
        });
        Ok(ok_reply("teleportado", HashMap::new(), state))
    }

    fn cmd_use_item(&mut self, r: UseItemRequest) -> Outcome {
        let id = self.player_id(&r.player_id)?;
        let hand = if r.hand.is_empty() {
            "main"
        } else {
            r.hand.as_str()
        };
        if hand != "main" && hand != "off" {
            return Err(invalid("hand deve ser \"main\" ou \"off\""));
        }
        let hold = if r.hold_ms > 0 { r.hold_ms } else { 250 };
        let off = hand == "off";
        let crosshair = self.crosshair_entity(&id, 3.5);
        // Protocolo 1.4: agachado, com um item na mão e mirando um companheiro = passa o item.
        if let Some(target) = crosshair.as_deref() {
            if let Some(reply) = self.give_by_click(&id, target, hand, off) {
                return Ok(reply);
            }
        }
        let effect = self
            .with_entity(&id, |_, e| {
                e.animation = Some(Animation {
                    name: "use_item".to_string(),
                    remaining_ms: Some(hold),
                });
                // Protocolo 1.3: efeito do item da mão (comer, atirar, bloquear).
                e.player_inventory
                    .as_mut()
                    .map(|inv| use_held_item(inv, off, hold))
            })
            .flatten();
        let mut d = data([("hand", hand)]);
        if let Some(effect) = effect {
            d.extend(effect);
        }
        if let Some(target) = crosshair {
            let is_companion = self
                .entities
                .get(&target)
                .is_some_and(|t| t.kind == Kind::Companion);
            if is_companion {
                let (sneaking, item) = self
                    .entities
                    .get(&id)
                    .map(|p| {
                        (
                            p.movement.as_ref().is_some_and(|m| m.sneak),
                            p.inventory
                                .first()
                                .map(|s| s.item.clone())
                                .unwrap_or_default(),
                        )
                    })
                    .unwrap_or_default();
                self.push_event(
                    "companion.interact",
                    Some(&id),
                    Some(&target),
                    data([
                        ("hand", Value::from(hand)),
                        ("item", Value::from(item)),
                        ("sneaking", Value::from(sneaking)),
                    ]),
                    None,
                );
            }
            d.insert("target".into(), Value::from(target));
        }
        Ok(ok_reply("item usado", d, None))
    }

    /// Protocolo 1.4: o jogador agachado, com um item na mão (`off` = secundária), usa o item
    /// mirando o companheiro: a pilha inteira da mão passa para ele, que guarda com as regras de
    /// equipamento, e sai `companion.item_received` (`source = "click"`). `None` = não é esse caso
    /// (alvo não é companheiro, jogador em pé ou mão vazia): segue o `use_item` normal.
    fn give_by_click(
        &mut self,
        player: &str,
        companion: &str,
        hand: &str,
        off: bool,
    ) -> Option<CommandResult> {
        let gear = self
            .entities
            .get(companion)
            .filter(|c| c.kind == Kind::Companion)?
            .gear
            .clone()
            .unwrap_or_default();
        let p = self.entities.get(player)?;
        if !p.movement.as_ref().is_some_and(|m| m.sneak) {
            return None;
        }
        let held = p
            .player_inventory
            .as_ref()
            .and_then(|inv| inv.hand(off))
            .cloned()?;
        let mut d = data([
            ("hand", Value::from(hand)),
            ("item", Value::from(held.id.as_str())),
            ("count", Value::from(held.count)),
            ("target", Value::from(companion)),
        ]);
        if !gear.fits(&held) {
            d.insert("given".into(), Value::from(false));
            d.insert("reason".into(), Value::from("inventory_full"));
            return Some(ok_reply(
                "o companheiro não tem espaço para o item",
                d,
                None,
            ));
        }
        self.with_entity(player, |_, p| {
            if let Some(inv) = p.player_inventory.as_mut() {
                inv.take_hand(off);
            }
        });
        let stored = self
            .with_entity(companion, |_, c| {
                c.gear
                    .get_or_insert_with(CompanionGear::default)
                    .store(held.clone())
            })
            .flatten()?;
        self.emit_item_received(companion, player, &held, "click", stored);
        d.insert("given".into(), Value::from(true));
        d.insert("slot".into(), Value::from(stored.0));
        d.insert("equipped".into(), Value::from(stored.1));
        Some(ok_reply("item entregue ao companheiro", d, None))
    }

    fn cmd_attack(&mut self, r: AttackRequest) -> Outcome {
        let id = self.player_id(&r.player_id)?;
        let target = if r.target_id.trim().is_empty() {
            self.crosshair_entity(&id, 3.5)
        } else {
            Some(self.existing(&r.target_id)?)
        };
        self.with_entity(&id, |_, e| {
            e.animation = Some(Animation {
                name: "attack".to_string(),
                remaining_ms: Some(250),
            });
        });
        match target {
            None => Ok(ok_reply("nada na mira", HashMap::new(), None)),
            Some(t) if t == id => Err(invalid("o jogador não pode atacar a si mesmo")),
            Some(t) => {
                let killed = self.damage(&t, 4.0, Some(&id), "player_attack");
                Ok(ok_reply(
                    "ataque aplicado",
                    data([("target", Value::from(t)), ("killed", Value::from(killed))]),
                    None,
                ))
            }
        }
    }

    fn cmd_chat(&mut self, r: ChatRequest) -> Outcome {
        let id = self.player_id(&r.player_id)?;
        if r.message.is_empty() {
            return Err(invalid("Chat exige `message`"));
        }
        // Protocolo 1.9: comandos de teste do mock (`/mb dialogue`, `/mb quest`, ...; módulo `rpg`).
        if let Some(line) = r
            .message
            .strip_prefix("/mb")
            .filter(|rest| rest.is_empty() || rest.starts_with(' '))
        {
            return self.mb_command(line);
        }
        if let Some(command) = r.message.strip_prefix('/') {
            return Ok(ok_reply(
                format!("comando simulado: /{command}"),
                data([("command", command)]),
                None,
            ));
        }
        self.push_event(
            "player.chat",
            Some(&id),
            None,
            data([("message", r.message.as_str())]),
            None,
        );
        Ok(ok_reply("mensagem enviada", HashMap::new(), None))
    }

    // ------------------------------------------------------------------
    // Inventário do protagonista (protocolo 1.3)
    // ------------------------------------------------------------------

    fn cmd_get_inventory(&mut self, r: GetInventoryRequest) -> Outcome {
        let id = self.player_id(&r.player_id)?;
        let state = self
            .entities
            .get(&id)
            .and_then(|e| e.player_inventory.as_ref())
            .map(|inv| inv.state(self.entity_ref(&id)))
            .ok_or_else(|| no_inventory(&id))?;
        Ok(ok_payload(Payload::Inventory(state)))
    }

    fn cmd_select_slot(&mut self, r: SelectSlotRequest) -> Outcome {
        let id = self.player_id(&r.player_id)?;
        let slot = r.slot;
        let item = self
            .with_entity(&id, |_, e| {
                let inv = e.player_inventory.as_mut()?;
                Some(inv.select(slot).then(|| item_id(inv.hand(false))))
            })
            .flatten()
            .ok_or_else(|| no_inventory(&id))?
            .ok_or_else(|| {
                invalid(format!(
                    "slot fora da barra: {slot} (use 0 a {})",
                    HOTBAR_SLOTS - 1
                ))
            })?;
        Ok(ok_reply(
            "slot selecionado",
            data([("slot", Value::from(slot)), ("item", Value::from(item))]),
            None,
        ))
    }

    fn cmd_swap_hands(&mut self, r: SwapHandsRequest) -> Outcome {
        let id = self.player_id(&r.player_id)?;
        let (main_hand, off_hand) = self
            .with_entity(&id, |_, e| {
                let inv = e.player_inventory.as_mut()?;
                inv.swap_hands();
                Some((item_id(inv.hand(false)), item_id(inv.hand(true))))
            })
            .flatten()
            .ok_or_else(|| no_inventory(&id))?;
        Ok(ok_reply(
            "mãos trocadas",
            data([("main_hand", main_hand), ("off_hand", off_hand)]),
            None,
        ))
    }

    // ------------------------------------------------------------------
    // World
    // ------------------------------------------------------------------

    fn cmd_get_world(&mut self, r: GetWorldRequest) -> Outcome {
        if !r.world.is_empty() && !WORLDS.contains(&r.world.as_str()) {
            return Err(not_found("mundo", &r.world));
        }
        let mut world = self.world_state();
        if !r.world.is_empty() {
            world.world = r.world;
        }
        Ok(ok_payload(Payload::World(world)))
    }

    fn cmd_set_time(&mut self, r: SetTimeRequest) -> Outcome {
        self.time_of_day_ms = r.time_of_day_ms.rem_euclid(DAY_LENGTH_MS);
        self.world_dirty = true;
        Ok(ok_reply(
            "hora alterada",
            data([("time_of_day_ms", self.time_of_day_ms)]),
            None,
        ))
    }

    fn cmd_set_weather(&mut self, r: SetWeatherRequest) -> Outcome {
        let weather = r.weather.trim();
        if !matches!(weather, "clear" | "rain" | "thunder") {
            return Err(invalid(format!(
                "clima desconhecido: {weather} (use clear, rain ou thunder)"
            )));
        }
        self.weather = weather.to_string();
        self.weather_remaining_ms = (r.duration_ms > 0).then_some(r.duration_ms);
        self.world_dirty = true;
        Ok(ok_reply(
            "clima alterado",
            data([("weather", weather)]),
            None,
        ))
    }

    fn cmd_set_block(&mut self, r: SetBlockRequest) -> Outcome {
        let Some(pos) = r.position else {
            return Err(invalid("SetBlock exige `position`"));
        };
        finite(&pos)?;
        let key = block_key(&pos);
        let block = r.block.trim();
        // Protocolo 1.8: ar abaixo de y = 64 cava o chão implícito (fica lembrado).
        let previous = if block.is_empty() || block == "air" || block.ends_with(":air") {
            self.remove_block(key)
        } else {
            self.put_block(key, block)
        };
        Ok(ok_reply(
            "bloco alterado",
            data([("previous", previous.unwrap_or_else(|| "air".to_string()))]),
            None,
        ))
    }

    fn cmd_spawn_entity(&mut self, r: SpawnEntityRequest) -> Outcome {
        let ty = r.r#type.trim().to_string();
        if ty.is_empty() {
            return Err(invalid("SpawnEntity exige `type`"));
        }
        if ty == COMPANION_TYPE {
            return Err(invalid(
                "use Companion.SpawnCompanion para criar companheiros",
            ));
        }
        if !r.world.is_empty() && !WORLDS.contains(&r.world.as_str()) {
            return Err(not_found("mundo", &r.world));
        }
        let pos = match r.position {
            Some(p) => {
                finite(&p)?;
                p
            }
            None => self.in_front_of_player(2.0),
        };
        let is_item = ty.contains("item");
        let id = self.new_entity_id("mock-entity");
        let name = if r.name.is_empty() {
            ty.rsplit([':', '/'])
                .next()
                .unwrap_or(ty.as_str())
                .to_string()
        } else {
            r.name.clone()
        };
        let kind = if is_item { Kind::Item } else { Kind::Npc };
        let mut e = Entity::new(&id, kind, &ty, &name, pos);
        if let Some(rot) = r.rotation {
            e.yaw = wrap_degrees(rot.yaw);
            e.pitch = rot.pitch.clamp(-90.0, 90.0);
        }
        if !r.world.is_empty() {
            e.world = r.world.clone();
        }
        if is_item {
            e.tags = vec!["item".into()];
            e.health = 1.0;
            e.max_health = 1.0;
        } else {
            let hostile = ty.contains("zombie") || ty.contains("hostile");
            e.tags = vec![
                "npc".into(),
                if hostile { "hostile" } else { "passive" }.into(),
            ];
            e.hostile_to_player = hostile;
            e.goals = vec![crate::world::Goal {
                name: "wander".into(),
                priority: 6,
                running: false,
            }];
            e.behavior = Behavior::wander();
            e.idle_behavior = Behavior::wander();
        }
        e.extra = r.extra;
        let state = self.insert_entity(e);
        Ok(ok_payload(Payload::Entity(state)))
    }

    fn cmd_despawn(&mut self, r: DespawnRequest) -> Outcome {
        let id = self.existing(&r.entity_id)?;
        if self
            .entities
            .get(&id)
            .is_some_and(|e| e.kind == Kind::Player)
        {
            return Err(invalid("não é possível remover o jogador"));
        }
        self.with_entity(&id, |w, e| w.interrupt_action(e, "removido"));
        self.remove_entity(&id, "despawned");
        Ok(ok_reply(
            "entidade removida",
            data([("entity_id", id)]),
            None,
        ))
    }

    /// Protocolo 1.2: ajusta parâmetros da entidade (só o jogador simulado tem). Cada nome
    /// precisa existir; o valor é convertido para o tipo do parâmetro (`int` aceita real sem
    /// fração, `double` aceita inteiro). Tudo ou nada: um item inválido recusa o pedido.
    fn cmd_set_entity_parameters(&mut self, r: SetEntityParametersRequest) -> Outcome {
        let id = if r.entity_id.trim().is_empty() {
            PLAYER_ID.to_string()
        } else {
            self.existing(&r.entity_id)?
        };
        let known = self
            .entities
            .get(&id)
            .map(|e| e.parameters.clone())
            .ok_or_else(|| not_found("entidade", &id))?;
        if known.is_empty() {
            return Err(invalid(format!("{id} não tem parâmetros ajustáveis")));
        }
        if r.parameters.is_empty() {
            return Err(invalid("SetEntityParameters exige ao menos um parâmetro"));
        }
        let mut names: Vec<&String> = r.parameters.keys().collect();
        names.sort();
        let mut converted: Vec<(String, Value)> = Vec::new();
        for name in names {
            let Some(current) = known.get(name.as_str()) else {
                let mut list: Vec<&str> = known.keys().map(String::as_str).collect();
                list.sort_unstable();
                return Err(invalid(format!(
                    "parâmetro desconhecido: {name} (conhecidos: {})",
                    list.join(", ")
                )));
            };
            let wanted = &r.parameters[name.as_str()];
            let value = convert_parameter(current, wanted).ok_or_else(|| {
                invalid(format!(
                    "parâmetro {name}: valor incompatível com o tipo {}",
                    value_type_name(current)
                ))
            })?;
            converted.push((name.clone(), value));
        }
        let changed: HashMap<String, Value> = self
            .with_entity(&id, |_, e| {
                let mut changed = HashMap::new();
                for (name, value) in converted {
                    if e.parameters.get(&name) != Some(&value) {
                        e.parameters.insert(name.clone(), value.clone());
                        changed.insert(name, value);
                    }
                }
                changed
            })
            .unwrap_or_default();
        let count = changed.len();
        if count > 0 {
            self.push_event(
                "entity.parameters_changed",
                Some(&id),
                None,
                data([("changed", Value::map(changed))]),
                None,
            );
        }
        let state = self.entity_state(&id);
        Ok(ok_reply(
            if count > 0 {
                "parâmetros ajustados"
            } else {
                "parâmetros já tinham esses valores"
            },
            data([("changed", Value::from(count))]),
            state,
        ))
    }

    // ------------------------------------------------------------------
    // Npc
    // ------------------------------------------------------------------

    fn cmd_list_npcs(&mut self, r: ListNpcsRequest) -> Outcome {
        let filter_near = r.radius_m > 0.0;
        let near = match (&r.near, filter_near) {
            (Some(n), true) => Some(n.clone()),
            (None, true) => self.entities.get(PLAYER_ID).map(|p| p.pos.clone()),
            _ => None,
        };
        let ty = r.r#type.trim();
        let mut found: Vec<(f64, EntityState)> = self
            .entities
            .values()
            .filter(|e| e.kind == Kind::Npc && e.alive)
            .filter(|e| ty.is_empty() || e.type_name == ty)
            .filter_map(|e| {
                let d = near.as_ref().map(|n| n.distance(&e.pos)).unwrap_or(0.0);
                if near.is_some() && d > r.radius_m {
                    None
                } else {
                    Some((d, self.state_of(e, r.include_goals)))
                }
            })
            .collect();
        if near.is_some() {
            found.sort_by(|a, b| a.0.total_cmp(&b.0));
        }
        let mut npcs: Vec<EntityState> = found.into_iter().map(|(_, s)| s).collect();
        if r.limit > 0 {
            npcs.truncate(r.limit as usize);
        }
        Ok(ok_payload(Payload::Npcs(ListNpcsResponse { npcs })))
    }

    fn cmd_get_npc(&mut self, r: GetNpcRequest) -> Outcome {
        let id = self.npc_id(&r.npc_id)?;
        let state = self
            .entity_state(&id)
            .ok_or_else(|| not_found("NPC", &id))?;
        Ok(ok_payload(Payload::Entity(state)))
    }

    fn cmd_move_to(&mut self, r: MoveToRequest) -> Outcome {
        let id = self.npc_id(&r.npc_id)?;
        let Some(target) = r.position else {
            return Err(invalid("MoveTo exige `position`"));
        };
        finite(&target)?;
        let speed = if r.speed > 0.0 { r.speed } else { 1.0 };
        let stop = if r.stop_distance_m > 0.0 {
            r.stop_distance_m
        } else {
            0.5
        };
        let distance = self
            .entities
            .get(&id)
            .map(|e| e.pos.distance_xz(&target))
            .unwrap_or(0.0);
        self.with_entity(&id, |w, e| {
            w.interrupt_action(e, "substituída por Npc.MoveTo");
            w.clear_target(e);
            e.behavior = Behavior::MoveTo {
                target,
                speed,
                stop,
            };
        });
        Ok(ok_reply(
            "indo até a posição",
            data([("distance", distance)]),
            None,
        ))
    }

    fn cmd_follow(&mut self, r: FollowRequest) -> Outcome {
        let id = self.npc_id(&r.npc_id)?;
        if r.stop {
            self.with_entity(&id, |w, e| {
                w.interrupt_action(e, "Npc.Follow com stop");
                e.behavior = e.idle_behavior.clone();
            });
            return Ok(ok_reply("parou de seguir", HashMap::new(), None));
        }
        let target = self.existing(&r.target_id)?;
        if target == id {
            return Err(invalid("um NPC não pode seguir a si mesmo"));
        }
        let min = if r.min_distance_m > 0.0 {
            r.min_distance_m
        } else {
            2.0
        };
        let max = if r.max_distance_m > min {
            r.max_distance_m
        } else {
            min.max(10.0)
        };
        let speed = if r.speed > 0.0 { r.speed } else { 1.0 };
        let target_id = target.clone();
        self.with_entity(&id, |w, e| {
            w.interrupt_action(e, "substituída por Npc.Follow");
            w.clear_target(e);
            e.behavior = Behavior::Follow {
                target_id,
                min,
                max,
                speed,
            };
        });
        Ok(ok_reply("seguindo", data([("target", target)]), None))
    }

    fn cmd_attack_target(&mut self, r: AttackTargetRequest) -> Outcome {
        let id = self.npc_id(&r.npc_id)?;
        if r.target_id.trim().is_empty() {
            self.with_entity(&id, |w, e| {
                w.interrupt_action(e, "alvo limpo");
                w.clear_target(e);
                e.behavior = e.idle_behavior.clone();
            });
            return Ok(ok_reply("alvo limpo", HashMap::new(), None));
        }
        let target = self.existing(&r.target_id)?;
        if target == id {
            return Err(invalid("um NPC não pode atacar a si mesmo"));
        }
        self.with_entity(&id, |w, e| {
            w.interrupt_action(e, "substituída por Npc.AttackTarget");
            w.set_attack_target(e, &target);
        });
        Ok(ok_reply("atacando", data([("target", target)]), None))
    }

    fn cmd_look_at(&mut self, r: LookAtRequest) -> Outcome {
        let id = self.npc_id(&r.npc_id)?;
        let point = match r.target {
            None => return Err(invalid("LookAt exige `position` ou `entity_id`")),
            Some(look_at_request::Target::Position(p)) => {
                finite(&p)?;
                p
            }
            Some(look_at_request::Target::EntityId(tid)) => self.eye_of(tid.trim())?,
        };
        self.with_entity(&id, |_, e| e.face_towards(&point));
        Ok(ok_reply("olhando", HashMap::new(), None))
    }

    fn cmd_play_animation(&mut self, r: PlayAnimationRequest) -> Outcome {
        let id = self.npc_id(&r.npc_id)?;
        let name = r.animation.trim().to_string();
        if name.is_empty() {
            return Err(invalid("PlayAnimation exige `animation`"));
        }
        let remaining_ms = animation_duration(r.duration_ms, r.r#loop);
        let anim_name = name.clone();
        self.with_entity(&id, |_, e| {
            e.animation = Some(Animation {
                name: anim_name,
                remaining_ms,
            });
        });
        Ok(ok_reply(
            "animação iniciada",
            data([("animation", name)]),
            None,
        ))
    }

    fn cmd_say(&mut self, r: SayRequest) -> Outcome {
        let id = self.npc_id(&r.npc_id)?;
        if r.text.is_empty() {
            return Err(invalid("Say exige `text`"));
        }
        let radius = if r.radius_m > 0.0 { r.radius_m } else { 16.0 };
        let listeners = self.say(&id, &r.text, radius)?;
        Ok(ok_reply(
            "fala emitida",
            data([("listeners", listeners)]),
            None,
        ))
    }

    /// Emite uma fala (som de voz com o texto) e devolve quantos ouvintes há no raio.
    fn say(&mut self, id: &str, text: &str, radius: f64) -> Result<usize, CommandResult> {
        let eye = self.eye_of(id)?;
        let listeners = self
            .entities
            .values()
            .filter(|e| {
                e.id != id && e.alive && e.kind != Kind::Item && e.eye().distance(&eye) <= radius
            })
            .count();
        self.with_entity(id, |_, e| {
            e.animation = Some(Animation {
                name: "talk".to_string(),
                remaining_ms: Some(1000),
            });
        });
        let volume = (radius / 16.0).clamp(0.1, 1.0) as f32;
        self.emit_sound("mock:voice", eye, volume, Some(id), "voice", Some(text));
        Ok(listeners)
    }

    // ------------------------------------------------------------------
    // Companion
    // ------------------------------------------------------------------

    fn cmd_spawn_companion(&mut self, r: SpawnCompanionRequest) -> Outcome {
        let owner = if r.owner_id.trim().is_empty() {
            PLAYER_ID.to_string()
        } else {
            self.existing(&r.owner_id)?
        };
        let owner_pos = self
            .entities
            .get(&owner)
            .map(|o| o.pos.clone())
            .unwrap_or_else(|| self.spawn.clone());
        let pos = match r.position {
            Some(p) => {
                finite(&p)?;
                p
            }
            None => Vec3::new(owner_pos.x + 1.5, owner_pos.y, owner_pos.z + 1.5),
        };
        let id = self.new_entity_id("mock-companion");
        let name = if r.name.is_empty() {
            "Companheiro".to_string()
        } else {
            r.name.clone()
        };
        let mut e = Entity::new(&id, Kind::Companion, COMPANION_TYPE, &name, pos);
        e.tags = vec!["companion".into(), "passive".into()];
        e.owner = Some(owner);
        // Protocolo 1.4: começa sem nada (mãos, armadura e mochila vazias).
        e.gear = Some(CompanionGear::default());
        e.variant = r.variant;
        e.speed = 4.0;
        e.extra = r.extra;
        let owner_eye = Vec3::new(owner_pos.x, owner_pos.y + 1.62, owner_pos.z);
        e.face_towards(&owner_eye);
        let state = self.insert_entity(e);
        Ok(ok_payload(Payload::Entity(state)))
    }

    /// Começa uma ação de deslocamento do companheiro (interrompe a anterior).
    fn start_action(&mut self, id: &str, action: &'static str, behavior: Behavior) {
        self.with_entity(id, |w, e| {
            w.interrupt_action(e, &format!("substituída por {action}"));
            if !matches!(behavior, Behavior::Attack { .. }) {
                w.clear_target(e);
            }
            e.action = Some(action.to_string());
            e.behavior = behavior;
        });
    }

    fn find_item(&self, companion_id: &str, p: &CompanionPickUp) -> Result<String, CommandResult> {
        let entity_id = p.entity_id.trim();
        if !entity_id.is_empty() {
            return match self.entities.get(entity_id) {
                Some(e) if e.kind == Kind::Item => Ok(entity_id.to_string()),
                Some(_) => Err(invalid(format!("{entity_id} não é um item"))),
                None => Err(not_found("item", entity_id)),
            };
        }
        let origin = self
            .entities
            .get(companion_id)
            .map(|e| e.pos.clone())
            .unwrap_or_default();
        let radius = if p.radius_m > 0.0 { p.radius_m } else { 16.0 };
        let wanted = p.item.trim();
        self.entities
            .values()
            .filter(|e| {
                e.kind == Kind::Item
                    && (wanted.is_empty() || e.type_name == wanted || e.type_name.ends_with(wanted))
            })
            .map(|e| (e.pos.distance(&origin), e.id.clone()))
            .filter(|(d, _)| *d <= radius)
            .min_by(|a, b| a.0.total_cmp(&b.0))
            .map(|(_, id)| id)
            .ok_or_else(|| not_found("item próximo", if wanted.is_empty() { "*" } else { wanted }))
    }

    fn cmd_control_companion(&mut self, r: ControlCompanionRequest) -> Outcome {
        let id = self.companion_id(&r.companion_id)?;
        let Some(action) = r.action else {
            return Err(invalid("ControlCompanion exige uma ação"));
        };
        // Protocolo 1.10: a voz não é ordem; segue mesmo com o jogo segurando a companheira.
        if let Action::Voice(v) = &action {
            return self.companion_voice(&id, v);
        }
        // Protocolo 1.9 (regra de controle): enquanto o jogo segura a companheira, toda ordem
        // responde UNAVAILABLE com a causa.
        self.check_host_control(&id)?;
        let owner = self
            .entities
            .get(&id)
            .and_then(|e| e.owner.clone())
            .unwrap_or_else(|| PLAYER_ID.to_string());

        let action_name = match action {
            Action::MoveTo(m) => {
                let Some(target) = m.position else {
                    return Err(invalid("move_to exige `position`"));
                };
                finite(&target)?;
                let speed = if m.speed > 0.0 { m.speed } else { 1.0 };
                self.start_action(
                    &id,
                    "move_to",
                    Behavior::MoveTo {
                        target,
                        speed,
                        stop: 0.5,
                    },
                );
                "move_to"
            }
            Action::Follow(f) => {
                let target = if f.target_id.trim().is_empty() {
                    owner
                } else {
                    self.existing(&f.target_id)?
                };
                if target == id {
                    return Err(invalid("o companheiro não pode seguir a si mesmo"));
                }
                let min = if f.min_distance_m > 0.0 {
                    f.min_distance_m
                } else {
                    2.0
                };
                let max = if f.max_distance_m > min {
                    f.max_distance_m
                } else {
                    min.max(8.0)
                };
                let speed = if f.speed > 0.0 { f.speed } else { 1.0 };
                self.start_action(
                    &id,
                    "follow",
                    Behavior::Follow {
                        target_id: target,
                        min,
                        max,
                        speed,
                    },
                );
                "follow"
            }
            Action::Attack(a) => {
                let target = self.existing(&a.target_id)?;
                if target == id {
                    return Err(invalid("o companheiro não pode atacar a si mesmo"));
                }
                self.with_entity(&id, |w, e| {
                    w.interrupt_action(e, "substituída por attack");
                    // Protocolo 1.4: ataca com a melhor arma que carrega.
                    if let Some(gear) = e.gear.as_mut() {
                        gear.equip_best_weapon();
                    }
                    e.action = Some("attack".to_string());
                    w.set_attack_target(e, &target);
                });
                "attack"
            }
            Action::PickUp(p) => {
                let item_id = self.find_item(&id, &p)?;
                self.start_action(&id, "pick_up", Behavior::PickUp { item_id });
                "pick_up"
            }
            Action::Give(g) => {
                let target = if g.target_id.trim().is_empty() {
                    owner
                } else {
                    self.existing(&g.target_id)?
                };
                if target == id {
                    return Err(invalid("o companheiro não pode entregar a si mesmo"));
                }
                // Protocolo 1.4: `item` vazio = o último item coletado que ele ainda carrega
                // (senão o da mão); `count` 0 = a pilha inteira.
                let (item, count) = {
                    let gear = self
                        .entities
                        .get(&id)
                        .and_then(|e| e.gear.clone())
                        .unwrap_or_default();
                    let wanted = g.item.trim();
                    let stack = if wanted.is_empty() {
                        gear.default_give()
                    } else {
                        gear.find(wanted)
                    };
                    match stack {
                        None if gear.is_empty() => {
                            return Err(invalid("o companheiro não tem itens"));
                        }
                        None => return Err(not_found("item no inventário", wanted)),
                        Some(s) => (
                            s.id.clone(),
                            if g.count > 0 {
                                g.count.min(gear.count_of(&s.id))
                            } else {
                                s.count
                            },
                        ),
                    }
                };
                self.start_action(
                    &id,
                    "give",
                    Behavior::Give {
                        target_id: target,
                        item,
                        count,
                    },
                );
                "give"
            }
            Action::Say(s) => {
                if s.text.is_empty() {
                    return Err(invalid("say exige `text`"));
                }
                let radius = if s.radius_m > 0.0 { s.radius_m } else { 16.0 };
                self.say(&id, &s.text, radius)?;
                self.emit_action_finished(&id, "say", true, None);
                "say"
            }
            Action::Stop(_) => {
                self.with_entity(&id, |w, e| {
                    w.interrupt_action(e, "stop");
                    w.clear_target(e);
                    e.behavior = Behavior::Idle;
                    e.vel = Vec3::new(0.0, e.vy, 0.0);
                    if e.anim_action {
                        e.anim_action = false;
                        e.animation = None;
                        w.emit_action_finished(&e.id, "play_animation", false, Some("stop"));
                    }
                });
                self.emit_action_finished(&id, "stop", true, None);
                "stop"
            }
            Action::LookAt(l) => {
                let point = match l.target {
                    None => return Err(invalid("look_at exige `position` ou `entity_id`")),
                    Some(companion_look_at::Target::Position(p)) => {
                        finite(&p)?;
                        p
                    }
                    Some(companion_look_at::Target::EntityId(tid)) => self.eye_of(tid.trim())?,
                };
                self.with_entity(&id, |_, e| e.face_towards(&point));
                self.emit_action_finished(&id, "look_at", true, None);
                "look_at"
            }
            Action::Equip(q) => {
                let (slot, item) = self
                    .with_entity(&id, |_, e| {
                        e.gear
                            .get_or_insert_with(CompanionGear::default)
                            .equip(&q.item, &q.slot)
                    })
                    .ok_or_else(|| not_found("companheiro", &id))?
                    .map_err(|err| match err {
                        EquipError::Invalid(m) => invalid(m),
                        EquipError::NotFound(m) => fail(ResultCode::NotFound, m),
                        EquipError::Full(m) => fail(ResultCode::Error, m),
                    })?;
                self.emit_action_finished(&id, "equip", true, None);
                let message = if item.is_empty() {
                    format!("nada para equipar em {slot}")
                } else {
                    format!("{item} equipado em {slot}")
                };
                return Ok(ok_reply(
                    message,
                    data([
                        ("action", Value::from("equip")),
                        ("slot", Value::from(slot)),
                        ("item", Value::from(item)),
                    ]),
                    None,
                ));
            }
            // Protocolo 1.8: aposentadas (o core já responde UNIMPLEMENTED; aqui, por garantia).
            Action::Mine(_) => return Err(retired("use break_block")),
            Action::Explore(_) | Action::Obtain(_) | Action::Staircase(_) => {
                return Err(retired(
                    "decisão do host: get_blocks + break_block + place + walk",
                ));
            }
            // Protocolo 1.8: primitivas (módulo `blocks`).
            Action::BreakBlock(b) => {
                let job = self.break_block_job(&b)?;
                let reply = Self::break_block_reply(&job);
                self.start_action(&id, "break_block", Behavior::BreakBlock(Box::new(job)));
                return Ok(reply);
            }
            Action::Walk(w) => {
                let job = Self::walk_job(w)?;
                let n = job.points.len();
                self.start_action(&id, "walk", Behavior::Walk(Box::new(job)));
                return Ok(ok_reply(
                    "andando",
                    data([
                        ("action", Value::from("walk")),
                        ("accepted", Value::from(true)),
                        ("points", Value::from(n)),
                    ]),
                    None,
                ));
            }
            Action::Rename(n) => {
                // Protocolo 1.5: troca o nome exibido na hora (não mexe na ação em andamento);
                // vazio = sem nome visível. O `ListCompanions` e o estado passam a mostrar o novo.
                let name = n.name.trim().to_string();
                if name.chars().count() > COMPANION_NAME_MAX_CHARS {
                    return Err(invalid(format!(
                        "rename: o nome passa de {COMPANION_NAME_MAX_CHARS} caracteres"
                    )));
                }
                self.with_entity(&id, |_, e| e.name = name.clone())
                    .ok_or_else(|| not_found("companheiro", &id))?;
                let message = if name.is_empty() {
                    "nome removido".to_string()
                } else {
                    format!("nome trocado para {name}")
                };
                return Ok(ok_reply(
                    message,
                    data([
                        ("action", Value::from("rename")),
                        ("name", Value::from(name)),
                    ]),
                    None,
                ));
            }
            // Protocolo 1.6 (ver `autonomy.rs`): craft e place são na hora no mock (o fim sai logo
            // em companion.action_finished).
            Action::Craft(c) => {
                self.companion_craft(&id, &c)?;
                "craft"
            }
            Action::Place(p) => {
                self.companion_place(&id, &p)?;
                "place"
            }
            Action::Expression(x) => {
                // Aparência: troca na hora, sem mexer na ação em andamento.
                return self.companion_expression(&id, &x);
            }
            // Protocolo 1.9 (módulo `rpg`).
            Action::Wait(w) => {
                let behavior = self.companion_wait(&id, &w)?;
                self.start_action(&id, "wait", behavior);
                let mode = if w.sandbox { "sandbox" } else { "stay" };
                return Ok(ok_reply(
                    format!("esperando ({mode})"),
                    data([("action", "wait"), ("mode", mode)]),
                    None,
                ));
            }
            Action::Interact(i) => {
                let (behavior, d) = self.companion_interact(&id, &i)?;
                self.start_action(&id, "interact", behavior);
                return Ok(ok_reply("interagindo", d, None));
            }
            Action::UseAbility(u) => {
                let (behavior, d) = self.companion_use_ability(&id, &u)?;
                self.start_action(&id, "use_ability", behavior);
                return Ok(ok_reply("usando a habilidade", d, None));
            }
            Action::Appearance(a) => return self.companion_appearance(&id, &a),
            Action::Voice(v) => return self.companion_voice(&id, &v),
            Action::PlayAnimation(a) => {
                let name = a.animation.trim().to_string();
                if name.is_empty() {
                    return Err(invalid("play_animation exige `animation`"));
                }
                let remaining_ms = animation_duration(a.duration_ms, a.r#loop);
                self.with_entity(&id, |w, e| {
                    if e.anim_action {
                        w.emit_action_finished(&e.id, "play_animation", false, Some("substituída"));
                    }
                    e.anim_action = true;
                    e.animation = Some(Animation { name, remaining_ms });
                });
                "play_animation"
            }
        };
        Ok(ok_reply(
            format!("ação {action_name} aceita"),
            data([("action", action_name)]),
            None,
        ))
    }

    /// Protocolo 1.10: confere a ordem dos pedaços; o dono sempre ouve (não há som de verdade).
    fn companion_voice(&mut self, id: &str, v: &CompanionVoiceChunk) -> Outcome {
        let (utterance, next) = self.voices.get(id).copied().unwrap_or_default();
        if v.utterance != utterance && v.seq != 0 && !v.cancel {
            return Err(fail(
                ResultCode::Unavailable,
                "voice_unknown: a fala não começou",
            ));
        }
        // Corte, repetido ou atrasado: nada a tocar.
        if !v.cancel && (v.utterance != utterance || v.seq >= next) {
            self.voices
                .insert(id.to_string(), (v.utterance, v.seq.saturating_add(1)));
        }
        Ok(ok_reply(
            "voz",
            data([
                ("action", Value::from("voice")),
                ("owner", Value::from(!v.skip_owner)),
                ("listeners", Value::from(i64::from(!v.skip_owner))),
            ]),
            None,
        ))
    }

    /// Protocolo 1.4: o que o companheiro carrega (ver `CompanionGear::state`), com a referência
    /// dele em `player`.
    fn cmd_get_companion_inventory(&mut self, r: GetCompanionInventoryRequest) -> Outcome {
        let id = self.companion_id(&r.companion_id)?;
        let state = self
            .entities
            .get(&id)
            .map(|e| e.gear.clone().unwrap_or_default())
            .ok_or_else(|| not_found("companheiro", &id))?
            .state(self.entity_ref(&id));
        Ok(ok_payload(Payload::Inventory(state)))
    }

    fn cmd_despawn_companion(&mut self, r: DespawnCompanionRequest) -> Outcome {
        let id = self.companion_id(&r.companion_id)?;
        self.with_entity(&id, |w, e| w.interrupt_action(e, "companheiro removido"));
        self.remove_entity(&id, "despawned");
        Ok(ok_reply(
            "companheiro removido",
            data([("companion_id", id)]),
            None,
        ))
    }

    // ------------------------------------------------------------------
    // Perception
    // ------------------------------------------------------------------

    fn cmd_get_perception(&mut self, r: GetPerceptionRequest) -> Outcome {
        let observer = if r.observer_id.trim().is_empty() {
            PLAYER_ID.to_string()
        } else {
            self.existing(&r.observer_id)?
        };
        let report = self
            .perception(&observer)
            .ok_or_else(|| not_found("observador", &observer))?;
        Ok(ok_payload(Payload::Perception(report)))
    }

    fn cmd_set_perception_params(&mut self, r: SetPerceptionParamsRequest) -> Outcome {
        let Some(params) = r.params else {
            return Err(invalid("SetPerceptionParams exige `params`"));
        };
        validate_params(&params).map_err(invalid)?;
        if r.observer_id.trim().is_empty() {
            self.default_params = params;
            self.observer_params.clear();
            return Ok(ok_reply(
                "parâmetros padrão alterados",
                HashMap::new(),
                None,
            ));
        }
        let observer = self.existing(&r.observer_id)?;
        self.observer_params.insert(observer.clone(), params);
        Ok(ok_reply(
            "parâmetros do observador alterados",
            data([("observer_id", observer)]),
            None,
        ))
    }
}
