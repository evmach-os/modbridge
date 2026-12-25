namespace ModBridge.Authoring.Avatars;

/// <summary>Onde largar um objeto para o jogador ver.</summary>
public static class DropPoint
{
    /// <summary>
    /// Um ponto na frente do jogador (metros, z para cima; <paramref name="yaw"/> em graus, 0 = +y, horário, a convenção do Skyrim),
    /// à altura do peito: cai no chão mesmo numa subida. Objeto grande vai mais longe, para não nascer em cima dele.
    /// </summary>
    public static (double X, double Y, double Z) InFront(double x, double y, double z, double yaw, IReadOnlyList<double> size)
    {
        var reach = 1.2 + (Math.Max(size.ElementAtOrDefault(0), size.ElementAtOrDefault(1)) / 2);
        var angle = yaw * Math.PI / 180;
        return (x + (Math.Sin(angle) * reach), y + (Math.Cos(angle) * reach), z + 1.0);
    }
}
