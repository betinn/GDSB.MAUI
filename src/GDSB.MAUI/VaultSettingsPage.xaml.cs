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
    }

    // O painel de ajuda só atende enquanto esta página está à vista: com Shell, a página anterior
    // continua carregada na pilha, e sem isso o "?" de uma tela abriria o painel da outra também.
    protected override void OnAppearing()
    {
        base.OnAppearing();
        HelpSheet.StartListening();
        _isShowing = true;
        HoldWindowWhileSaving();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        HelpSheet.StopListening();
        _isShowing = false;
        HoldWindowWhileSaving();
    }

    // Na primeira vez que o Shell mostra a página, OnAppearing roda antes de Window ser preenchida.
    protected override void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);

        if (_isShowing && propertyName == nameof(Window))
            HoldWindowWhileSaving();
    }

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
            ? Platforms.Windows.WindowCloseGuard.Attach(Window, () => !_viewModel.IsBusy)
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
}
