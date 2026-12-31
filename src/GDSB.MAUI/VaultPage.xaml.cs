using System.ComponentModel;
using System.Runtime.CompilerServices;
using GDSB.MAUI.Services;
using GDSB.MAUI.ViewModels;
using GDSB.MAUI.Views;

namespace GDSB.MAUI;

public partial class VaultPage : ContentPage
{
    // Fração da altura da folha a partir da qual soltar o arrasto fecha em vez de voltar, e um
    // piso em dp para folhas curtas (poucos campos), onde uma fração pequena viraria só alguns
    // pixels e fecharia com quase nenhum arrasto.
    private const double SheetDismissFractionThreshold = 0.28;
    private const double SheetDismissMinThreshold = 80;
    private static readonly Color EditorScrimColor = Color.FromRgba(0, 0, 0, 0.6);

    private readonly VaultViewModel _viewModel;
    private readonly ILocalizationService _localization;

    // Janela em que os eventos foram assinados: guardada porque a propriedade Window já pode estar nula
    // quando a página sai, e a janela vive mais que a página.
    private Window? _subscribedWindow;

    private bool _isShowing;

#if WINDOWS
    private Platforms.Windows.WindowCloseGuard? _closeGuard;
#endif

    // TranslationY da folha quando o arrasto começou, e o último TotalY visto no Running - ver
    // comentário em OnEditorSheetPanUpdated sobre por que o Completed do Android não serve.
    private double _sheetPanStart;
    private double _sheetLastTotalY;

    private readonly Thickness _sheetPadding;

    public VaultPage(VaultViewModel viewModel, ILocalizationService localization)
    {
        InitializeComponent();
        _sheetPadding = EditorSheet.Padding;
        _viewModel = viewModel;
        _localization = localization;
        BindingContext = _viewModel;
        _viewModel.ToastRequested += OnToastRequested;
        _viewModel.SecretCreated += OnSecretCreated;
        _viewModel.SecretUpdated += OnSecretUpdated;
        _viewModel.SecretDeleted += OnSecretDeleted;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.FocusSearchRequested += OnFocusSearchRequested;
        _viewModel.CloseAppRequested += OnCloseAppRequested;
        _viewModel.Conflict.PropertyChanged += OnConflictPropertyChanged;
        TrashNoticeView.SizeChanged += OnTrashNoticeSizeChanged;
        TrashNoticeView.PropertyChanged += OnTrashNoticePropertyChanged;
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        _viewModel.OnSizeChanged(width);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        // O painel de ajuda só atende enquanto esta página está à vista: com Shell, a página
        // anterior continua carregada na pilha, e sem isso o "?" de uma tela abriria o painel da
        // outra também.
        HelpSheet.StartListening();

        _isShowing = true;
        SubscribeWindow();

#if ANDROID
        // O teclado virtual pode continuar aberto do Entry de senha da tela anterior
        // (Unlock/CreateVault) - fecha explicitamente ao entrar no cofre.
        Platforms.Android.KeyboardDismissal.Hide();
#endif

        await _viewModel.CheckOutsideChangeAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        HelpSheet.StopListening();
        _isShowing = false;
        UnsubscribeWindow();
        _viewModel.HideSecrets();
    }

    // O voltar do aparelho no Android (botão ou gesto) só passa por aqui, nunca pelo
    // BackButtonBehavior. Devolver false deixaria o Shell desempilhar a página, e com ela a edição.
    protected override bool OnBackButtonPressed()
    {
        if (HelpSheet.IsOpen)
            HelpSheet.Hide();
        else if (_viewModel.GoBackCommand.CanExecute(null))
            _viewModel.GoBackCommand.Execute(null);

        return true;
    }

