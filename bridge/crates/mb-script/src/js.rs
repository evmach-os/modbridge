//! JavaScript e TypeScript sem Node: o oxc tira os tipos dos `.ts` e o QuickJS-ng (rquickjs) roda. Cada tarefa é uma função
//! `async`. `import` só alcança o projeto. As linhas dos erros voltam ao `.ts` pelo mapa de fontes.

use crate::clock::Clock;
use crate::{
    CANCELLED, Component, Engine, ErrorKind, Event, Json, Limits, ScriptError, Sources, SyncHost,
    TIMEOUT,
};
use oxc_allocator::Allocator;
use oxc_codegen::{Codegen, CodegenOptions};
use oxc_parser::Parser;
use oxc_semantic::SemanticBuilder;
use oxc_span::SourceType;
use oxc_transformer::{TransformOptions, Transformer};
use parking_lot::Mutex;
use rquickjs::function::IntoArgs;
use rquickjs::loader::{ImportAttributes, Loader, Resolver};
use rquickjs::module::Declared;
use rquickjs::{
    Context, Ctx, Exception, FromJs, Function, Module, Object, Persistent, Runtime, Value,
};
use std::collections::BTreeMap;
use std::path::Path;
use std::sync::Arc;
use std::time::Instant;

/// Pilha dos scripts.
const STACK: usize = 512 << 10;
/// Tarefas pendentes interrompidas num trecho antes de desistir do motor.
const MAX_INTERRUPTED: usize = 1_000;

/// Linha do JavaScript (a partir de 0) → coluna dela, e linha e coluna no `.ts` (a partir de 1).
type Map = BTreeMap<u32, Vec<(u32, u32, u32)>>;

