using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ModBridge.Runtime;

namespace ModBridge.Studio;

/// <summary>
/// Primeira abertura, sem pasta de dados em lugar nenhum: pergunta onde guardar tudo. Aparece antes de o app gravar
/// qualquer coisa; fechar sem escolher não cria nada.
/// </summary>
internal sealed class DataLocationWindow : Window
{
    private readonly RadioButton _shared;
    private readonly RadioButton _beside;
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, Margin = new Thickness(0, 8, 0, 0) };

    private DataLocationWindow(string shared, string? sharedProblem, string beside, string? besideProblem)
    {
        Title = "ModBridge";
        Width = 580;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontSize = 14;

        _shared = Option("Na pasta de programas do Windows (recomendado)", shared, "Continua valendo se você mover ou atualizar o programa.", sharedProblem);
        _beside = Option("Junto com o programa", beside, "Para pen drive, ou para levar tudo copiando uma pasta só.", besideProblem);
        (_shared.IsEnabled ? _shared : _beside).IsChecked = true;

        var ok = new Button { Content = "Continuar", IsDefault = true, MinWidth = 100, Padding = new Thickness(12, 5, 12, 5), IsEnabled = _shared.IsEnabled || _beside.IsEnabled };
        ok.Click += (_, _) => Save();
        var cancel = new Button { Content = "Sair", IsCancel = true, MinWidth = 100, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Onde guardar os dados do ModBridge?", FontSize = 19, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "Configurações, avatares, memória dos personagens, prints e clipes ficam nesta pasta.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 12),
        });
        panel.Children.Add(_shared);
        panel.Children.Add(_beside);
        panel.Children.Add(_error);
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>Pergunta e já deixa a pasta escolhida em uso.</summary>
    /// <returns>Falso = a pessoa saiu sem escolher.</returns>
    public static bool Ask()
    {
        var beside = ModBridgeHome.BesideDirectory(Environment.ProcessPath);
        var window = new DataLocationWindow(
            ModBridgeHome.SharedDirectory,
            Directory.Exists(ModBridgeHome.SharedDirectory) ? "Esta pasta já é de outro usuário deste Windows." : null,
            beside ?? "",
            beside is null || !ModBridgeHome.CanWrite(Path.GetDirectoryName(beside)!) ? "O Windows não deixa gravar na pasta do programa." : null);
        return window.ShowDialog() == true;
    }

    private void Save()
    {
        var directory = (string)(_shared.IsChecked == true ? _shared : _beside).Tag;
        try
        {
            ModBridgeHome.Choose(directory);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _error.Text = $"Não deu para criar a pasta: {ex.Message} Escolha a outra opção.";
        }
    }

    private static RadioButton Option(string title, string directory, string hint, string? problem)
    {
        var text = new StackPanel { Margin = new Thickness(4, -2, 0, 0) };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = directory + FreeSpace(directory), TextWrapping = TextWrapping.Wrap, FontSize = 12.5 });
        text.Children.Add(new TextBlock { Text = problem ?? hint, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Brushes.DimGray });
        return new RadioButton { Content = text, Tag = directory, IsEnabled = problem is null, GroupName = "onde", Margin = new Thickness(0, 0, 0, 12) };
    }

    private static string FreeSpace(string directory)
    {
        try
        {
            return Path.GetPathRoot(directory) is { Length: > 0 } root ? $"  ({new DriveInfo(root).AvailableFreeSpace / 1e9:N0} GB livres)" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "";
        }
    }
}