    // Na primeira vez que o Shell mostra a página, OnAppearing roda antes de Window ser preenchida:
    // assinar só ali não assinava nada, e a senha mostrada grande continuava aberta na volta ao app.
    protected override void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);

        if (_isShowing && propertyName == nameof(Window))
            SubscribeWindow();
    }

    // Stopped, e não Deactivated: no Windows, Deactivated dispara só de clicar em outra janela, que é
    // justamente o que se faz para digitar lá a senha mostrada grande.
    private void SubscribeWindow()
    {
        UnsubscribeWindow();
        _subscribedWindow = Window;
        if (_subscribedWindow is not null)
        {
            _subscribedWindow.Stopped += OnWindowStopped;
            _subscribedWindow.Resumed += OnWindowReturned;
#if WINDOWS
            _subscribedWindow.Activated += OnWindowReturned;
#endif
        }

#if WINDOWS
        // Só enquanto o cofre está à vista: nas outras telas a janela fecha direto.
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

        _subscribedWindow.Stopped -= OnWindowStopped;
        _subscribedWindow.Resumed -= OnWindowReturned;
#if WINDOWS
        _subscribedWindow.Activated -= OnWindowReturned;
#endif
        _subscribedWindow = null;
    }

    private void OnWindowStopped(object? sender, EventArgs e) => _viewModel.HideSecrets();

    private async void OnWindowReturned(object? sender, EventArgs e) => await _viewModel.CheckOutsideChangeAsync();

    // A pessoa mandou fechar, foi perguntada e respondeu: agora fecha de verdade.
    private void OnCloseAppRequested(object? sender, EventArgs e)
    {
        var window = _subscribedWindow;
        if (window is null)
            return;

        UnsubscribeWindow();

        // Fora do clique que respondeu à pergunta: a janela não se desfaz por baixo do próprio botão.
        Dispatcher.Dispatch(() => Application.Current?.CloseWindow(window));
    }

    private void OnFocusSearchRequested(object? sender, EventArgs e)
    {
        // Com a pergunta ou o aviso de conflito abertos o campo de busca está coberto.
        if (_viewModel.IsConfirmingClose || _viewModel.Conflict.IsOpen)
            return;

        // Os dois layouts existem ao mesmo tempo na árvore - só o visível recebe o foco.
        var entry = _viewModel.IsWideLayout ? WideSearchEntry : CompactSearchEntry;
        entry.Focus();

#if WINDOWS
        (entry.Handler?.PlatformView as Microsoft.UI.Xaml.Controls.TextBox)?.SelectAll();
#endif
    }

#if WINDOWS
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        if (Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement element)
            return;

        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Key = global::Windows.System.VirtualKey.F,
            Modifiers = global::Windows.System.VirtualKeyModifiers.Control,
        };
        accelerator.Invoked += OnSearchAcceleratorInvoked;
        element.KeyboardAccelerators.Add(accelerator);

        // Sem isto o WinUI mostra um tooltip "Ctrl+F" ao pousar o mouse em qualquer ponto da página.
        element.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
    }

    private void OnSearchAcceleratorInvoked(
        Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        // Com outra página por cima na pilha do Shell, o atalho não é desta.
        if (Shell.Current?.CurrentPage != this)
            return;

        args.Handled = true;
        _viewModel.FocusSearchCommand.Execute(null);
    }
#endif

    // Os três selos, por cima da lista já atualizada. Só chegam aqui quando a gravação no
    // arquivo deu certo - ver os eventos correspondentes no VaultViewModel.
    // S2325 ("make static") é falso positivo: SealOverlay e Toast são elementos nomeados do XAML
    // (campos de instância gerados por InitializeComponent), mas o Sonar não resolve esse tipo de
    // campo gerado - mesmo caso de HasErrorMessage/CanInteract em VaultSettingsViewModel.
#pragma warning disable S2325
    private async void OnSecretCreated(object? sender, EventArgs e)
        => await SealOverlay.PlayAsync(LockSealMode.Create, _localization.Get("Seal_SecretCreated"), 760);

    private async void OnSecretUpdated(object? sender, EventArgs e)
        => await SealOverlay.PlayAsync(LockSealMode.Update, _localization.Get("Seal_SettingsSaved"), 620);

    private async void OnSecretDeleted(object? sender, EventArgs e)
        => await SealOverlay.PlayAsync(LockSealMode.Delete, _localization.Get("Seal_SecretDeleted"), 740);

    private async void OnToastRequested(object? sender, string message) => await Toast.ShowAsync(message);
#pragma warning restore S2325

    // Fechar pelo "X", pelo toque no scrim ou salvando não mexe em TranslationY - só o próprio
    // arrasto faz isso. Zerar aqui na reabertura (em vez de só ao final do arrasto) garante que os
    // quatro caminhos de fechar deixem a folha pronta pra próxima abertura, mesmo se o gesto tiver
    // sido interrompido de um jeito que ResetSheet não tenha rodado.
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VaultViewModel.IsCompactEditorOpen) && _viewModel.IsCompactEditorOpen)
            ResetSheet();

        // O painel de ajuda fica por cima de tudo: aberto, esconderia a pergunta.
        if (e.PropertyName == nameof(VaultViewModel.IsConfirmingClose) && _viewModel.IsConfirmingClose)
            HelpSheet.Hide();

        // Escolher outro filtro também é tocar fora do menu; aberto, ele gastaria o próximo voltar.
        if (e.PropertyName == nameof(VaultViewModel.IsTrashSelected) && !_viewModel.IsTrashSelected)
            _viewModel.CloseTrashMenu();
    }

    private void OnTrashNoticeSizeChanged(object? sender, EventArgs e) => MakeRoomForTrashNotice();

    private void OnTrashNoticePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsVisible))
            MakeRoomForTrashNotice();
    }

    // Com o aviso à vista, listas e editor terminam acima dele, e o toast comum sobe.
