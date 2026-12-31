using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;

namespace GDSB.MAUI.ViewModels
{
    // Um card da Lixeira. Não expõe usuário nem senha: para ler, copiar ou editar é preciso restaurar.
    public partial class TrashItemViewModel : ObservableObject
    {
        private readonly VaultViewModel _owner;

        internal TrashItemViewModel(SecretBox box, VaultViewModel owner)
        {
            Box = box;
            _owner = owner;
            RestoreCommand = new AsyncRelayCommand(() => _owner.RestoreItemCommand.ExecuteAsync(this));
            MoreOptionsCommand = new RelayCommand(() => _owner.ToggleTrashMenuCommand.Execute(this));
            DeleteForeverCommand = new AsyncRelayCommand(() => _owner.DeleteForeverCommand.ExecuteAsync(this));
        }

        internal SecretBox Box { get; }

        public IAsyncRelayCommand RestoreCommand { get; }

        /// <summary>Abre e fecha o menu do card; abrir um fecha o de outro.</summary>
        public IRelayCommand MoreOptionsCommand { get; }

        /// <summary>Pergunta antes; só apaga com o "sim".</summary>
        public IAsyncRelayCommand DeleteForeverCommand { get; }

        [ObservableProperty]
        private bool isMenuOpen;

        public string Name => VaultViewModel.NameForMessage(Box);

        public string Initial => SecretBoxItemViewModel.InitialOf(Box);

        /// <summary>"apagado de vez em N dias".</summary>
        public string DaysLeftText => _owner.DescribeDaysLeft(Box);

        // O idioma mudou ou o dia virou.
        internal void RefreshText() => OnPropertyChanged(nameof(DaysLeftText));
    }
}
