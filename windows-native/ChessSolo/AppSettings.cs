using System.IO;
using System.Text.Json;

namespace ChessSolo;

public sealed class AppSettings
{
    public int Elo { get; set; } = 1500;
    public bool PlayAsBlack { get; set; }
    public string TimeControl { get; set; } = "10 + 0";
    public int Threads { get; set; } = Math.Clamp(Environment.ProcessorCount, 1, 16);
    public int HashMb { get; set; } = 256;
    public string BoardTheme { get; set; } = "Зелёная";
    public bool ShowCoordinates { get; set; } = true;
    public bool ShowLegalMoves { get; set; } = true;
    public string EnginePath { get; set; } = "";

    public AppSettings Copy() => new()
    {
        Elo = Elo, PlayAsBlack = PlayAsBlack, TimeControl = TimeControl,
        Threads = Threads, HashMb = HashMb, BoardTheme = BoardTheme,
        ShowCoordinates = ShowCoordinates, ShowLegalMoves = ShowLegalMoves,
        EnginePath = EnginePath
    };
}

public static class SettingsStore
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChessSolo");
    private static readonly string SettingsFile = Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsFile)) return new AppSettings();
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile)) ?? new AppSettings();
        }
        catch { return new AppSettings(); }
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(SettingsFile,
            JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }
}