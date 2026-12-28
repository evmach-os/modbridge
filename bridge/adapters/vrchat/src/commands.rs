//! Comandos do protocolo → mensagens OSC (CONTRACTS §14.2).
//!
//! [`plan`] é puro: decide a resposta, o que mandar agora, o que "soltar" depois (timers) e o
//! que atualizar no cache de parâmetros. O runtime executa o plano (envia por UDP etc.).

use std::collections::HashMap;
use std::time::Duration;

use mb_core::capability::op_name;
use mb_proto::data;
use mb_proto::v1::command::Op;
use mb_proto::v1::command_result::Payload;
use mb_proto::v1::{
    ChatRequest, CommandReply, CommandResult, GetPlayersResponse, JumpRequest, LookRequest,
    PlayAnimationRequest, ResultCode, SetEntityParametersRequest, SetMovementRequest,
    UseItemRequest, Value, look_request,
};
use rosc::OscType;

use crate::osc::{
    AVATAR_PARAMETERS_PREFIX, CHATBOX_INPUT, INPUT_HORIZONTAL, INPUT_JUMP, INPUT_LOOK_HORIZONTAL,
    INPUT_RUN, INPUT_USE_LEFT, INPUT_USE_RIGHT, INPUT_VERTICAL, ParamKind, value_to_osc,
};
use crate::state::AvatarState;
use crate::{CHATBOX_MAX_CHARS, LOCAL_PLAYER_ID, VrchatConfig};

/// Parâmetro de emote do VRChat (menu de ações padrão).
pub(crate) const EMOTE_PARAMETER: &str = "VRCEmote";

/// O que fazer com um comando.
#[derive(Debug, Clone, PartialEq)]
pub(crate) struct Plan {
    /// Resposta (sem `request_id`; o runtime preenche).
    pub result: CommandResult,
    /// Mensagens a mandar agora, em ordem.
    pub sends: Vec<(String, Vec<OscType>)>,
    /// Mensagens a mandar depois de um tempo (ex.: soltar um botão). Substituem um timer
    /// pendente do mesmo endereço.
    pub timers: Vec<(String, OscType, Duration)>,
    /// Atualizações otimistas do cache de parâmetros.
    pub params: Vec<(String, Value, ParamKind)>,
    /// Pôr o estado do jogador (depois de aplicar o plano) em `CommandReply.entity`.
    pub reply_with_player: bool,
}

impl Plan {
    fn reply(result: CommandResult) -> Self {
        Self {
            result,
            sends: Vec::new(),
            timers: Vec::new(),
            params: Vec::new(),
            reply_with_player: false,
        }
    }

    fn fail(code: ResultCode, message: impl Into<String>) -> Self {
        Self::reply(fail(code, message))
    }

    fn invalid(message: impl Into<String>) -> Self {
        Self::fail(ResultCode::InvalidArgument, message)
    }

    fn send(mut self, addr: &str, args: Vec<OscType>) -> Self {
        self.sends.push((addr.to_string(), args));
        self
    }

    fn after(mut self, addr: &str, value: OscType, delay: Duration) -> Self {
        self.timers.push((addr.to_string(), value, delay));
        self
    }
}

/// Contexto de planejamento.
#[derive(Debug)]
pub(crate) struct Ctx<'a> {
    /// Estado do avatar.
    pub avatar: &'a AvatarState,
    /// Configuração do adaptador.
    pub config: &'a VrchatConfig,
    /// Sessão atual.
    pub session_id: &'a str,
    /// Houve tráfego OSC recente.
    pub osc_active: bool,
}

