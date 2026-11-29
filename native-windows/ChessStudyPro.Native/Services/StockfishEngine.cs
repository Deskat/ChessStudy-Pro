using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace ChessStudyPro.Native.Services;

public sealed record EnginePosition(string Fen, string Checkers);
public sealed record EngineSearchResult(string BestMove, string Evaluation, int Depth);

public sealed class StockfishEngine : IDisposable
{
    private Process? _process;
    private Channel<string> _output = Channel.CreateUnbounded<string>();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly Regex PerftMove = new(@"^(?:info string\s+)?([a-h][1-8][a-h][1-8][qrbn]?):\s*\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BestMove = new(@"^bestmove\s+(\S+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DepthPattern = new(@"\bdepth\s+(\d+)", RegexOptions.Compiled);
    private static readonly Regex CpPattern = new(@"\bscore\s+cp\s+(-?\d+)", RegexOptions.Compiled);
    private static readonly Regex MatePattern = new(@"\bscore\s+mate\s+(-?\d+)", RegexOptions.Compiled);

    public bool IsRunning => _process is { HasExited: false };

    public async Task StartAsync(string executablePath)
    {
        if (!File.Exists(executablePath))
            throw new FileNotFoundException("Не найден файл Stockfish.", executablePath);

        DisposeProcess();
        _output = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = true
        });

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            CreateNoWindow = true
        };

        _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        _process.OutputDataReceived += (_, args) =>
        {
            if (args.Data is null)
                _output.Writer.TryComplete();
            else
                _output.Writer.TryWrite(args.Data);
        };

        if (!_process.Start())
            throw new InvalidOperationException("Windows не смог запустить Stockfish.");

        _process.BeginOutputReadLine();

        await _gate.WaitAsync();
        try
        {
            DrainOutput();
            Send("uci");
            await ReadUntilAsync(line => line.Trim() == "uciok", TimeSpan.FromSeconds(20));
            DrainOutput();
            Send("isready");
            await ReadUntilAsync(line => line.Trim() == "readyok", TimeSpan.FromSeconds(20));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ConfigureAsync(int elo, int threads, int hashMb)
    {
        await _gate.WaitAsync();
        try
        {
            EnsureRunning();
            Send($"setoption name Threads value {Math.Clamp(threads, 1, 64)}");
            Send($"setoption name Hash value {Math.Clamp(hashMb, 16, 4096)}");
            Send("setoption name MultiPV value 1");

            if (elo >= 1320)
            {
                Send("setoption name UCI_LimitStrength value true");
                Send($"setoption name UCI_Elo value {Math.Clamp(elo, 1320, 3000)}");
                Send("setoption name Skill Level value 20");
            }
            else
            {
                Send("setoption name UCI_LimitStrength value false");
                Send("setoption name Skill Level value 0");
            }

            Send("isready");
            await ReadUntilAsync(line => line.Trim() == "readyok", TimeSpan.FromSeconds(20));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<EnginePosition> GetPositionAsync(IReadOnlyList<string> moves)
    {
        await _gate.WaitAsync();
        try
        {
            EnsureRunning();
            DrainOutput();
            SendPosition(moves);
            Send("d");

            string? fen = null;
            string checkers = "";
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

            while (true)
            {
                var line = await _output.Reader.ReadAsync(timeout.Token);
                if (line.StartsWith("Fen:", StringComparison.OrdinalIgnoreCase))
                    fen = line["Fen:".Length..].Trim();
                if (line.StartsWith("Checkers:", StringComparison.OrdinalIgnoreCase))
                {
                    checkers = line["Checkers:".Length..].Trim();
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(fen))
                throw new InvalidOperationException("Stockfish не вернул FEN позиции.");

            return new EnginePosition(fen, checkers);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<List<string>> GetLegalMovesAsync(IReadOnlyList<string> moves)
    {
        await _gate.WaitAsync();
        try
        {
            EnsureRunning();
            DrainOutput();
            SendPosition(moves);
            Send("go perft 1");

            var legal = new List<string>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));

            while (true)
            {
                var line = await _output.Reader.ReadAsync(timeout.Token);
                var match = PerftMove.Match(line);
                if (match.Success)
                    legal.Add(match.Groups[1].Value.ToLowerInvariant());

                if (line.StartsWith("Nodes searched:", StringComparison.OrdinalIgnoreCase))
                    break;
            }

            return legal;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<EngineSearchResult> SearchAsync(IReadOnlyList<string> moves, int thinkTimeMs)
    {
        await _gate.WaitAsync();
        try
        {
            EnsureRunning();
            DrainOutput();
            SendPosition(moves);
            Send($"go movetime {Math.Clamp(thinkTimeMs, 100, 10000)}");

            var lines = new List<string>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(Math.Clamp(thinkTimeMs, 100, 10000) + 30000));

            string bestLine;
            while (true)
            {
                var line = await _output.Reader.ReadAsync(timeout.Token);
                lines.Add(line);
                if (line.StartsWith("bestmove ", StringComparison.OrdinalIgnoreCase))
                {
                    bestLine = line;
                    break;
                }
            }

            var best = BestMove.Match(bestLine);
            var evaluation = "—";
            var depth = 0;

            foreach (var line in lines)
            {
                var depthMatch = DepthPattern.Match(line);
                if (depthMatch.Success && int.TryParse(depthMatch.Groups[1].Value, out var parsedDepth))
                    depth = parsedDepth;

                var cp = CpPattern.Match(line);
                var mate = MatePattern.Match(line);

                if (cp.Success && int.TryParse(cp.Groups[1].Value, out var centipawns))
                    evaluation = $"{(centipawns >= 0 ? "+" : "")}{centipawns / 100.0:0.00}";
                else if (mate.Success)
                    evaluation = $"мат в {mate.Groups[1].Value}";
            }

            return new EngineSearchResult(best.Success ? best.Groups[1].Value.ToLowerInvariant() : "0000", evaluation, depth);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void SendPosition(IReadOnlyList<string> moves)
    {
        var command = moves.Count == 0
            ? "position startpos"
            : "position startpos moves " + string.Join(' ', moves);
        Send(command);
    }

    private void Send(string command)
    {
        EnsureRunning();
        _process!.StandardInput.WriteLine(command);
        _process.StandardInput.Flush();
    }

    private async Task<List<string>> ReadUntilAsync(Func<string, bool> predicate, TimeSpan timeout)
    {
        var lines = new List<string>();
        using var cts = new CancellationTokenSource(timeout);
        while (true)
        {
            var line = await _output.Reader.ReadAsync(cts.Token);
            lines.Add(line);
            if (predicate(line))
                return lines;
        }
    }

    private void DrainOutput()
    {
        while (_output.Reader.TryRead(out _)) { }
    }

    private void EnsureRunning()
    {
        if (_process is null || _process.HasExited)
            throw new InvalidOperationException("Stockfish не запущен. Выбери файл движка в настройках.");
    }

    public void Dispose()
    {
        try
        {
            if (IsRunning)
            {
                _process!.StandardInput.WriteLine("quit");
                _process.StandardInput.Flush();
                if (!_process.WaitForExit(1500))
                    _process.Kill(true);
            }
        }
        catch
        {
            try { if (IsRunning) _process!.Kill(true); } catch { }
        }
        finally
        {
            DisposeProcess();
            _gate.Dispose();
        }
    }

    private void DisposeProcess()
    {
        try
        {
            if (_process is not null)
            {
                if (!_process.HasExited)
                    _process.Kill(true);
                _process.Dispose();
            }
        }
        catch
        {
            // The engine may already have exited.
        }
        finally
        {
            _process = null;
        }
    }
}
