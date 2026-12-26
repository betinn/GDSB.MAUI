namespace GDSB.MAUI.Views;

public partial class ToastView : ContentView
{
    // O aviso de cópia traz o nome do item e o prazo da área de transferência: precisa de tempo
    // para ser lido.
    private static readonly TimeSpan VisibleFor = TimeSpan.FromSeconds(3.5);

    private CancellationTokenSource? _showCts;

    public ToastView()
    {
        InitializeComponent();
    }

    public async Task ShowAsync(string message)
    {
        if (_showCts is not null)
            await _showCts.CancelAsync();
        var cts = new CancellationTokenSource();
        _showCts = cts;

        ToastLabel.Text = message;
        await ToastBorder.FadeToAsync(1, 120);

        try
        {
            await Task.Delay(VisibleFor, cts.Token);
            await ToastBorder.FadeToAsync(0, 220);
        }
        catch (TaskCanceledException)
        {
            // Um novo toast chegou antes do delay acabar - a chamada nova assume o fade-out.
        }
    }
}
