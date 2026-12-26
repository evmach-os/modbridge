-- Preâmbulo dos scripts Lua: módulos, contexto e corrotinas. Recebe os textos, o compilador, as
-- funções internas, os tipos do host e o nulo do JSON.
local texts, compile, sync, expired, types, NULL = ...
local loaded, components = {}, {}
local create, resume, yield, status = coroutine.create, coroutine.resume, coroutine.yield, coroutine.status
local pack, unpack, rawerror, rawpcall, rawxpcall = table.pack, table.unpack, error, pcall, xpcall
local WAIT = {} -- marca a pausa do motor, para não confundir com o yield do script

-- Corrotina → `ctx` da tarefa dela: as funções entregues ao host rodam em nome desse contexto.
local owners = setmetatable({}, { __mode = "k" })
local running = coroutine.running

-- Uma corrotina do próprio script também pode chamar o jogo: a pausa do motor atravessa e só a dela fica.
local function through(co, r)
  while r[1] and r[2] == WAIT do
    r = pack(resume(co, yield(unpack(r, 2, r.n))))
  end
  return r
end
function coroutine.resume(co, ...)
  local r = through(co, pack(resume(co, ...)))
  return unpack(r, 1, r.n)
end
function coroutine.create(f)
  local co = create(f)
  owners[co] = owners[running()]
  return co
end
function coroutine.wrap(f)
  local co = coroutine.create(f)
  return function(...)
    local r = through(co, pack(resume(co, ...)))
    if not r[1] then rawerror(r[2], 0) end
    return unpack(r, 2, r.n)
  end
end

-- Tempo esgotado não pode ser engolido por pcall.
local function guard(...)
  if expired() then rawerror((select(2, ...)), 0) end
  return ...
end
function pcall(...) return guard(rawpcall(...)) end
function xpcall(...) return guard(rawxpcall(...)) end

local function module(file)
  local m = loaded[file]
  if m == nil then
    loaded[file] = false -- ciclo de require devolve false em vez de não acabar
    m = compile(file, texts[file])()
    if m == nil then m = true end
    loaded[file] = m
  end
  return m
end

function require(name)
  local file = tostring(name):gsub("%.lua$", ""):gsub("%.", "/") .. ".lua"
  if texts[file] == nil then
    rawerror("o módulo '" .. tostring(name) .. "' não existe no projeto", 2)
  end
  return module(file)
end

-- `release` devolve ao host os objetos soltos e recebe de volta as funções que ele não usa mais.
local released, functions, nextFunction, starts = {}, {}, 1, 0
local function flush()
  starts = starts + 1
  if #released == 0 and starts % 256 ~= 0 then return end
  local r = released
  released = {}
  if #r == 0 then r = nil end
  local ok, unused = sync("release", { h = r })
  if ok and unused then
    for _, id in ipairs(unused) do functions[id] = nil end
  end
end

local function reference(f)
  local id = nextFunction
  nextFunction = id + 1
  functions[id] = f
  local owner = owners[running()]
  return { ["$f"] = id, ["$c"] = owner and rawget(owner, "$h") }
end
-- Funções dentro dos argumentos viram referências; a tabela do script não é mexida.
local function encode(v, depth)
  if type(v) == "function" then return reference(v) end
  if type(v) ~= "table" or depth > 32 or getmetatable(v) ~= nil then return v end
  local copy
  for k, x in next, v do
    local e = encode(x, depth + 1)
    if e ~= x then
      if not copy then
        copy = {}
        for k2, x2 in next, v do copy[k2] = x2 end
      end
      copy[k] = e
    end
  end
  return copy or v
end

local function text(...)
  local p = pack(...)
  for i = 1, p.n do p[i] = tostring(p[i]) end
  return table.concat(p, " ")
end
local function logger(h)
  local function level(l)
    return function(...) sync("log", { h = h, level = l, message = text(...) }) end
  end
  return { debug = level("debug"), info = level("info"), warn = level("warn"), error = level("error") }
end
local general = logger(nil)
function print(...) general.info(...) end

-- `level`: quantos quadros acima está o script, para o erro apontar a linha dele.
local function wait(level, name, args)
  local ok, v = yield(WAIT, name, args)
  if not ok then rawerror(v, level + 1) end
  return v
end
local function now(level, name, args)
  local ok, v = sync(name, args)
  if not ok then rawerror(v, level + 1) end
  return v
