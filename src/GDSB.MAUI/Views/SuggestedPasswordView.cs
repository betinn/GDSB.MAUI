using GDSB.MAUI.Services;

namespace GDSB.MAUI.Views;

/// <summary>
/// Senha sugerida: a mesma quebra por blocos e as mesmas cores da "mostrada grande", em tamanho de
/// prévia.
/// </summary>
public class SuggestedPasswordView : PasswordLargeView
{
    private const double PreviewFontSize = 17;

    public static readonly BindableProperty PasswordProperty = BindableProperty.Create(
        nameof(Password), typeof(string), typeof(SuggestedPasswordView), string.Empty,
        propertyChanged: (bindable, _, newValue) =>
            ((SuggestedPasswordView)bindable).Blocks = PasswordBlocks.Split(newValue as string ?? string.Empty));

    // S2325 é falso positivo: uma bindable property não existe sem instância (ver SelectableChip).
#pragma warning disable S2325
    public string Password
    {
        get => (string)GetValue(PasswordProperty);
        set => SetValue(PasswordProperty, value);
    }
#pragma warning restore S2325

    protected override void OnAdd(int index, IView view)
    {
        if (view is Label { FormattedText: { } text } label)
        {
            label.FontSize = PreviewFontSize;
            foreach (var span in text.Spans)
                span.FontSize = PreviewFontSize;
        }

        base.OnAdd(index, view);
    }
}
