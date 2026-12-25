// Objects — os objetos de exemplo e as frases do resultado de um interact.
//
// O contrato (protocolo 1.9) ainda não LISTA portas e baús por perto (o npc.query só traz atores): ou você passa o id
// do objeto (no Skyrim, a referência — ex.: "0001A6F4"; no mock, "mock:door" e "mock:chest"), ou deixa vazio e ela usa
// o objeto mais perto à frente dela.

public static class Objects
{
    /// <summary>A porta do mundo simulado (o mock a deixa em -4 64 3).</summary>
    public const string MockDoor = "mock:door";

    /// <summary>O baú do mundo simulado (em 2 64 -3).</summary>
    public const string MockChest = "mock:chest";

    /// <summary>"door"/"open" → "Abri a porta."; a falha pelo motivo do jogo.</summary>
    public static string Line(bool success, string? kind, string? state, string? reason) => success
        ? (kind, state) switch
        {
            ("door" or "gate", "open") => "Abri a porta.",
            ("door" or "gate", "closed") => "Fechei a porta.",
            ("container", "open") => "Abri o baú.",
            ("container", "closed") => "Fechei o baú.",
            ("lever" or "button", _) => "Puxei a alavanca.",
            ("corpse", _) => "Revistei o corpo.",
            ("npc", _) => "Falei com a pessoa.",
            _ => "Pronto.",
        }
        : reason switch
        {
            "not_found" => "Não achei isso por aqui.",
            "too_far" => "Está longe demais.",
            "unreachable" => "Não consigo chegar lá.",
            "locked" => "Está trancado.",
            "interrupted" => "Fui interrompida.",
            _ => $"Não deu ({reason ?? "?"}).",
        };
}
