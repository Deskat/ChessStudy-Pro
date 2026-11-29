using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using ChessDotNet;

namespace ChessSolo;

public partial class MainWindow : Window
{
    private AppSettings _settings = SettingsStore.Load();
    private ChessGame _game = new();
    private readonly List<string> _uciMoves = new();
    private readonly DispatcherTimer _clockTimer;
    private UniformGrid _boardGrid = new();
    private ListBox _history = new();
    private TextBlock _statusText = new();
    private TextBlock _ratingText = new();
    private TextBlock _topClock = new();
    private TextBlock _bottomClock = new();
    private TextBlock _topName = new();
    private TextBlock _bottomName = new();
    private string? _selectedSquare;
    private string? _lastFrom;
    private string? _lastTo;
    private HashSet<string> _legalTargets = new();
    private StockfishEngine? _engine;
    private bool _botThinking;
    private bool _gameFinished;
    private bool _clockEnabled;
    private int _incrementSeconds;
    private TimeSpan _whiteTime;
    private TimeSpan _blackTime;

    public MainWindow()
    {
        InitializeComponent();
        BuildInterface();
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += ClockTick;
        StartNewGame();

        Closing += (_, _) =>
        {
            _clockTimer.Stop();
            _engine?.Dispose();
        };
    }

    private void BuildInterface()
    {
        Root.Children.Clear();
        var outer = new Grid { Margin = new Thickness(22) };
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.Children.Add(outer);

        var header = new Grid { Margin = new Thickness(0, 0, 0, 20) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var brand = new StackPanel();
        brand.Children.Add(new TextBlock { Text = "CHESSOLO", FontSize = 23, FontWeight = FontWeights.ExtraBold, Foreground = Brushes.White });
        brand.Children.Add(new TextBlock { Text = "Тренировка против Stockfish", FontSize = 12, Foreground = Brush("#9AA99E"), Margin = new Thickness(1, 2, 0, 0) });
        header.Children.Add(brand);

        var headerButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var newGame = MakeButton("Новая партия", "#5C8B39");
        newGame.Margin = new Thickness(0, 0, 10, 0);
        newGame.Click += (_, _) => StartNewGame();
        headerButtons.Children.Add(newGame);
        var settings = MakeButton("Настройки", "#29372E");
        settings.Click += OpenSettings;
        headerButtons.Children.Add(settings);
        Grid.SetColumn(headerButtons, 1);
        header.Children.Add(headerButtons);
        outer.Children.Add(header);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 620 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        Grid.SetRow(body, 1);
        outer.Children.Add(body);

        var playArea = new Grid { Margin = new Thickness(0, 0, 22, 0) };
        playArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        playArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        playArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.Children.Add(playArea);
        playArea.Children.Add(BuildPlayerCard(true));

        var boardFrame = new Border
        {
            Width = 640,
            Height = 640,
            Background = Brush("#202B24"),
            BorderBrush = Brush("#35453A"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(4),
            Child = _boardGrid = new UniformGrid { Rows = 8, Columns = 8 }
        };
        var boardView = new Viewbox { Child = boardFrame, Stretch = Stretch.Uniform, MaxWidth = 650, MaxHeight = 650 };
        var boardHolder = new Grid { Margin = new Thickness(0, 12, 0, 12), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        boardHolder.Children.Add(boardView);
        Grid.SetRow(boardHolder, 1);
        playArea.Children.Add(boardHolder);

        var bottomCard = BuildPlayerCard(false);
        Grid.SetRow(bottomCard, 2);
        playArea.Children.Add(bottomCard);

        var side = new Border { Background = Brush("#19231E"), CornerRadius = new CornerRadius(12), Padding = new Thickness(18) };
        Grid.SetColumn(side, 1);
        body.Children.Add(side);

        var sideScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var panel = new StackPanel();
        sideScroll.Content = panel;
        side.Child = sideScroll;

        panel.Children.Add(new TextBlock { Text = "ПАРТИЯ", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brush("#9AA99E"), Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(new TextBlock { Text = "Твой единственный соперник", FontSize = 19, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "Stockfish 19 · локальный движок", FontSize = 12, Foreground = Brush("#A2B0A6"), Margin = new Thickness(0, 4, 0, 18) });

        panel.Children.Add(new TextBlock { Text = "УРОВЕНЬ СОПЕРНИКА", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brush("#9AA99E") });
        _ratingText = new TextBlock { FontSize = 32, FontWeight = FontWeights.Bold, Foreground = Brush("#9BCB6A"), Margin = new Thickness(0, 2, 0, 2) };
        panel.Children.Add(_ratingText);
        panel.Children.Add(new TextBlock { Text = "Настраивается от 0 до 3000", FontSize = 11, Foreground = Brush("#A2B0A6"), Margin = new Thickness(0, 0, 0, 18) });

        _statusText = new TextBlock
        {
            Text = "Готов к игре", FontSize = 13, Foreground = Brush("#D8E2DA"),
            TextWrapping = TextWrapping.Wrap, Background = Brush("#202D24"),
            Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 16)
        };
        panel.Children.Add(_statusText);

        var undo = MakeButton("Отменить ход", "#34463A");
        undo.Margin = new Thickness(0, 0, 0, 8);
        undo.Click += UndoMove;
        panel.Children.Add(undo);

        var resign = MakeButton("Сдаться", "#563B35");
        resign.Click += Resign;
        panel.Children.Add(resign);

        panel.Children.Add(new Border { Height = 1, Background = Brush("#334238"), Margin = new Thickness(0, 18, 0, 14) });
        panel.Children.Add(new TextBlock { Text = "ХОДЫ", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brush("#9AA99E"), Margin = new Thickness(0, 0, 0, 9) });

        _history = new ListBox
        {
            Height = 280, Background = Brush("#151E18"), Foreground = Brush("#E0E8E2"),
            BorderThickness = new Thickness(0), FontSize = 13, Padding = new Thickness(8)
        };
        panel.Children.Add(_history);

        panel.Children.Add(new TextBlock
        {
            Text = "Игра полностью локальная. Подключение к Chess.com и интернет для ходов не нужны.",
            FontSize = 11, Foreground = Brush("#8F9E93"), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 18, 0, 0)
        });

        UpdateLabels();
        RefreshBoard();
    }

    private Border BuildPlayerCard(bool bot)
    {
        var card = new Border { Background = Brush("#19231E"), CornerRadius = new CornerRadius(9), Padding = new Thickness(13, 9, 13, 9) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var avatar = new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(19),
            Background = bot ? Brush("#334B3B") : Brush("#34485A"),
            Child = new TextBlock
            {
                Text = bot ? "♞" : "♙", FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 25,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brushes.White
            }
        };
        grid.Children.Add(avatar);

        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = bot ? "Stockfish 19" : "Ты", FontSize = 14, FontWeight = FontWeights.Bold };
        var meta = new TextBlock { Text = bot ? "Компьютер" : "Белые", FontSize = 11, Foreground = Brush("#A1B0A5") };
        labels.Children.Add(name);
        labels.Children.Add(meta);
        Grid.SetColumn(labels, 1);
        grid.Children.Add(labels);

        var clock = new TextBlock
        {
            Text = "10:00", FontSize = 21, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 2, 0)
        };
        Grid.SetColumn(clock, 2);
        grid.Children.Add(clock);

        if (bot) { _topName = name; _topClock = clock; }
        else { _bottomName = name; _bottomClock = clock; }
        card.Child = grid;
        return card;
    }

    private void StartNewGame()
    {
        _game = new ChessGame();
        _uciMoves.Clear();
        _selectedSquare = null;
        _lastFrom = null;
        _lastTo = null;
        _legalTargets.Clear();
        _botThinking = false;
        _gameFinished = false;
        ResetClock();
        UpdateLabels();
        RefreshBoard();
        UpdateHistory();
        SetStatus("Партия началась. Твой ход.");
        _clockTimer.Start();
        if (_settings.PlayAsBlack) _ = PlayBotMoveAsync();
    }

    private void ResetClock()
    {
        var parts = _settings.TimeControl.Split('+', StringSplitOptions.TrimEntries);
        var minutes = 0;
        _clockEnabled = parts.Length == 2 && int.TryParse(parts[0], out minutes) && minutes > 0;
        _incrementSeconds = parts.Length == 2 && int.TryParse(parts[1], out var increment) ? increment : 0;
        var initial = _clockEnabled ? TimeSpan.FromMinutes(minutes) : TimeSpan.Zero;
        _whiteTime = initial;
        _blackTime = initial;
        UpdateClockText();
    }

    private void ClockTick(object? sender, EventArgs e)
    {
        if (!_clockEnabled || _gameFinished) return;
        if (_game.WhoseTurn == Player.White) _whiteTime -= TimeSpan.FromSeconds(1);
        else _blackTime -= TimeSpan.FromSeconds(1);

        if (_whiteTime <= TimeSpan.Zero || _blackTime <= TimeSpan.Zero)
        {
            if (_whiteTime < TimeSpan.Zero) _whiteTime = TimeSpan.Zero;
            if (_blackTime < TimeSpan.Zero) _blackTime = TimeSpan.Zero;
            _gameFinished = true;
            _clockTimer.Stop();
            var winner = _whiteTime == TimeSpan.Zero ? "чёрные" : "белые";
            SetStatus("Время вышло. Победили " + winner + ".");
        }
        UpdateClockText();
    }

    private void UpdateClockText()
    {
        if (_topClock == null || _bottomClock == null) return;
        if (!_clockEnabled) { _topClock.Text = "∞"; _bottomClock.Text = "∞"; return; }
        _topClock.Text = FormatTime(_settings.PlayAsBlack ? _whiteTime : _blackTime);
        _bottomClock.Text = FormatTime(_settings.PlayAsBlack ? _blackTime : _whiteTime);
    }

    private static string FormatTime(TimeSpan time) =>
        $"{(int)Math.Max(0, time.TotalMinutes):00}:{Math.Max(0, time.Seconds):00}";

    private async Task PlayBotMoveAsync()
    {
        if (_gameFinished || _botThinking) return;
        var botColor = _settings.PlayAsBlack ? Player.White : Player.Black;
        if (_game.WhoseTurn != botColor) return;

        _botThinking = true;
        SetStatus("Stockfish думает…");
        try
        {
            var enginePath = string.IsNullOrWhiteSpace(_settings.EnginePath)
                ? System.IO.Path.Combine(AppContext.BaseDirectory, "Engine", "stockfish.exe")
                : _settings.EnginePath;
            _engine ??= new StockfishEngine(enginePath);
            var legal = _game.GetValidMoves(_game.WhoseTurn).Select(MoveToUci).ToList();
            var move = await _engine.GetBestMoveAsync(_game.GetFen(), _settings.Elo, _settings.Threads, _settings.HashMb, legal);

            if (_gameFinished) return;
            if (move is "(none)" or "0000") { CheckGameEnd(); return; }
            ApplyUciMove(move);
            if (!_gameFinished) SetStatus("Твой ход.");
        }
        catch (Exception ex)
        {
            SetStatus("Не удалось запустить движок: " + ex.Message);
            MessageBox.Show(this, ex.Message, "Ошибка Stockfish", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _botThinking = false;
            RefreshBoard();
            UpdateLabels();
        }
    }

    private async void OnSquareClick(object sender, RoutedEventArgs e)
    {
        if (_gameFinished || _botThinking) return;
        if (sender is not Button button || button.Tag is not string square) return;

        var userColor = _settings.PlayAsBlack ? Player.Black : Player.White;
        if (_game.WhoseTurn != userColor) return;

        if (_selectedSquare != null && _legalTargets.Contains(square))
        {
            var sourcePiece = _game.GetPieceAt(new Position(_selectedSquare));
            char? promotion = null;
            if (sourcePiece != null && (sourcePiece.GetFenCharacter() == 'P' || sourcePiece.GetFenCharacter() == 'p') && (square[1] == '8' || square[1] == '1'))
                promotion = 'Q';

            var from = _selectedSquare;
            var move = new Move(from, square, userColor, promotion);
            var type = _game.MakeMove(move, false);
            if (type == MoveType.Invalid) { SetStatus("Этот ход недопустим."); return; }

            RecordMove(from, square, promotion);
            _selectedSquare = null;
            _legalTargets.Clear();
            AfterMove(userColor);
            RefreshBoard();
            if (!CheckGameEnd()) await PlayBotMoveAsync();
            return;
        }

        var piece = _game.GetPieceAt(new Position(square));
        if (piece != null && piece.Owner == userColor)
        {
            if (_selectedSquare == square) { _selectedSquare = null; _legalTargets.Clear(); }
            else
            {
                _selectedSquare = square;
                _legalTargets = _game.GetValidMoves(new Position(square))
                    .Select(move => move.NewPosition.ToString().ToLowerInvariant()).ToHashSet();
            }
        }
        else { _selectedSquare = null; _legalTargets.Clear(); }
        RefreshBoard();
    }

    private void ApplyUciMove(string uci)
    {
        if (uci.Length < 4) throw new InvalidOperationException("Stockfish вернул некорректный ход: " + uci);
        var from = uci[..2].ToLowerInvariant();
        var to = uci.Substring(2, 2).ToLowerInvariant();
        char? promotion = uci.Length > 4 ? char.ToUpperInvariant(uci[4]) : null;
        var mover = _game.WhoseTurn;
        var type = _game.MakeMove(new Move(from, to, mover, promotion), false);
        if (type == MoveType.Invalid) throw new InvalidOperationException("Движок вернул недопустимый ход: " + uci);
        RecordMove(from, to, promotion);
        _selectedSquare = null;
        _legalTargets.Clear();
        AfterMove(mover);
        RefreshBoard();
        CheckGameEnd();
    }

    private void RecordMove(string from, string to, char? promotion)
    {
        var uci = from + to + (promotion.HasValue ? char.ToLowerInvariant(promotion.Value).ToString() : "");
        _uciMoves.Add(uci.ToLowerInvariant());
        _lastFrom = from;
        _lastTo = to;
        UpdateHistory();
        UpdateLabels();
    }

    private void AfterMove(Player mover)
    {
        if (_clockEnabled)
        {
            if (mover == Player.White) _whiteTime += TimeSpan.FromSeconds(_incrementSeconds);
            else _blackTime += TimeSpan.FromSeconds(_incrementSeconds);
        }
        UpdateClockText();
    }

    private bool CheckGameEnd()
    {
        if (_game.IsCheckmated(_game.WhoseTurn))
        {
            _gameFinished = true;
            _clockTimer.Stop();
            var winner = _game.WhoseTurn == Player.White ? Player.Black : Player.White;
            var userColor = _settings.PlayAsBlack ? Player.Black : Player.White;
            SetStatus(winner == userColor ? "Мат! Ты выиграл." : "Мат. Победил Stockfish.");
            return true;
        }
        if (_game.IsDraw())
        {
            _gameFinished = true;
            _clockTimer.Stop();
            SetStatus("Ничья.");
            return true;
        }
        return false;
    }

    private void UndoMove(object sender, RoutedEventArgs e)
    {
        if (_botThinking || _uciMoves.Count == 0) return;
        var remove = Math.Min(2, _uciMoves.Count);
        _uciMoves.RemoveRange(_uciMoves.Count - remove, remove);
        RebuildGame();
        _gameFinished = false;
        _selectedSquare = null;
        _legalTargets.Clear();
        ResetClock();
        _clockTimer.Start();
        RefreshBoard();
        UpdateHistory();
        UpdateLabels();
        SetStatus("Последний ход отменён.");
        var botColor = _settings.PlayAsBlack ? Player.White : Player.Black;
        if (_game.WhoseTurn == botColor) _ = PlayBotMoveAsync();
    }

    private void RebuildGame()
    {
        _game = new ChessGame();
        _lastFrom = null;
        _lastTo = null;
        foreach (var uci in _uciMoves)
        {
            var from = uci[..2];
            var to = uci.Substring(2, 2);
            char? promotion = uci.Length > 4 ? char.ToUpperInvariant(uci[4]) : null;
            if (_game.MakeMove(new Move(from, to, _game.WhoseTurn, promotion), false) == MoveType.Invalid) break;
            _lastFrom = from;
            _lastTo = to;
        }
    }

    private void Resign(object sender, RoutedEventArgs e)
    {
        if (_gameFinished || _botThinking) return;
        if (MessageBox.Show(this, "Завершить партию и сдаться?", "Сдаться", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _gameFinished = true;
        _clockTimer.Stop();
        SetStatus("Партия завершена. Ты сдался.");
    }

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_settings) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        var oldEnginePath = _settings.EnginePath;
        _settings = dialog.Settings;
        SettingsStore.Save(_settings);
        if (!string.Equals(oldEnginePath, _settings.EnginePath, StringComparison.OrdinalIgnoreCase))
        {
            _engine?.Dispose();
            _engine = null;
        }
        StartNewGame();
    }

    private void RefreshBoard()
    {
        if (_boardGrid == null) return;
        _boardGrid.Children.Clear();
        for (var row = 0; row < 8; row++)
        {
            for (var col = 0; col < 8; col++)
            {
                var flipped = _settings.PlayAsBlack;
                var file = flipped ? 7 - col : col;
                var rank = flipped ? row + 1 : 8 - row;
                var square = ((char)('a' + file)).ToString() + rank;
                var piece = _game.GetPieceAt(new Position(square));
                var isLight = (row + col) % 2 == 0;
                var background = GetSquareBrush(isLight);
                if (square == _lastFrom || square == _lastTo) background = Brush("#B8C56A");
                if (_selectedSquare == square) background = Brush("#E4D36B");

                var content = new Grid();
                if (piece != null)
                {
                    var fenPiece = piece.GetFenCharacter();
                    content.Children.Add(new TextBlock
                    {
                        Text = PieceGlyph(fenPiece),
                        FontFamily = new FontFamily("Segoe UI Symbol"),
                        FontSize = 58,
                        Foreground = char.IsUpper(fenPiece) ? Brush("#F8F8EF") : Brush("#202621"),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Effect = new DropShadowEffect
                        {
                            Color = char.IsUpper(fenPiece) ? Colors.Black : Colors.White,
                            Opacity = 0.34, BlurRadius = 2, ShadowDepth = 1
                        }
                    });
                }

                if (_settings.ShowLegalMoves && _legalTargets.Contains(square))
                {
                    var targetPiece = _game.GetPieceAt(new Position(square));
                    content.Children.Add(new Ellipse
                    {
                        Width = targetPiece == null ? 18 : 46,
                        Height = targetPiece == null ? 18 : 46,
                        Stroke = targetPiece == null ? Brushes.Transparent : Brush("#526A35"),
                        StrokeThickness = targetPiece == null ? 0 : 5,
                        Fill = targetPiece == null ? Brush("#667E5A") : Brushes.Transparent,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false
                    });
                }

                if (_settings.ShowCoordinates && (col == 0 || row == 7))
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = col == 0 ? rank.ToString() : ((char)('a' + file)).ToString(),
                        FontSize = 10, FontWeight = FontWeights.Bold,
                        Foreground = isLight ? Brush("#65755F") : Brush("#DCE4D7"),
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(4, 0, 0, 2), IsHitTestVisible = false
                    });
                }

                var cell = new Button
                {
                    Tag = square, Content = content, Background = background,
                    BorderThickness = new Thickness(0), Padding = new Thickness(0),
                    Focusable = false, Cursor = Cursors.Hand
                };
                cell.Click += OnSquareClick;
                _boardGrid.Children.Add(cell);
            }
        }
        UpdateClockText();
        UpdateLabels();
    }

    private Brush GetSquareBrush(bool isLight) => _settings.BoardTheme switch
    {
        "Коричневая" => Brush(isLight ? "#E9D5B5" : "#A87952"),
        "Синяя" => Brush(isLight ? "#DCE7E8" : "#66899A"),
        _ => Brush(isLight ? "#E8EEDB" : "#769656")
    };

    private static string PieceGlyph(char fen) => fen switch
    {
        'K' => "♔", 'Q' => "♕", 'R' => "♖", 'B' => "♗", 'N' => "♘", 'P' => "♙",
        'k' => "♚", 'q' => "♛", 'r' => "♜", 'b' => "♝", 'n' => "♞", 'p' => "♟",
        _ => ""
    };

    private static string MoveToUci(Move move)
    {
        var uci = move.OriginalPosition.ToString().ToLowerInvariant() +
                  move.NewPosition.ToString().ToLowerInvariant();
        if (move.Promotion.HasValue) uci += char.ToLowerInvariant(move.Promotion.Value);
        return uci;
    }

    private void UpdateHistory()
    {
        if (_history == null) return;
        var rows = new List<string>();
        for (var i = 0; i < _uciMoves.Count; i += 2)
        {
            var white = PrettyMove(_uciMoves[i]);
            var black = i + 1 < _uciMoves.Count ? PrettyMove(_uciMoves[i + 1]) : "";
            rows.Add($"{(i / 2) + 1,2}.  {white,-10} {black}");
        }
        _history.ItemsSource = rows;
        if (_history.Items.Count > 0) _history.ScrollIntoView(_history.Items[_history.Items.Count - 1]);
    }

    private static string PrettyMove(string move) =>
        move.Length >= 4 ? move[..2] + "–" + move.Substring(2, 2) : move;

    private void UpdateLabels()
    {
        if (_ratingText != null) _ratingText.Text = _settings.Elo.ToString("N0");
        var botColour = _settings.PlayAsBlack ? "белыми" : "чёрными";
        if (_topName != null) _topName.Text = "Stockfish 19 · " + botColour;
        if (_bottomName != null) _bottomName.Text = _settings.PlayAsBlack ? "Ты · чёрные" : "Ты · белые";
    }

    private void SetStatus(string message)
    {
        if (_statusText != null) _statusText.Text = message;
    }

    private static Button MakeButton(string label, string color) => new()
    {
        Content = label, MinWidth = 104, Height = 40, Padding = new Thickness(13, 6, 13, 6),
        Margin = new Thickness(0), Background = Brush(color), Foreground = Brushes.White,
        BorderThickness = new Thickness(0), FontSize = 12, FontWeight = FontWeights.SemiBold,
        Cursor = Cursors.Hand
    };

    private static SolidColorBrush Brush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));
}