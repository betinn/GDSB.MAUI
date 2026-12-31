using GDSB.MAUI.Services;

namespace GDSB.MAUI.Controls
{
    // Medidor de força de senha: barra e texto. O texto é obrigatório - a cor nunca informa sozinha.
    public class StrengthMeter : VerticalStackLayout
    {
        public static readonly BindableProperty LevelProperty = BindableProperty.Create(
            nameof(Level), typeof(PasswordStrengthLevel), typeof(StrengthMeter), PasswordStrengthLevel.None,
            propertyChanged: (bindable, _, _) => ((StrengthMeter)bindable).Refresh());

        public static readonly BindableProperty TextProperty = BindableProperty.Create(
            nameof(Text), typeof(string), typeof(StrengthMeter), string.Empty,
            propertyChanged: (bindable, _, _) => ((StrengthMeter)bindable).Refresh());

        public static readonly BindableProperty IsBarVisibleProperty = BindableProperty.Create(
            nameof(IsBarVisible), typeof(bool), typeof(StrengthMeter), true,
            propertyChanged: (bindable, _, _) => ((StrengthMeter)bindable).Refresh());

        private readonly ColumnDefinition _filled = new(new GridLength(0, GridUnitType.Star));
        private readonly ColumnDefinition _empty = new(new GridLength(1, GridUnitType.Star));
        private readonly Grid _bar;
        private readonly BoxView _fill = CreateSegment();
        private readonly Label _label = new() { FontSize = 12.5, FontFamily = "OpenSansSemibold" };

        public StrengthMeter()
        {
            Spacing = 4;

            _bar = new Grid { HeightRequest = 6, ColumnDefinitions = { _filled, _empty } };

            var track = CreateSegment();
            track.Color = ResourceColor("BorderDark");
            Grid.SetColumnSpan(track, 2);
            _bar.Add(track);
            _bar.Add(_fill);

            Add(_bar);
            Add(_label);
            Refresh();
        }

        // S2325 é falso positivo: uma bindable property não existe sem instância (ver SelectableChip).
#pragma warning disable S2325
        public PasswordStrengthLevel Level
        {
            get => (PasswordStrengthLevel)GetValue(LevelProperty);
            set => SetValue(LevelProperty, value);
        }

        public string Text
        {
            get => (string)GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }

        public bool IsBarVisible
        {
            get => (bool)GetValue(IsBarVisibleProperty);
            set => SetValue(IsBarVisibleProperty, value);
        }
#pragma warning restore S2325

        // O estilo implícito de BoxView pinta um fundo que apareceria atrás da cor.
        private static BoxView CreateSegment() => new() { BackgroundColor = Colors.Transparent, CornerRadius = 3 };

        private void Refresh()
        {
            var (fraction, colorKey) = Level switch
            {
                PasswordStrengthLevel.Weak => (0.25, "Danger"),
                PasswordStrengthLevel.Fair => (0.6, "FavoriteGold"),
                PasswordStrengthLevel.Strong => (1.0, "Success"),
                _ => (0.0, "TextSecondaryDark"),
            };

            var color = ResourceColor(colorKey);

            _filled.Width = new GridLength(fraction, GridUnitType.Star);
            _empty.Width = new GridLength(1 - fraction, GridUnitType.Star);
            _fill.Color = color;
            _bar.IsVisible = IsBarVisible;
            _label.TextColor = color;
            _label.Text = Text;
        }

        private static Color ResourceColor(string key)
        {
            var resources = Application.Current?.Resources;
            if (resources is not null && resources.TryGetValue(key, out var value) && value is Color color)
                return color;

            return Colors.Gray;
        }
    }
}
