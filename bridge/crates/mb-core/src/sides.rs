//! De que lado cada operação é, num jogo que abre dois links na mesma sessão: o cliente, que controla o protagonista,
//! e o servidor (integrado ou dedicado), que conhece o mundo, os NPCs e o companheiro. Vale para qualquer jogo com
//! essa divisão (CONTRACTS §6, §13.1 e §20); quem abre um link só, `SIDE_BOTH`, não passa por aqui.

use mb_proto::v1::Side;
use mb_proto::v1::command::Op;
use mb_proto::v1::player_task_request::Action as PlayerTaskAction;

use crate::adapter::RouteTarget;

/// Protocolo 1.7: lado da ação do `player_task` — o que dirige o personagem no cliente, o que
/// calcula no servidor e o `stop` (ou o pedido sem ação) nos dois (`SIDE_BOTH`).
pub fn player_task_side(action: Option<&PlayerTaskAction>) -> Side {
    match action {
        Some(
            PlayerTaskAction::Walk(_)
            | PlayerTaskAction::MineBlock(_)
            | PlayerTaskAction::Place(_)
            | PlayerTaskAction::Eat(_)
            | PlayerTaskAction::Collect(_)
            // Protocolo 1.9: mira e clique direito (o personagem aperta o botão).
            | PlayerTaskAction::Activate(_),
        ) => Side::Client,
        Some(
            PlayerTaskAction::Path(_)
            | PlayerTaskAction::Craft(_)
            | PlayerTaskAction::Smelt(_)
            | PlayerTaskAction::Scan(_),
        ) => Side::Server,
        Some(PlayerTaskAction::Stop(_)) | None => Side::Both,
    }
}

/// Lado que executa a operação: ações do protagonista no cliente; o resto no
/// servidor. Protocolo 1.7: o `player_task` depende da ação ([`player_task_side`]; `stop` =
/// `SIDE_BOTH`, os dois lados).
pub fn side_for(op: &Op) -> Side {
    match op {
        Op::PlayerTask(r) => player_task_side(r.action.as_ref()),
        Op::SetMovement(_)
        | Op::Look(_)
        | Op::Jump(_)
        | Op::UseItem(_)
        | Op::Attack(_)
        | Op::Chat(_)
        // Protocolo 1.3: inventário do protagonista.
        | Op::GetInventory(_)
        | Op::SelectSlot(_)
        | Op::SwapHands(_) => Side::Client,
        Op::GetPlayers(_)
        | Op::Teleport(_)
        | Op::GetWorld(_)
        | Op::SetTime(_)
        | Op::SetWeather(_)
        | Op::SetBlock(_)
        // Protocolo 1.8: leitura de blocos (o servidor conhece o mundo; relé pelo cliente).
        | Op::GetBlocks(_)
        // Protocolo 1.9 (complemento): objetos por perto (idem; relé pelo cliente).
        | Op::GetObjects(_)
        | Op::SpawnEntity(_)
        | Op::Despawn(_)
        // Protocolo 1.2: o lado servidor é quem conhece as entidades.
        | Op::SetEntityParameters(_)
        | Op::ListNpcs(_)
        | Op::GetNpc(_)
        | Op::MoveTo(_)
        | Op::Follow(_)
        | Op::AttackTarget(_)
        | Op::LookAt(_)
        | Op::PlayAnimation(_)
        | Op::Say(_)
        | Op::SpawnCompanion(_)
        | Op::ListCompanions(_)
        // Todas as ações do companheiro (inclusive as do protocolo 1.6: craft, place e
        // expression; as primitivas do 1.8: break_block e walk; e as do 1.9: wait, interact,
        // use_ability e appearance; e a voice do 1.10).
        | Op::ControlCompanion(_)
        | Op::DespawnCompanion(_)
        // Protocolo 1.4: o companheiro é uma entidade do servidor.
        | Op::GetCompanionInventory(_)
        | Op::GetPerception(_)
        | Op::SetPerceptionParams(_)
        | Op::Coop(_)
        | Op::VrHaptics(_)
        | Op::VrRules(_) => Side::Server,
    }
}

/// Rota da operação: ações do protagonista só no cliente; operações de servidor preferem o
/// lado servidor e, sem ele, vão para o link (cliente em relé) que declarou a capacidade.
/// Protocolo 1.7: o `stop` do piloto automático (`SIDE_BOTH`) vai a todos os links que declaram
/// `player.autopilot` ou `player.tasks` (`RouteTarget::All`).
pub fn route_for(op: &Op) -> RouteTarget {
    match side_for(op) {
        Side::Client => RouteTarget::Side(Side::Client),
        Side::Both => RouteTarget::All,
        side => RouteTarget::Prefer(side),
    }
}
