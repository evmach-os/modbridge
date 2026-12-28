//! `World`: ambiente.

use mb_proto::v1::command::Op;
use mb_proto::v1::world_server::World;
use mb_proto::v1::{
    BlocksResponse, CommandReply, DespawnRequest, EntityState, GetBlocksRequest, GetObjectsRequest,
    GetWorldRequest, ObjectsResponse, SetBlockRequest, SetEntityParametersRequest, SetTimeRequest,
    SetWeatherRequest, SpawnEntityRequest, WorldState,
};
use tonic::{Request, Response, Status};

use crate::context::ControlContext;
use crate::payload;

/// Protocolo 1.8: máximo de células por `GetBlocks` (ex.: 32x32x32).
pub const MAX_BLOCKS_CELLS: u64 = 32_768;

/// Protocolo 1.8: valida a região do `GetBlocks` (cantos presentes e finitos; volume inclusivo,
/// com cada eixo arredondado para baixo e os cantos em qualquer ordem, até [`MAX_BLOCKS_CELLS`]).
/// Devolve o número de células.
pub(crate) fn validate_get_blocks(req: &GetBlocksRequest) -> Result<u64, Status> {
    let (Some(min), Some(max)) = (req.min.as_ref(), req.max.as_ref()) else {
        return Err(Status::invalid_argument("GetBlocks exige `min` e `max`"));
    };
    if !min.is_finite() || !max.is_finite() {
        return Err(Status::invalid_argument(
            "GetBlocks: `min`/`max` com valores não finitos",
        ));
    }
    let span = |a: f64, b: f64| -> u64 {
        let (a, b) = (a.floor(), b.floor());
        // Diferença em f64 (pode ser enorme); satura no u64.
        let d = (a - b).abs() + 1.0;
        if d >= u64::MAX as f64 {
            u64::MAX
        } else {
            d as u64
        }
    };
    let cells = span(min.x, max.x)
        .saturating_mul(span(min.y, max.y))
        .saturating_mul(span(min.z, max.z));
    if cells > MAX_BLOCKS_CELLS {
        return Err(Status::invalid_argument(format!(
            "GetBlocks: região de {cells} células; o máximo é {MAX_BLOCKS_CELLS} por pedido (divida em partes)"
        )));
    }
    Ok(cells)
}

/// Protocolo 1.9 (complemento): raio padrão do `GetObjects` (`radius_m = 0`), em metros.
pub const OBJECTS_DEFAULT_RADIUS_M: f64 = 16.0;
/// Protocolo 1.9 (complemento): raio máximo do `GetObjects`, em metros.
pub const OBJECTS_MAX_RADIUS_M: f64 = 64.0;
/// Protocolo 1.9 (complemento): quantos objetos o `GetObjects` devolve com `limit = 0`.
pub const OBJECTS_DEFAULT_LIMIT: i32 = 64;
/// Protocolo 1.9 (complemento): máximo de objetos por `GetObjects`.
pub const OBJECTS_MAX_LIMIT: i32 = 256;

/// Protocolo 1.9 (complemento): valida o `GetObjects` (centro finito; `radius_m` finito em
/// `[0, 64]`; `limit` em `[0, 256]`; kinds sem nomes vazios). Devolve o limite efetivo
/// (`0` → [`OBJECTS_DEFAULT_LIMIT`]).
pub(crate) fn validate_get_objects(req: &GetObjectsRequest) -> Result<usize, Status> {
    if req.center.as_ref().is_some_and(|c| !c.is_finite()) {
        return Err(Status::invalid_argument(
            "GetObjects: `center` com valores não finitos",
        ));
    }
    if !req.radius_m.is_finite() || req.radius_m < 0.0 || req.radius_m > OBJECTS_MAX_RADIUS_M {
        return Err(Status::invalid_argument(format!(
            "GetObjects: `radius_m` = {}; vale de 0 (padrão {OBJECTS_DEFAULT_RADIUS_M}) a {OBJECTS_MAX_RADIUS_M}",
            req.radius_m
        )));
    }
    if req.limit < 0 || req.limit > OBJECTS_MAX_LIMIT {
        return Err(Status::invalid_argument(format!(
            "GetObjects: `limit` = {}; vale de 0 (padrão {OBJECTS_DEFAULT_LIMIT}) a {OBJECTS_MAX_LIMIT}",
            req.limit
        )));
    }
    if req.kinds.iter().any(|k| k.trim().is_empty()) {
        return Err(Status::invalid_argument(
            "GetObjects: `kinds` com nome vazio",
        ));
    }
    let limit = if req.limit == 0 {
        OBJECTS_DEFAULT_LIMIT
    } else {
        req.limit
    };
    Ok(usize::try_from(limit).unwrap_or(0))
}

