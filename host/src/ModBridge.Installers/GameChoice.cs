using System.Globalization;

namespace ModBridge.Installers;

/// <summary>Uma opção de <see cref="GameChoice"/>.</summary>
public sealed record GameChoiceOption(string Value, string Label);

/// <summary>Uma escolha que só um jogo tem, mostrada em Jogar. A primeira opção é o padrão. A DLL a lê com <c>mb_loader::choices</c>.</summary>
/// <param name="AnyKey">Vale qualquer tecla ou botão do mouse, pelo número do Windows (1 a 254); a única opção é a de costume.</param>
/// <param name="Section">A parte do <c>vr.toml</c> em que ela fica, quando o painel do VR muda a mesma escolha; nulo = <c>[game]</c>. Com <c>true</c> e <c>false</c>, é uma chave de liga e desliga.</param>
/// <param name="Group">O título da parte recolhida em que ela fica; nulo = à vista.</param>
public sealed record GameChoice(string Key, string Label, string Hint, IReadOnlyList<GameChoiceOption> Options, bool AnyKey = false, string? Group = null, string? Section = null)
{
    internal string Written(string value) => value is "true" or "false" ? value : $"\"{value}\"";

    /// <summary>Uma tecla que a pessoa pode trocar.</summary>
    public static GameChoice ForKey(string key, string label, int usual, string group) =>
        new(key, label, string.Empty, [new(usual.ToString(CultureInfo.InvariantCulture), string.Empty)], AnyKey: true, group);

    internal bool Accepts(string value) => Options.Any(o => o.Value == value)
        || (AnyKey && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var key) && key is > 0 and < 255);
}