/// Objeto do JavaScript guardado entre trechos.
#[derive(Clone)]
struct Saved(Persistent<Object<'static>>);

// SAFETY: só é usado dentro de `Context::with`, que tranca o motor, e é solto antes dele.
unsafe impl Send for Saved {}

/// O que o preâmbulo avisou, ainda sem o lugar no `.ts`.
enum Raw {
    Call {
        task: u64,
        call: u64,
        name: String,
        args: String,
    },
    Done {
        task: u64,
        json: String,
    },
    Failed {
        task: u64,
        message: String,
        stack: String,
    },
    Cancelled {
        task: u64,
    },
}

/// Promessa rejeitada que ninguém esperou até agora.
struct Floating {
    promise: usize,
    message: String,
    stack: String,
}

pub struct JsEngine {
    // antes do contexto: quem guarda valor do JavaScript é solto primeiro
    api: Option<Saved>,
    components: Vec<Component>,
    maps: BTreeMap<String, Map>,
    raw: Arc<Mutex<Vec<Raw>>>,
    floating: Arc<Mutex<Vec<Floating>>>,
    clock: Arc<Clock>,
    limits: Limits,
    broken: bool,
    context: Context,
    runtime: Runtime,
}

fn error(kind: ErrorKind, message: impl Into<String>) -> ScriptError {
    ScriptError {
        kind,
        file: String::new(),
        line: 0,
        column: 0,
        message: message.into(),
    }
}

/// Linha e coluna (a partir de 1) de uma posição do texto.
fn position(text: &str, byte: usize) -> (u32, u32) {
    let before = text.get(..byte.min(text.len())).unwrap_or(text);
    let line = before.matches('\n').count() as u32 + 1;
    let column = before.rsplit('\n').next().map_or(0, |l| l.chars().count()) as u32 + 1;
    (line, column)
}

/// JavaScript e mapa de linhas de um arquivo. `.js` não muda, e o mapa vazio diz que as linhas são as dele.
fn convert(file: &str, text: &str) -> Result<(String, Map), Vec<ScriptError>> {
    if !file.ends_with(".ts") {
        return Ok((text.to_string(), Map::new()));
    }
    let path = Path::new(file);
    let allocator = Allocator::default();
    macro_rules! check {
        ($d:expr) => {{
            let v: Vec<ScriptError> = $d
                .iter()
                .map(|e| {
                    let byte = e.labels.iter().next().map_or(0, |l| l.offset() as usize);
                    let (line, column) = position(text, byte);
                    ScriptError {
                        file: file.into(),
                        line,
                        column,
                        ..error(ErrorKind::Script, e.message.to_string())
                    }
                })
                .collect();
            if !v.is_empty() {
                return Err(v);
            }
        }};
    }
    let parsed = Parser::new(&allocator, text, SourceType::ts()).parse();
    check!(parsed.diagnostics);
    let mut program = parsed.program;
    let semantic = SemanticBuilder::new().with_enum_eval(true).build(&program);
    check!(semantic.diagnostics);
    let scoping = semantic.semantic.into_scoping();
    let transformed = Transformer::new(&allocator, path, &TransformOptions::default())
        .build_with_scoping(scoping, &mut program);
    check!(transformed.diagnostics);
    let out = Codegen::new()
        .with_options(CodegenOptions {
            source_map_path: Some(path.to_path_buf()),
            ..Default::default()
        })
        .build(&program);
    let mut map = Map::new();
    if let Some(m) = &out.map {
        for t in m.get_tokens() {
            let place = (t.get_dst_col(), t.get_src_line() + 1, t.get_src_col() + 1);
            map.entry(t.get_dst_line()).or_default().push(place);
        }
    }
    Ok((out.code, map))
}

/// Acha os `import` só entre os arquivos do projeto.
struct Files(Arc<BTreeMap<String, String>>);

impl Resolver for Files {
    fn resolve<'js>(
        &mut self,
        _ctx: &Ctx<'js>,
        base: &str,
        name: &str,
        _attributes: Option<ImportAttributes<'js>>,
    ) -> rquickjs::Result<String> {
        let mut parts: Vec<&str> = Vec::new();
        if name.starts_with('.') {
            parts = base.split('/').collect();
            parts.pop();
        }
        for p in name.split('/') {
            match p {
                "." | "" => {}
                ".." => {
                    parts.pop();
                }
                p => parts.push(p),
            }
        }
        let joined = parts.join("/");
        let bare = joined.strip_suffix(".js").unwrap_or(&joined);
        [joined.clone(), format!("{bare}.ts"), format!("{bare}.js")]
            .into_iter()
            .find(|c| self.0.contains_key(c))
            .ok_or_else(|| {
                rquickjs::Error::new_resolving_message(base, name, "não existe no projeto")
            })
    }
}

impl Loader for Files {
    fn load<'js>(
        &mut self,
        ctx: &Ctx<'js>,
        name: &str,
        _attributes: Option<ImportAttributes<'js>>,
    ) -> rquickjs::Result<Module<'js, Declared>> {
        let code = self
            .0
            .get(name)
            .ok_or_else(|| rquickjs::Error::new_loading(name))?;
        Module::declare(ctx.clone(), name, code.as_str())
    }
}

/// Mensagem e pilha de um valor lançado.
fn thrown<'js>(ctx: &Ctx<'js>, v: Value<'js>) -> (String, String) {
    match v.as_exception() {
        Some(x) => (
            x.message().unwrap_or_default(),
            x.stack().unwrap_or_default(),
        ),
        None => {
            let text = ctx
                .json_stringify(v)
                .ok()
                .flatten()
                .and_then(|s| s.to_string().ok());
            (text.unwrap_or_else(|| "exceção".into()), String::new())
        }
    }
}

