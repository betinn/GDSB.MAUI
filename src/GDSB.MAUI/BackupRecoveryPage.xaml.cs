using GDSB.MAUI.Services;
using GDSB.MAUI.ViewModels;
using GDSB.MAUI.Views;

namespace GDSB.MAUI;

public partial class BackupRecoveryPage : ContentPage
{
    private readonly BackupRecoveryViewModel _viewModel;
    private readonly ILocalizationService _localization;

    public BackupRecoveryPage(BackupRecoveryViewModel viewModel, ILocalizationService localization)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _localization = localization;
        BindingContext = _viewModel;
        _viewModel.BackupDeleted += OnBackupDeleted;
        _viewModel.AllBackupsDeleted += OnAllBackupsDeleted;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Initialize();

        // O painel de ajuda só atende enquanto esta página está à vista: com Shell, a página
        // anterior continua carregada na pilha, e sem isso o "?" de uma tela abriria o painel da
        // outra também.
        HelpSheet.StartListening();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        HelpSheet.StopListening();
    }

    // O voltar do aparelho no Android: sem isto a restauração seguiria sem a tela, e abriria o cofre sozinha
    // no fim.
    protected override bool OnBackButtonPressed() => _viewModel.IsBusy || base.OnBackButtonPressed();

    // S2325 ("make static") é falso positivo: SealOverlay é um elemento nomeado do XAML (campo de
    // instância gerado por InitializeComponent), mas o Sonar não resolve esse tipo de campo
    // gerado - mesmo caso de VaultPage.OnSecretDeleted.
#pragma warning disable S2325
    private async void OnBackupDeleted(object? sender, EventArgs e)
        => await SealOverlay.PlayAsync(LockSealMode.Delete, _localization.Get("Seal_BackupDeleted"), 740);

    private async void OnAllBackupsDeleted(object? sender, EventArgs e)
        => await SealOverlay.PlayAsync(LockSealMode.Delete, _localization.Get("Seal_AllBackupsDeleted"), 740);
#pragma warning restore S2325
}
