// Arg — leitura tolerante dos argumentos das habilidades.
//
// Os argumentos de um passo chegam de três lugares: as receitas em JSON (Planos/*.json, onde "{pessoa}" é trocado
// pelo argumento da receita), os planos que a IA compõe e o código. Então um número pode vir como 3, 3.0 ou "3", um
// sim/não como true ou "sim", e um "{assunto}" que ninguém preencheu pode sobrar no texto. Aqui tudo isso vira o valor
// certo — ou o padrão.

public static class Arg
{
    /// <summary>Texto (sem espaços nas pontas); nulo se vazio ou um "{marcador}" que não foi trocado.</summary>
    public static string? Text(ActionArgs args, string key)
    {
        if (!args.TryGet<string>(key, out var value))
        {
            return null;
        }

        var text = value.Trim().Trim('"').Trim();
        return text.Length == 0 || IsPlaceholder(text) || text.Equals("null", StringComparison.OrdinalIgnoreCase) ? null : text;
    }

    /// <summary>Número (aceita "3", "2,5"); <paramref name="fallback"/> se não houver ou não converter.</summary>
    public static double Number(ActionArgs args, string key, double fallback)
    {
        if (args.TryGet<double>(key, out var number) && double.IsFinite(number))
        {
            return number;
        }

        var text = Text(args, key);
        return text is not null
               && double.TryParse(text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
               && double.IsFinite(parsed)
            ? parsed
            : fallback;
    }

    /// <summary>Inteiro entre <paramref name="min"/> e <paramref name="max"/>.</summary>
    public static int Int(ActionArgs args, string key, int fallback, int min, int max) =>
        (int)Math.Clamp(Math.Round(Number(args, key, fallback)), min, max);

    /// <summary>Sim/não (aceita true/false, "sim"/"não", 1/0).</summary>
    public static bool Bool(ActionArgs args, string key, bool fallback)
    {
        if (args.TryGet<bool>(key, out var flag))
        {
            return flag;
        }

        return Text(args, key)?.ToLowerInvariant() switch
        {
            "true" or "sim" or "s" or "1" or "yes" => true,
            "false" or "não" or "nao" or "n" or "0" or "no" => false,
            _ => fallback,
        };
    }

    /// <summary>Um "{marcador}" que sobrou de uma receita?</summary>
    public static bool IsPlaceholder(string? text) =>
        text is { Length: >= 2 } t && t[0] == '{' && t[^1] == '}' && !t.Contains(' ', StringComparison.Ordinal);

    /// <summary>Valor de um parâmetro do avatar a partir do texto: sim/não → bool, inteiro → long, número → double.</summary>
    public static object ParameterValue(string? text)
    {
        var value = (text ?? string.Empty).Trim();
        if (bool.TryParse(value, out var flag))
        {
            return flag;
        }

        if (value is "sim" or "ligado" or "on")
        {
            return true;
        }

        if (value is "não" or "nao" or "desligado" or "off")
        {
            return false;
        }

        if (long.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var whole))
        {
            return whole;
        }

        return double.TryParse(value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number
            : true;
    }
}