impl JsEngine {
    /// Lugar do primeiro quadro da pilha que está num script.
    fn place(&self, stack: &str) -> Option<(String, u32, u32)> {
        stack.lines().find_map(|l| {
            let (file, map) = self
                .maps
                .iter()
                .filter(|(f, _)| l.contains(&format!("{f}:")))
                .max_by_key(|(f, _)| f.len())?;
            let rest = l.rsplit_once(&format!("{file}:"))?.1;
            let mut n = rest
                .split(|c: char| !c.is_ascii_digit())
                .map_while(|x| x.parse::<u32>().ok());
            let (line, column) = (n.next()?, n.next().unwrap_or(1));
            if map.is_empty() {
                return Some((file.clone(), line, column));
            }
            // o trecho sem posição própria herda a da linha anterior
            let (_, tokens) = map.range(..=line.saturating_sub(1)).next_back()?;
            let t = tokens
                .iter()
                .rev()
                .find(|t| t.0 < column)
                .or(tokens.first())?;
            Some((file.clone(), t.1, t.2))
        })
    }

    fn located(&self, kind: ErrorKind, message: String, stack: &str) -> ScriptError {
        let (file, line, column) = self.place(stack).unwrap_or_default();
        ScriptError {
            kind,
            file,
            line,
            column,
            message,
        }
    }

    /// A exceção pendente, com o lugar no `.ts`.
    fn pending(&self, ctx: &Ctx, e: &rquickjs::Error) -> ScriptError {
        if !e.is_exception() {
            return error(ErrorKind::Script, e.to_string());
        }
        let (message, stack) = thrown(ctx, ctx.catch());
        if self.clock.expired() {
            return self.located(ErrorKind::Timeout, TIMEOUT.into(), &stack);
        }
        self.located(ErrorKind::Script, message, &stack)
    }

    pub fn load(
        sources: &Sources,
        types: &Json,
        host: SyncHost,
        limits: Limits,
    ) -> Result<Self, Vec<ScriptError>> {
        let (mut codes, mut maps, mut errors) = (BTreeMap::new(), BTreeMap::new(), Vec::new());
        for (file, text) in sources {
            match convert(file, text) {
                Ok((code, map)) => {
                    codes.insert(file.clone(), code);
                    maps.insert(file.clone(), map);
                }
                Err(e) => errors.extend(e),
            }
        }
        if !errors.is_empty() {
            return Err(errors);
        }
        let one = |e: rquickjs::Error| vec![error(ErrorKind::Script, e.to_string())];
        let runtime = Runtime::new().map_err(one)?;
        runtime.set_memory_limit(limits.memory);
        runtime.set_max_stack_size(STACK);
        let codes = Arc::new(codes);
        runtime.set_loader(Files(codes.clone()), Files(codes.clone()));
        let clock = Arc::new(Clock::new());
        let c = clock.clone();
        runtime.set_interrupt_handler(Some(Box::new(move || c.check())));
        let floating: Arc<Mutex<Vec<Floating>>> = Arc::default();
        let f = floating.clone();
        runtime.set_host_promise_rejection_tracker(Some(Box::new(
            move |ctx, promise, reason, handled| {
                // SAFETY: só o endereço, como identidade; a promessa não é acessada por ele.
                let id = unsafe { rquickjs::qjs::JS_VALUE_GET_PTR(promise.as_raw()) } as usize;
                if handled {
                    f.lock().retain(|x| x.promise != id);
                    return;
                }
                let (message, stack) = thrown(&ctx, reason);
                if message != CANCELLED {
                    f.lock().push(Floating {
                        promise: id,
                        message,
                        stack,
                    });
                }
            },
        )));
        let context = Context::full(&runtime).map_err(one)?;
        let mut me = Self {
            api: None,
            components: Vec::new(),
            maps,
            raw: Arc::default(),
            floating,
            clock,
            limits,
            broken: false,
            context: context.clone(),
            runtime,
        };
        let (api, components) = context.with(|ctx| {
            me.clock.begin(limits.load);
            let api = me
                .prepare(&ctx, types, host)
                .map_err(|e| vec![me.pending(&ctx, &e)])?;
            let (mut components, mut errors) = (Vec::new(), Vec::new());
            for file in codes.keys() {
                me.clock.begin(limits.load);
                match open(&ctx, &api, file) {
                    Ok(c) => components.extend(c),
                    Err(e) => errors.push(me.pending(&ctx, &e)),
                }
            }
            if !errors.is_empty() {
                return Err(errors);
            }
            Ok((Saved(Persistent::save(&ctx, api)), components))
        })?;
        me.floating.lock().clear();
        me.api = Some(api);
        me.components = components;
        Ok(me)
    }

