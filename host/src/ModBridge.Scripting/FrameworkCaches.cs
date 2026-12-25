using System.Reflection;
using System.Text.Json;

namespace ModBridge.Scripting;

/// <summary>
/// Caches do .NET que seguram tipos de script depois que a versão sai e impedem o <c>AssemblyLoadContext</c> coletável
/// de ser descarregado.
/// </summary>
/// <remarks>
/// O <c>System.Text.Json</c> guarda, num cache estático e compartilhado por todas as opções, os acessores gerados para
/// os membros dos tipos (des)serializados. Ele só expira quando alguém volta a usar JSON. Um cérebro com decisão
/// tipada (ou uma ferramenta tipada) põe tipos do script nesse cache, e a versão antiga ficaria viva até a próxima
/// chamada de JSON. Ao descarregar uma versão, o host chama o mesmo gancho que o hot reload do próprio .NET usa
/// (<c>JsonSerializerOptionsUpdateHandler.ClearCache</c>, registrado com <c>[MetadataUpdateHandler]</c>). Só custa
/// refazer os metadados do JSON na próxima chamada.
/// </remarks>
internal static class FrameworkCaches
{
    private static readonly Lazy<Action?> ClearJson = new(CreateClearJson, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Limpa os caches conhecidos. Nunca lança.</summary>
    public static void ReleaseScriptTypes()
    {
        try
        {
            ClearJson.Value?.Invoke();
        }
        catch (Exception)
        {
            // Nota: só higiene de memória; se a API interna mudar numa versão futura do .NET, o descarregamento volta a
            // depender da expiração natural do cache do System.Text.Json.
        }
    }

    private static Action? CreateClearJson()
    {
        var handler = typeof(JsonSerializer).Assembly.GetType("System.Text.Json.JsonSerializerOptionsUpdateHandler");
        var method = handler?.GetMethod("ClearCache", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(Type[])]);
        return method is null ? null : () => method.Invoke(null, [null]);
    }
}
