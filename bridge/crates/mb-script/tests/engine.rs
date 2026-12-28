//! As mesmas regras em Lua, JavaScript e TypeScript, sem host nenhum.

use mb_script::{Engine, ErrorKind, Event, Json, Language, Limits, ScriptError, Sources, load};
use parking_lot::Mutex;
use serde_json::json;
use std::sync::Arc;
use std::time::Duration;

type Log = Arc<Mutex<Vec<String>>>;

fn limits() -> Limits {
    Limits {
        slice: Duration::from_millis(60),
        memory: 32 << 20,
        ..Limits::default()
    }
}

fn try_open(files: &[(&str, &str)]) -> Result<(Box<dyn Engine>, Log), Vec<ScriptError>> {
    let language = if files[0].0.ends_with(".lua") {
        Language::Lua
    } else {
        Language::JavaScript
    };
    let sources: Sources = files
        .iter()
        .map(|(a, t)| (a.to_string(), t.to_string()))
        .collect();
    let log = Log::default();
    let l = log.clone();
    let host = Arc::new(move |name: &str, args: Json| match name {
        "log" => {
            l.lock()
                .push(args["message"].as_str().unwrap_or_default().to_string());
            Ok(Json::Null)
        }
        "get" => Ok(match args["p"].as_str() {
            Some("player") => json!({ "v": { "$h": 2, "$t": "Player" }, "o": true }),
            _ => json!({ "v": 7 }),
        }),
        "invoke" => match args["m"].as_str() {
            Some("sum") => {
                Ok(json!({ "v": args["a"][0].as_i64().unwrap() + args["a"][2].as_i64().unwrap() }))
            }
            _ => Err("não pode".into()),
        },
        "release" => Ok(Json::Null),
        _ => Err(format!("função desconhecida: {name}")),
    });
    let types = json!({
        "Ctx": { "methods": {}, "properties": ["player"] },
        "Player": { "methods": { "walk": true, "sum": false, "bad": false }, "properties": ["health"] },
    });
    Ok((load(language, &sources, &types, host, limits())?, log))
}

fn open(files: &[(&str, &str)]) -> (Box<dyn Engine>, Log) {
    try_open(files).unwrap_or_else(|e| panic!("{e:?}"))
}

fn call(e: &[Event]) -> u64 {
    match e {
        [Event::Call { call, .. }] => *call,
        e => panic!("esperava uma chamada: {e:?}"),
    }
}

fn failed(e: &[Event]) -> &ScriptError {
    match e {
        [Event::Failed { error, .. }] => error,
        e => panic!("esperava uma falha: {e:?}"),
    }
}

/// Roda o mesmo teste nas duas linguagens.
fn both(lua: &str, ts: &str, test: impl Fn(Box<dyn Engine>, Log)) {
    for file in [("Acoes/a.lua", lua), ("Acoes/a.ts", ts)] {
        eprintln!("== {}", file.0);
        let (engine, log) = open(&[file]);
        test(engine, log);
    }
}

#[test]
fn pauses_and_continues_without_stopping_the_others() {
    both(
        r#"return { name = "ir", run = function(ctx, a)
  local p = ctx.call("player.position", { id = a.id })
  ctx.log.info("x", p.x)
  ctx.sleep(10)
  return p.x + 1
end }"#,
        r#"interface A { id: string }
export default { name: "ir", async run(ctx: any, a: A): Promise<number> {
  const p: { x: number } = await ctx.call("player.position", { id: a.id });
  ctx.log.info("x", p.x);
  await ctx.sleep(10);
  return p.x + 1;
} };"#,
        |mut e, log| {
            assert_eq!(e.components()[0].fields, json!({ "name": "ir" }));
            assert_eq!(e.components()[0].functions, ["run"]);
            let one = e.start(1, 0, "run", &[Json::Null, json!({ "id": "a" })]);
            assert_eq!(
                one,
                [Event::Call {
                    task: 1,
                    call: call(&one),
                    name: "player.position".into(),
                    args: json!({ "id": "a" })
                }]
            );
            let two = e.start(2, 0, "run", &[Json::Null, json!({ "id": "b" })]);
            // a segunda responde antes da primeira
            let two = e.resume(call(&two), Ok(json!({ "x": 20 })));
            let one = e.resume(call(&one), Ok(json!({ "x": 10 })));
            assert_eq!(*log.lock(), ["x 20", "x 10"]);
            assert_eq!(
                e.resume(call(&one), Ok(Json::Null)),
                [Event::Done {
                    task: 1,
                    result: json!(11)
                }]
            );
            assert_eq!(
                e.resume(call(&two), Ok(Json::Null)),
                [Event::Done {
                    task: 2,
                    result: json!(21)
                }]
            );
        },
    );
}