    fn prepare<'js>(
        &self,
        ctx: &Ctx<'js>,
        types: &Json,
        host: SyncHost,
    ) -> rquickjs::Result<Object<'js>> {
        let raw = self.raw.clone();
        let emit = Function::new(
            ctx.clone(),
            move |kind: String, task: f64, call: f64, a: String, b: String| {
                let task = task as u64;
                raw.lock().push(match kind.as_str() {
                    "call" => Raw::Call {
                        task,
                        call: call as u64,
                        name: a,
                        args: b,
                    },
                    "done" => Raw::Done { task, json: b },
                    "cancelled" => Raw::Cancelled { task },
                    _ => Raw::Failed {
                        task,
                        message: a,
                        stack: b,
                    },
                });
            },
        )?;
        let clock = self.clock.clone();
        let sync = Function::new(
            ctx.clone(),
            move |ctx: Ctx<'js>, name: String, args: String| {
                let args = serde_json::from_str(&args).unwrap_or_default();
                let t = Instant::now();
                let r = host(&name, args);
                clock.discount(t.elapsed());
                r.map(|v| v.to_string())
                    .map_err(|m| Exception::throw_message(&ctx, &m))
            },
        )?;
        let build: Function = ctx.eval(include_str!("preamble.js"))?;
        build.call((emit, sync, CANCELLED, types.to_string()))
    }

    /// Roda um trecho em nome de `task` e junta o que aconteceu.
    fn slice<R>(
        &mut self,
        task: u64,
        name: &str,
        args: impl for<'js> IntoArgs<'js>,
    ) -> (Option<R>, Vec<Event>)
    where
        R: for<'js> FromJs<'js>,
    {
        let Some(api) = self.api.clone().filter(|_| !self.broken) else {
            let e = error(
                ErrorKind::Script,
                "o motor parou depois de um laço infinito; salve o script para recarregar",
            );
            return (None, vec![Event::Failed { task, error: e }]);
        };
        self.clock.begin(self.limits.slice);
        let mut broken = false;
        let (result, stopped) = self.context.clone().with(|ctx| {
            let mut stopped = None;
            let api = match api.0.restore(&ctx) {
                Ok(a) => a,
                Err(e) => return (None, Some(self.pending(&ctx, &e))),
            };
            let result = match api
                .get::<_, Function>(name)
                .and_then(|f| f.call::<_, R>(args))
            {
                Ok(r) => Some(r),
                Err(e) => {
                    stopped = Some(self.pending(&ctx, &e));
                    None
                }
            };
            // continuações dos `await`
            let mut interrupted = 0;
            while let Err(e) = ctx.drain_jobs() {
                let (message, stack) = e
                    .into_value(&ctx)
                    .map_or_else(|e| (e.to_string(), String::new()), |v| thrown(&ctx, v));
                let expired = self.clock.expired();
                let (kind, message) = match expired {
                    true => (ErrorKind::Timeout, TIMEOUT.into()),
                    false => (ErrorKind::Script, message),
                };
                stopped.get_or_insert_with(|| self.located(kind, message, &stack));
                interrupted += 1;
                if interrupted > MAX_INTERRUPTED {
                    broken = true;
                    break;
                }
            }
            if self.clock.expired() && stopped.is_none() {
                stopped = Some(error(ErrorKind::Timeout, TIMEOUT));
            }
            if stopped.is_some() {
                self.clock.begin(self.limits.slice);
                let _ = api
                    .get::<_, Function>("drop")
                    .and_then(|f| f.call::<_, bool>((task as f64,)));
            }
            (result, stopped)
        });
        self.broken = broken;
        let mut events = Vec::new();
        for r in std::mem::take(&mut *self.raw.lock()) {
            events.push(match r {
                Raw::Call { task: t, .. } | Raw::Done { task: t, .. }
                    if stopped.is_some() && t == task =>
                {
                    continue;
                }
                Raw::Call {
                    task,
                    call,
                    name,
                    args,
                } => Event::Call {
                    task,
                    call,
                    name,
                    args: serde_json::from_str(&args).unwrap_or_default(),
                },
                Raw::Done { task, json } => Event::Done {
                    task,
                    result: serde_json::from_str(&json).unwrap_or_default(),
                },
                Raw::Failed {
                    task,
                    message,
                    stack,
                } => Event::Failed {
                    task,
                    error: self.located(ErrorKind::Script, message, &stack),
                },
                Raw::Cancelled { task } => Event::Failed {
                    task,
                    error: error(ErrorKind::Cancelled, CANCELLED),
                },
            });
        }
        let floating = std::mem::take(&mut *self.floating.lock());
        match stopped {
            Some(error) => {
                events.retain(|e| !matches!(e, Event::Failed { task: t, .. } if *t == task));
                events.push(Event::Failed { task, error });
            }
            None => events.extend(floating.into_iter().map(|f| Event::Unhandled {
                task,
                error: self.located(ErrorKind::Script, f.message, &f.stack),
            })),
        }
        (result, events)
    }
}

