using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace ModBridge.Coop.Tests;

/// <summary>O serviço de convites, com uma sala só, para testes: segue o contrato do de verdade.</summary>
internal sealed class FakeMeetingService : HttpMessageHandler
{
    public const string Code = "abcdefghijklmnopqrstuv0123";

    private readonly Lock _lock = new();
    private readonly List<Person> _people = [];
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private long _version = 1;
    private bool _gone;

    private sealed class Person
    {
        public required string Id { get; init; }

        public required string Name { get; init; }

        public required string Print { get; init; }

        public uint? Slot { get; set; }

        public string State { get; set; } = "pendente";

        public string? End { get; set; }

        public List<(long At, object Signal)> Signals { get; } = [];
    }

    public ConcurrentQueue<string> Bodies { get; } = [];

    public bool Relay { get; set; } = true;

    public string[] Stun { get; init; } = ["stun:exemplo:3478"];

    public int Tickets { get; private set; }

    public int Resumed { get; private set; }

    public bool Over { get; private set; }

    public void Restart()
    {
        lock (_lock)
        {
            _gone = true;
            _people.ForEach(p => p.Signals.Clear());
        }
    }

    public void Touch()
    {
        lock (_lock)
        {
            _version++;
        }
    }

    public void Drop(uint slot)
    {
        lock (_lock)
        {
            _people.RemoveAll(p => p.Slot == slot);
            _version++;
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Bodies.Enqueue(body);
        Bodies.Enqueue(request.RequestUri!.ToString());
        var json = body.Length == 0 ? default : JsonDocument.Parse(body).RootElement;
        var path = request.RequestUri.AbsolutePath.Split("/public/jogo/")[1].Split('/');
        var access = request.Headers.TryGetValues("X-Sala-Acesso", out var values) ? values.Single() : "";
        if (path[^1] == "novidades")
        {
            var since = long.Parse(request.RequestUri.Query.Split("desde=")[1].Split('&')[0], System.Globalization.CultureInfo.InvariantCulture);
            for (var i = 0; i < 200; i++)
            {
                lock (_lock)
                {
                    if (_gone || _people.All(p => p.Id != access) || _version > since)
                    {
                        break;
                    }
                }

                await Task.Delay(10, cancellationToken);
            }
        }

        lock (_lock)
        {
            return Answer(request.Method.Method, path, access, json);
        }
    }

    private HttpResponseMessage Answer(string method, string[] path, string access, JsonElement body)
    {
        string Text(string name) => body.GetProperty(name).GetString()!;
        var me = _people.FirstOrDefault(p => p.Id == access);
        switch (method, path)
        {
            case ("POST", ["salas"]):
                _people.Add(new Person { Id = "host", Name = Text("apelido"), Print = Text("impressao"), Slot = 1, State = "aprovado" });
                return Good(201, new { acesso = "host", sala = Room(_people[0]) });
            case ("POST", ["salas", "retomar"]) when access == "host" && Text("retomada") == "cifrado":
                (_gone, Resumed) = (false, Resumed + 1);
                return Good(200, Room(me!));
            case ("POST", ["previa"]) when Text("codigo") == Code:
                return Good(200, new { jogo = "Jogo", nome = (string?)null, pessoas = _people.Count, maximo = 4 });
            case ("POST", ["entradas"]) when Text("codigo") == Code:
                var asked = new Person { Id = $"p{_people.Count}", Name = Text("apelido"), Print = Text("impressao") };
                _people.Add(asked);
                _version++;
                return Good(202, new { acesso = asked.Id, sala = Room(asked) });
            case ("POST", ["previa" or "entradas"]):
                return Bad(404, "convite_invalido");
        }

        if (_gone || me is null)
        {
            return Bad(404, "nao_encontrado");
        }

        switch (method, path)
        {
            case ("GET", [_, _, "novidades"]):
                var since = _version;
                var signals = me.Signals.Select(s => s.Signal).ToList();
                me.Signals.Clear();
                return Good(200, new { versao = since, fim = Over ? "encerrada" : me.End, sala = Room(me), sinais = signals, retomada = me.Slot == 1 ? "cifrado" : null });
            case ("POST", [_, _, "links"]):
                return Good(201, new { id = "l", codigo = Code, url = $"https://servico.exemplo/jogo#c.{Code}" });
            case ("PUT", [_, _, "pessoas", var id]):
                var person = _people.Single(p => p.Id == id);
                if (body.GetProperty("aprovar").GetBoolean())
                {
                    (person.Slot, person.State) = ((uint)_people.Count(p => p.Slot is not null) + 1, "aprovado");
                }
                else
                {
                    person.End = "recusado";
                }

                _version++;
                return Good(200, Room(me));
            case ("DELETE", [_, _, "pessoas", var gone]):
                _people.Single(p => p.Id == gone).End = "removido";
                _version++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case ("DELETE", [_, _]):
                Over = true;
                _version++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case ("POST", [_, _, "sinais"]):
                _version++;
                _people.Single(p => p.Slot == body.GetProperty("para").GetUInt32()).Signals.Add((_version, new { de = me.Slot, dados = Text("dados") }));
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            case ("POST", [_, _, "rele"]) when Relay && _people.Count(p => p.Slot is not null) > 1:
                Tickets++;
                return Good(200, new { enderecos = new[] { "servico.exemplo:3479" }, bilhete = Convert.ToBase64String(new byte[16]), chave = Convert.ToBase64String(new byte[32]) });
            case ("POST", [_, _, "rele"]):
                return Bad(503, "rele_indisponivel");
            default:
                return Bad(400, "validacao");
        }
    }

    private object Room(Person me) => new
    {
        id = "sala", jogo = "Jogo", nome = (string?)null, maximo = 4, minhaPessoaId = me.Id, minhaVaga = me.Slot, meuEstado = me.State,
        stun = me.State == "aprovado" ? Stun : [],
        pessoas = _people.Where(p => p.End is null && me.State == "aprovado")
            .Select(p => new { pessoaId = p.Id, nome = p.Name, conta = (object?)null, vaga = p.Slot, estado = p.State, impressao = p.Print, amigo = false }),
    };

    private HttpResponseMessage Good(int status, object value) => Json(status, new { isSuccess = true, value, error = (string?)null, code = (string?)null });

    private HttpResponseMessage Bad(int status, string code) => Json(status, new { isSuccess = false, value = (object?)null, error = "x", code });

    private HttpResponseMessage Json(int status, object body) =>
        new((HttpStatusCode)status) { Content = new StringContent(JsonSerializer.Serialize(body, _json), Encoding.UTF8, "application/json") };
}
