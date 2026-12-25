using GDSB.MAUI.Services;
using Microsoft.Maui.Layouts;

namespace GDSB.MAUI.Views;

/// <summary>
/// Senha "mostrada grande": um Label por bloco, com quebra de linha só ENTRE blocos. Um Label único
/// quebraria no meio de um bloco (hífen e outros símbolos são ponto de quebra), e o FlexLayout não
/// mede a altura direito dentro de um ScrollView - por isso o arranjo próprio.
/// </summary>
public class PasswordLargeView : Layout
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

    protected override ILayoutManager CreateLayoutManager() => new BlockWrapLayoutManager(this);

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

    private sealed class BlockWrapLayoutManager(PasswordLargeView layout) : ILayoutManager
    {
        private const double ColumnGap = 14;
        private const double RowGap = 4;

        // S1172 e S2325: são os membros de ILayoutManager, que a varredura do Sonar não resolve sem o
        // MAUI. A altura não entra na conta e a assinatura não pode mudar.
#pragma warning disable S1172, S2325
        public Size Measure(double widthConstraint, double heightConstraint)
        {
            // Cada bloco é medido sem limite de largura: é o que impede a quebra dentro dele.
            foreach (var child in layout)
                child.Measure(double.PositiveInfinity, double.PositiveInfinity);

            return Flow(widthConstraint, null);
        }

        public Size ArrangeChildren(Rect bounds)
        {
            Flow(bounds.Width, bounds.Location);
            return bounds.Size;
        }
#pragma warning restore S1172, S2325

        // Um percurso só para medir e posicionar, para os dois nunca discordarem sobre onde quebra.
        private Size Flow(double maxWidth, Point? origin)
        {
            double x = 0, y = 0, rowHeight = 0, widest = 0;

            foreach (var child in layout)
            {
                var size = child.DesiredSize;

                // A folga de meio ponto absorve o arredondamento entre a medida e o arranjo.
                if (x > 0 && x + size.Width > maxWidth + 0.5)
                {
                    x = 0;
                    y += rowHeight + RowGap;
                    rowHeight = 0;
                }

                if (origin is { } start)
                    child.Arrange(new Rect(start.X + x, start.Y + y, size.Width, size.Height));

                widest = Math.Max(widest, x + size.Width);
                rowHeight = Math.Max(rowHeight, size.Height);
                x += size.Width + ColumnGap;
            }

            return new Size(widest, y + rowHeight);
        }
    }
}
