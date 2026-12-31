using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.MAUI.Services;

namespace GDSB.MAUI.ViewModels
{
    // Envolve um VaultBackupInfo com propriedades já prontas pra UI (data local, tamanho legível,
    // rótulo do tipo), em vez de espalhar conversores pelo XAML - mesmo padrão de
    // SecretBoxItemViewModel. Não é ObservableObject: BackupRecoveryViewModel reconstrói a coleção
    // inteira no LanguageChanged (ver Refresh), mais barato que cada item assinar o evento.
    public class BackupItemViewModel
    {
        private readonly ILocalizationService _localization;
        private readonly BackupRecoveryViewModel _owner;

        public VaultBackupInfo Info { get; }

        // Comandos próprios sem parâmetro, encaminhando pro comando do dono com "this" -
        // evita CommandParameter/RelativeSource no XAML.
        public IRelayCommand BeginRestoreCommand { get; }
        public IRelayCommand PromptDeleteCommand { get; }

        public BackupItemViewModel(VaultBackupInfo info, ILocalizationService localization, BackupRecoveryViewModel owner)
        {
            ArgumentNullException.ThrowIfNull(owner);

            Info = info;
            _localization = localization;
            _owner = owner;

            BeginRestoreCommand = new RelayCommand(() => _owner.BeginRestoreCommand.Execute(this));
            PromptDeleteCommand = new RelayCommand(() => _owner.PromptDeleteCommand.Execute(this));
        }

        public string VaultName => Info.VaultName;

        public string DisplayName => Info.DisplayName;

        // Formato e separador de data vêm do catálogo (Format_DateTimeShort); CultureInfo.CurrentCulture
        // explícito para não depender de a formatação de data respeitar a cultura da thread por
        // acaso.
        public string CreatedAtDisplay => Info.CreatedAtUtc.ToLocalTime()
            .ToString(_localization.Get("Format_DateTimeShort"), CultureInfo.CurrentCulture);

        // O separador decimal (",5" vs ".5") segue a cultura vigente; as unidades (B/KB/MB) também
        // vêm do catálogo, ainda que hoje o valor seja igual nos dois idiomas.
        public string SizeDisplay => Info.SizeBytes switch
        {
            < 1024 => $"{Info.SizeBytes.ToString(CultureInfo.CurrentCulture)} {_localization.Get("Format_SizeBytes")}",
            < 1024 * 1024 => $"{(Info.SizeBytes / 1024.0).ToString("0.#", CultureInfo.CurrentCulture)} {_localization.Get("Format_SizeKilobytes")}",
            _ => $"{(Info.SizeBytes / (1024.0 * 1024.0)).ToString("0.#", CultureInfo.CurrentCulture)} {_localization.Get("Format_SizeMegabytes")}",
        };

        public string KindLabel => _localization.Get(
            Info.Kind == VaultBackupKind.LegacyV1 ? "Backups_LegacyKindLabel" : "HelpVisual_SampleBackupKind");

        // Os que "apagar os backups antigos" deixa para trás: o aviso manda procurá-los nesta lista.
        public bool HasOtherOrigin => Info.IsForeign || Info.IsFromElsewhere;

        public string OtherOriginLabel => _localization.Get("BackupRecovery_ForeignLabel");

        public bool IsReplaced => Info.IsReplaced;

        // Um rótulo só por cartão: ser de outra origem é o que a pessoa precisa saber primeiro.
        public bool HasReplacedLabel => IsReplaced && !HasOtherOrigin;

        public string ReplacedLabel => _localization.Get("BackupRecovery_ReplacedLabel");
    }
}
