//! `modbridge medir`: olha de fora por uns segundos e diz quanto cada parte gasta.
//!
//! Não muda nada no jogo nem no ModBridge. Funciona sem o bridge, e aí só mede processador e memória.

use std::io::{BufRead, Write};
use std::time::{Duration, Instant};

use anyhow::Context;
use clap::Args;
use mb_core::events::PERFORMANCE_FRAMES;
use mb_proto::time::{now_unix_ms, now_unix_us};
use mb_proto::v1::events_client::EventsClient;
use mb_proto::v1::session_client::SessionClient;
use mb_proto::v1::{Event, ListSessionsRequest, PingRequest, SessionInfo, SubscribeRequest};
use serde::Serialize;
use tokio::sync::mpsc;
use tonic::transport::Channel;

use super::machine::Machine;
use super::record::{self, BRIDGE, GAME, Record, Report};
use super::usage::{Part, Sample, Use, Watch};
use super::{batch_of, clock, folder};
use crate::{client, home};

/// De quanto em quanto tempo perguntar algo ao bridge, para medir a resposta.
const ASK: Duration = Duration::from_millis(50);
const STEP: Duration = Duration::from_secs(1);
/// Quanto esperar o bridge aparecer, antes de medir sem ele.
const PATIENCE: Duration = Duration::from_secs(3);

/// Opções de `modbridge medir`.
#[derive(Debug, Clone, Args)]
pub struct MeasureArgs {
    /// Por quanto tempo medir. 0 = até alguém mandar parar (Ctrl+C, ou uma linha na entrada, com --ao-vivo).
    #[arg(long, value_name = "N", default_value_t = 60)]
    pub segundos: u64,

    /// Escreve o resultado em JSON.
    #[arg(long)]
    pub json: bool,

    /// Escreve também uma linha de JSON por segundo. Fechar a entrada termina a medida.
    #[arg(long)]
    pub ao_vivo: bool,

    /// Guarda o resultado no histórico da tela Desempenho.
    #[arg(long)]
    pub guardar: bool,

    /// Não mede a placa de vídeo.
    #[arg(long)]
    pub sem_placa: bool,

    /// Só estes processos, e os filhos deles, são o ModBridge (padrão: todos os que têm o nome dele).
    #[arg(long, value_name = "PID")]
    pub pid: Vec<u32>,

    /// Alvo do Control API (padrão: MODBRIDGE_CONTROL, senão pipe e depois TCP).
    #[arg(long, value_name = "pipe://NOME|tcp://HOST:PORTA")]
    pub control: Option<String>,
}

/// Uma linha do ao vivo.
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Now {
    kind: &'static str,
    seconds: f64,
    cpu_percent: Option<f64>,
    cores: Option<f64>,
    memory_mb: Option<f64>,
    game_cpu_percent: Option<f64>,
    game_gpu_percent: Option<f64>,
    answer_ms: Option<f32>,
    /// Do jogo, neste segundo.
    game: Option<String>,
    frames: usize,
    mean_ms: Option<f32>,
    worst_ms: Option<f32>,
    connector_ms: Option<f32>,
    scene: Option<String>,
}

enum News {
    Answer(usize, Option<f32>),
    Sessions(Vec<SessionInfo>),
    Frames(Box<Event>),
}

/// Executa `modbridge medir`.
pub async fn run_measure(args: MeasureArgs) -> anyhow::Result<()> {
    let report = measure(&args).await?;
    if args.guardar {
        keep(&report)?;
    }
    if args.ao_vivo {
        say(&report)?;
    } else if args.json {
        println!("{}", serde_json::to_string_pretty(&report)?);
    } else {
        report.sentences.iter().for_each(|line| println!("{line}"));
    }
    Ok(())
}

fn say(what: &impl Serialize) -> anyhow::Result<()> {
    let mut out = std::io::stdout().lock();
    writeln!(out, "{}", serde_json::to_string(what)?)?;
    out.flush()?;
    Ok(())
}