#[test]
fn error_after_waiting_has_file_and_line() {
    both(
        "return { run = function(ctx)\n  ctx.sleep(1)\n  local a = nil\n  return a.x\nend }",
        "export default { async run(ctx: any) {\n  await ctx.sleep(1);\n  const a: any = null;\n  return a.x;\n} };",
        |mut e, _| {
            let c = call(&e.start(1, 0, "run", &[]));
            let ev = e.resume(c, Ok(Json::Null));
            let error = failed(&ev);
            assert_eq!(
                (error.kind, error.line),
                (ErrorKind::Script, 4),
                "{error:?}"
            );
            assert!(error.file.starts_with("Acoes/a."), "{error:?}");
        },
    );
}

#[test]
fn error_from_the_game_points_to_the_call_and_can_be_caught() {
    both(
        "return { run = function(ctx)\n  local ok = pcall(ctx.call, 'a')\n  ctx.log.info(ok)\n  ctx.call('b')\nend }",
        "export default { async run(ctx: any) {\n  try { await ctx.call('a'); } catch { ctx.log.info(false); }\n\n  await ctx.call('b');\n} };",
        |mut e, log| {
            let c = call(&e.start(1, 0, "run", &[]));
            let c = call(&e.resume(c, Err("sem sessão".into())));
            assert_eq!(*log.lock(), ["false"]);
            let ev = e.resume(c, Err("sem sessão".into()));
            assert_eq!(
                (failed(&ev).line, failed(&ev).message.as_str()),
                (4, "sem sessão"),
                "{ev:?}"
            );
        },
    );
}

#[test]
fn cancel_ends_the_wait_even_if_the_script_swallows_it() {
    both(
        "return { run = function(ctx) while true do pcall(ctx.sleep, 5) end end }",
        "export default { async run(ctx: any) { while (true) { try { await ctx.sleep(5); } catch { if (ctx.cancelled) await new Promise(() => {}); } } } };",
        |mut e, _| {
            let c = call(&e.start(1, 0, "run", &[]));
            assert_eq!(failed(&e.cancel(1)).kind, ErrorKind::Cancelled);
            assert!(e.resume(c, Ok(Json::Null)).is_empty());
            assert!(matches!(
                e.start(2, 0, "run", &[])[..],
                [Event::Call { task: 2, .. }]
            ));
        },
    );
}

#[test]
fn endless_loop_is_stopped_before_and_after_waiting() {
    both(
        "return { a = function() while true do end end, b = function(ctx) ctx.sleep(1) while true do pcall(function() while true do end end) end end, c = function() return 1 end }",
        "export default { a() { while (true) {} }, async b(ctx: any) { await ctx.sleep(1); while (true) { try { while (true) {} } catch {} } }, c: () => 1 };",
        |mut e, _| {
            let ev = e.start(1, 0, "a", &[]);
            assert_eq!(
                (failed(&ev).kind, failed(&ev).line),
                (ErrorKind::Timeout, 1)
            );
            let c = call(&e.start(2, 0, "b", &[]));
            assert_eq!(
                failed(&e.resume(c, Ok(Json::Null))).kind,
                ErrorKind::Timeout
            );
            assert_eq!(
                e.start(3, 0, "c", &[]),
                [Event::Done {
                    task: 3,
                    result: json!(1)
                }]
            );
        },
    );
}

