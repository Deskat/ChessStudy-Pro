namespace ChessStudyPro.Native;

public partial class PromotionDialog : System.Windows.Window
{
    public string SelectedPiece { get; private set; } = "q";

    public PromotionDialog(bool white)
    {
        InitializeComponent();
        QueenButton.Content = white ? "♕" : "♛";
        RookButton.Content = white ? "♖" : "♜";
        BishopButton.Content = white ? "♗" : "♝";
        KnightButton.Content = white ? "♘" : "♞";
    }

    private void Choose(string piece)
    {
        SelectedPiece = piece;
        DialogResult = true;
        Close();
    }

    private void Queen_Click(object sender, System.Windows.RoutedEventArgs e) => Choose("q");
    private void Rook_Click(object sender, System.Windows.RoutedEventArgs e) => Choose("r");
    private void Bishop_Click(object sender, System.Windows.RoutedEventArgs e) => Choose("b");
    private void Knight_Click(object sender, System.Windows.RoutedEventArgs e) => Choose("n");
}
