using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using ChessStudyPro.Native.Models;
using ChessStudyPro.Native.Services;

namespace ChessStudyPro.Native;

public partial class MainWindow : Window
{
    private readonly string _settingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChessStudyProNative");
    private readonly string _settingsPath;
    private readonly DispatcherTimer _clockTimer;
    private readonly List<string> _uciMoves = [];
    private readonly List<string> _sanMoves = [];
    private readonly List<string> _positionKeys = [];
    private readonly List<TimeSnapshot> _clockHistory = [];
    private readonly Random _random = new();

    private AppSettings _settings = new();
    private StockfishEngine? _engine;
    private EnginePosition? _position;
    private List<string> _legalMoves = [];
    private string? _selectedSquare;
    private string? _lastMoveFrom;
    private string? _lastMoveTo;
    private string? _hintMove;
    private bool _humanIsWhite = true;
    private bool _busy;
    private bool _gameFinished;
    private bool _gameActive;
    private string _gameResult = "*";
    private int _initialSeconds;
    private int _incrementSeconds;
    private TimeSpan _whiteRemaining;
    private TimeSpan _blackRemaining;

    private readonly record struct TimeSnapshot(TimeSpan White, TimeSpan Black);

    public MainWindow()
    {
        InitializeComponent();
        _settingsPath = Path.Combine(_settingsDirectory, "settings.json");
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += ClockTimer_Tick;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        LoadSettings();
        ApplySettingsToControls();

        var bundledEngine = FindBundledEngine();
        if (string.IsNullOrWhiteSpace(_settings.EnginePath) && bundledEngine is not null)
            _settings.EnginePath = bundledEngine;

        var enginePath = File.Exists(_settings.EnginePath) ? _settings.EnginePath : bundledEngine;
        if (enginePath is not null)
        {
            _settings.EnginePath = enginePath;
            await StartEngineAsync(enginePath, startGame: true);
        }
        else
        {
            SetEngineStatus("Stockfish не подключён", false);
            SetStatus("Выбери Stockfish в правой панели, чтобы начать игру.");
            EnginePathText.Text = "Файл Stockfish пока не найден.";
        }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _clockTimer.Stop();
        _engine?.Dispose();
    }

    private void LoadSettings()
    {
        try
        {
            Directory.CreateDirectory(_settingsDirectory);
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                _settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch
        {
            _settings = new AppSettings();
        }

        _settings.BotElo = Math.Clamp(_settings.BotElo, 0, 3000);
        _settings.ThinkTimeMs = Math.Clamp(_settings.ThinkTimeMs, 200, 3000);
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(_settingsDirectory);
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            SetStatus("Не удалось сохранить настройки Windows.");
        }
    }

    private void ApplySettingsToControls()
    {
        EloSlider.Value = _settings.BotElo;
        EloTextBox.Text = _settings.BotElo.ToString(CultureInfo.InvariantCulture);
        ThinkTimeSlider.Value = _settings.ThinkTimeMs;
        ThinkTimeText.Text = $"{_settings.ThinkTimeMs} мс";
        SelectByTag(SideComboBox, _settings.HumanSide);
        SelectByTag(TimeControlComboBox, _settings.TimeControl);
        SelectByTag(ThreadsComboBox, _settings.Threads.ToString(CultureInfo.InvariantCulture));
        SelectByTag(HashComboBox, _settings.HashMb.ToString(CultureInfo.InvariantCulture));
        SelectByTag(BoardThemeComboBox, _settings.BoardTheme);
        LegalMovesCheckBox.IsChecked = _settings.ShowLegalMoves;
        CoordinatesCheckBox.IsChecked = _settings.ShowCoordinates;
        SoundCheckBox.IsChecked = _settings.MoveSounds;
        EnginePathText.Text = string.IsNullOrWhiteSpace(_settings.EnginePath) ? "Stockfish не выбран" : _settings.EnginePath;
        UpdateEloExplanation();
    }

