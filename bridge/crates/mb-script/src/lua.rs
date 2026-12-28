//! Lua 5.4 (mlua). Sem `io`, `os`, `package` nem `debug`. Cada tarefa é uma corrotina: para o script, a espera é invisível.

use crate::clock::Clock;
use crate::{
    CANCELLED, Component, Engine, ErrorKind, Event, Json, Limits, ScriptError, Sources, SyncHost,
    TIMEOUT,
};
use mlua::serde::SerializeOptions;
use mlua::thread::ThreadStatus;
use mlua::{
    Function, HookTriggers, IntoLua, IntoLuaMulti, Lua, LuaOptions, LuaSerdeExt, MultiValue,
    StdLib, Table, Thread, Value, VmState,
};
use std::collections::HashMap;
use std::sync::Arc;
use std::time::Instant;

/// Instruções entre duas olhadas no relógio.
const INSTRUCTIONS: u32 = 10_000;
/// Prefixo dos blocos nas mensagens do Lua (`projeto/arquivo.lua:12:`).
const PREFIX: &str = "projeto/";

pub struct LuaEngine {
    components: Vec<Component>,
    /// Chamada → tarefa que a espera.
    calls: HashMap<u64, u64>,
    tasks: HashMap<u64, Thread>,
    next_call: u64,
    start: Function,
    close: Function,
    wait: Table,
    clock: Arc<Clock>,
    limits: Limits,
    lua: Lua,
}

fn options() -> SerializeOptions {
    SerializeOptions::new()
        .set_array_metatable(false)
        .serialize_none_to_null(false)
        .serialize_unit_to_null(false)
}

/// `projeto/a.lua:12: mensagem` → lugar e mensagem.
fn place(text: &str) -> Option<(String, u32, String)> {
    let rest = text.strip_prefix(PREFIX)?;
    let (file, rest) = rest.split_once(".lua:")?;
    let digits = rest
        .find(|c: char| !c.is_ascii_digit())
        .unwrap_or(rest.len());
    let line = rest[..digits].parse().ok()?;
    let message = rest[digits..]
        .trim_start_matches(':')
        .trim_start()
        .to_string();
    Some((format!("{file}.lua"), line, message))
}

fn describe(e: &mlua::Error, clock: &Clock) -> ScriptError {
    let text = e.to_string();
    let head = text.split("\nstack traceback:").next().unwrap_or_default();
    let mut head = head;
    for p in ["runtime error: ", "syntax error: "] {
        head = head.strip_prefix(p).unwrap_or(head);
    }
    let (file, line, message) = place(head).unwrap_or_else(|| {
        // sem lugar na mensagem: o primeiro quadro da pilha que está num script
        match text.lines().find_map(|l| place(l.trim())) {
            Some((f, l, _)) => (f, l, head.to_string()),
            None => (String::new(), 0, head.to_string()),
        }
    });
    let timeout = clock.expired();
    ScriptError {
        kind: if timeout {
            ErrorKind::Timeout
        } else {
            ErrorKind::Script
        },
        file,
        line,
        column: 0,
        message: if timeout { TIMEOUT.into() } else { message },
    }
}

fn prepare(
    sources: &Sources,
    types: &Json,
    host: SyncHost,
    clock: &Arc<Clock>,
    limits: Limits,
) -> mlua::Result<(Lua, Function, Function, Table)> {
    let lua = Lua::new_with(
        StdLib::COROUTINE | StdLib::TABLE | StdLib::STRING | StdLib::UTF8 | StdLib::MATH,
        LuaOptions::default(),
    )?;
    lua.set_memory_limit(limits.memory)?;
    let g = lua.globals();
    // carregar arquivo ou código pronto (bytecode) fugiria da caixa
    for name in ["load", "loadfile", "dofile", "collectgarbage"] {
        g.set(name, Value::Nil)?;
    }
    g.get::<Table>("string")?.set("dump", Value::Nil)?;
    let texts = lua.create_table()?;
    for (file, text) in sources {
        texts.set(file.as_str(), text.as_str())?;
    }
    let compile = lua.create_function(|lua, (file, text): (String, mlua::LuaString)| {
        lua.load(text.as_bytes().to_vec())
            .set_name(format!("@{PREFIX}{file}"))
            .set_mode(mlua::chunk::ChunkMode::Text)
            .into_function()
    })?;
    let c = clock.clone();
    let sync = lua.create_function(move |lua, (name, args): (String, Value)| {
        let args: Json = lua.from_value(args)?;
        let t = Instant::now();
        let r = host(&name, args);
        c.discount(t.elapsed());
        // par (deu certo?, valor): quem dá o lugar ao erro é o preâmbulo
        Ok(match r {
            Ok(v) => (true, lua.to_value_with(&v, options())?),
            Err(m) => (false, m.into_lua(lua)?),
        })
    })?;
    let c = clock.clone();
    let expired = lua.create_function(move |_, ()| Ok(c.expired()))?;
    let (open, start, wait) = lua
        .load(include_str!("preamble.lua"))
        .set_name("=modbridge")
        .call((
            texts,
            compile,
            sync,
            expired,
            lua.to_value_with(types, options())?,
            lua.null(),
        ))?;
    let c = clock.clone();
    lua.set_global_hook(
        HookTriggers::new().every_nth_instruction(INSTRUCTIONS),
        move |_, d| {
            if !c.check() {
                return Ok(VmState::Continue);
            }
            // o Lua não põe o lugar em erro vindo daqui
            let place = match (d.source().short_src, d.current_line()) {
                (Some(s), Some(l)) => format!("{s}:{l}: "),
                _ => String::new(),
            };
            Err(mlua::Error::runtime(format!("{place}{TIMEOUT}")))
        },
    )?;
    Ok((lua, open, start, wait))
}