/// Protocolo 1.9 (complemento): garante o contrato da resposta qualquer que seja o shim — do mais
/// perto para o mais longe (`distance_m`; empate pelo `id`) e no máximo `limit` objetos
/// (`truncated` liga se sobrou).
pub(crate) fn finish_objects(mut resp: ObjectsResponse, limit: usize) -> ObjectsResponse {
    resp.objects.sort_by(|a, b| {
        a.distance_m
            .total_cmp(&b.distance_m)
            .then_with(|| a.id.cmp(&b.id))
    });
    if resp.objects.len() > limit {
        resp.objects.truncate(limit);
        resp.truncated = true;
    }
    resp
}

/// Serviço `World`.
#[derive(Debug, Clone)]
pub struct WorldService {
    ctx: ControlContext,
}

impl WorldService {
    /// Cria o serviço.
    pub fn new(ctx: ControlContext) -> Self {
        Self { ctx }
    }
}

#[tonic::async_trait]
impl World for WorldService {
    async fn get_world(
        &self,
        request: Request<GetWorldRequest>,
    ) -> Result<Response<WorldState>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        let result = self.ctx.run(&session, Op::GetWorld(req)).await?;
        Ok(Response::new(payload::world(result)?))
    }

    async fn set_time(
        &self,
        request: Request<SetTimeRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        self.ctx.reply(&session, Op::SetTime(req)).await
    }

    async fn set_weather(
        &self,
        request: Request<SetWeatherRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if req.weather.trim().is_empty() {
            return Err(Status::invalid_argument("SetWeather exige `weather`"));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::SetWeather(req)).await
    }

    async fn set_block(
        &self,
        request: Request<SetBlockRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if req.position.is_none() {
            return Err(Status::invalid_argument("SetBlock exige `position`"));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::SetBlock(req)).await
    }

    /// Protocolo 1.8: lê os blocos de uma região (capacidade `world.blocks`, checada pelo core).
    async fn get_blocks(
        &self,
        request: Request<GetBlocksRequest>,
    ) -> Result<Response<BlocksResponse>, Status> {
        let req = request.into_inner();
        validate_get_blocks(&req)?;
        let session = req.session.clone();
        let result = self.ctx.run(&session, Op::GetBlocks(req)).await?;
        Ok(Response::new(payload::blocks(result)?))
    }

    /// Protocolo 1.9 (complemento): objetos por perto (capacidade `world.objects`, checada pelo
    /// core).
    async fn get_objects(
        &self,
        request: Request<GetObjectsRequest>,
    ) -> Result<Response<ObjectsResponse>, Status> {
        let req = request.into_inner();
        let limit = validate_get_objects(&req)?;
        let session = req.session.clone();
        let result = self.ctx.run(&session, Op::GetObjects(req)).await?;
        Ok(Response::new(finish_objects(
            payload::objects(result)?,
            limit,
        )))
    }

    async fn spawn_entity(
        &self,
        request: Request<SpawnEntityRequest>,
    ) -> Result<Response<EntityState>, Status> {
        let req = request.into_inner();
        if req.r#type.trim().is_empty() {
            return Err(Status::invalid_argument("SpawnEntity exige `type`"));
        }
        let session = req.session.clone();
        let result = self.ctx.run(&session, Op::SpawnEntity(req)).await?;
        Ok(Response::new(payload::entity(result)?))
    }

    async fn despawn(
        &self,
        request: Request<DespawnRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if req.entity_id.trim().is_empty() {
            return Err(Status::invalid_argument("Despawn exige `entity_id`"));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::Despawn(req)).await
    }

    /// Protocolo 1.2 (CONTRACTS §14.1): ajusta parâmetros da entidade (`entity_id` vazio =
    /// jogador principal). Exige a capacidade `entity.parameters` (checada pelo core).
    async fn set_entity_parameters(
        &self,
        request: Request<SetEntityParametersRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if req.parameters.is_empty() {
            return Err(Status::invalid_argument(
                "SetEntityParameters exige ao menos um item em `parameters`",
            ));
        }
        if req.parameters.keys().any(|k| k.trim().is_empty()) {
            return Err(Status::invalid_argument(
                "SetEntityParameters: nome de parâmetro vazio",
            ));
        }
        if req.parameters.values().any(|v| v.kind.is_none()) {
            return Err(Status::invalid_argument(
                "SetEntityParameters: parâmetro sem valor (Value vazio)",
            ));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::SetEntityParameters(req)).await
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_proto::v1::Vec3;
    use tonic::Code;

    fn req(min: Option<Vec3>, max: Option<Vec3>) -> GetBlocksRequest {
        GetBlocksRequest {
            min,
            max,
            ..Default::default()
        }
    }

    #[test]
    fn get_blocks_region_validation() {
        let v = |x, y, z| Some(Vec3::new(x, y, z));
        // Inclusivo, arredondado para baixo, cantos trocados.
        assert_eq!(
            validate_get_blocks(&req(v(0.0, 0.0, 0.0), v(0.0, 0.0, 0.0))).ok(),
            Some(1)
        );
        assert_eq!(
            validate_get_blocks(&req(v(2.9, 64.5, -0.5), v(0.1, 63.0, -1.0))).ok(),
            Some(6)
        );
        assert_eq!(
            validate_get_blocks(&req(v(0.0, 0.0, 0.0), v(31.0, 31.0, 31.0))).ok(),
            Some(32_768)
        );
        for (r, want) in [
            (req(None, v(1.0, 1.0, 1.0)), "`min` e `max`"),
            (req(v(1.0, 1.0, 1.0), None), "`min` e `max`"),
            (req(v(f64::NAN, 0.0, 0.0), v(1.0, 1.0, 1.0)), "não finitos"),
            (
                req(v(0.0, 0.0, 0.0), v(f64::INFINITY, 1.0, 1.0)),
                "não finitos",
            ),
            (req(v(0.0, 0.0, 0.0), v(32.0, 31.0, 31.0)), "32768"),
            (req(v(-1e300, 0.0, 0.0), v(1e300, 0.0, 0.0)), "máximo"),
        ] {
            let err = validate_get_blocks(&r).expect_err("deveria recusar");
            assert_eq!(err.code(), Code::InvalidArgument);
            assert!(err.message().contains(want), "{}", err.message());
        }
    }

    #[test]
    fn get_objects_validation() {
        let ok = |r: GetObjectsRequest| validate_get_objects(&r).expect("válido");
        assert_eq!(ok(GetObjectsRequest::default()), 64);
        assert_eq!(
            ok(GetObjectsRequest {
                radius_m: 64.0,
                limit: 256,
                center: Some(Vec3::new(1.0, 2.0, 3.0)),
                kinds: vec!["door".into()],
                ..Default::default()
            }),
            256
        );
        for (r, want) in [
            (
                GetObjectsRequest {
                    radius_m: 64.5,
                    ..Default::default()
                },
                "radius_m",
            ),
            (
                GetObjectsRequest {
                    radius_m: -1.0,
                    ..Default::default()
                },
                "radius_m",
            ),
            (
                GetObjectsRequest {
                    radius_m: f64::NAN,
                    ..Default::default()
                },
                "radius_m",
            ),
            (
                GetObjectsRequest {
                    limit: 257,
                    ..Default::default()
                },
                "limit",
            ),
            (
                GetObjectsRequest {
                    limit: -1,
                    ..Default::default()
                },
                "limit",
            ),
            (
                GetObjectsRequest {
                    center: Some(Vec3::new(f64::INFINITY, 0.0, 0.0)),
                    ..Default::default()
                },
                "center",
            ),
            (
                GetObjectsRequest {
                    kinds: vec![" ".into()],
                    ..Default::default()
                },
                "kinds",
            ),
        ] {
            let err = validate_get_objects(&r).expect_err("deveria recusar");
            assert_eq!(err.code(), Code::InvalidArgument);
            assert!(err.message().contains(want), "{}", err.message());
        }
    }

    #[test]
    fn objects_sorted_by_distance_and_truncated() {
        use mb_proto::v1::WorldObject;
        let obj = |id: &str, d: f64| WorldObject {
            id: id.into(),
            distance_m: d,
            ..Default::default()
        };
        let resp = ObjectsResponse {
            world: "w".into(),
            objects: vec![obj("c", 9.0), obj("a", 1.0), obj("b", 1.0), obj("d", 3.0)],
            truncated: false,
        };
        let all = finish_objects(resp.clone(), 64);
        let ids: Vec<_> = all.objects.iter().map(|o| o.id.as_str()).collect();
        assert_eq!(ids, ["a", "b", "d", "c"]);
        assert!(!all.truncated);
        let two = finish_objects(resp, 2);
        let ids: Vec<_> = two.objects.iter().map(|o| o.id.as_str()).collect();
        assert_eq!(ids, ["a", "b"]);
        assert!(two.truncated);
    }
}
