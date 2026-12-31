using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;
using System.ComponentModel;

namespace GDSB.MAUI.ViewModels
{
    // Campos do item em edição. Não grava nem navega: quem decide quando salvar e quando sair é o
    // VaultViewModel.
    public partial class ItemEditorViewModel : LocalizedObject
    {
        // O que estava gravado quando a edição começou; item novo parte de um SecretBox vazio.
        private SecretBox _original = new();

        // O que o campo tinha antes da primeira sugestão usada, para o desfazer.
        private string? _replacedBySuggestion;
        private string? _lastSuggestionUsed;

        public ItemEditorViewModel(PasswordGeneratorViewModel generator, ILocalizationService localizationService)
            : base(localizationService)
        {
            Generator = generator;
            Generator.PropertyChanged += OnGeneratorPropertyChanged;
        }

        public PasswordGeneratorViewModel Generator { get; }

        [ObservableProperty]
        private string name = string.Empty;

        [ObservableProperty]
        private string url = string.Empty;

        [ObservableProperty]
        private string user = string.Empty;

        [ObservableProperty]
        private string password = string.Empty;

        [ObservableProperty]
        private string obs = string.Empty;

        [ObservableProperty]
        private bool favorito;

        [ObservableProperty]
        private string? validationError;

        [ObservableProperty]
        private bool isPasswordHidden = true;

        // S2325 ("make static") é falso positivo: todas leem estado por instância (propriedades
        // geradas por [ObservableProperty]) e precisam ser de instância para o binding do XAML.
#pragma warning disable S2325
        public bool HasValidationError => !string.IsNullOrEmpty(ValidationError);

        public string EyeGlyph => IsPasswordHidden ? "👁" : "🙈";

        public bool CanUndoSuggestion => _replacedBySuggestion is not null;

        public PasswordStrengthLevel StrengthLevel => PasswordStrength.Evaluate(Password).Level;

        public string StrengthText
        {
            get
            {
                var key = PasswordStrength.Evaluate(Password).TextKey;
                return key.Length == 0 ? string.Empty : Localization.Get(key);
            }
        }

        public bool HasStrength => StrengthLevel != PasswordStrengthLevel.None;

        public bool HasPasswordChanged => !string.IsNullOrEmpty(Password) && Password != _original.Pass;

        public string SaveButtonText => Localization.Get(HasPasswordChanged
            ? "ItemEditor_SaveAndCopyButton"
            : "ItemEditor_SaveButton");

        // Com a prévia aberta a ação principal é "Usar esta senha", não "Salvar".
        public bool IsSavePrimary => !Generator.IsOpen;

        // Compara o que seria gravado com o que estava gravado, e não o texto cru dos campos.
        public bool IsDirty =>
            Trimmed(Name) != Trimmed(_original.BoxName)
            || Trimmed(Url) != Trimmed(_original.Url)
            || Trimmed(User) != Trimmed(_original.User)
            || (Password ?? string.Empty) != _original.Pass
            || Lines(Obs) != Lines(_original.Obs)
            || Favorito != _original.Favorito;
#pragma warning restore S2325

        /// <summary>Começa a edição de um item; null é um item novo (ou nada em edição).</summary>
        public void Load(SecretBox? box)
        {
            Generator.Close();
            ForgetReplaced();

            _original = new SecretBox
            {
                BoxName = box?.BoxName ?? string.Empty,
                Url = box?.Url ?? string.Empty,
                User = box?.User ?? string.Empty,
                Pass = box?.Pass ?? string.Empty,
                Obs = box?.Obs ?? string.Empty,
                Favorito = box?.Favorito ?? false,
            };

            Name = _original.BoxName;
            Url = _original.Url;
            User = _original.User;
            Password = _original.Pass;
            Obs = _original.Obs;
            Favorito = _original.Favorito;
            ValidationError = null;
            IsPasswordHidden = true;

            // O instantâneo muda mesmo quando nenhum campo muda de valor.
            NotifyPasswordState();
            OnPropertyChanged(nameof(IsDirty));
        }

        // S2325: o Sonar não reconhece a escrita e a leitura das propriedades geradas por
        // [ObservableProperty] como estado de instância.
#pragma warning disable S2325
        public void HideSecrets() => IsPasswordHidden = true;
#pragma warning restore S2325

        /// <summary>Cópia do item como estava gravado quando a edição começou.</summary>
        internal SecretBox Original() => new()
        {
            BoxName = _original.BoxName,
            Url = _original.Url,
            User = _original.User,
            Pass = _original.Pass,
            Obs = _original.Obs,
            Favorito = _original.Favorito,
        };

        internal EditorDraft Capture(bool isNewItem) => new()
        {
            Original = isNewItem ? null : Original(),
            Name = Name,
            Url = Url,
            User = User,
            Password = Password,
            Obs = Obs,
            Favorito = Favorito,
        };