fn open<'js>(ctx: &Ctx<'js>, api: &Object<'js>, file: &str) -> rquickjs::Result<Option<Component>> {
    let module: Object = Module::import(ctx, file)?.finish()?;
    let found: Option<String> = api.get::<_, Function>("open")?.call((module,))?;
    let Some(found) = found else { return Ok(None) };
    let mut j: Json = serde_json::from_str(&found).unwrap_or_default();
    let functions = serde_json::from_value(j["functions"].take()).unwrap_or_default();
    Ok(Some(Component {
        file: file.into(),
        functions,
        fields: j["fields"].take(),
    }))
}

impl Engine for JsEngine {
    fn components(&self) -> &[Component] {
        &self.components
    }

    fn start(&mut self, task: u64, component: usize, function: &str, args: &[Json]) -> Vec<Event> {
        let args = Json::from(args).to_string();
        self.slice::<()>(
            task,
            "start",
            (task as f64, component as f64, function.to_string(), args),
        )
        .1
    }

    fn resume(&mut self, call: u64, result: Result<Json, String>) -> Vec<Event> {
        let api = self.api.clone();
        let task = self.context.with(|ctx| {
            let f: Function = api?.0.restore(&ctx).ok()?.get("taskOf").ok()?;
            f.call::<_, f64>((call as f64,)).ok()
        });
        let Some(task) = task.filter(|t| *t >= 0.0) else {
            return Vec::new();
        };
        let (ok, value) = match result {
            Ok(v) => (true, v.to_string()),
            Err(m) => (false, m),
        };
        self.slice::<f64>(task as u64, "settle", (call as f64, ok, value))
            .1
    }

    fn cancel(&mut self, task: u64) -> Vec<Event> {
        let (_, mut events) = self.slice::<()>(task, "cancel", (task as f64,));
        // o script engoliu o cancelamento e continua esperando algo que não vem
        let (pending, _) = self.slice::<bool>(task, "drop", (task as f64,));
        if pending == Some(true) {
            events.push(Event::Failed {
                task,
                error: error(ErrorKind::Cancelled, CANCELLED),
            });
        }
        events
    }

    fn memory(&self) -> usize {
        self.runtime.memory_usage().malloc_size.max(0) as usize
    }
}