/// Sucesso com `CommandReply`.
pub(crate) fn ok_reply(message: impl Into<String>, data: HashMap<String, Value>) -> CommandResult {
    let message = message.into();
    CommandResult {
        request_id: 0,
        code: ResultCode::Ok as i32,
        message: message.clone(),
        payload: Some(Payload::Reply(CommandReply {
            code: ResultCode::Ok as i32,
            message,
            data,
            entity: None,
        })),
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

/// Planeja um comando.
pub(crate) fn plan(op: Op, ctx: &Ctx<'_>) -> Plan {
    match op {
        Op::GetPlayers(_) => Plan::reply(CommandResult {
            request_id: 0,
            code: ResultCode::Ok as i32,
            message: String::new(),
            payload: Some(Payload::Players(GetPlayersResponse {
                players: vec![ctx.avatar.player_state(ctx.session_id, ctx.osc_active)],
            })),
        }),
        Op::SetMovement(r) => movement(r),
        Op::Look(r) => look(r, ctx),
        Op::Jump(r) => jump(r, ctx),
        Op::Chat(r) => chat(r),
        Op::UseItem(r) => use_item(r, ctx),
        Op::SetEntityParameters(r) => set_parameters(r, ctx),
        Op::PlayAnimation(r) => play_animation(r, ctx),
        other => Plan::fail(
            ResultCode::Unsupported,
            format!(
                "o VRChat (OSC) não suporta `{}`: só jogador local, chatbox, parâmetros e emotes",
                op_name(&other)
            ),
        ),
    }
}

/// `player_id`/`entity_id` vazio ou `vrchat-local`; senão `NOT_FOUND`.
fn check_local(id: &str) -> Result<(), Plan> {
    let id = id.trim();
    if id.is_empty() || id == LOCAL_PLAYER_ID {
        Ok(())
    } else {
        Err(Plan::fail(
            ResultCode::NotFound,
            format!(
                "entidade não encontrada: {id} (o OSC do VRChat só expõe o jogador local, `{LOCAL_PLAYER_ID}`)"
            ),
        ))
    }
}

fn movement(r: SetMovementRequest) -> Plan {
    if let Err(p) = check_local(&r.player_id) {
        return p;
    }
    if !r.forward.is_finite() || !r.strafe.is_finite() {
        return Plan::invalid("forward/strafe devem ser finitos");
    }
    let forward = r.forward.clamp(-1.0, 1.0);
    let strafe = r.strafe.clamp(-1.0, 1.0);
    let release = forward == 0.0 && strafe == 0.0 && !r.sprint && !r.sneak;
    let run = i32::from(r.sprint && !release);
    let mut message = if release {
        "movimento solto".to_string()
    } else {
        "movimento aplicado".to_string()
    };
    if r.sneak {
        message.push_str(" (sneak ignorado: o OSC do VRChat não tem agachar)");
    }
    let mut plan = Plan::reply(ok_reply(
        message,
        data([
            ("forward", Value::from(forward)),
            ("strafe", Value::from(strafe)),
            ("sprint", Value::bool(run == 1)),
            ("duration_ms", Value::int(r.duration_ms.max(0))),
        ]),
    ))
    .send(INPUT_VERTICAL, vec![OscType::Float(forward)])
    .send(INPUT_HORIZONTAL, vec![OscType::Float(strafe)])
    .send(INPUT_RUN, vec![OscType::Int(run)]);
    if !release && r.duration_ms > 0 {
        let d = Duration::from_millis(r.duration_ms.unsigned_abs());
        plan = plan
            .after(INPUT_VERTICAL, OscType::Float(0.0), d)
            .after(INPUT_HORIZONTAL, OscType::Float(0.0), d)
            .after(INPUT_RUN, OscType::Int(0), d);
    }
    plan
}

fn look(r: LookRequest, ctx: &Ctx<'_>) -> Plan {
    if let Err(p) = check_local(&r.player_id) {
        return p;
    }
    let delta = match r.target {
        None => return Plan::invalid("Look exige um alvo; no VRChat só `delta` (relativo)"),
        Some(look_request::Target::Delta(d)) => d,
        Some(look_request::Target::Rotation(_)) => {
            return Plan::invalid(
                "o VRChat só aceita olhar relativo (`delta.yaw`); rotação absoluta não é suportada \
                 (player.look: convention = relative-only)",
            );
        }
        Some(look_request::Target::Position(_)) | Some(look_request::Target::EntityId(_)) => {
            return Plan::invalid(
                "o VRChat só aceita olhar relativo (`delta.yaw`); olhar para posição/entidade não é \
                 suportado (o OSC do VRChat não expõe posições)",
            );
        }
    };
    if !delta.yaw.is_finite() || !delta.pitch.is_finite() {
        return Plan::invalid("delta com valores não finitos");
    }
    let pitch_note = if delta.pitch != 0.0 {
        " (delta.pitch ignorado: o OSC do VRChat não tem eixo vertical de olhar)"
    } else {
        ""
    };
    let dps = ctx.config.effective_look_deg_per_sec();
    let yaw = delta.yaw;
    let duration_ms = ((f64::from(yaw.abs()) / f64::from(dps)) * 1000.0).round() as u64;
    if duration_ms == 0 {
        return Plan::reply(ok_reply(
            format!("nada a girar{pitch_note}"),
            data([("yaw", Value::from(yaw)), ("duration_ms", Value::int(0))]),
        ));
    }
    let axis = if yaw > 0.0 { 1.0 } else { -1.0 };
    Plan::reply(ok_reply(
        format!("girando {yaw:.1}° em {duration_ms} ms{pitch_note}"),
        data([
            ("yaw", Value::from(yaw)),
            ("duration_ms", Value::from(duration_ms)),
            ("deg_per_sec", Value::from(dps)),
        ]),
    ))
    .send(INPUT_LOOK_HORIZONTAL, vec![OscType::Float(axis)])
    .after(
        INPUT_LOOK_HORIZONTAL,
        OscType::Float(0.0),
        Duration::from_millis(duration_ms),
    )
}

fn jump(r: JumpRequest, ctx: &Ctx<'_>) -> Plan {
    if let Err(p) = check_local(&r.player_id) {
        return p;
    }
    Plan::reply(ok_reply("pulo", HashMap::new()))
        .send(INPUT_JUMP, vec![OscType::Int(1)])
        .after(INPUT_JUMP, OscType::Int(0), ctx.config.button_press)
}

fn chat(r: ChatRequest) -> Plan {
    if let Err(p) = check_local(&r.player_id) {
        return p;
    }
    if r.message.trim().is_empty() {
        return Plan::invalid("Chat exige `message`");
    }
    let total = r.message.chars().count();
    let truncated = total > CHATBOX_MAX_CHARS;
    let text: String = r.message.chars().take(CHATBOX_MAX_CHARS).collect();
    let message = if truncated {
        tracing::warn!(
            chars = total,
            max = CHATBOX_MAX_CHARS,
            "VRChat: mensagem do chatbox cortada"
        );
        format!(
            "enviado ao chatbox (cortado em {CHATBOX_MAX_CHARS} de {total} caracteres: limite do VRChat)"
        )
    } else {
        "enviado ao chatbox".to_string()
    };
    Plan::reply(ok_reply(
        message,
        data([
            ("truncated", Value::bool(truncated)),
            ("length", Value::from(text.chars().count())),
            ("target", Value::string("chatbox")),
        ]),
    ))
    .send(
        CHATBOX_INPUT,
        vec![
            OscType::String(text),
            OscType::Bool(true),
            OscType::Bool(false),
        ],
    )
}

fn use_item(r: UseItemRequest, ctx: &Ctx<'_>) -> Plan {
    if let Err(p) = check_local(&r.player_id) {
        return p;
    }
    let addr = match r.hand.trim().to_ascii_lowercase().as_str() {
        "" | "main" | "right" => INPUT_USE_RIGHT,
        "off" | "left" => INPUT_USE_LEFT,
        other => {
            return Plan::invalid(format!(
                "mão inválida: {other} (use \"main\"/\"right\" ou \"off\"/\"left\")"
            ));
        }
    };
    let hold = if r.hold_ms > 0 {
        Duration::from_millis(r.hold_ms.unsigned_abs())
    } else {
        ctx.config.button_press
    };
    Plan::reply(ok_reply(
        "uso aplicado",
        data([
            ("input", Value::string(addr)),
            (
                "hold_ms",
                Value::from(u64::try_from(hold.as_millis()).unwrap_or(u64::MAX)),
            ),
        ]),
    ))
    .send(addr, vec![OscType::Int(1)])
    .after(addr, OscType::Int(0), hold)
}

/// Nome de parâmetro aceitável num endereço OSC.
fn valid_parameter_name(name: &str) -> bool {
    !name.is_empty()
        && !name.starts_with('/')
        && !name.chars().any(|c| {
            c.is_control() || matches!(c, ' ' | '#' | '*' | ',' | '?' | '[' | ']' | '{' | '}')
        })
}

fn set_parameters(r: SetEntityParametersRequest, ctx: &Ctx<'_>) -> Plan {
    if let Err(p) = check_local(&r.entity_id) {
        return p;
    }
    if r.parameters.is_empty() {
        return Plan::invalid("SetEntityParameters exige ao menos um parâmetro");
    }
    let mut names: Vec<&String> = r.parameters.keys().collect();
    names.sort();
    let mut plan = Plan::reply(ok_reply("parâmetros enviados", HashMap::new()));
    let mut unknown: Vec<String> = Vec::new();
    for name in names {
        let name_trim = name.trim();
        if !valid_parameter_name(name_trim) {
            return Plan::invalid(format!("nome de parâmetro inválido: {name:?}"));
        }
        if ctx.avatar.is_readonly(name_trim) {
            return Plan::invalid(format!(
                "o parâmetro {name_trim} é só de leitura (calculado pelo VRChat)"
            ));
        }
        let value = &r.parameters[name.as_str()];
        let known = ctx.avatar.kind_of(name_trim);
        let (osc, normalized, kind) = match value_to_osc(value, known) {
            Ok(v) => v,
            Err(e) => {
                let ty = known.map(ParamKind::name).unwrap_or("desconhecido");
                return Plan::invalid(format!("parâmetro {name_trim} (tipo {ty}): {e}"));
            }
        };
        if ctx.avatar.knows_parameters() && !ctx.avatar.knows(name_trim) {
            unknown.push(name_trim.to_string());
        }
        plan = plan.send(&format!("{AVATAR_PARAMETERS_PREFIX}{name_trim}"), vec![osc]);
        plan.params.push((name_trim.to_string(), normalized, kind));
    }
    let count = plan.params.len();
    let mut message = format!("{count} parâmetro(s) enviado(s) ao avatar");
    if !unknown.is_empty() {
        message.push_str(&format!(
            " (aviso: não constam do avatar atual: {})",
            unknown.join(", ")
        ));
    }
    plan.result = ok_reply(
        message,
        data([
            ("sent", Value::from(count)),
            ("unknown", Value::list(unknown)),
        ]),
    );
    plan.reply_with_player = true;
    plan
}

/// `emote:<n>` → `n` (0–255).
pub(crate) fn parse_emote(animation: &str) -> Option<i32> {
    let a = animation.trim();
    let (prefix, rest) = a.split_once(':')?;
    if !prefix.trim().eq_ignore_ascii_case("emote") {
        return None;
    }
    let n: i32 = rest.trim().parse().ok()?;
    (0..=255).contains(&n).then_some(n)
}

fn play_animation(r: PlayAnimationRequest, ctx: &Ctx<'_>) -> Plan {
    if let Err(p) = check_local(&r.npc_id) {
        return p;
    }
    let Some(n) = parse_emote(&r.animation) else {
        return Plan::invalid(format!(
            "animação {:?} não suportada: no VRChat use \"emote:<n>\" (n de 0 a 255, vira o parâmetro VRCEmote)",
            r.animation
        ));
    };
    let addr = format!("{AVATAR_PARAMETERS_PREFIX}{EMOTE_PARAMETER}");
    let reset_after = if n == 0 || (r.r#loop && r.duration_ms <= 0) {
        None
    } else if r.duration_ms > 0 {
        Some(Duration::from_millis(r.duration_ms.unsigned_abs()))
    } else {
        Some(ctx.config.emote_reset)
    };
    let mut plan = Plan::reply(ok_reply(
        if n == 0 {
            "emote parado"
        } else {
            "emote iniciado"
        },
        data([
            ("emote", Value::from(n)),
            ("parameter", Value::string(EMOTE_PARAMETER)),
            (
                "reset_ms",
                Value::from(
                    reset_after
                        .map(|d| u64::try_from(d.as_millis()).unwrap_or(u64::MAX))
                        .unwrap_or(0),
                ),
            ),
        ]),
    ))
    .send(&addr, vec![OscType::Int(n)]);
    plan.params.push((
        EMOTE_PARAMETER.to_string(),
        Value::int(i64::from(n)),
        ParamKind::Int,
    ));
    if let Some(d) = reset_after {
        plan = plan.after(&addr, OscType::Int(0), d);
    }
    plan.reply_with_player = true;
    plan
}