impl LuaEngine {
    pub fn load(
        sources: &Sources,
        types: &Json,
        host: SyncHost,
        limits: Limits,
    ) -> Result<Self, Vec<ScriptError>> {
        let clock = Arc::new(Clock::new());
        clock.begin(limits.load);
        let one = |e: mlua::Error| vec![describe(&e, &clock)];
        let close: Function;
        let (lua, open, start, wait) =
            prepare(sources, types, host, &clock, limits).map_err(one)?;
        close = lua
            .globals()
            .get::<Table>("coroutine")
            .and_then(|t| t.get("close"))
            .map_err(one)?;
        let (mut components, mut errors) = (Vec::new(), Vec::new());
        for file in sources.keys() {
            clock.begin(limits.load);
            let r = open
                .call::<(Option<Vec<String>>, Value)>(file.as_str())
                .and_then(|(functions, fields)| {
                    let Some(functions) = functions else {
                        return Ok(None);
                    };
                    let fields = lua.from_value(fields)?;
                    Ok(Some(Component {
                        file: file.clone(),
                        functions,
                        fields,
                    }))
                });
            match r {
                Ok(c) => components.extend(c),
                Err(e) => errors.push(describe(&e, &clock)),
            }
        }
        if !errors.is_empty() {
            return Err(errors);
        }
        Ok(Self {
            components,
            calls: HashMap::new(),
            tasks: HashMap::new(),
            next_call: 1,
            start,
            close,
            wait,
            clock,
            limits,
            lua,
        })
    }

    fn failed(&self, task: u64, e: &mlua::Error) -> Vec<Event> {
        vec![Event::Failed {
            task,
            error: describe(e, &self.clock),
        }]
    }

    fn run(&mut self, task: u64, thread: Thread, args: impl IntoLuaMulti) -> Vec<Event> {
        self.clock.begin(self.limits.slice);
        let r = match thread.resume::<MultiValue>(args) {
            Ok(r) => r,
            Err(e) => return self.failed(task, &e),
        };
        let mut r = r.into_iter();
        let first = r.next().unwrap_or(Value::Nil);
        if thread.status() != ThreadStatus::Resumable {
            return match self.lua.from_value(first) {
                Ok(result) => vec![Event::Done { task, result }],
                Err(e) => self.failed(task, &e),
            };
        }
        if first != Value::Table(self.wait.clone()) {
            let e = mlua::Error::runtime("coroutine.yield fora de uma corrotina do script");
            return self.failed(task, &e);
        }
        let name = r
            .next()
            .and_then(|v| v.to_string().ok())
            .unwrap_or_default();
        let args = match self.lua.from_value(r.next().unwrap_or(Value::Nil)) {
            Ok(a) => a,
            Err(e) => return self.failed(task, &e),
        };
        let call = self.next_call;
        self.next_call += 1;
        self.calls.insert(call, task);
        self.tasks.insert(task, thread);
        vec![Event::Call {
            task,
            call,
            name,
            args,
        }]
    }
}

impl Engine for LuaEngine {
    fn components(&self) -> &[Component] {
        &self.components
    }

    fn start(&mut self, task: u64, component: usize, function: &str, args: &[Json]) -> Vec<Event> {
        self.clock.begin(self.limits.slice);
        let ready = self
            .lua
            .to_value_with(args.first().unwrap_or(&Json::Null), options())
            .and_then(|ctx| {
                let t = self
                    .start
                    .call::<Thread>((task, component + 1, function, ctx))?;
                let args = args
                    .iter()
                    .skip(1)
                    .map(|a| self.lua.to_value_with(a, options()))
                    .collect::<mlua::Result<Vec<_>>>()?;
                Ok((t, MultiValue::from_vec(args)))
            });
        match ready {
            Ok((t, args)) => self.run(task, t, args),
            Err(e) => self.failed(task, &e),
        }
    }

    fn resume(&mut self, call: u64, result: Result<Json, String>) -> Vec<Event> {
        let Some(task) = self.calls.remove(&call) else {
            return Vec::new();
        };
        let Some(thread) = self.tasks.remove(&task) else {
            return Vec::new();
        };
        match result {
            Ok(v) => match self.lua.to_value_with(&v, options()) {
                Ok(v) => self.run(task, thread, (true, v)),
                Err(e) => self.failed(task, &e),
            },
            Err(m) => self.run(task, thread, (false, m)),
        }
    }

    fn cancel(&mut self, task: u64) -> Vec<Event> {
        let Some(thread) = self.tasks.remove(&task) else {
            return Vec::new();
        };
        self.calls.retain(|_, t| *t != task);
        self.clock.begin(self.limits.slice);
        // fecha as variáveis `<close>`; erro nelas não muda o resultado
        let _ = self.close.call::<MultiValue>(thread);
        let error = ScriptError {
            kind: ErrorKind::Cancelled,
            file: String::new(),
            line: 0,
            column: 0,
            message: CANCELLED.into(),
        };
        vec![Event::Failed { task, error }]
    }

    fn memory(&self) -> usize {
        self.lua.used_memory()
    }
}
