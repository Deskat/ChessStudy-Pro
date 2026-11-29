using System.Diagnostics;
using System.IO;

namespace ChessSolo;

public sealed class StockfishEngine : IDisposable
{
    private readonly string _enginePath;
    private readonly object _sync = new();
    private readonly object _writeSync = new();
    private readonly SemaphoreSlim _operation = new(1, 1);
    private Process? _process;
    private TaskCompletionSource<string>? _pending;
    private Func<string, bool>? _pendingMatcher;
    private readonly Dictionary<int, (int Depth, string Move)> _candidates = new();

    public StockfishEngine(string enginePath) => _enginePath = enginePath;

    public async Task<string> GetBestMoveAsync(string fen, int elo, int threads, int hashMb, IReadOnlyList<string> legalMoves)
    {
        await _operation.WaitAsync();
        try
        {
            await EnsureStartedAsync();
            lock (_sync) _candidates.Clear();

            var lowStrength = elo < 1320;
            SendOption("Threads", Math.Clamp(threads, 1, 32).ToString());
            SendOption("Hash", Math.Clamp(hashMb, 16, 2048).ToString());
            SendOption("MultiPV", lowStrength ? "8" : "1");
            SendOption("UCI_LimitStrength", lowStrength ? "false" : "true");
            if (lowStrength) SendOption("Skill Level", "0");
            else SendOption("UCI_Elo", Math.Clamp(elo, 1320, 3000).ToString());

            await SendAndWaitAsync("isready", line => line == "readyok");
            Write("position fen " + fen);
            var result = await SendAndWaitAsync("go movetime 900",
                line => line.StartsWith("bestmove ", StringComparison.Ordinal));
            var parts = result.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var best = parts.Length > 1 ? parts[1] : "(none)";
            if (best == "(none)" || best == "0000" || !lowStrength) return best;

            if (elo < 400 && legalMoves.Count > 0)
                return legalMoves[Random.Shared.Next(legalMoves.Count)];

            List<(int Index, string Move)> candidates;
            lock (_sync)
            {
                candidates = _candidates.OrderBy(x => x.Key)
                    .Select(x => (x.Key, x.Value.Move))
                    .Where(x => !string.IsNullOrWhiteSpace(x.Move)).ToList();
            }
            if (candidates.Count == 0) return best;

            var count = elo < 700 ? 8 : elo < 950 ? 5 : 3;
            var pool = candidates.Take(count).ToList();
            var spread = elo < 700 ? 0.75 : elo < 950 ? 1.15 : 2.0;
            var index = Math.Clamp((int)(Math.Pow(Random.Shared.NextDouble(), spread) * pool.Count), 0, pool.Count - 1);
            return pool[index].Move;
        }
        finally { _operation.Release(); }
    }

    private async Task EnsureStartedAsync()
    {
        if (_process is { HasExited: false }) return;
        if (!File.Exists(_enginePath))
            throw new FileNotFoundException("Не найден Stockfish. Проверьте путь к движку в настройках.", _enginePath);

        var info = new ProcessStartInfo
        {
            FileName = _enginePath,
            WorkingDirectory = Path.GetDirectoryName(_enginePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true
        };
        _process = new Process { StartInfo = info, EnableRaisingEvents = true };
        _process.OutputDataReceived += OnOutput;
        _process.ErrorDataReceived += (_, _) => { };
        if (!_process.Start()) throw new InvalidOperationException("Не удалось запустить Stockfish.");
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        await SendAndWaitAsync("uci", line => line == "uciok");
        await SendAndWaitAsync("isready", line => line == "readyok");
    }

    private void OnOutput(object sender, DataReceivedEventArgs args)
    {
        var line = args.Data;
        if (string.IsNullOrWhiteSpace(line)) return;

        if (line.StartsWith("info ", StringComparison.Ordinal) && line.Contains(" pv ", StringComparison.Ordinal))
        {
            var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var d = Array.IndexOf(p, "depth");
            var m = Array.IndexOf(p, "multipv");
            var v = Array.IndexOf(p, "pv");
            if (d >= 0 && m >= 0 && v >= 0 && d + 1 < p.Length && m + 1 < p.Length && v + 1 < p.Length &&
                int.TryParse(p[d + 1], out var depth) && int.TryParse(p[m + 1], out var multi))
            {
                lock (_sync)
                {
                    if (!_candidates.TryGetValue(multi, out var old) || depth >= old.Depth)
                        _candidates[multi] = (depth, p[v + 1]);
                }
            }
        }

        TaskCompletionSource<string>? completion = null;
        lock (_sync)
        {
            if (_pending != null && _pendingMatcher?.Invoke(line) == true)
            {
                completion = _pending;
                _pending = null;
                _pendingMatcher = null;
            }
        }
        completion?.TrySetResult(line);
    }

    private void SendOption(string name, string value) => Write($"setoption name {name} value {value}");

    private void Write(string command)
    {
        var process = _process;
        if (process == null || process.HasExited) throw new InvalidOperationException("Stockfish не запущен.");
        lock (_writeSync)
        {
            process.StandardInput.WriteLine(command);
            process.StandardInput.Flush();
        }
    }

    private async Task<string> SendAndWaitAsync(string command, Func<string, bool> matcher)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync) { _pending = tcs; _pendingMatcher = matcher; }
        try
        {
            Write(command);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return await tcs.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("Stockfish не ответил вовремя. Попробуйте перезапустить партию.");
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_pending, tcs)) { _pending = null; _pendingMatcher = null; }
            }
        }
    }

    public void Dispose()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                lock (_writeSync)
                {
                    _process.StandardInput.WriteLine("quit");
                    _process.StandardInput.Flush();
                }
                if (!_process.WaitForExit(1200)) _process.Kill(true);
            }
        }
        catch { }
        finally { _process?.Dispose(); _process = null; _operation.Dispose(); }
    }
}