using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;

namespace GDSB.MAUI.ViewModels
{
    // Envolve um SecretBox com propriedades já prontas pra UI (inicial do avatar, etc.),
    // em vez de espalhar conversores pelo XAML.
    public partial class SecretBoxItemViewModel : ObservableObject
    {
        private readonly VaultViewModel _owner;

        public SecretBox Box { get; }

        // Comandos próprios sem parâmetro, encaminhando pro comando do dono com "this" -
        // evita CommandParameter/RelativeSource no XAML.
        public IAsyncRelayCommand OpenUrlCommand { get; }
        public IAsyncRelayCommand ToggleFavoriteCommand { get; }
        public IAsyncRelayCommand CopyUserCommand { get; }
        public IAsyncRelayCommand CopyPasswordCommand { get; }
        public IRelayCommand OpenEditorCommand { get; }

        public SecretBoxItemViewModel(SecretBox box, VaultViewModel owner, bool isFoundInNotes = false)
        {
            ArgumentNullException.ThrowIfNull(owner);

            Box = box;
            _owner = owner;
            IsFoundInNotes = isFoundInNotes;

            OpenUrlCommand = new AsyncRelayCommand(() => _owner.OpenUrlCommand.ExecuteAsync(this));
            ToggleFavoriteCommand = new AsyncRelayCommand(() => _owner.ToggleFavoriteCommand.ExecuteAsync(this));
            CopyUserCommand = new AsyncRelayCommand(() => _owner.CopyUserCommand.ExecuteAsync(this));
            CopyPasswordCommand = new AsyncRelayCommand(() => _owner.CopyPasswordCommand.ExecuteAsync(this));
            OpenEditorCommand = new RelayCommand(() => _owner.OpenEditorCommand.Execute(this));
        }

        public string BoxName => Box.BoxName;
        public string Url => Box.Url;
        public string User => Box.User;
        public string Pass => Box.Pass;
        public string Obs => Box.Obs;
        public bool HasObs => !string.IsNullOrWhiteSpace(Box.Obs);
        public bool HasUrl => !string.IsNullOrWhiteSpace(Box.Url);
        public bool HasUser => !string.IsNullOrWhiteSpace(Box.User);
        public bool HasPass => !string.IsNullOrEmpty(Box.Pass);
        public bool Favorito => Box.Favorito;

        /// <summary>O que tocar na estrela faz agora: o estado só pela cor não chega ao leitor de tela.</summary>
        public string FavoriteDescription => _owner.FavoriteDescriptionFor(Favorito);

        /// <summary>Segunda linha do card: o usuário ou, sem ele, o aviso de que não há.</summary>
        public string UserLine => HasUser ? Box.User : _owner.NoUserLine;

        /// <summary>A busca achou este item só pela observação; o card avisa sem mostrar o trecho.</summary>
        public bool IsFoundInNotes { get; }

        internal void RefreshLocalizedText()
        {
            OnPropertyChanged(nameof(UserLine));
            OnPropertyChanged(nameof(FavoriteDescription));
        }

        public string Initial => InitialOf(Box);

        internal static string InitialOf(SecretBox box) => string.IsNullOrEmpty(box.BoxName)
            ? "?"
            : box.BoxName[..1].ToUpperInvariant();
    }
}