#[test]
fn endless_microtasks_are_stopped() {
    let (mut e, _) = open(&[(
        "a.ts",
        "export default { async a() { while (true) await null; }, b() { const f = () => { Promise.resolve().then(f); Promise.resolve().then(f); }; f(); }, c: () => 1 };",
    )]);
    assert_eq!(failed(&e.start(1, 0, "a", &[])).kind, ErrorKind::Timeout);
    assert_eq!(
        e.start(2, 0, "c", &[]),
        [Event::Done {
            task: 2,
            result: json!(1)
        }]
    );
    assert!(
        e.start(3, 0, "b", &[])
            .iter()
            .any(|e| matches!(e, Event::Failed { task: 3, .. }))
    );
}

#[test]
fn waiting_does_not_spend_the_time_limit() {
    both(
        "return { run = function(ctx) for i = 1, 3 do ctx.sleep(1) end return 'ok' end }",
        "export default { async run(ctx: any) { for (let i = 0; i < 3; i++) await ctx.sleep(1); return 'ok'; } };",
        |mut e, _| {
            let mut ev = e.start(1, 0, "run", &[]);
            for _ in 0..3 {
                std::thread::sleep(Duration::from_millis(70));
                ev = e.resume(call(&ev), Ok(Json::Null));
            }
            assert_eq!(
                ev,
                [Event::Done {
                    task: 1,
                    result: json!("ok")
                }]
            );
        },
    );
}

#[test]
fn memory_and_recursion_have_limits() {
    both(
        "return { a = function() local t = {} while true do t[#t + 1] = ('x'):rep(1e6) .. #t end end, b = function() local function f(n) return 1 + f(n) end return f(1) end, c = function() return 1 end }",
        "export default { a() { const t: string[] = []; while (true) t.push('x'.repeat(1e6) + t.length + 'y'); }, b() { const f = (n: number): number => 1 + f(n); return f(1); }, c: () => 1 };",
        |mut e, _| {
            failed(&e.start(1, 0, "a", &[]));
            failed(&e.start(2, 0, "b", &[]));
            assert_eq!(
                e.start(3, 0, "c", &[]),
                [Event::Done {
                    task: 3,
                    result: json!(1)
                }]
            );
        },
    );
}

#[test]
fn no_way_out_of_the_sandbox() {
    both(
        "return { run = function() local t = {} for _, n in ipairs{'io','os','package','debug','load','loadfile','dofile','collectgarbage'} do if _G[n] ~= nil then t[#t+1] = n end end if string.dump then t[#t+1] = 'dump' end return #t end }",
        "export default { run: () => ['require', 'process', 'std', 'os', 'fetch', 'setTimeout', 'Deno', '__api'].filter((n) => n in globalThis).length };",
        |mut e, _| {
            assert_eq!(
                e.start(1, 0, "run", &[]),
                [Event::Done {
                    task: 1,
                    result: json!(0)
                }]
            )
        },
    );
    assert!(try_open(&[("a.lua", "require('../fora')")]).is_err());
    assert!(try_open(&[("a.ts", "import '../../fora'; export default { a() {} };")]).is_err());
}

#[test]
fn forgotten_await_shows_the_error() {
    let (mut e, _) = open(&[(
        "a.ts",
        "export default { async run() {\n  (async () => {\n    throw new Error('sumiu');\n  })();\n} };",
    )]);
    let ev = e.start(1, 0, "run", &[]);
    let error = ev.iter().find_map(|e| match e {
        Event::Unhandled { error, .. } => Some(error),
        _ => None,
    });
    assert_eq!(
        error.map(|e| (e.line, e.message.as_str())),
        Some((3, "sumiu")),
        "{ev:?}"
    );
}

