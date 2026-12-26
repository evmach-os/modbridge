// Preâmbulo dos scripts JavaScript: contexto, tarefas e chamadas. Recebe as funções internas e devolve as do motor.
(emit, sync, CANCELLED, typesJson) => {
  const { stringify, parse } = JSON;
  const components = [];
  const tasks = new Map();
  const calls = new Map();
  let nextCall = 1;

  class Cancelled extends Error {
    constructor() {
      super(CANCELLED);
      this.name = "Cancelled";
    }
  }

  const text = (v) => (typeof v === "string" ? v : v instanceof Error ? String(v) : stringify(v) ?? String(v));
  const logger = (h) => {
    const level = (l) => (...v) => {
      sync("log", stringify({ h, level: l, message: v.map(text).join(" ") }));
    };
    return Object.freeze({ debug: level("debug"), info: level("info"), warn: level("warn"), error: level("error") });
  };
  const general = logger();
  globalThis.console = Object.freeze({ ...general, log: general.info });

  // Objetos do host: cada tipo vira uma classe; o objeto guarda o número e a tarefa em nome de quem chama.
  const H = Symbol("h");
  const T = Symbol("t");
  const classes = new Map();
  let released = [];
  const functions = new Map();
  let nextFunction = 1;
  let starts = 0;
  const registry = new FinalizationRegistry((h) => released.push(h));
  // `release` devolve ao host os objetos soltos e recebe de volta as funções que ele não usa mais.
  const flush = () => {
    if (released.length === 0 && ++starts % 256 !== 0) return;
    const h = released;
    released = [];
    for (const id of parse(sync("release", stringify({ h }))) ?? []) functions.delete(id);
  };
  const reference = (t, f) => {
    functions.set(nextFunction, f);
    return { $f: nextFunction++, $c: t.bound[H] };
  };
  // Funções dentro dos argumentos viram referências.
  const encode = (t) => (_, v) => (typeof v === "function" ? reference(t, v) : typeof v === "bigint" ? String(v) : v);
  const revive = (t, v) => {
    if (v === null || typeof v !== "object") return v;
    const proto = classes.get(v.$t);
    if (proto) {
      const o = Object.create(proto, { [H]: { value: v.$h }, [T]: { value: t } });
      registry.register(o, v.$h);
      return o;
    }
    for (const k of Object.keys(v)) v[k] = revive(t, v[k]);
    return v;
  };
  const result = (t, r) => (r.o ? revive(t, r.v) : r.v);
  const now = (t, name, args) => result(t, parse(sync(name, stringify(args, encode(t)))) ?? {});
  for (const [name, d] of Object.entries(parse(typesJson) ?? {})) {
    const proto = { toJSON() { return { $h: this[H] }; } };
    for (const [m, waits] of Object.entries(d.methods)) {
      proto[m] = waits
        ? function (...a) { return call(this[T], "invoke", { h: this[H], m, a }, true); }
        : function (...a) { return now(this[T], "invoke", { h: this[H], m, a }); };
    }
    for (const p of d.properties) {
      Object.defineProperty(proto, p, { get() { return now(this[T], "get", { h: this[H], p }); } });
    }
    classes.set(name, Object.freeze(proto));
  }

  // Só para ler melhor (e para o editor): `export default event("tipo", async (ctx, e) => { ... })`.
  globalThis.component = (c) => c;
  globalThis.event = (event, handle) => ({ event, handle });
  globalThis.action = (action, run, options) => ({ ...options, action, run });
  // Entre duas entidades ou posições; sem uma delas, infinito.
  globalThis.distance = (a, b) => {
    [a, b] = [a?.position ?? a, b?.position ?? b];
    return a?.x === undefined || b?.x === undefined ? Infinity : Math.hypot(a.x - b.x, a.y - b.y, a.z - b.z);
  };

  // `site` guarda o lugar da chamada: o erro volta depois do await, quando a pilha do script já se foi.
  const call = (t, name, args, bound) => {
    if (t.cancelled) return Promise.reject(new Cancelled());
    const json = stringify(args ?? null, encode(t));
    const site = new Error().stack;
    return new Promise((resolve, reject) => {
      const id = nextCall++;
      calls.set(id, { t, resolve, reject, site, bound });
      emit("call", t.id, id, name, json);
    });
  };

  const context = (t, value) => {
    const bound = value === null || value === undefined ? {} : revive(t, value);
    t.bound = bound; // as funções entregues ao host rodam em nome deste contexto
    return Object.create(bound, {
      [H]: { value: bound[H] },
      [T]: { value: t },
      cancelled: { get: () => t.cancelled },
      log: { value: logger(bound[H]) },
      call: { value: (name, args) => call(t, name, args) },
      sleep: { value: (ms) => call(t, "sleep", { ms }) },
      // Deixa a função rodando por conta própria; erro nela vai para o log.
      fire: {
        value: (f) => {
          if (typeof f !== "function") throw new TypeError("ctx.fire precisa de uma função");
          now(t, "fire", { h: bound[H], f: reference(t, f).$f });
        },
      },
    });
  };

  const fail = (t, e) => {
    if (!tasks.delete(t.id)) return;
    if (t.cancelled || e instanceof Cancelled) emit("cancelled", t.id, 0, CANCELLED, "");
    else if (e instanceof Error) emit("failed", t.id, 0, e.message || e.name, e.stack ?? "");
    else emit("failed", t.id, 0, text(e), "");
  };

  return {
    open(module) {
      const c = module.default;
      if (c === null || typeof c !== "object") return null;
      const functions = Object.keys(c).filter((k) => typeof c[k] === "function").sort();
      if (functions.length === 0) return null;
      components.push(c);
      return stringify({ functions, fields: c });
    },
    start(id, component, name, args) {
      const t = { id, cancelled: false };
      tasks.set(id, t);
      flush();
      const [value, ...raw] = parse(args);
      const rest = raw.map((v) => revive(t, v));
      let run;
      // "$fn"/"$once": função que o script entregou ao host (o primeiro argumento é o número dela)
      if (name === "$fn" || name === "$once") {
        const id = rest.shift();
        run = functions.get(id);
        if (name === "$once") functions.delete(id);
      } else {
        const c = components[component];
        run = (...a) => c[name](...a);
      }
      (async () => stringify((await run(context(t, value), ...rest)) ?? null) ?? "null")().then(
        (json) => {
          if (t.cancelled) fail(t);
          else if (tasks.delete(id)) emit("done", id, 0, "", json);
        },
        (e) => fail(t, e),
      );
    },
    settle(id, ok, value) {
      const c = calls.get(id);
      if (!c) return -1;
      calls.delete(id);
      if (ok) c.resolve(c.bound ? result(c.t, parse(value)) : parse(value));
      else {
        const e = new Error(value);
        e.stack = c.site;
        c.reject(e);
      }
      return c.t.id;
    },
    cancel(id) {
      const t = tasks.get(id);
      if (t) t.cancelled = true;
      for (const [n, c] of [...calls]) {
        if (c.t.id !== id) continue;
        c.t.cancelled = true;
        calls.delete(n);
        c.reject(new Cancelled());
      }
    },
    // Esquece a tarefa; devolve se ela ainda não tinha terminado.
    drop(id) {
      for (const [n, c] of [...calls]) if (c.t.id === id) calls.delete(n);
      return tasks.delete(id);
    },
    taskOf: (id) => calls.get(id)?.t.id ?? -1,
  };
}