        // Escreve em propriedades geradas por [ObservableProperty], que o Sonar não vê como dado de
        // instância (S2325).
#pragma warning disable S2325
        internal void Restore(EditorDraft draft)
        {
            Name = draft.Name;
            Url = draft.Url;
            User = draft.User;
            Password = draft.Password;
            Obs = draft.Obs;
            Favorito = draft.Favorito;
        }
#pragma warning restore S2325

        internal bool Validate()
        {
            if (string.IsNullOrWhiteSpace(Name))
                ValidationError = Localization.Get("Vault_NameValidationMessage");
            else if (string.IsNullOrWhiteSpace(Password))
                ValidationError = Localization.Get("Vault_PasswordValidationMessage");
            else
                ValidationError = null;

            return ValidationError is null;
        }

#pragma warning disable S2325 // mesmo motivo de HideSecrets
        internal void ApplyTo(SecretBox box)
        {
            box.BoxName = Trimmed(Name);
            box.Url = Trimmed(Url);
            box.User = Trimmed(User);
            box.Pass = Password ?? string.Empty;
            box.Obs = Trimmed(Obs);
            box.Favorito = Favorito;
        }
#pragma warning restore S2325

        // A estrela da lista já gravou: o editor não pode desfazer isso ao salvar.
        internal void SyncFavorite(bool value)
        {
            _original.Favorito = value;
            Favorito = value;
            OnPropertyChanged(nameof(IsDirty));
        }

        [RelayCommand]
        private void TogglePasswordVisibility() => IsPasswordHidden = !IsPasswordHidden;

        [RelayCommand]
        private void ToggleGenerator()
        {
            if (Generator.IsOpen)
                Generator.Close();
            else
                Generator.Open();
        }

        [RelayCommand]
        private void UseSuggestion()
        {
            if (!Generator.IsOpen)
                return;

            // Sugestões em seguida mantêm a senha anterior à primeira; o que foi digitado à mão
            // entre uma e outra passa a ser o que o desfazer devolve.
            if (_replacedBySuggestion is null || Password != _lastSuggestionUsed)
                _replacedBySuggestion = Password ?? string.Empty;

            _lastSuggestionUsed = Generator.Suggestion;
            Password = Generator.Suggestion;
            Generator.Remember();
            Generator.Close();
            OnPropertyChanged(nameof(CanUndoSuggestion));
        }

        [RelayCommand]
        private void UndoSuggestion()
        {
            if (_replacedBySuggestion is null)
                return;

            Password = _replacedBySuggestion;
            ForgetReplaced();
        }

        private void ForgetReplaced()
        {
            _replacedBySuggestion = null;
            _lastSuggestionUsed = null;
            OnPropertyChanged(nameof(CanUndoSuggestion));
        }

        private void OnGeneratorPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PasswordGeneratorViewModel.IsOpen))
                OnPropertyChanged(nameof(IsSavePrimary));
        }

        private void NotifyPasswordState()
        {
            OnPropertyChanged(nameof(HasPasswordChanged));
            OnPropertyChanged(nameof(SaveButtonText));
            OnPropertyChanged(nameof(StrengthLevel));
            OnPropertyChanged(nameof(StrengthText));
            OnPropertyChanged(nameof(HasStrength));
        }

        // Mesma comparação do IsDirty, deixando a estrela de fora.
        internal static bool SameContentButFavorite(SecretBox first, SecretBox second) =>
            Trimmed(first.BoxName) == Trimmed(second.BoxName)
            && Trimmed(first.Url) == Trimmed(second.Url)
            && Trimmed(first.User) == Trimmed(second.User)
            && (first.Pass ?? string.Empty) == (second.Pass ?? string.Empty)
            && Lines(first.Obs) == Lines(second.Obs);

        private static string Trimmed(string? value) => (value ?? string.Empty).Trim();

        // O campo de várias linhas pode devolver outra quebra de linha sem a pessoa digitar nada.
        private static string Lines(string? value) =>
            Trimmed(value).Replace("\r\n", "\n").Replace('\r', '\n');

        partial void OnNameChanged(string value) => OnPropertyChanged(nameof(IsDirty));

        partial void OnUrlChanged(string value) => OnPropertyChanged(nameof(IsDirty));

        partial void OnUserChanged(string value) => OnPropertyChanged(nameof(IsDirty));

        partial void OnPasswordChanged(string value)
        {
            NotifyPasswordState();
            OnPropertyChanged(nameof(IsDirty));
        }

        partial void OnObsChanged(string value) => OnPropertyChanged(nameof(IsDirty));

        partial void OnFavoritoChanged(bool value) => OnPropertyChanged(nameof(IsDirty));

        partial void OnValidationErrorChanged(string? value) => OnPropertyChanged(nameof(HasValidationError));

        partial void OnIsPasswordHiddenChanged(bool value) => OnPropertyChanged(nameof(EyeGlyph));
    }
}