    private static void SelectByTag(ComboBox combo, string tag)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    private static string SelectedTag(ComboBox combo, string fallback)
    {
        return (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;
    }

    private string? FindBundledEngine()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Stockfish");
        if (!Directory.Exists(folder))
            return null;

        var fixedPath = Path.Combine(folder, "stockfish.exe");
        if (File.Exists(fixedPath))
            return fixedPath;

        return Directory.GetFiles(folder, "*.exe", SearchOption.AllDirectories)
            .FirstOrDefault(path => Path.GetFileName(path).StartsWith("stockfish", StringComparison.OrdinalIgnoreCase));
    }

    private async Task StartEngineAsync(string path, bool startGame)
    {
        try
        {
            _busy = true;
            SetStatus("Запускаю Stockfish…");
            _engine?.Dispose();
            _engine = new StockfishEngine();
            await _engine.StartAsync(path);
            _settings.EnginePath = path;
            EnginePathText.Text = path;
            await ConfigureEngineAsync();
            SetEngineStatus("Stockfish подключён", true);
            SaveSettings();
            if (startGame)
                await StartNewGameAsync();
        }
        catch (Exception ex)
        {
            _engine?.Dispose();
            _engine = null;
            SetEngineStatus("Ошибка запуска Stockfish", false);
            SetStatus($"Не удалось запустить движок: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Stockfish", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ConfigureEngineAsync()
    {
        if (_engine is null)
            return;

        int requestedThreads = int.TryParse(SelectedTag(ThreadsComboBox, "0"), out var t) ? t : 0;
        int actualThreads = requestedThreads == 0 ? Math.Clamp(Environment.ProcessorCount, 1, 16) : requestedThreads;
        int hash = int.TryParse(SelectedTag(HashComboBox, "256"), out var h) ? h : 256;
        int elo = (int)EloSlider.Value;

        await _engine.ConfigureAsync(elo, actualThreads, hash);
        OpponentEloText.Text = $"{elo} Elo · {actualThreads} поток(ов)";
        UpdateEloExplanation();
    }

    private async Task StartNewGameAsync()
    {
        if (_engine is null || !_engine.IsRunning)
        {
            SetStatus("Сначала выбери исполняемый файл Stockfish.");
            return;
        }

        try
        {
            _busy = true;
            _gameFinished = false;
            _gameActive = true;
            _gameResult = "*";
            _uciMoves.Clear();
            _sanMoves.Clear();
            _positionKeys.Clear();
            _clockHistory.Clear();
            _selectedSquare = null;
            _lastMoveFrom = null;
            _lastMoveTo = null;
            _hintMove = null;

            _humanIsWhite = SelectedTag(SideComboBox, "white") == "white";
            HumanSideText.Text = _humanIsWhite ? "Белые фигуры" : "Чёрные фигуры";

            var timeParts = SelectedTag(TimeControlComboBox, "600:0").Split(':');
            _initialSeconds = int.TryParse(timeParts[0], out var seconds) ? seconds : 600;
            _incrementSeconds = timeParts.Length > 1 && int.TryParse(timeParts[1], out var inc) ? inc : 0;
            _whiteRemaining = TimeSpan.FromSeconds(_initialSeconds);
            _blackRemaining = TimeSpan.FromSeconds(_initialSeconds);
            _clockHistory.Add(new TimeSnapshot(_whiteRemaining, _blackRemaining));
            _clockTimer.Stop();

            await ConfigureEngineAsync();
            await RefreshPositionAsync();
            _clockTimer.Start();
            SetStatus(_humanIsWhite ? "Твой ход за белых." : "Stockfish начинает за белых.");

            if (!_humanIsWhite)
                await MakeBotMoveAsync();
        }
        catch (Exception ex)
        {
            SetStatus($"Не удалось начать партию: {ex.Message}");
        }
        finally
        {
            _busy = false;
            RenderBoard();
        }
    }

    private async Task RefreshPositionAsync()
    {
        if (_engine is null)
            return;

        _position = await _engine.GetPositionAsync(_uciMoves);
        _legalMoves = await _engine.GetLegalMovesAsync(_uciMoves);
        if (_positionKeys.Count == 0)
            _positionKeys.Add(PositionKey(_position.Fen));

        RenderBoard();
        UpdateMoveList();
        UpdateTurnLabels();
    }

    private async Task ApplyMoveAsync(string uci)
    {
        if (_engine is null || _position is null)
            return;

        var beforeFen = _position.Fen;
        var beforeLegal = _legalMoves.ToArray();
        var movingSide = SideToMove(beforeFen);

        _uciMoves.Add(uci);
        var nextPosition = await _engine.GetPositionAsync(_uciMoves);
        var nextLegal = await _engine.GetLegalMovesAsync(_uciMoves);
        var san = BuildSan(uci, beforeFen, beforeLegal, nextPosition, nextLegal);

        _sanMoves.Add(san);
        _position = nextPosition;
        _legalMoves = nextLegal;
        _positionKeys.Add(PositionKey(nextPosition.Fen));
        _lastMoveFrom = uci[..2];
        _lastMoveTo = uci[2..4];
        _selectedSquare = null;
        _hintMove = null;

        if (_initialSeconds > 0)
        {
            if (movingSide == 'w')
                _whiteRemaining += TimeSpan.FromSeconds(_incrementSeconds);
            else
                _blackRemaining += TimeSpan.FromSeconds(_incrementSeconds);
        }

        _clockHistory.Add(new TimeSnapshot(_whiteRemaining, _blackRemaining));
        RenderBoard();
        UpdateMoveList();
        UpdateTurnLabels();

        if (CheckGameEnd())
        {
            _gameActive = false;
            _clockTimer.Stop();
        }

        if (_settings.MoveSounds)
            System.Media.SystemSounds.Asterisk.Play();
    }

    private async Task MakeBotMoveAsync()
    {
        if (_engine is null || _position is null || _gameFinished || SideToMove(_position.Fen) == (_humanIsWhite ? 'w' : 'b'))
            return;

        try
        {
            SetStatus($"Stockfish ({(int)EloSlider.Value} Elo) думает…");
            int thinkTime = (int)ThinkTimeSlider.Value;
            var result = await _engine.SearchAsync(_uciMoves, thinkTime);
            var selected = result.BestMove;

            int elo = (int)EloSlider.Value;
            if (elo < 1320 && _legalMoves.Count > 0)
            {
                double randomMoveChance = 0.88 * Math.Pow((1320 - elo) / 1320.0, 0.85);
                if (_random.NextDouble() < randomMoveChance)
                    selected = _legalMoves[_random.Next(_legalMoves.Count)];
            }

            if (selected == "0000" || !_legalMoves.Contains(selected))
                selected = _legalMoves.FirstOrDefault() ?? "0000";

            if (selected != "0000")
            {
                await ApplyMoveAsync(selected);
                if (!_gameFinished)
                    SetStatus("Твой ход.");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Ошибка хода Stockfish: {ex.Message}");
        }
    }

    private async void BoardSquare_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_gameActive || _gameFinished || _position is null || sender is not Button button)
            return;

        if (SideToMove(_position.Fen) != (_humanIsWhite ? 'w' : 'b'))
            return;

        var square = button.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(square))
            return;

        if (_selectedSquare is null)
        {
            if (IsHumanPiece(square))
            {
                _selectedSquare = square;
                _hintMove = null;
                RenderBoard();
            }
            return;
        }

        if (square == _selectedSquare)
        {
            _selectedSquare = null;
            RenderBoard();
            return;
        }

        var candidates = _legalMoves
            .Where(move => move.Length >= 4 && move[..2] == _selectedSquare && move[2..4] == square)
            .ToList();

        if (candidates.Count == 0)
        {
            _selectedSquare = IsHumanPiece(square) ? square : null;
            RenderBoard();
            return;
        }

        string chosenMove = candidates[0];
        if (candidates.Any(move => move.Length == 5))
        {
            var dialog = new PromotionDialog(_humanIsWhite) { Owner = this };
            if (dialog.ShowDialog() != true)
                return;
            chosenMove = candidates.FirstOrDefault(move => move.EndsWith(dialog.SelectedPiece, StringComparison.OrdinalIgnoreCase))
                         ?? candidates[0];
        }

        _busy = true;
        try
        {
            await ApplyMoveAsync(chosenMove);
            if (!_gameFinished)
            {
                await MakeBotMoveAsync();
                if (!_gameFinished)
                    SetStatus("Твой ход.");
            }
        }
        finally
        {
            _busy = false;
            RenderBoard();
        }
    }

    private bool IsHumanPiece(string square)
    {
        if (_position is null)
            return false;

        char piece = PieceAt(ParseBoard(_position.Fen), square);
        if (piece == '\0')
            return false;

        return _humanIsWhite ? char.IsUpper(piece) : char.IsLower(piece);
    }

    private void RenderBoard()
    {
        if (BoardGrid is null)
            return;

        BoardGrid.Children.Clear();
        BoardGrid.RowDefinitions.Clear();
        BoardGrid.ColumnDefinitions.Clear();

        for (int i = 0; i < 8; i++)
        {
            BoardGrid.RowDefinitions.Add(new RowDefinition());
            BoardGrid.ColumnDefinitions.Add(new ColumnDefinition());
        }

        char[,] board = _position is null ? new char[8, 8] : ParseBoard(_position.Fen);
        var targets = _selectedSquare is null
            ? new HashSet<string>()
            : _legalMoves.Where(move => move.StartsWith(_selectedSquare, StringComparison.OrdinalIgnoreCase) && move.Length >= 4)
                .Select(move => move[2..4]).ToHashSet();

        var (light, dark) = BoardColors();
        for (int screenRow = 0; screenRow < 8; screenRow++)
        {
            for (int screenCol = 0; screenCol < 8; screenCol++)
            {
                int rank = _humanIsWhite ? 7 - screenRow : screenRow;
                int file = _humanIsWhite ? screenCol : 7 - screenCol;
                string square = $"{(char)('a' + file)}{rank + 1}";
                char piece = board[7 - rank, file];

                Brush background = (rank + file) % 2 == 0 ? light : dark;
                if (square == _lastMoveFrom || square == _lastMoveTo)
                    background = new SolidColorBrush(Color.FromRgb(190, 197, 125));
                if (square == _selectedSquare)
                    background = new SolidColorBrush(Color.FromRgb(231, 205, 104));
                if (_hintMove is not null && (square == _hintMove[..2] || square == _hintMove[2..4]))
                    background = new SolidColorBrush(Color.FromRgb(116, 164, 203));

                var tile = new Button
                {
                    Tag = square,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0),
                    BorderThickness = square == _selectedSquare ? new Thickness(3) : new Thickness(0),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(255, 237, 150)),
                    Background = background,
                    Focusable = false,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch
                };
                tile.Click += BoardSquare_Click;

                var content = new Grid();
                if (piece != '\0')
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = PieceGlyph(piece),
                        FontFamily = new FontFamily("Segoe UI Symbol"),
                        FontSize = 47,
                        Foreground = char.IsUpper(piece)
                            ? new SolidColorBrush(Color.FromRgb(250, 248, 236))
                            : new SolidColorBrush(Color.FromRgb(29, 34, 39)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                else if (targets.Contains(square) && _settings.ShowLegalMoves)
                {
                    content.Children.Add(new Ellipse
                    {
                        Width = 15,
                        Height = 15,
                        Fill = new SolidColorBrush(Color.FromArgb(110, 30, 45, 50)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                if (_settings.ShowCoordinates && (screenRow == 7 || screenCol == 0))
                {
                    var coordinate = new TextBlock
                    {
                        Text = screenRow == 7 ? square[..1] : square[1..],
                        FontSize = 10,
                        FontWeight = FontWeights.Bold,
                        Foreground = (rank + file) % 2 == 0
                            ? new SolidColorBrush(Color.FromRgb(181, 136, 99))
                            : new SolidColorBrush(Color.FromRgb(240, 217, 181)),
                        HorizontalAlignment = screenRow == 7 ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                        VerticalAlignment = screenRow == 7 ? VerticalAlignment.Bottom : VerticalAlignment.Top,
                        Margin = new Thickness(4)
                    };
                    content.Children.Add(coordinate);
                }

                tile.Content = content;
                Grid.SetRow(tile, screenRow);
                Grid.SetColumn(tile, screenCol);
                BoardGrid.Children.Add(tile);
            }
        }
    }

    private (Brush Light, Brush Dark) BoardColors()
    {
        return SelectedTag(BoardThemeComboBox, _settings.BoardTheme) switch
        {
            "ocean" => (new SolidColorBrush(Color.FromRgb(220, 232, 226)), new SolidColorBrush(Color.FromRgb(91, 139, 139))),
            "graphite" => (new SolidColorBrush(Color.FromRgb(197, 203, 210)), new SolidColorBrush(Color.FromRgb(93, 105, 117))),
            _ => (new SolidColorBrush(Color.FromRgb(240, 217, 181)), new SolidColorBrush(Color.FromRgb(181, 136, 99)))
        };
    }

    private static string PieceGlyph(char piece)
    {
        return piece switch
        {
            'K' => "♔", 'Q' => "♕", 'R' => "♖", 'B' => "♗", 'N' => "♘", 'P' => "♙",
            'k' => "♚", 'q' => "♛", 'r' => "♜", 'b' => "♝", 'n' => "♞", 'p' => "♟",
            _ => ""
        };
    }

    private static char[,] ParseBoard(string fen)
    {
        var board = new char[8, 8];
        var ranks = fen.Split(' ')[0].Split('/');
        for (int row = 0; row < Math.Min(8, ranks.Length); row++)
        {
            int file = 0;
            foreach (char symbol in ranks[row])
            {
                if (char.IsDigit(symbol))
                    file += symbol - '0';
                else if (file < 8)
                    board[row, file++] = symbol;
            }
        }
        return board;
    }

    private static char PieceAt(char[,] board, string square)
    {
        if (square.Length < 2)
            return '\0';
        int file = square[0] - 'a';
        int rank = square[1] - '1';
        if (file is < 0 or > 7 || rank is < 0 or > 7)
            return '\0';
        return board[7 - rank, file];
    }

    private static char SideToMove(string fen)
    {
        var fields = fen.Split(' ');
        return fields.Length > 1 && fields[1] == "b" ? 'b' : 'w';
    }

    private static string PositionKey(string fen)
    {
        var fields = fen.Split(' ');
        return string.Join(' ', fields.Take(Math.Min(4, fields.Length)));
    }

    private static string BuildSan(
        string move,
        string beforeFen,
        IReadOnlyList<string> legalBefore,
        EnginePosition afterPosition,
        IReadOnlyList<string> legalAfter)
    {
        var board = ParseBoard(beforeFen);
        var from = move[..2];
        var to = move[2..4];
        int fromFile = from[0] - 'a';
        int toFile = to[0] - 'a';
        char piece = PieceAt(board, from);
        char type = char.ToUpperInvariant(piece);

        string san;
        if (type == 'K' && Math.Abs(toFile - fromFile) == 2)
        {
            san = toFile > fromFile ? "O-O" : "O-O-O";
        }
        else
        {
            bool capture = PieceAt(board, to) != '\0';
            var fenFields = beforeFen.Split(' ');
            if (!capture && type == 'P' && fenFields.Length > 3 && fenFields[3] == to && fromFile != toFile)
                capture = true;

            var builder = new StringBuilder();
            if (type != 'P')
            {
                builder.Append(type);
                var alternatives = legalBefore
                    .Where(candidate => candidate != move && candidate.Length >= 4 && candidate[2..4] == to
                        && char.ToUpperInvariant(PieceAt(board, candidate[..2])) == type)
                    .ToList();

                if (alternatives.Count > 0)
                {
                    bool sameFile = alternatives.Any(candidate => candidate[0] == from[0]);
                    bool sameRank = alternatives.Any(candidate => candidate[1] == from[1]);
                    if (!sameFile)
                        builder.Append(from[0]);
                    else if (!sameRank)
                        builder.Append(from[1]);
                    else
                        builder.Append(from);
                }
            }
            else if (capture)
            {
                builder.Append(from[0]);
            }

            if (capture)
                builder.Append('x');
            builder.Append(to);

            if (move.Length == 5)
                builder.Append('=').Append(char.ToUpperInvariant(move[4]));

            san = builder.ToString();
        }

        if (legalAfter.Count == 0 && !string.IsNullOrWhiteSpace(afterPosition.Checkers))
            san += "#";
        else if (!string.IsNullOrWhiteSpace(afterPosition.Checkers))
            san += "+";

        return san;
    }

    private bool CheckGameEnd()
    {
        if (_position is null)
            return false;

        if (_legalMoves.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(_position.Checkers))
            {
                _gameResult = SideToMove(_position.Fen) == 'w' ? "0-1" : "1-0";
                FinishGame($"Мат! Результат: {_gameResult}");
            }
            else
            {
                _gameResult = "1/2-1/2";
                FinishGame("Пат — ничья.");
            }
            return true;
        }

        var fields = _position.Fen.Split(' ');
        if (fields.Length > 4 && int.TryParse(fields[4], out int halfMoves) && halfMoves >= 100)
        {
            _gameResult = "1/2-1/2";
            FinishGame("Ничья по правилу 50 ходов.");
            return true;
        }

        if (_positionKeys.Count(key => key == PositionKey(_position.Fen)) >= 3)
        {
            _gameResult = "1/2-1/2";
            FinishGame("Ничья: троекратное повторение позиции.");
            return true;
        }

        if (IsInsufficientMaterial(_position.Fen))
        {
            _gameResult = "1/2-1/2";
            FinishGame("Ничья: недостаточно материала для мата.");
            return true;
        }

        return false;
    }

    private static bool IsInsufficientMaterial(string fen)
    {
        string boardText = fen.Split(' ')[0];
        var pieces = boardText.Where(char.IsLetter).Select(char.ToUpperInvariant)
            .Where(piece => piece != 'K').ToList();

        if (pieces.Count == 0)
            return true;
        if (pieces.Count == 1 && (pieces[0] == 'B' || pieces[0] == 'N'))
            return true;

        if (pieces.All(piece => piece == 'B'))
        {
            var board = ParseBoard(fen);
            var bishopColors = new List<int>();
            for (int row = 0; row < 8; row++)
            for (int col = 0; col < 8; col++)
            {
                if (char.ToUpperInvariant(board[row, col]) == 'B')
                    bishopColors.Add((row + col) % 2);
            }
            return bishopColors.Distinct().Count() <= 1;
        }
        return false;
    }

    private void FinishGame(string message)
    {
        _gameFinished = true;
        _gameActive = false;
        _clockTimer.Stop();
        GameStatusText.Text = message;
        SetStatus(message);
        UpdateTurnLabels();
    }

    private void UpdateTurnLabels()
    {
        if (_position is null)
            return;

        char side = SideToMove(_position.Fen);
        TurnText.Text = side == 'w' ? "Белые" : "Чёрные";
        RefreshClockText();
        TopStatusText.Text = _gameFinished ? "Партия завершена" : (side == (_humanIsWhite ? 'w' : 'b') ? "Твой ход" : "Ход Stockfish");
    }

    private void UpdateMoveList()
    {
        int fullMoves = (_sanMoves.Count + 1) / 2;
        GameStatusText.Text = _gameFinished ? GameStatusText.Text : $"Сделано ходов: {_sanMoves.Count} · Номер хода: {Math.Max(1, fullMoves)}";
    }

    private void ClockTimer_Tick(object? sender, EventArgs e)
    {
        if (!_gameActive || _gameFinished || _initialSeconds <= 0 || _position is null)
            return;

        if (SideToMove(_position.Fen) == 'w')
        {
            _whiteRemaining -= TimeSpan.FromSeconds(1);
            if (_whiteRemaining <= TimeSpan.Zero)
            {
                _whiteRemaining = TimeSpan.Zero;
                _gameResult = _humanIsWhite ? "0-1" : "1-0";
                FinishGame("Время белых закончилось.");
            }
        }
        else
        {
            _blackRemaining -= TimeSpan.FromSeconds(1);
            if (_blackRemaining <= TimeSpan.Zero)
            {
                _blackRemaining = TimeSpan.Zero;
                _gameResult = _humanIsWhite ? "1-0" : "0-1";
                FinishGame("Время чёрных закончилось.");
            }
        }
        RefreshClockText();
    }

    private void RefreshClockText()
    {
        WhiteClockText.Text = _initialSeconds <= 0 ? "—" : FormatClock(_whiteRemaining);
        BlackClockText.Text = _initialSeconds <= 0 ? "—" : FormatClock(_blackRemaining);
    }

    private static string FormatClock(TimeSpan value)
    {
        return value.TotalHours >= 1 ? value.ToString(@"h\:mm\:ss") : value.ToString(@"m\:ss");
    }

    private void UpdateEloExplanation()
    {
        if (EloExplanationText is null)
            return;

        int elo = (int)EloSlider.Value;
        EloExplanationText.Text = elo < 1320
            ? "Ниже 1320: Stockfish ослабляется случайным выбором легальных ходов."
            : "Используется ограничение силы Stockfish UCI_Elo.";
        OpponentEloText.Text = $"{elo} Elo";
    }

    private void SetEngineStatus(string text, bool connected)
    {
        EngineStatusText.Text = text;
        EngineStatusDot.Fill = connected
            ? new SolidColorBrush(Color.FromRgb(95, 190, 125))
            : new SolidColorBrush(Color.FromRgb(214, 158, 54));
    }

    private void SetStatus(string text)
    {
        TopStatusText.Text = text;
    }

    private async void NewGameButton_Click(object sender, RoutedEventArgs e) => await StartNewGameAsync();

    private async void ChooseEngineButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выбери Stockfish для Windows",
            Filter = "Stockfish (stockfish*.exe)|stockfish*.exe|Все EXE-файлы|*.exe",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
            await StartEngineAsync(dialog.FileName, startGame: true);
    }

    private async void RestartEngineButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_settings.EnginePath) || !File.Exists(_settings.EnginePath))
        {
            var dialog = new OpenFileDialog
            {
                Title = "Выбери Stockfish для Windows",
                Filter = "Stockfish (stockfish*.exe)|stockfish*.exe|Все EXE-файлы|*.exe",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) == true)
                await StartEngineAsync(dialog.FileName, startGame: true);
            return;
        }
        await StartEngineAsync(_settings.EnginePath, startGame: true);
    }

    private async void HintButton_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null || _position is null || _busy || _gameFinished)
            return;

        try
        {
            _busy = true;
            var result = await _engine.SearchAsync(_uciMoves, (int)ThinkTimeSlider.Value);
            _hintMove = result.BestMove == "0000" ? null : result.BestMove;
            RenderBoard();
            SetStatus(_hintMove is null ? "Подсказка недоступна." : $"Подсказка: {result.BestMove} · оценка {result.Evaluation}");
        }
        catch (Exception ex)
        {
            SetStatus($"Ошибка подсказки: {ex.Message}");
        }
        finally
        {
            _busy = false;
        }
    }

    private async void AnalyzeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null || _position is null || _busy)
            return;

        try
        {
            _busy = true;
            SetStatus("Анализирую текущую позицию…");
            var result = await _engine.SearchAsync(_uciMoves, Math.Max(1200, (int)ThinkTimeSlider.Value));
            SetStatus($"Оценка Stockfish: {result.Evaluation} · глубина {result.Depth} · лучший ход {result.BestMove}");
        }
        catch (Exception ex)
        {
            SetStatus($"Ошибка анализа: {ex.Message}");
        }
        finally
        {
            _busy = false;
        }
    }

    private async void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _engine is null || _uciMoves.Count == 0)
            return;

        try
        {
            _busy = true;
            int removeCount = Math.Min(2, _uciMoves.Count);
            _uciMoves.RemoveRange(_uciMoves.Count - removeCount, removeCount);
            _sanMoves.RemoveRange(_sanMoves.Count - removeCount, removeCount);
            if (_positionKeys.Count > _uciMoves.Count + 1)
                _positionKeys.RemoveRange(_uciMoves.Count + 1, _positionKeys.Count - (_uciMoves.Count + 1));
            if (_clockHistory.Count > _uciMoves.Count + 1)
                _clockHistory.RemoveRange(_uciMoves.Count + 1, _clockHistory.Count - (_uciMoves.Count + 1));

            if (_clockHistory.Count > 0)
            {
                var last = _clockHistory[^1];
                _whiteRemaining = last.White;
                _blackRemaining = last.Black;
            }

            _gameFinished = false;
            _gameActive = true;
            _gameResult = "*";
            _lastMoveFrom = _uciMoves.Count > 0 ? _uciMoves[^1][..2] : null;
            _lastMoveTo = _uciMoves.Count > 0 ? _uciMoves[^1][2..4] : null;
            await RefreshPositionAsync();
            CheckGameEnd();
            _clockTimer.Start();
            SetStatus("Последние ходы отменены.");
        }
        catch (Exception ex)
        {
            SetStatus($"Не удалось отменить ход: {ex.Message}");
        }
        finally
        {
            _busy = false;
            RenderBoard();
        }
    }

    private void CopyFenButton_Click(object sender, RoutedEventArgs e)
    {
        if (_position is null)
            return;
        Clipboard.SetText(_position.Fen);
        SetStatus("FEN скопирован в буфер обмена.");
    }

    private void SavePgnButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Сохранить шахматную партию",
            Filter = "PGN game (*.pgn)|*.pgn",
            FileName = $"ChessStudy-{DateTime.Now:yyyyMMdd-HHmm}.pgn"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        string white = _humanIsWhite ? "Player" : "Stockfish 19";
        string black = _humanIsWhite ? "Stockfish 19" : "Player";
        string date = DateTime.Now.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture);
        string timeControl = SelectedTag(TimeControlComboBox, "0:0").Replace(':', '+');
        var builder = new StringBuilder();
        builder.AppendLine("[Event \\"ChessStudy Pro game\\"]");
        builder.AppendLine("[Site \\"Local\\"]");
        builder.AppendLine($"[Date \\"{date}\\"]");
        builder.AppendLine($"[White \\"{white}\\"]");
        builder.AppendLine($"[Black \\"{black}\\"]");
        builder.AppendLine($"[Result \\"{_gameResult}\\"]");
        builder.AppendLine($"[TimeControl \\"{timeControl}\\"]");
        builder.AppendLine();
        for (int i = 0; i < _sanMoves.Count; i++)
        {
            if (i % 2 == 0)
                builder.Append($"{(i / 2) + 1}. ");
            builder.Append(_sanMoves[i]).Append(' ');
        }
        builder.Append(_gameResult);
        File.WriteAllText(dialog.FileName, builder.ToString());
        SetStatus("PGN сохранён.");
    }

    private void EloSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (EloTextBox is null)
            return;
        int elo = (int)Math.Round(EloSlider.Value);
        EloTextBox.Text = elo.ToString(CultureInfo.InvariantCulture);
        UpdateEloExplanation();
        _settings.BotElo = elo;
        SaveSettings();
    }

    private void EloTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(EloTextBox.Text, out int elo))
            EloSlider.Value = Math.Clamp(elo, 0, 3000);
        else
            EloTextBox.Text = ((int)EloSlider.Value).ToString(CultureInfo.InvariantCulture);
    }

    private void EloTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            EloTextBox_LostFocus(sender, new RoutedEventArgs());
            Keyboard.ClearFocus();
        }
    }

    private void ThinkTimeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ThinkTimeText is null)
            return;
        _settings.ThinkTimeMs = (int)Math.Round(ThinkTimeSlider.Value);
        ThinkTimeText.Text = $"{_settings.ThinkTimeMs} мс";
        SaveSettings();
    }

    private void Settings_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
            return;

        _settings.HumanSide = SelectedTag(SideComboBox, "white");
        _settings.TimeControl = SelectedTag(TimeControlComboBox, "600:0");
        _settings.Threads = int.TryParse(SelectedTag(ThreadsComboBox, "0"), out var threads) ? threads : 0;
        _settings.HashMb = int.TryParse(SelectedTag(HashComboBox, "256"), out var hash) ? hash : 256;
        _settings.BoardTheme = SelectedTag(BoardThemeComboBox, "classic");
        SaveSettings();
        RenderBoard();

        if (_gameActive && SelectedTag(SideComboBox, "white") != (_humanIsWhite ? "white" : "black"))
            SetStatus("Смена стороны применяется в следующей партии.");
        else
            SetStatus("Настройки сохранены. Для смены силы движка начни новую партию.");
    }

    private void VisualSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;

        _settings.ShowLegalMoves = LegalMovesCheckBox.IsChecked == true;
        _settings.ShowCoordinates = CoordinatesCheckBox.IsChecked == true;
        _settings.MoveSounds = SoundCheckBox.IsChecked == true;
        SaveSettings();
        RenderBoard();
    }
}
