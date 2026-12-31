using System.Windows.Input;

namespace GDSB.MAUI.Behaviors
{
    // Propriedade anexada (só tem efeito no Windows): torna focável por Tab um elemento que não é
    // Button e executa o comando com Enter ou Espaço. É o par de teclado do TapGestureRecognizer
    // nas camadas de toque da lista do cofre.
    public static class KeyboardActivation
    {
        public static readonly BindableProperty CommandProperty =
            BindableProperty.CreateAttached("Command", typeof(ICommand), typeof(KeyboardActivation), null
#if WINDOWS
                , propertyChanged: OnCommandChanged
#endif
                );

        public static ICommand? GetCommand(BindableObject view) => view.GetValue(CommandProperty) as ICommand;

        public static void SetCommand(BindableObject view, ICommand? value) => view.SetValue(CommandProperty, value);

#if WINDOWS
        // A assinatura feita no elemento nativo, guardada no próprio elemento para poder desfazer.
        private static readonly BindableProperty SubscriptionProperty =
            BindableProperty.CreateAttached("Subscription", typeof(Action), typeof(KeyboardActivation), null);

        private static void OnCommandChanged(BindableObject bindable, object oldValue, object newValue)
        {
            if (bindable is not VisualElement element)
                return;

            // O comando muda a cada reciclagem do item: desassina antes para não acumular.
            element.Loaded -= OnLoaded;
            element.Unloaded -= OnUnloaded;
            element.HandlerChanging -= OnHandlerChanging;
            element.Loaded += OnLoaded;
            element.Unloaded += OnUnloaded;
            element.HandlerChanging += OnHandlerChanging;

            Attach(element);
        }

        private static void OnLoaded(object? sender, EventArgs e) => Attach((VisualElement)sender!);

        private static void OnUnloaded(object? sender, EventArgs e) => Detach((VisualElement)sender!);

        private static void OnHandlerChanging(object? sender, HandlerChangingEventArgs e) => Detach((VisualElement)sender!);

        private static void Attach(VisualElement element)
        {
            if (element.GetValue(SubscriptionProperty) is not null
                || element.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement platformView)
            {
                return;
            }

            platformView.IsTabStop = true;
            platformView.UseSystemFocusVisuals = true;

            void OnKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
            {
                if (e.Key is not (global::Windows.System.VirtualKey.Enter or global::Windows.System.VirtualKey.Space))
                    return;

                e.Handled = true;

                // Tecla segurada repete o KeyDown: só o primeiro conta.
                var command = GetCommand(element);
                if (!e.KeyStatus.WasKeyDown && command is not null && command.CanExecute(null))
                    command.Execute(null);
            }

            platformView.KeyDown += OnKeyDown;
            element.SetValue(SubscriptionProperty, new Action(() => platformView.KeyDown -= OnKeyDown));
        }

        private static void Detach(VisualElement element)
        {
            if (element.GetValue(SubscriptionProperty) is not Action unsubscribe)
                return;

            unsubscribe();
            element.ClearValue(SubscriptionProperty);
        }
#endif
    }
}
