//! API em C (`include/mb_script.h`). Nenhum pânico atravessa: vira erro no JSON devolvido.

use crate::{Engine, ErrorKind, Event, Json, Language, Limits, ScriptError, Sources, load};
use parking_lot::Mutex;
use serde_json::json;
use std::ffi::c_void;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::Arc;
use std::time::Duration;

/// Versão do contrato em C.
const ABI: u32 = 1;

/// Motor visto de fora.
pub struct Handle(Mutex<Box<dyn Engine>>);

/// Resposta de uma função síncrona.
pub struct Reply(Result<Json, String>);

/// Texto entregue a quem chamou; volta em `mb_script_free`.
#[repr(C)]
pub struct Text {
    data: *mut u8,
    len: usize,
    cap: usize,
}

type Sync = unsafe extern "C" fn(*mut c_void, *const u8, usize, *const u8, usize, *mut Reply);

struct User(*mut c_void);
// SAFETY: o cabeçalho pede um ponteiro que valha em qualquer thread até `mb_script_close`.
unsafe impl Send for User {}
unsafe impl std::marker::Sync for User {}

impl Text {
    fn new(s: String) -> Self {
        let mut v = std::mem::ManuallyDrop::new(s.into_bytes());
        Self {
            data: v.as_mut_ptr(),
            len: v.len(),
            cap: v.capacity(),
        }
    }
}

/// # Safety
/// `data` aponta para `len` bytes válidos, ou `len` é 0.
unsafe fn text<'a>(data: *const u8, len: usize) -> std::borrow::Cow<'a, str> {
    if data.is_null() || len == 0 {
        return "".into();
    }
    // SAFETY: garantido por quem chama.
    String::from_utf8_lossy(unsafe { std::slice::from_raw_parts(data, len) })
}

fn error_json(e: &ScriptError) -> Json {
    let kind = match e.kind {
        ErrorKind::Script => "script",
        ErrorKind::Timeout => "timeout",
        ErrorKind::Cancelled => "cancelled",
    };
    json!({ "kind": kind, "file": e.file, "line": e.line, "column": e.column, "message": e.message })
}

fn event_json(e: &Event) -> Json {
    match e {
        Event::Call {
            task,
            call,
            name,
            args,
        } => {
            json!({ "type": "call", "task": task, "call": call, "name": name, "args": args })
        }
        Event::Done { task, result } => json!({ "type": "done", "task": task, "result": result }),
        Event::Failed { task, error } => {
            json!({ "type": "failed", "task": task, "error": error_json(error) })
        }
        Event::Unhandled { task, error } => {
            json!({ "type": "unhandled", "task": task, "error": error_json(error) })
        }
    }
}

fn internal(message: &str) -> ScriptError {
    ScriptError {
        kind: ErrorKind::Script,
        file: String::new(),
        line: 0,
        column: 0,
        message: message.into(),
    }
}

/// Roda um trecho e devolve os eventos em JSON.
unsafe fn events(e: *mut Handle, task: u64, f: impl FnOnce(&mut dyn Engine) -> Vec<Event>) -> Text {
    let events = catch_unwind(AssertUnwindSafe(|| {
        // SAFETY: o motor veio de `mb_script_load` e ainda não foi fechado.
        f(unsafe { &*e }.0.lock().as_mut())
    }))
    .unwrap_or_else(|_| {
        vec![Event::Failed {
            task,
            error: internal("erro interno do motor de scripts"),
        }]
    });
    Text::new(Json::from(events.iter().map(event_json).collect::<Vec<_>>()).to_string())
}

fn open(request: &str, sync: Sync, user: User) -> Result<Box<dyn Engine>, Vec<ScriptError>> {
    let r: Json = serde_json::from_str(request).map_err(|e| vec![internal(&e.to_string())])?;
    let language = match r["language"].as_str() {
        Some("lua") => Language::Lua,
        Some("javascript") => Language::JavaScript,
        other => {
            return Err(vec![internal(&format!(
                "linguagem desconhecida: {other:?}"
            ))]);
        }
    };
    let sources: Sources =
        serde_json::from_value(r["files"].clone()).map_err(|e| vec![internal(&e.to_string())])?;
    let d = Limits::default();
    let ms = |name: &str, d: Duration| r["limits"][name].as_u64().map_or(d, Duration::from_millis);
    let limits = Limits {
        memory: r["limits"]["memory"]
            .as_u64()
            .map_or(d.memory, |m| m as usize),
        slice: ms("sliceMs", d.slice),
        load: ms("loadMs", d.load),
    };
    let user = Arc::new(user);
    let host = Arc::new(move |name: &str, args: Json| {
        let args = args.to_string();
        let mut reply = Reply(Err(format!("'{name}' não respondeu")));
        // SAFETY: os textos vivem durante a chamada, e `reply` é local.
        unsafe {
            sync(
                user.0,
                name.as_ptr(),
                name.len(),
                args.as_ptr(),
                args.len(),
                &mut reply,
            )
        };
        reply.0
    });
    load(language, &sources, &r["types"], host, limits)
}

