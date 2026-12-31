namespace GDSB.MAUI.Views;

public partial class ToastView : ContentView
{
    // O aviso de cópia traz o nome do item e o prazo da área de transferência: precisa de tempo
    // para ser lido.
    private static readonly TimeSpan VisibleFor = TimeSpan.FromSeconds(3.5);

    public static readonly BindableProperty MessageProperty = BindableProperty.Create(
        nameof(Message), typeof(string), typeof(ToastView), string.Empty,
        propertyChanged: (bindable, _, newValue) => ((ToastView)bindable).ToastLabel.Text = (string)newValue);

    private CancellationTokenSource? _showCts;
    private View? _actionView;

    public ToastView()
    {
        InitializeComponent();
    }

    // S2325 é falso positivo: uma bindable property não existe sem instância (ver SelectableChip), e
    // Host é elemento nomeado do XAML.
#pragma warning disable S2325
    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    /// <summary>Distância entre a caixa e a borda de baixo da tela.</summary>
    public double BottomGap => Host.Padding.Bottom;
#pragma warning restore S2325

    /// <summary>
    /// Ação à direita do texto. Com ela a caixa fica fixa, e quem decide quando aparece é o IsVisible.
    /// </summary>
    public View? ActionView
    {
        get => _actionView;
        set
        {
            _actionView = value;
            ShowWithAction(value);
        }
    }

    public async Task ShowAsync(string message)
    {
        if (_showCts is not null)
            await _showCts.CancelAsync();
        var cts = new CancellationTokenSource();
        _showCts = cts;

        Message = message;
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

#pragma warning disable S2325 // falso positivo: ToastBorder e ToastLabel são gerados do XAML, que o Sonar não vê
    // A coluna do texto é a que cede: um nome comprido quebra em linhas e a ação continua inteira.
    private void ShowWithAction(View? action)
    {
        if (action is null)
            return;

        Grid.SetColumn(action, 1);
        ToastLabel.VerticalOptions = LayoutOptions.Center;
        ToastBorder.Content = null;
        ToastBorder.Content = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
            ColumnSpacing = 8,
            Children = { ToastLabel, action },
        };
        ToastBorder.Padding = new Thickness(18, 4, 6, 4);
        ToastBorder.HorizontalOptions = LayoutOptions.Fill;
        ToastBorder.InputTransparent = false;
        ToastBorder.Opacity = 1;

        // Só a caixa recebe toque: o que está ao lado dela continua respondendo.
        Host.InputTransparent = true;
        Host.CascadeInputTransparent = false;
    }
#pragma warning restore S2325
}
