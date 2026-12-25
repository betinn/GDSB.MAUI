using GDSB.MAUI.Controls;
using GDSB.MAUI.Services;

namespace GDSB.MAUI.Views;

/// <summary>
/// Senha "mostrada grande": um Label por bloco, com quebra de linha só ENTRE blocos. Um Label único
/// quebraria no meio de um bloco (hífen e outros símbolos são ponto de quebra).
/// </summary>
public class PasswordLargeView : WrapLayout
{
    private const double LargeFontSize = 30;

    public static readonly BindableProperty BlocksProperty = BindableProperty.Create(
        nameof(Blocks), typeof(IReadOnlyList<IReadOnlyList<PasswordRun>>), typeof(PasswordLargeView),
        propertyChanged: (bindable, _, _) => ((PasswordLargeView)bindable).Rebuild());

    // S2325 é falso positivo: uma bindable property não existe sem instância (ver SelectableChip).
#pragma warning disable S2325
    public IReadOnlyList<IReadOnlyList<PasswordRun>>? Blocks
    {
        get => (IReadOnlyList<IReadOnlyList<PasswordRun>>?)GetValue(BlocksProperty);
        set => SetValue(BlocksProperty, value);
    }
#pragma warning restore S2325

    public PasswordLargeView()
    {
        ColumnGap = 14;
        RowGap = 4;

        // Cada bloco é medido sem limite de largura: é o que impede a quebra dentro dele.
        MeasureUnbounded = true;
    }

    private static string MonospaceFont => DeviceInfo.Current.Platform == DevicePlatform.WinUI ? "Consolas" : "monospace";

    // Fechar o painel esvazia a lista, e com ela os Labels: a senha não fica na árvore visual.
    private void Rebuild()
    {
        Clear();

        foreach (var block in Blocks ?? [])
            Add(CreateBlockLabel(block));
    }

    private static Label CreateBlockLabel(IReadOnlyList<PasswordRun> block)
    {
        var text = new FormattedString();

        foreach (var run in block)
        {
            text.Spans.Add(new Span
            {
                Text = run.Text,
                TextColor = ColorFor(run.Kind),
                FontFamily = MonospaceFont,
                FontSize = LargeFontSize,
                FontAttributes = FontAttributes.Bold,
            });
        }

        return new Label
        {
            FormattedText = text,
            FontFamily = MonospaceFont,
            FontSize = LargeFontSize,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.NoWrap,
        };
    }

    private static Color ColorFor(PasswordCharKind kind)
    {
        var key = kind switch
        {
            PasswordCharKind.Digit => "PrimaryDark",
            PasswordCharKind.Symbol => "FavoriteGold",
            _ => "TextPrimaryDark",
        };

        var resources = Application.Current?.Resources;
        if (resources is not null && resources.TryGetValue(key, out var value) && value is Color color)
            return color;

        return Colors.White;
    }
}
