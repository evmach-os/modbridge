// Reacao — a decisão tipada que a IA devolve, e a regra simples usada quando não há IA.
//
// DecideAsync<Reacao> manda ao motor o esquema JSON deste record (o enum vira a lista de opções): o modelo SÓ
// consegue escrever um JSON válido nele, e a resposta volta pronta como objeto C#. Os nomes dos campos vão para o
// modelo (em camelCase: "escolha", "motivo") — por isso estão em português, a língua do pedido.

/// <summary>As três reações possíveis.</summary>
public enum Escolha
{
    Fugir,
    Lutar,
    Ignorar,
}

/// <summary>O que fazer depois de levar dano, e por quê (uma frase curta).</summary>
public sealed record Reacao(Escolha Escolha, string Motivo)
{
    /// <summary>
    /// Sem IA: vida abaixo de 40 % → fugir; alguém bateu → lutar; senão (queda, fogo...) → ignorar.
    /// </summary>
    public static Reacao ByRule(double health, bool hasAttacker) =>
        health < 0.4 ? new Reacao(Escolha.Fugir, "regra: vida baixa")
        : hasAttacker ? new Reacao(Escolha.Lutar, "regra: alguém me atacou")
        : new Reacao(Escolha.Ignorar, "regra: nada a enfrentar");
}
