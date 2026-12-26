using System.ComponentModel;
using System.Runtime.CompilerServices;
using GDSB.MAUI.Services;
using GDSB.MAUI.ViewModels;
using GDSB.MAUI.Views;

namespace GDSB.MAUI;

public partial class VaultSettingsPage : ContentPage
{
    private readonly VaultSettingsViewModel _viewModel;
    private readonly ILocalizationService _localization;

    private bool _isShowing;

    // Janela em que Stopped foi assinado: a propriedade Window já pode estar nula quando a página sai.
    private Window? _subscribedWindow;

#if WINDOWS
    private Platforms.Windows.WindowCloseGuard? _closeGuard;
#endif

    public VaultSettingsPage(VaultSettingsViewModel viewModel, ILocalizationService localization)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _localization = localization;
        BindingContext = _viewModel;
        _viewModel.SettingsSaved += OnSettingsSaved;
        _viewModel.Copy.PropertyChanged += OnCopyPropertyChanged;
    }

    // O painel de ajuda só atende enquanto esta página está à vista: com Shell, a página anterior
    // continua carregada na pilha, e sem isso o "?" de uma tela abriria o painel da outra também.
    protected override void OnAppearing()
    {
        base.OnAppearing();
        HelpSheet.StartListening();
        _isShowing = true;
        FollowWindow();
        HoldWindowWhileSaving();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        HelpSheet.StopListening();
        _isShowing = false;
        FollowWindow();
        HoldWindowWhileSaving();

        // Com o seletor de arquivos aberto a tela não foi deixada: o que está no campo fica.
        if (!_viewModel.Copy.IsBusy)
            _viewModel.Copy.ClearSecrets();

        MaskTestPassword();
    }

    // Na primeira vez que o Shell mostra a página, OnAppearing roda antes de Window ser preenchida.
    protected override void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);

        if (_isShowing && propertyName == nameof(Window))
        {
            FollowWindow();
            HoldWindowWhileSaving();
        }
    }

    // Stopped, e não Deactivated: no Windows, Deactivated dispara só de clicar em outra janela.
    private void FollowWindow()
    {
        if (_subscribedWindow is not null)
            _subscribedWindow.Stopped -= OnWindowStopped;

        _subscribedWindow = _isShowing ? Window : null;

        if (_subscribedWindow is not null)
            _subscribedWindow.Stopped += OnWindowStopped;
    }

    private void OnWindowStopped(object? sender, EventArgs e) => MaskTestPassword();

    // O voltar do aparelho no Android: sem isto o Shell sairia da tela no meio de uma gravação.
    protected override bool OnBackButtonPressed()
    {
        if (HelpSheet.IsOpen)
            HelpSheet.Hide();
        else if (_viewModel.GoBackCommand.CanExecute(null))
            _viewModel.GoBackCommand.Execute(null);

        return true;
    }

    // Fechar a janela no meio da gravação poderia deixar o arquivo do cofre pela metade.
    private void HoldWindowWhileSaving()
    {
#if WINDOWS
        _closeGuard?.Dispose();
        _closeGuard = _isShowing
            ? Platforms.Windows.WindowCloseGuard.Attach(Window, () => !_viewModel.IsSaving)
            : null;
#endif
    }

    // S2325 ("make static") é falso positivo: SealOverlay é um elemento nomeado do XAML (campo de
    // instância gerado por InitializeComponent), mas o Sonar não resolve esse tipo de campo
    // gerado - mesmo caso de VaultPage.OnSecretUpdated e de HasErrorMessage/CanInteract em
    // VaultSettingsViewModel.
#pragma warning disable S2325
    private async void OnSettingsSaved(object? sender, EventArgs e)
        => await SealOverlay.PlayAsync(LockSealMode.Update, _localization.Get("Seal_SettingsSaved"), 620);
#pragma warning restore S2325

    // Idem: daqui para baixo só se mexe em elementos nomeados do XAML.
#pragma warning disable S2325
    private void OnCopyPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // Nome vazio é o ViewModel relendo o estado inteiro das cópias.
            case null or "" or nameof(VaultCopyViewModel.SaveResultText):
                // O resultado de uma cópia gravada é esta mesma frase: uma vez só na tela.
                // Numa cópia que ficou neste aparelho não há nuvem para conferir.
                CloudNoteLabel.IsVisible = _viewModel.Copy.HasCopy
                    && !_viewModel.Copy.IsCopyOnThisDevice
                    && _viewModel.Copy.SaveResultText != _localization.Get("Copy_CloudNote");
                break;

            // O próximo teste começa com o campo mascarado.
            case nameof(VaultCopyViewModel.IsTestingCopy) when !_viewModel.Copy.IsTestingCopy:
                MaskTestPassword();
                break;
        }
    }

    private void OnTestPasswordEyeClicked(object? sender, EventArgs e) =>
        SetTestPasswordMasked(!TestPasswordEntry.IsPassword);

    private void MaskTestPassword() => SetTestPasswordMasked(true);

    private void SetTestPasswordMasked(bool masked)
    {
        if (TestPasswordEntry.IsPassword == masked)
            return;

        TestPasswordEntry.IsPassword = masked;
        TestPasswordEyeButton.Text = masked ? "👁" : "🙈";
        SemanticProperties.SetDescription(TestPasswordEyeButton,
            _localization.Get(masked ? "ItemEditor_ShowPassword" : "ItemEditor_HidePassword"));
    }

    private void OnDeleteOldBackupsLabelTapped(object? sender, TappedEventArgs e) =>
        DeleteOldBackupsCheck.IsChecked = !DeleteOldBackupsCheck.IsChecked;
#pragma warning restore S2325
}
