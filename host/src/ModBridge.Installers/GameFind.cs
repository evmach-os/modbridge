namespace ModBridge.Installers;

/// <summary>Como achar um jogo neste computador. A procura é só no disco: nada sobre os jogos da pessoa sai dele.</summary>
/// <param name="Steam">App id na Steam; vazio = não é da Steam.</param>
/// <param name="Folder">Pasta em <c>steamapps\common</c>.</param>
/// <param name="Executable">Executável, em <paramref name="To"/>.</param>
/// <param name="To">Pasta do executável, dentro da do jogo; vazia = a própria.</param>
/// <param name="AppData">Pasta em <c>%APPDATA%</c>, num jogo que não é da Steam.</param>
public sealed record GameFind(string Steam, string Folder, string Executable, string To, string AppData = "");