fn keep(report: &Report) -> anyhow::Result<()> {
    let to = folder(&home::home_dir()).join("medidas");
    std::fs::create_dir_all(&to).context("não criei a pasta das medidas")?;
    let name = clock::moment(report.at, clock::offset_ms());
    let name = name[..19].replace(' ', "-").replace(':', "");
    let text = serde_json::to_vec(report)?;
    std::fs::write(to.join(format!("{name}.json")), text).context("não guardei a medida")
}

async fn measure(args: &MeasureArgs) -> anyhow::Result<Report> {
    let (tell, mut news) = mpsc::unbounded_channel();
    let control = client::connect_default(args.control.as_deref());
    let channel = match tokio::time::timeout(PATIENCE, control).await {
        Ok(Ok((_, channel))) => Some(channel),
        // Pediram este, e não outro.
        Ok(Err(e)) if args.control.is_some() => return Err(e),
        _ => None,
    };
    tokio::spawn(stay(channel, args.control.clone(), tell));
    let mut stop = stopper(args.ao_vivo);
    let mut watch = Watch::new(args.pid.clone(), !args.sem_placa);
    let cores = std::thread::available_parallelism().map_or(1, |n| n.get());
    let mut record = Record::default();
    let mut games: Vec<u32> = Vec::new();
    let begun = Instant::now();
    let at = now_unix_ms();
    let mut step = tokio::time::interval_at((begun + STEP).into(), STEP);
    let mut now = Second::default();
    loop {
        tokio::select! {
            _ = step.tick() => {
                let sample = tokio::task::block_in_place(|| watch.sample(&games));
                record.sample(&sample);
                let now = std::mem::take(&mut now);
                if args.ao_vivo {
                    say(&now.told(begun.elapsed().as_secs_f64(), &sample, cores))?;
                }
                if args.segundos > 0 && begun.elapsed() >= Duration::from_secs(args.segundos) - STEP / 2 {
                    break;
                }
            }
            Some(one) = news.recv() => match one {
                News::Answer(stage, ms) => {
                    record.answer(stage, ms);
                    if stage == BRIDGE {
                        now.answer = ms.or(now.answer);
                    }
                }
                News::Sessions(all) => {
                    games = all.iter().map(|s| s.process_id).filter(|id| *id != 0).collect();
                    for s in &all {
                        record.meet(&s.id, &s.game, &s.game_version);
                    }
                    now.games = all.into_iter().map(|s| (s.id, s.game)).collect();
                }
                News::Frames(event) => {
                    if let Some(batch) = batch_of(&event) {
                        record.frames(&event.session, &batch);
                        now.frames(&event.session, &batch);
                    }
                }
            },
            _ = &mut stop => break,
        }
    }
    let seconds = begun.elapsed().as_secs_f64();
    Ok(record.report(at, seconds, Machine::read()))
}

/// O que se viu desde a última linha do ao vivo.
#[derive(Default)]
struct Second {
    answer: Option<f32>,
    games: Vec<(String, String)>,
    waits: Vec<f32>,
    ours: Vec<f32>,
    session: String,
    scene: Option<String>,
}

impl Second {
    fn frames(&mut self, session: &str, batch: &mb_measure::Batch) {
        let played = mb_measure::slow::in_play(batch);
        for frame in played {
            self.waits.push(frame.seconds() * 1e3);
            self.ours
                .extend(frame.ours_us.map(|us| f32::from(us) / 1e3));
        }
        self.session = session.into();
        self.scene = Some(record::scene(batch));
    }

    fn told(self, seconds: f64, sample: &Sample, cores: usize) -> Now {
        let mean =
            |all: &[f32]| (!all.is_empty()).then(|| all.iter().sum::<f32>() / all.len() as f32);
        let part = |part| sample.parts.get(&part).copied();
        let percent = |u: Use| u.cores * 100.0 / cores.max(1) as f64;
        let ours = part(Part::ModBridge);
        let game = part(Part::Game);
        let named = |(id, name): &(String, String)| (*id == self.session).then(|| name.clone());
        Now {
            kind: "now",
            seconds,
            cpu_percent: ours.map(percent),
            cores: ours.map(|u| u.cores),
            memory_mb: ours.map(|u| u.private as f64 / (1 << 20) as f64),
            game_cpu_percent: game.map(percent),
            game_gpu_percent: game.and_then(|u| u.gpu),
            answer_ms: self.answer,
            game: self
                .games
                .iter()
                .find_map(named)
                .or_else(|| Some(self.games.first()?.1.clone())),
            frames: self.waits.len(),
            mean_ms: mean(&self.waits),
            worst_ms: self.waits.iter().copied().reduce(f32::max),
            connector_ms: mean(&self.ours),
            scene: self.scene,
        }
    }
}

