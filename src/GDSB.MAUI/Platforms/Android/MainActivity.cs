using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using GDSB.MAUI.Platforms.Android;
using GDSB.MAUI.Services;

namespace GDSB.MAUI
{
    // WindowSoftInputMode, LaunchMode e os intent-filters ficam aqui, nos atributos, e não no
    // AndroidManifest.xml: o nome que o .NET Android gera para esta classe é mangled (crc64...), então
    // um nó <activity android:name=".MainActivity"> escrito à mão não cairia na Activity que o app
    // realmente sobe. AdjustResize evita que o Android empurre a janela inteira (pan) quando o teclado
    // abre - o ajuste de fato é feito pelo SafeAreaEdges das páginas.
    //
    // SingleTask, e não SingleTop: um "Abrir com" disparado por outro app (Drive, gerenciador de
    // arquivos) criaria uma segunda MainActivity dentro da tarefa dele, e seriam duas telas editando
    // cofres ao mesmo tempo. Com SingleTask existe uma só, e o arquivo chega por OnNewIntent.
    //
    // Primeiro filtro: URI cujo caminho termina na extensão, com qualquer MIME (o rótulo depende do
    // provedor). O PATTERN_SIMPLE_GLOB do Android não faz backtracking: ".*\\.gdsbx" para no primeiro
    // ponto que encontra e não casa com "meu.cofre.gdsbx" nem com uma pasta "com.app/". Por isso há uma
    // variante para cada quantidade de pontos anteriores, de 0 a 3. Do Android 12 (API 31) em diante o
    // DataPathSuffixes cobre qualquer quantidade; versões anteriores ignoram o atributo.
    // O Android compara o caminho com caixa exata, então só três grafias (.gdsbx, .GDSBX e .Gdsbx)
    // casam pelo caminho. Outra mistura, com MIME fora do segundo filtro, não lista o app no "Abrir
    // com"; pelo seletor de dentro do app o arquivo abre.
    //
    // Segundo filtro: o content:// do Google Drive é opaco e não carrega o nome do arquivo, então
    // nenhum padrão de caminho casa e sobra o MIME. O custo é o GDSB aparecer no "Abrir com" de
    // qualquer binário genérico e de vídeo .ts (rótulo que o Drive já deu a um cofre); quem recusa o
    // que não é cofre é a leitura do conteúdo. "*/*" sem caminho foi recusado: ofereceria o app para
    // toda foto, PDF e documento do aparelho.
    [Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTask, WindowSoftInputMode = SoftInput.AdjustResize, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
    [IntentFilter(new[] { Intent.ActionView },
        Categories = new[] { Intent.CategoryDefault, Intent.CategoryOpenable },
        DataSchemes = new[] { "content", "file" },
        DataHost = "*",
        DataMimeType = "*/*",
        DataPathPatterns = new[]
        {
            @".*\\.gdsbx", @".*\\..*\\.gdsbx", @".*\\..*\\..*\\.gdsbx", @".*\\..*\\..*\\..*\\.gdsbx",
            @".*\\.GDSBX", @".*\\..*\\.GDSBX", @".*\\..*\\..*\\.GDSBX", @".*\\..*\\..*\\..*\\.GDSBX",
            @".*\\.Gdsbx", @".*\\..*\\.Gdsbx", @".*\\..*\\..*\\.Gdsbx", @".*\\..*\\..*\\..*\\.Gdsbx",
        },
        DataPathSuffixes = new[] { ".gdsbx", ".GDSBX", ".Gdsbx" })]
    [IntentFilter(new[] { Intent.ActionView },
        Categories = new[] { Intent.CategoryDefault, Intent.CategoryOpenable },
        DataScheme = "content",
        DataMimeTypes = new[] { "application/octet-stream", "video/mp2t" })]
    public class MainActivity : MauiAppCompatActivity
    {
        // Ponte pro Storage Access Framework (ver Platforms/Android/Services/FilePickerService):
        // o resultado de ActionOpenDocument/ActionCreateDocument só chega aqui, na Activity que
        // disparou o intent - o serviço registra um callback por request code e espera por ele.
        private static readonly Dictionary<int, Action<Result, Intent?>> PendingDocumentPicks = new();

        public static void RegisterDocumentPickCallback(int requestCode, Action<Result, Intent?> callback) =>
            PendingDocumentPicks[requestCode] = callback;

        // Ponte pro BiometricUnlockService: chamar BiometricPrompt.Authenticate antes da janela
        // ganhar foco (ex.: logo no OnCreate/primeiro OnResume, ou disparado de código nosso
        // assim que a página aparece) faz o prompt do sistema falhar silenciosamente ou nem
        // aparecer - o serviço espera esse evento com foco=true antes de chamar Authenticate.
        public static event Action<bool>? WindowFocusChanged;

        public override void OnWindowFocusChanged(bool hasFocus)
        {
            base.OnWindowFocusChanged(hasFocus);

            if (!hasFocus)
                SecureWindows.FollowActivity(this);

            WindowFocusChanged?.Invoke(hasFocus);
        }

        private IIdleLockService? _idleLockService;

        private IIdleLockService? IdleLock =>
            _idleLockService ??= IPlatformApplication.Current?.Services.GetService<IIdleLockService>();

        // Toque, tecla (inclusive o voltar) e mouse reiniciam a contagem de inatividade; o evento
        // segue o caminho dele.
        public override bool DispatchTouchEvent(MotionEvent? ev)
        {
            IdleLock?.NotifyActivity();
            return base.DispatchTouchEvent(ev);
        }

        public override bool DispatchKeyEvent(KeyEvent? e)
        {
            IdleLock?.NotifyActivity();
            return base.DispatchKeyEvent(e);
        }

        // Roda e ponteiro do mouse, que não passam pelo toque.
        public override bool DispatchGenericMotionEvent(MotionEvent? ev)
        {
            IdleLock?.NotifyActivity();
            return base.DispatchGenericMotionEvent(ev);
        }

        protected override void OnCreate(Bundle? savedInstanceState)
        {
            // Só numa abertura nova: com estado salvo (Activity recriada) ou vinda da lista de apps
            // recentes, o Android reentrega o intent antigo, e o arquivo já tratado voltaria sozinho.
            // Antes do base.OnCreate porque ainda não há página: o arquivo fica pendente e a
            // UnlockPage o retira ao aparecer.
            if (savedInstanceState is null && Intent is { } intent && !intent.Flags.HasFlag(ActivityFlags.LaunchedFromHistory))
                IncomingVaultIntent.Publish(this, intent);

            // Antes do primeiro quadro, para o cofre nunca aparecer numa captura ou nos recentes.
            if (IPlatformApplication.Current?.Services.GetService<IScreenProtectionService>() is { IsEnabled: true })
                Window?.AddFlags(WindowManagerFlags.Secure);

            base.OnCreate(savedInstanceState);
        }

        protected override void OnNewIntent(Intent? intent)
        {
            base.OnNewIntent(intent);
            IncomingVaultIntent.Publish(this, intent);
        }

        protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
        {
            base.OnActivityResult(requestCode, resultCode, data);

            if (PendingDocumentPicks.Remove(requestCode, out var callback))
                callback(resultCode, data);
        }
    }
}
