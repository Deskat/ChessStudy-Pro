namespace ChessStudyPro.Native.Models;

public sealed class AppSettings
{
    public int BotElo { get; set; } = 1600;
    public string HumanSide { get; set; } = "white";
    public string TimeControl { get; set; } = "600:0";
    public int Threads { get; set; } = 0;
    public int HashMb { get; set; } = 256;
    public int ThinkTimeMs { get; set; } = 700;
    public bool ShowLegalMoves { get; set; } = true;
    public bool ShowCoordinates { get; set; } = true;
    public bool MoveSounds { get; set; } = false;
    public string BoardTheme { get; set; } = "classic";
    public string EnginePath { get; set; } = "";
}