/// Termina com Ctrl+C e, no ao vivo, com uma linha na entrada ou quando quem abriu este comando fecha.
fn stopper(by_input: bool) -> std::pin::Pin<Box<dyn Future<Output = ()> + Send>> {
    let (told, mut heard) = mpsc::unbounded_channel::<()>();
    if by_input {
        // Uma thread solta: a leitura da entrada não pode ser cancelada, e seguraria a saída.
        std::thread::spawn(move || {
            _ = std::io::stdin().lock().read_line(&mut String::new());
            _ = told.send(());
        });
    }
    Box::pin(async move {
        tokio::select! {
            _ = heard.recv(), if by_input => {}
            _ = tokio::signal::ctrl_c() => {}
        }
    })
}

/// Fica com o bridge, mesmo que ele abra depois ou reinicie.
async fn stay(
    mut channel: Option<Channel>,
    control: Option<String>,
    tell: mpsc::UnboundedSender<News>,
) {
    while !tell.is_closed() {
        if let Some(channel) = channel {
            tokio::select! {
                () = ask(channel.clone(), tell.clone()) => {}
                () = listen(channel, tell.clone()) => {}
            }
        }
        tokio::time::sleep(PATIENCE).await;
        let again = client::connect_default(control.as_deref()).await;
        channel = again.ok().map(|(_, channel)| channel);
    }
}

/// Pergunta e cronometra, e uma vez por segundo vê que jogos estão abertos.
async fn ask(channel: Channel, tell: mpsc::UnboundedSender<News>) {
    let mut client = SessionClient::new(channel);
    let mut session = String::new();
    let mut step = tokio::time::interval(ASK);
    step.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);
    for turn in 0u64.. {
        step.tick().await;
        if turn.is_multiple_of(20)
            && let Ok(all) = client.list_sessions(ListSessionsRequest {}).await
        {
            let all = all.into_inner().sessions;
            session = all.first().map(|s| s.id.clone()).unwrap_or_default();
            if tell.send(News::Sessions(all)).is_err() {
                return;
            }
        }
        // Uma pergunta ao bridge e outra ao jogo, sem uma esperar a outra.
        let to_game = !session.is_empty() && turn % 2 == 1;
        let ping = PingRequest {
            session: if to_game {
                session.clone()
            } else {
                String::new()
            },
            client_time_us: now_unix_us(),
            payload: Vec::new(),
        };
        let begun = Instant::now();
        let answer = client.ping(ping).await;
        let took = begun.elapsed().as_secs_f32() * 1e3;
        let (stage, ms) = match (to_game, answer) {
            (true, Ok(reply)) => (GAME, Some(reply.into_inner().link_rtt_us as f32 / 1e3)),
            (true, Err(_)) => (GAME, None),
            (false, answer) => (BRIDGE, answer.is_ok().then_some(took)),
        };
        if tell.send(News::Answer(stage, ms)).is_err() {
            return;
        }
    }
}

async fn listen(channel: Channel, tell: mpsc::UnboundedSender<News>) {
    let request = SubscribeRequest {
        types: vec![PERFORMANCE_FRAMES.into()],
        ..SubscribeRequest::default()
    };
    let Ok(stream) = EventsClient::new(channel).subscribe(request).await else {
        return;
    };
    let mut stream = stream.into_inner();
    while let Ok(Some(event)) = stream.message().await {
        if tell.send(News::Frames(Box::new(event))).is_err() {
            return;
        }
    }
}
