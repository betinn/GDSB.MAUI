using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;

namespace GDSB.MAUI.ViewModels
{
    // Prévia "Senha sugerida" do editor. Só sugere: quem decide colocar no campo é o dono
    // (ItemEditorViewModel), que lê Suggestion e chama Remember().
    public partial class PasswordGeneratorViewModel : LocalizedObject
    {
        private const string SettingsKey = "gdsb.passwordGenerator";
        private const int BankLength = 6;

        private readonly IPreferencesService _preferencesService;
        private PasswordGeneratorOptions _options;

        // Preenchido só enquanto o atalho de banco está ligado: é a configuração para onde voltar.
        private PasswordGeneratorOptions? _beforeBank;

        private bool _isOpen;
        private string _suggestion = string.Empty;

        public PasswordGeneratorViewModel(IPreferencesService preferencesService, ILocalizationService localizationService)
            : base(localizationService)
        {
            _preferencesService = preferencesService;
            _options = LoadOptions();
        }

        public bool IsOpen
        {
            get => _isOpen;
            private set => SetProperty(ref _isOpen, value);
        }

        public string Suggestion
        {
            get => _suggestion;
            private set
            {
                if (!SetProperty(ref _suggestion, value))
                    return;

                OnPropertyChanged(nameof(StrengthLevel));
                OnPropertyChanged(nameof(StrengthText));
            }
        }

        public int Length
        {
            get => _options.Length;
            set
            {
                var length = Math.Clamp(value, PasswordGenerator.MinLength, PasswordGenerator.MaxLength);
                if (length != _options.Length)
                    Apply(_options with { Length = length });
            }
        }

        public string LengthText => Localization.Format("Generator_LengthLabel", Length);

        public bool UseLetters => _options.Letters;

        public bool UseDigits => _options.Digits;

        public bool UseSymbols => _options.Symbols;

        public bool AvoidLookalikes => _options.AvoidLookalikes;

        public bool LowercaseOnly => _options.LowercaseOnly;

        public bool IsBankPassword => _beforeBank is not null;

        public PasswordStrengthLevel StrengthLevel => PasswordStrength.Evaluate(Suggestion).Level;

        public string StrengthText
        {
            get
            {
                var key = PasswordStrength.Evaluate(Suggestion).TextKey;
                return key.Length == 0 ? string.Empty : Localization.Get(key);
            }
        }

        public void Open()
        {
            // Recarrega a cada abertura: o que foi mexido sem usar (inclusive o atalho de banco)
            // não pode vazar para o próximo item.
            _beforeBank = null;
            _options = LoadOptions();
            NotifyOptionsChanged();

            Suggestion = PasswordGenerator.Generate(_options);
            IsOpen = true;
        }

        public void Close()
        {
            IsOpen = false;
            Suggestion = string.Empty;
        }

        public void Remember()
        {
            // Lembrar o modo banco faria o próximo site ganhar 6 dígitos em silêncio.
            if (IsBankPassword)
                return;

            _preferencesService.SetString(SettingsKey, JsonSerializer.Serialize(_options));
        }

        [RelayCommand]
        private void Regenerate()
        {
            if (IsOpen)
                Suggestion = PasswordGenerator.Generate(_options);
        }

        [RelayCommand]
        private void IncreaseLength() => Length++;

        [RelayCommand]
        private void DecreaseLength() => Length--;

        [RelayCommand]
        private void ToggleLetters() => ChangeClasses(_options with
        {
            Letters = !_options.Letters,
            LowercaseOnly = !_options.Letters && _options.LowercaseOnly
        });

        [RelayCommand]
        private void ToggleDigits() => ChangeClasses(_options with { Digits = !_options.Digits });

        [RelayCommand]
        private void ToggleSymbols() => ChangeClasses(_options with { Symbols = !_options.Symbols });

        [RelayCommand]
        private void ToggleLowercaseOnly() => ChangeClasses(_options with
        {
            LowercaseOnly = !_options.LowercaseOnly,
            Letters = !_options.LowercaseOnly || _options.Letters
        });

        [RelayCommand]
        private void ToggleAvoidLookalikes() =>
            Apply(_options with { AvoidLookalikes = !_options.AvoidLookalikes });

        [RelayCommand]
        private void ToggleBankPassword()
        {
            if (_beforeBank is { } previous)
            {
                _beforeBank = null;
                Apply(previous);
                return;
            }

            _beforeBank = _options;
            Apply(new PasswordGeneratorOptions(BankLength, false, true, false, false, false));
        }

        private void ChangeClasses(PasswordGeneratorOptions next)
        {
            if (!HasAnyClass(next))
                return;

            if (_beforeBank is { } previous)
            {
                // Saiu do modo banco por uma classe: volta tudo ao que era, com ela ligada. Senão a
                // próxima configuração lembrada seria a do banco, sem ninguém ter desligado nada.
                next = previous with
                {
                    Letters = previous.Letters || next.Letters,
                    Symbols = previous.Symbols || next.Symbols,
                    LowercaseOnly = previous.LowercaseOnly || next.LowercaseOnly,
                };
                _beforeBank = null;
            }

            Apply(next);
        }

        private void Apply(PasswordGeneratorOptions options)
        {
            _options = options;
            NotifyOptionsChanged();
            Regenerate();
        }

        private void NotifyOptionsChanged()
        {
            OnPropertyChanged(nameof(Length));
            OnPropertyChanged(nameof(LengthText));
            OnPropertyChanged(nameof(UseLetters));
            OnPropertyChanged(nameof(UseDigits));
            OnPropertyChanged(nameof(UseSymbols));
            OnPropertyChanged(nameof(AvoidLookalikes));
            OnPropertyChanged(nameof(LowercaseOnly));
            OnPropertyChanged(nameof(IsBankPassword));
        }

        private PasswordGeneratorOptions LoadOptions()
        {
            var json = _preferencesService.GetString(SettingsKey, null);
            if (string.IsNullOrWhiteSpace(json))
                return PasswordGeneratorOptions.Default;

            try
            {
                var saved = JsonSerializer.Deserialize<PasswordGeneratorOptions>(json);
                return IsUsable(saved) ? saved! : PasswordGeneratorOptions.Default;
            }
            catch (JsonException)
            {
                return PasswordGeneratorOptions.Default;
            }
        }

        private static bool IsUsable(PasswordGeneratorOptions? options) =>
            options is not null
            && options.Length is >= PasswordGenerator.MinLength and <= PasswordGenerator.MaxLength
            && HasAnyClass(options)
            && (options.Letters || !options.LowercaseOnly);

        private static bool HasAnyClass(PasswordGeneratorOptions options) =>
            options.Letters || options.Digits || options.Symbols;
    }
}
