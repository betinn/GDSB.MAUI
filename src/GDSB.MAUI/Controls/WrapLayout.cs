using Microsoft.Maui.Layouts;

namespace GDSB.MAUI.Controls
{
    /// <summary>
    /// Linha que quebra: filhos lado a lado, passando para a linha de baixo quando não cabem. O
    /// FlexLayout não mede a altura direito dentro de um ScrollView, daí o arranjo próprio.
    /// </summary>
    public class WrapLayout : Layout
    {
        public double ColumnGap { get; init; } = 8;

        public double RowGap { get; init; } = 8;

        /// <summary>
        /// Mede cada filho sem limite de largura, para o texto dele nunca quebrar por dentro.
        /// Desligado, a largura disponível limita o filho e um chip maior que a linha não é cortado.
        /// </summary>
        public bool MeasureUnbounded { get; init; }

        protected override ILayoutManager CreateLayoutManager() => new WrapLayoutManager(this);

        private sealed class WrapLayoutManager(WrapLayout layout) : ILayoutManager
        {
            // S1172 e S2325: são os membros de ILayoutManager, que a varredura do Sonar não resolve
            // sem o MAUI. A altura não entra na conta e a assinatura não pode mudar.
#pragma warning disable S1172, S2325
            public Size Measure(double widthConstraint, double heightConstraint)
            {
                var childWidth = layout.MeasureUnbounded ? double.PositiveInfinity : widthConstraint;

                foreach (var child in layout.Where(c => c.Visibility == Visibility.Visible))
                    child.Measure(childWidth, double.PositiveInfinity);

                return Place(widthConstraint, null);
            }

            public Size ArrangeChildren(Rect bounds)
            {
                Place(bounds.Width, bounds.Location);
                return bounds.Size;
            }
#pragma warning restore S1172, S2325

            // Um percurso só para medir e posicionar, para os dois nunca discordarem sobre onde quebra.
            private Size Place(double availableWidth, Point? start)
            {
                var cursor = new Point(0, 0);
                var lineHeight = 0.0;
                var usedWidth = 0.0;

                foreach (var child in layout.Where(c => c.Visibility == Visibility.Visible))
                {
                    var wanted = child.DesiredSize;

                    // A folga de meio ponto absorve o arredondamento entre a medida e o arranjo.
                    if (cursor.X > 0 && cursor.X + wanted.Width > availableWidth + 0.5)
                        cursor = new Point(0, cursor.Y + lineHeight + layout.RowGap);

                    if (cursor.X == 0)
                        lineHeight = 0;

                    if (start is { } origin)
                        child.Arrange(new Rect(origin.X + cursor.X, origin.Y + cursor.Y, wanted.Width, wanted.Height));

                    lineHeight = Math.Max(lineHeight, wanted.Height);
                    usedWidth = Math.Max(usedWidth, cursor.X + wanted.Width);
                    cursor.X += wanted.Width + layout.ColumnGap;
                }

                return new Size(usedWidth, cursor.Y + lineHeight);
            }
        }
    }
}