/// Versão do contrato.
#[unsafe(no_mangle)]
pub extern "C" fn mb_script_abi() -> u32 {
    ABI
}

/// # Safety
/// Veja `include/mb_script.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_script_load(
    request: *const u8,
    len: usize,
    sync: Sync,
    user: *mut c_void,
    out: *mut Text,
) -> *mut Handle {
    let user = User(user);
    // SAFETY: `request` e `out` são válidos, pelo contrato.
    let request = unsafe { text(request, len) };
    let r = catch_unwind(AssertUnwindSafe(|| open(&request, sync, user)))
        .unwrap_or_else(|_| Err(vec![internal("erro interno do motor de scripts")]));
    let (handle, json) = match r {
        Ok(e) => {
            let c: Vec<Json> = e
                .components()
                .iter()
                .map(|c| json!({ "file": c.file, "functions": c.functions, "fields": c.fields }))
                .collect();
            (
                Box::into_raw(Box::new(Handle(Mutex::new(e)))),
                json!({ "components": c }),
            )
        }
        Err(e) => (
            std::ptr::null_mut(),
            json!({ "errors": e.iter().map(error_json).collect::<Vec<_>>() }),
        ),
    };
    // SAFETY: idem.
    unsafe { out.write(Text::new(json.to_string())) };
    handle
}

/// # Safety
/// Veja `include/mb_script.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_script_start(
    e: *mut Handle,
    task: u64,
    component: usize,
    function: *const u8,
    function_len: usize,
    args: *const u8,
    args_len: usize,
) -> Text {
    // SAFETY: textos e motor válidos, pelo contrato.
    unsafe {
        let function = text(function, function_len);
        let args: Vec<Json> = serde_json::from_str(&text(args, args_len)).unwrap_or_default();
        events(e, task, |e| e.start(task, component, &function, &args))
    }
}

/// # Safety
/// Veja `include/mb_script.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_script_resume(
    e: *mut Handle,
    call: u64,
    ok: i32,
    value: *const u8,
    len: usize,
) -> Text {
    // SAFETY: textos e motor válidos, pelo contrato.
    unsafe {
        let value = text(value, len);
        let result = match ok {
            0 => Err(value.into_owned()),
            _ => serde_json::from_str(&value).map_err(|e| e.to_string()),
        };
        events(e, 0, |e| e.resume(call, result))
    }
}

/// # Safety
/// Veja `include/mb_script.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_script_cancel(e: *mut Handle, task: u64) -> Text {
    // SAFETY: motor válido, pelo contrato.
    unsafe { events(e, task, |e| e.cancel(task)) }
}

/// # Safety
/// Veja `include/mb_script.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_script_memory(e: *mut Handle) -> usize {
    // SAFETY: motor válido, pelo contrato.
    catch_unwind(AssertUnwindSafe(|| unsafe { &*e }.0.lock().memory())).unwrap_or(0)
}

/// # Safety
/// Veja `include/mb_script.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_script_answer(
    reply: *mut Reply,
    ok: i32,
    value: *const u8,
    len: usize,
) {
    // SAFETY: `reply` vale durante a função síncrona, pelo contrato.
    unsafe {
        let value = text(value, len);
        (*reply).0 = match ok {
            0 => Err(value.into_owned()),
            _ => serde_json::from_str(&value).map_err(|e| e.to_string()),
        };
    }
}

/// # Safety
/// Veja `include/mb_script.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_script_free(t: Text) {
    if !t.data.is_null() {
        // SAFETY: os três campos saíram de `Text::new`.
        drop(unsafe { Vec::from_raw_parts(t.data, t.len, t.cap) });
    }
}

/// # Safety
/// Veja `include/mb_script.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_script_close(e: *mut Handle) {
    if !e.is_null() {
        // SAFETY: veio de `mb_script_load`, e ninguém o usa mais.
        let e = unsafe { Box::from_raw(e) };
        let _ = catch_unwind(AssertUnwindSafe(|| drop(e)));
    }
}
