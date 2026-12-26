using System.ComponentModel;
using System.Runtime.CompilerServices;
using GDSB.MAUI.Services;
using GDSB.MAUI.ViewModels;
using GDSB.MAUI.Views;

namespace GDSB.MAUI;

public partial class UnlockPage : ContentPage
{
    // Abaixo desta altura, a marca e os dois avisos juntos empurrariam o botão de abrir para fora.
    private const double BrandWithNoticesMinHeight = 780;

    private readonly UnlockViewModel _viewModel;
    private readonly IIncomingVaultFileService _incomingFiles;

    // Ligado do OnAppearing ao OnDisappearing. Ser a CurrentPage do Shell não basta: na volta do
    // bloqueio ela já é a atual antes de aparecer.
    private bool _hasAppeared;

    // Janela em que os eventos foram assinados: a propriedade Window já pode estar nula quando a
    // página sai.
    private Window? _subscribedWindow;

    // A biometria já foi pedida desde que a página apareceu ou o app saiu da frente.
    private bool _hasAskedBiometric;

#if WINDOWS
    private Platforms.Windows.WindowCloseGuard? _closeGuard;
#endif

    public UnlockPage(UnlockViewModel viewModel, IIncomingVaultFileService incomingFiles)
    {
        InitializeComponent();
        _incomingFiles = incomingFiles;
        _viewModel = viewModel;
        BindingContext = _viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.CloseAppRequested += OnCloseAppRequested;
        BrandMark.Drawable = new BrandMarkDrawable();
        // No botão a digital é branca e sem a crista curta, como no protótipo: em 18px
        // ela vira um risco solto.
        BiometricButtonIcon.Drawable = new FingerprintDrawable
        {
            Stroke = Colors.White,
            StrokeWidth = 1.7f,
            Compact = true,
        };
        VersionLabel.Text = $"v{AppInfo.Current.VersionString}";
    }

    // Assina enquanto a página tiver Handler, e não entre OnAppearing e OnDisappearing: o arquivo
    // também pode chegar com o cofre aberto, quando quem está na tela é outra página. Desassinar
    // antes de assinar evita a assinatura dupla numa troca de Handler.
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        _incomingFiles.Arrived -= OnIncomingFileArrived;
        if (Handler is not null)
            _incomingFiles.Arrived += OnIncomingFileArrived;
    }

    // Sempre pela fila da thread de UI, mesmo já estando nela: o aviso sai de dentro do
    // OnCreate/OnNewIntent da Activity, que precisa terminar antes. A ordem com o retorno ao
    // primeiro plano não é garantida: no MAUI o Window.Resumed pode disparar no onRestart, antes do
    // onNewIntent que publica o arquivo. O ViewModel cobre esse caso: arquivo que chega durante o
    // prompt de digital impede abrir o outro cofre.
    private void OnIncomingFileArrived(object? sender, EventArgs e) => Dispatcher.Dispatch(async () =>
    {
        // Uma página de uma janela já destruída continua assinada (o serviço é singleton) e não
        // pode responder no lugar da página viva.
        var application = Application.Current;
        if (application is null || Window is null || !application.Windows.Contains(Window))
            return;

        if (Window.Page is not Shell shell || shell.CurrentPage != this)
            await _viewModel.NotifyIncomingWhileVaultOpenAsync();
        else if (_hasAppeared)
            await _viewModel.InitializeAsync();

        // Atual mas ainda sem aparecer: nada a fazer aqui. O OnAppearing limpa a seleção e só então
        // consulta a caixa; retirar o arquivo agora o perderia.
    });

    // Mantém o conteúdo com pelo menos a altura visível: assim a linha "*" continua centralizando
    // o bloco de desbloqueio quando sobra espaço, e o ScrollView assume quando não cabe (janela
    // baixa no Windows, celular pequeno). Sem isto seria um ou outro - ou o conteúdo cola no topo
    // sempre, ou nunca rola.
    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);

        if (height > 0)
            UnlockContent.MinimumHeightRequest = Math.Max(0, height - RootScroll.Padding.VerticalThickness);

        FitBrand();
    }

    private void FitBrand() =>
        BrandBlock.IsVisible = !_viewModel.HasPendingDraft || Height >= BrandWithNoticesMinHeight;

    // Com o atalho na tela, ficar ocupada é o pedido de biometria, automático ou pelo botão.
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UnlockViewModel.IsBusy) && _viewModel is { IsBusy: true, ShowBiometricUnlock: true })
            _hasAskedBiometric = true;

        if (e.PropertyName == nameof(UnlockViewModel.HasPendingDraft))
            FitBrand();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.ClearPassword();
        _hasAppeared = true;
        _hasAskedBiometric = false;

        // Window.Resumed cobre o app voltando de background enquanto a UnlockPage já estava
        // "appeared" (não navegou pra fora e voltou) - sem isso, sair do app e voltar (trocar de
        // app, tela de apps recentes etc.) sem exceder o timeout do auto-lock não re-oferecia a
        // biometria sozinha, só funcionava quando a página fazia OnAppearing de verdade de novo.
        SubscribeWindow();

        await _viewModel.InitializeAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _hasAppeared = false;
        UnsubscribeWindow();
    }

    // Na primeira vez que o Shell mostra a página, OnAppearing roda antes de Window ser preenchida.
    protected override void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);

        if (_hasAppeared && propertyName == nameof(Window))
            SubscribeWindow();
    }

    private void SubscribeWindow()
    {
        UnsubscribeWindow();
        _subscribedWindow = Window;
        if (_subscribedWindow is not null)
        {
            _subscribedWindow.Resumed += OnWindowResumed;
            _subscribedWindow.Stopped += OnWindowStopped;
        }

#if WINDOWS
        // Só enquanto esta página está à vista: com o cofre aberto quem segura a janela é a VaultPage.
        _closeGuard = Platforms.Windows.WindowCloseGuard.Attach(_subscribedWindow, _viewModel.CanCloseApp);
#endif
    }

    private void UnsubscribeWindow()
    {
#if WINDOWS
        _closeGuard?.Dispose();
        _closeGuard = null;
#endif

        if (_subscribedWindow is null)
            return;

        _subscribedWindow.Resumed -= OnWindowResumed;
        _subscribedWindow.Stopped -= OnWindowStopped;
        _subscribedWindow = null;
    }

    private void OnWindowStopped(object? sender, EventArgs e) => _hasAskedBiometric = false;

    // No Windows, Resumed vem a cada vez que a janela recupera o foco, inclusive ao cancelar o próprio
    // Windows Hello: pedir de novo aí prenderia a pessoa no pedido.
    private async void OnWindowResumed(object? sender, EventArgs e) =>
        await _viewModel.InitializeAsync(mayPromptBiometric: !_hasAskedBiometric);

    // A pessoa mandou fechar, foi perguntada sobre o rascunho e escolheu descartar.
    private void OnCloseAppRequested(object? sender, EventArgs e)
    {
        var window = _subscribedWindow;
        if (window is null)
            return;

        UnsubscribeWindow();

        // Fora do clique que respondeu à pergunta: a janela não se desfaz por baixo do próprio botão.
        Dispatcher.Dispatch(() => Application.Current?.CloseWindow(window));
    }
}
