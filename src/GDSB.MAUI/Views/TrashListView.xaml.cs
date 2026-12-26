using GDSB.MAUI.ViewModels;

namespace GDSB.MAUI.Views;

public partial class TrashListView : ContentView
{
    // Tempo para o card crescer com o menu, antes de rolar até ele.
    private static readonly TimeSpan RevealDelay = TimeSpan.FromMilliseconds(100);

    public TrashListView()
    {
        InitializeComponent();
#if ANDROID
        TrashList.HandlerChanged += OnTrashListHandlerChanged;
#endif
    }

#pragma warning disable S2325 // falso positivo: usa membros de instância que o Sonar não vê
    private VaultViewModel? ViewModel => BindingContext as VaultViewModel;
#pragma warning restore S2325

    // No último card, o menu abriria embaixo de "Esvaziar lixeira", fora da parte visível.
    private void OnMoreOptionsClicked(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not TrashItemViewModel item)
            return;

        Dispatcher.DispatchDelayed(RevealDelay, () =>
        {
            if (item.IsMenuOpen && ViewModel?.TrashItems.Contains(item) == true)
                TrashList.ScrollTo(item, position: ScrollToPosition.MakeVisible);
        });
    }

    // O toque fora do menu é observado no controle nativo, sem consumir: um gesto do MAUI na lista
    // atrapalharia a rolagem no Android e receberia também o clique dos botões no Windows.
#if ANDROID
    private void OnTrashListHandlerChanged(object? sender, EventArgs e)
    {
        if (TrashList.Handler?.PlatformView is AndroidX.RecyclerView.Widget.RecyclerView list)
            list.AddOnItemTouchListener(new OutsideTouchListener(this));
    }

    private sealed class OutsideTouchListener(TrashListView owner)
        : AndroidX.RecyclerView.Widget.RecyclerView.SimpleOnItemTouchListener
    {
        // Só ao soltar: fechar no começo do toque moveria os cards debaixo do dedo.
        public override bool OnInterceptTouchEvent(
            AndroidX.RecyclerView.Widget.RecyclerView recyclerView, global::Android.Views.MotionEvent e)
        {
            if (e.ActionMasked == global::Android.Views.MotionEventActions.Up && !IsOnOpenCard(recyclerView, e))
                owner.ViewModel?.CloseTrashMenu();

            return false;
        }

        private bool IsOnOpenCard(
            AndroidX.RecyclerView.Widget.RecyclerView recyclerView, global::Android.Views.MotionEvent e)
        {
            if (owner.ViewModel is not { } viewModel || recyclerView.FindChildViewUnder(e.GetX(), e.GetY()) is not { } card)
                return false;

            var index = recyclerView.GetChildAdapterPosition(card);
            return index >= 0 && index < viewModel.TrashItems.Count && viewModel.TrashItems[index].IsMenuOpen;
        }
    }
#elif WINDOWS
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        // Com handledEventsToo: a linha da lista marca o clique como tratado.
        if (Handler?.PlatformView is Microsoft.UI.Xaml.UIElement element)
        {
            element.AddHandler(
                Microsoft.UI.Xaml.UIElement.PointerPressedEvent,
                new Microsoft.UI.Xaml.Input.PointerEventHandler(OnPointerPressed),
                handledEventsToo: true);
        }
    }

    // Os botões já fecham o menu pelo próprio comando; fechar antes tiraria "Excluir de vez" do lugar.
    private void OnPointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        for (var node = e.OriginalSource as Microsoft.UI.Xaml.DependencyObject;
             node is not null;
             node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
        {
            if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase)
                return;
        }

        ViewModel?.CloseTrashMenu();
    }
#endif
}
