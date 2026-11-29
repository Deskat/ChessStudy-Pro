using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ChessSolo;

public sealed class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Slider _elo;
    private readonly TextBlock _eloValue;
    private readonly ComboBox _side, _time, _threads, _hash, _theme;
    private readonly CheckBox _coordinates, _legalMoves;
    private readonly TextBox _enginePath;
    public AppSettings Settings => _settings;

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings.Copy();
        Title = "Настройки ChessSolo";
        Width = 560; Height = 750; MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(16, 23, 19));
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");

        var root = new DockPanel { Margin = new Thickness(24) };
        Content = root;
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var cancel = MakeButton("Отмена", Color.FromRgb(48, 61, 53));
        cancel.Margin = new Thickness(0, 0, 10, 0);
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        footer.Children.Add(cancel);
        var save = MakeButton("Сохранить", Color.FromRgb(92, 139, 57));
        save.Click += SaveAndClose;
        footer.Children.Add(save);

        var panel = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(new TextBlock { Text = "ПАРАМЕТРЫ ПАРТИИ", FontSize = 21, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 18) });

        _eloValue = new TextBlock { Text = _settings.Elo.ToString(), FontSize = 21, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(145, 202, 97)) };
        _elo = new Slider { Minimum = 0, Maximum = 3000, TickFrequency = 50, IsSnapToTickEnabled = true, Value = _settings.Elo, Margin = new Thickness(0, 8, 0, 0) };
        _elo.ValueChanged += (_, _) => _eloValue.Text = ((int)_elo.Value).ToString();
        var eloBox = new StackPanel();
        eloBox.Children.Add(_eloValue); eloBox.Children.Add(_elo);
        eloBox.Children.Add(new TextBlock { Text = "Это ориентировочная сила игры, а не гарантированный официальный рейтинг.", Foreground = Muted, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });
        AddField(panel, "Сила Stockfish (ELO)", eloBox);

        _side = MakeCombo(new[] { "Белыми", "Чёрными" }, _settings.PlayAsBlack ? "Чёрными" : "Белыми");
        AddField(panel, "Играть за", _side);
        _time = MakeCombo(new[] { "Без времени", "1 + 0", "3 + 2", "5 + 0", "10 + 0", "15 + 10" }, _settings.TimeControl);
        AddField(panel, "Контроль времени", _time);
        _threads = MakeCombo(Enumerable.Range(1, Math.Clamp(Environment.ProcessorCount, 1, 32)).Select(x => x.ToString()), _settings.Threads.ToString());
        AddField(panel, "Потоки процессора", _threads);
        _hash = MakeCombo(new[] { "16", "32", "64", "128", "256", "512", "1024", "2048" }, _settings.HashMb.ToString());
        AddField(panel, "Память Hash (МБ)", _hash);
        _theme = MakeCombo(new[] { "Зелёная", "Коричневая", "Синяя" }, _settings.BoardTheme);
        AddField(panel, "Цвет доски", _theme);

        _coordinates = new CheckBox { Content = "Показывать координаты доски", IsChecked = _settings.ShowCoordinates, Foreground = Brushes.White, Margin = new Thickness(0, 10, 0, 4) };
        _legalMoves = new CheckBox { Content = "Показывать возможные ходы", IsChecked = _settings.ShowLegalMoves, Foreground = Brushes.White, Margin = new Thickness(0, 4, 0, 14) };
        panel.Children.Add(_coordinates); panel.Children.Add(_legalMoves);

        panel.Children.Add(new TextBlock { Text = "ДВИЖОК", FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 10) });
        panel.Children.Add(new TextBlock
        {
            Text = "По умолчанию используется встроенный Stockfish 19. Можно указать путь к другому UCI-совместимому движку.",
            Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
        });

        var engineRow = new Grid();
        engineRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        engineRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _enginePath = new TextBox
        {
            Text = _settings.EnginePath, Height = 36, Padding = new Thickness(8),
            Background = new SolidColorBrush(Color.FromRgb(30, 42, 35)), Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(65, 81, 69)), VerticalContentAlignment = VerticalAlignment.Center
        };
        engineRow.Children.Add(_enginePath);
        var browse = MakeButton("Обзор…", Color.FromRgb(48, 61, 53));
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Title = "Выберите UCI-движок", Filter = "Программы Windows (*.exe)|*.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) _enginePath.Text = dialog.FileName;
        };
        Grid.SetColumn(browse, 1); engineRow.Children.Add(browse);
        AddField(panel, "Путь к своему движку (необязательно)", engineRow);
    }

    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(160, 174, 164));

    private void SaveAndClose(object sender, RoutedEventArgs e)
    {
        _settings.Elo = (int)Math.Round(_elo.Value);
        _settings.PlayAsBlack = _side.SelectedItem?.ToString() == "Чёрными";
        _settings.TimeControl = _time.SelectedItem?.ToString() ?? "10 + 0";
        _settings.Threads = int.TryParse(_threads.SelectedItem?.ToString(), out var t) ? t : 1;
        _settings.HashMb = int.TryParse(_hash.SelectedItem?.ToString(), out var h) ? h : 256;
        _settings.BoardTheme = _theme.SelectedItem?.ToString() ?? "Зелёная";
        _settings.ShowCoordinates = _coordinates.IsChecked == true;
        _settings.ShowLegalMoves = _legalMoves.IsChecked == true;
        _settings.EnginePath = _enginePath.Text.Trim();
        DialogResult = true;
        Close();
    }

    private static void AddField(Panel panel, string label, UIElement control)
    {
        var group = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        group.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Muted, Margin = new Thickness(0, 0, 0, 6) });
        group.Children.Add(control);
        panel.Children.Add(group);
    }

    private static ComboBox MakeCombo(IEnumerable<string> values, string selected)
    {
        var combo = new ComboBox
        {
            ItemsSource = values.ToList(), SelectedItem = selected, Height = 36, Padding = new Thickness(8),
            Background = new SolidColorBrush(Color.FromRgb(30, 42, 35)), Foreground = Brushes.White
        };
        if (combo.SelectedItem == null && combo.Items.Count > 0) combo.SelectedIndex = 0;
        return combo;
    }

    private static Button MakeButton(string label, Color background) => new()
    {
        Content = label, MinWidth = 94, Height = 38, Padding = new Thickness(14, 6, 14, 6),
        Background = new SolidColorBrush(background), Foreground = Brushes.White, BorderThickness = new Thickness(0),
        FontWeight = FontWeights.SemiBold, Cursor = System.Windows.Input.Cursors.Hand
    };
}