#[test]
fn parallel_calls_and_modules() {
    let (mut e, _) = open(&[
        (
            "Acoes/a.ts",
            "import { soma } from '../util';\nexport default { async run(ctx: any) { const [a, b] = await Promise.all([ctx.call('a'), ctx.call('b')]); return soma(a, b); } };",
        ),
        (
            "util.ts",
            "export enum Tipo { A, B }\nexport const soma = (a: number, b: number) => a + b + Tipo.B;",
        ),
    ]);
    let ev = e.start(1, 0, "run", &[]);
    let [Event::Call { call: a, .. }, Event::Call { call: b, .. }] = ev[..] else {
        panic!("{ev:?}")
    };
    assert!(e.resume(b, Ok(json!(2))).is_empty());
    assert_eq!(
        e.resume(a, Ok(json!(1))),
        [Event::Done {
            task: 1,
            result: json!(4)
        }]
    );
}

#[test]
fn lua_coroutines_of_the_script_can_wait() {
    let (mut e, _) = open(&[
        (
            "a.lua",
            "local u = require('util')\nreturn { run = function(ctx) local f = coroutine.wrap(function() local v = ctx.call('a') coroutine.yield(v) return u.dobro(v) end) return f() + f() end }",
        ),
        (
            "util.lua",
            "return { dobro = function(v) return v * 2 end }",
        ),
    ]);
    let i = e
        .components()
        .iter()
        .position(|c| c.file == "a.lua")
        .unwrap();
    let c = call(&e.start(1, i, "run", &[]));
    assert_eq!(
        e.resume(c, Ok(json!(5))),
        [Event::Done {
            task: 1,
            result: json!(15)
        }]
    );
}

#[test]
fn load_errors_have_the_place() {
    for (file, text) in [
        ("a.lua", "local x = 1\nlocal y = = 2"),
        ("a.ts", "const x: number = 1;\nconst y = = 2;"),
        ("a.js", "const x = 1;\nconst y = = 2;"),
    ] {
        let e = try_open(&[(file, text)]).err().expect("deveria falhar");
        assert_eq!((e[0].file.as_str(), e[0].line), (file, 2), "{e:?}");
    }
}

#[test]
fn host_objects_have_properties_and_functions() {
    both(
        "return { run = function(ctx)\n  local p = ctx.player\n  ctx.log.info(p.health, p.sum(1, nil, 2), p:sum(3, nil, 4), pcall(p.bad))\n  local r = p.walk({ x = 1 })\n  ctx.log.info(r.target.health, r.n)\n  p.bad()\nend }",
        "export default { async run(ctx: any) {\n  const p = ctx.player;\n  let bad = true; try { p.bad(); } catch { bad = false; } ctx.log.info(p.health, p.sum(1, null, 2), p.sum(3, null, 4), bad);\n  const r = await p.walk({ x: 1 });\n  ctx.log.info(r.target.health, r.n);\n  p.bad();\n} };",
        |mut e, log| {
            let ev = e.start(1, 0, "run", &[json!({ "$h": 1, "$t": "Ctx" })]);
            let [
                Event::Call {
                    call, name, args, ..
                },
            ] = &ev[..]
            else {
                panic!("{ev:?}")
            };
            assert_eq!(
                (name.as_str(), args),
                ("invoke", &json!({ "h": 2, "m": "walk", "a": [{ "x": 1 }] }))
            );
            let ev = e.resume(
                *call,
                Ok(json!({ "v": { "target": { "$h": 3, "$t": "Player" }, "n": 5 }, "o": true })),
            );
            assert_eq!(
                (failed(&ev).line, failed(&ev).message.as_str()),
                (6, "não pode")
            );
            assert!(log.lock()[0].starts_with("7 3 7 false"), "{log:?}");
            assert_eq!(log.lock()[1], "7 5");
        },
    );
}
