using System.ComponentModel;
using GDSB.MAUI.Localization;
using GDSB.MAUI.ViewModels;

namespace GDSB.MAUI.Views;

public partial class ItemEditorView : ContentView
{
    // Tempo para o layout medir o que acabou de ficar visível, antes de rolar até ele.
    private static readonly TimeSpan RevealDelay = TimeSpan.FromMilliseconds(100);

    private VaultViewModel? _viewModel;
    private int _cursorPosition;
    private int _selectionLength;

    public ItemEditorView()
    {
        InitializeComponent();
        PasswordEntry.PropertyChanging += OnPasswordEntryPropertyChanging;
        PasswordEntry.PropertyChanged += OnPasswordEntryPropertyChanged;
        DescribeEyeButton();
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();

        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = BindingContext as VaultViewModel;

        if (_viewModel is not null)
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    // "Salvar e sair" com campo obrigatório vazio volta ao editor, possivelmente rolado longe do
    // aviso de validação.
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VaultViewModel.IsConfirmingClose) && _viewModel is { IsConfirmingClose: false })
            Reveal(ValidationLabel);
    }

    // S2325 ("make static") é falso positivo nos membros abaixo: eles tocam elementos nomeados do
    // XAML (campos gerados por InitializeComponent), que o Sonar não resolve.
#pragma warning disable S2325
    private void OnGenerateClicked(object? sender, EventArgs e)
    {
#if ANDROID
        // A prévia abre embaixo do campo, justamente onde o teclado estaria.
        Platforms.Android.KeyboardDismissal.Hide();
#endif
        Reveal(SuggestionHost);
    }

    private void Reveal(VisualElement element) =>
        Dispatcher.DispatchDelayed(RevealDelay, async () =>
        {
            if (element.IsVisible && Parent is ScrollView scroll)
                await scroll.ScrollToAsync(element, ScrollToPosition.MakeVisible, true);
        });

    // Trocar o IsPassword reescreve o texto nativo e perde o cursor: guarda antes, repõe depois.
    private void OnPasswordEntryPropertyChanging(object? sender, Microsoft.Maui.Controls.PropertyChangingEventArgs e)
    {
        if (e.PropertyName != Entry.IsPasswordProperty.PropertyName)
            return;

        _cursorPosition = PasswordEntry.CursorPosition;
        _selectionLength = PasswordEntry.SelectionLength;
    }

    private void OnPasswordEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != Entry.IsPasswordProperty.PropertyName)
            return;

        DescribeEyeButton();

        var cursor = _cursorPosition;
        var selection = _selectionLength;
        Dispatcher.Dispatch(() =>
        {
            var length = PasswordEntry.Text?.Length ?? 0;
            var position = Math.Min(cursor, length);

            // Passa pelo zero para o valor ser reenviado ao controle nativo mesmo se não mudou.
            PasswordEntry.CursorPosition = 0;
            PasswordEntry.CursorPosition = position;
            PasswordEntry.SelectionLength = Math.Min(selection, length - position);
        });
    }

    private void DescribeEyeButton() =>
        SemanticProperties.SetDescription(EyeButton, LocalizationServiceLocator.Resolve()
            .Get(PasswordEntry.IsPassword ? "ItemEditor_ShowPassword" : "ItemEditor_HidePassword"));
#pragma warning restore S2325
}