end

local metas = {}
local function revive(v)
  if type(v) ~= "table" then return v end
  local meta = metas[v["$t"]]
  if meta then return setmetatable({ ["$h"] = v["$h"] }, meta) end
  for k, x in pairs(v) do v[k] = revive(x) end
  return v
end
local function result(r)
  if r.o then return revive(r.v) end
  return r.v
end

-- Os argumentos, com os nulos do meio no lugar. Aceita `objeto:metodo()` e `objeto.metodo()`.
local function arguments(self, ...)
  local p = pack(...)
  local first = 1
  if p.n > 0 and rawequal(p[1], self) then first = 2 end
  local a = {}
  for i = first, p.n do
    local v = p[i]
    if v == nil then v = NULL else v = encode(v, 0) end
    a[i - first + 1] = v
  end
  return a
end

for name, t in pairs(types or {}) do
  local properties = {}
  for _, p in ipairs(t.properties) do properties[p] = true end
  metas[name] = {
    __name = (name:gsub("#.*", "")),
    __metatable = false,
    __index = function(self, k)
      -- `do_`, `repeat_`: nomes que o Lua reserva
      if type(k) == "string" and t.methods[k] == nil then k = k:gsub("_$", "") end
      local h = rawget(self, "$h")
      local waits = t.methods[k]
      if waits then
        return function(...) return result((wait(2, "invoke", { h = h, m = k, a = arguments(self, ...) }))) end
      elseif waits == false then
        return function(...) return result((now(2, "invoke", { h = h, m = k, a = arguments(self, ...) }))) end
      elseif properties[k] then
        return result((now(2, "get", { h = h, p = k })))
      end
    end,
    __newindex = function(_, k) rawerror("'" .. tostring(k) .. "' não pode ser mudado", 2) end,
    __gc = function(self) released[#released + 1] = rawget(self, "$h") end,
  }
end

local function context(value)
  local bound = type(value) == "table" and revive(value) or {}
  local h = rawget(bound, "$h")
  local ctx = {
    cancelled = false,
    log = logger(h),
    call = function(name, args) return (wait(2, name, args)) end,
    sleep = function(ms) wait(2, "sleep", { ms = ms }) end,
    -- Deixa a função rodando por conta própria; erro nela vai para o log.
    fire = function(f)
      if type(f) ~= "function" then rawerror("ctx.fire precisa de uma função", 2) end
      now(2, "fire", { h = h, f = reference(f)["$f"] })
    end,
  }
  return setmetatable(ctx, { __metatable = false, __index = bound }), bound
end

local function open(file)
  local c = module(file)
  if type(c) ~= "table" then return end
  local names, fields = {}, {}
  for k, v in pairs(c) do
    if type(k) == "string" then
      if type(v) == "function" then
        names[#names + 1] = k
      elseif type(v) ~= "userdata" and type(v) ~= "thread" then
        fields[k] = v
      end
    end
  end
  if #names == 0 then return end
  table.sort(names)
  components[#components + 1] = c
  return names, fields
end

local function start(_, component, name, value)
  flush()
  local ctx, bound = context(value)
  local co = create(function(...)
    local p = pack(...)
    for i = 1, p.n do p[i] = revive(p[i]) end
    -- "$fn"/"$once": função que o script entregou ao host (o primeiro argumento é o número dela)
    if name == "$fn" or name == "$once" then
      local f = functions[p[1]]
      if name == "$once" then functions[p[1]] = nil end
      return f(ctx, unpack(p, 2, p.n))
    end
    return components[component][name](ctx, unpack(p, 1, p.n))
  end)
  owners[co] = bound
  return co
end

-- Só para ler melhor (e para o editor): `return event("tipo", function(ctx, e) ... end)`.
function component(c) return c end
function event(name, handle) return { event = name, handle = handle } end
function action(name, run, options)
  local c = { action = name, run = run }
  for k, v in pairs(options or {}) do c[k] = v end
  return c
end
-- Entre duas entidades ou posições; sem uma delas, infinito.
function distance(a, b)
  a, b = a and (a.position or a), b and (b.position or b)
  if not (a and b and a.x and b.x) then return math.huge end
  return math.sqrt((a.x - b.x) ^ 2 + (a.y - b.y) ^ 2 + (a.z - b.z) ^ 2)
end

return open, start, WAIT