#pragma warning disable S2325
    private void MakeRoomForTrashNotice()
    {
        var room = TrashNoticeView.IsVisible ? Math.Max(0, TrashNoticeView.Height) : 0;
        var margin = new Thickness(0, 0, 0, room);

        CompactListHost.Margin = margin;
        WideListHost.Margin = margin;
        WideDetailHost.Margin = margin;
        EditorSheet.Padding = new Thickness(
            _sheetPadding.Left, _sheetPadding.Top, _sheetPadding.Right, _sheetPadding.Bottom + room);
        Toast.TranslationY = -Math.Max(0, room - TrashNoticeView.BottomGap);
    }
#pragma warning restore S2325

    private void OnConflictPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(VaultConflictViewModel.IsOpen) || !_viewModel.Conflict.IsOpen)
            return;

        HelpSheet.Hide();

#if ANDROID
        // Com o teclado aberto o aviso ficaria espremido no que sobra da tela.
        Platforms.Android.KeyboardDismissal.Hide();
#endif
    }

    private async void OnEditorSheetPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        switch (e.StatusType)
        {
            case GestureStatus.Started:
                EditorSheet.CancelAnimations();
                _sheetPanStart = EditorSheet.TranslationY;
                _sheetLastTotalY = 0;

#if ANDROID
                // Fecha o teclado antes de começar a arrastar: com SafeAreaEdges="SoftInput" a
                // página encolhe/estica quando o teclado abre ou fecha, e deixar isso acontecer no
                // meio do arrasto reancoraria a folha embaixo do dedo.
                Platforms.Android.KeyboardDismissal.Hide();
#endif
                break;

            case GestureStatus.Running:
                _sheetLastTotalY = e.TotalY;
                ApplyEditorSheetOffset(Math.Max(0, _sheetPanStart + e.TotalY));
                break;

            // Canceled junto com Completed: no Android o gesto costuma terminar em Canceled quando
            // o sistema assume o toque no meio do caminho, e sem tratar isso a folha ficaria parada
            // onde o dedo a deixou.
            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                // TotalY chega zerado no Completed do Android - por isso o deslocamento final usa
                // o último valor visto no Running, não e.TotalY.
                await SettleEditorSheetAsync(Math.Max(0, _sheetPanStart + _sheetLastTotalY));
                break;
        }
    }

    // S2325 ("make static") é falso positivo em ApplyEditorSheetOffset/ResetSheet: os dois só
    // tocam EditorSheet e EditorSheetOverlay, campos de instância gerados por InitializeComponent
    // a partir do x:Name no XAML - o Sonar não resolve esse tipo de campo. Mesmo caso de
    // OnSecretCreated/OnSecretUpdated/OnSecretDeleted logo acima.
#pragma warning disable S2325
    private void ApplyEditorSheetOffset(double offset)
    {
        EditorSheet.TranslationY = offset;

        var height = EditorSheet.Height;
        var progress = height > 0 ? Math.Clamp(offset / height, 0, 1) : 0;
        EditorSheetOverlay.BackgroundColor = Color.FromRgba(0, 0, 0, 0.6 * (1 - progress));
    }

    private void ResetSheet()
    {
        EditorSheet.CancelAnimations();
        EditorSheet.TranslationY = 0;
        EditorSheetOverlay.BackgroundColor = EditorScrimColor;
    }
#pragma warning restore S2325

    private async Task SettleEditorSheetAsync(double offset)
    {
        var height = EditorSheet.Height;
        var threshold = Math.Max(SheetDismissMinThreshold, height * SheetDismissFractionThreshold);

        var dismiss = offset >= threshold;

        // Com algo não salvo a folha não sai: volta à posição aberta e a pergunta aparece.
        if (dismiss && !(_viewModel.IsEditingItem && _viewModel.Editor.IsDirty))
        {
            // Completa a saída antes de fechar de fato, senão o IsVisible=False do binding cortaria
            // a folha no meio da tela em vez de deixá-la terminar de sair.
            await EditorSheet.TranslateToAsync(0, height, 160, Easing.CubicIn);
        }
        else
        {
            await EditorSheet.TranslateToAsync(0, 0, 140, Easing.CubicOut);
        }

        if (dismiss)
            _viewModel.RequestCloseEditorCommand.Execute(null);

        ResetSheet();
    }
}
