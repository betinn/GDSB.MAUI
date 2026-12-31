using Android.Content;
using Android.OS;
using Android.Security.Keystore;
using AndroidX.Biometric;
using AndroidX.Core.Content;
using AndroidX.Fragment.App;
using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;
using GDSB.MAUI.Services;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using Microsoft.Maui.ApplicationModel;

namespace GDSB.MAUI.Platforms.Android.Services
{
    // O "segredo selado" nunca é a chave de criptografia do cofre em si (essa é derivada por
    // arquivo, com PBKDF2 + salt próprio - ver AesGcmFileCryptoService): é a senha mestra, cifrada
    // com uma chave AES que mora só no Android Keystore, gerada com SetUserAuthenticationRequired
    // (true). Isso significa que nem o próprio app consegue usar essa chave sem antes passar pelo
    // BiometricPrompt de novo - a senha cifrada guardada em SharedPreferences é inútil sem isso.
    public class BiometricUnlockService : IBiometricUnlockService
    {
        private const string KeyAlias = "gdsb_biometric_unlock_key";
        private const string KeystoreProvider = "AndroidKeyStore";
        private const string Transformation = KeyProperties.KeyAlgorithmAes + "/" + KeyProperties.BlockModeGcm + "/" + KeyProperties.EncryptionPaddingNone;
        private const int GcmTagLengthBits = 128;

        private const string PrefsName = "gdsb_biometric";
        private const string IvPrefKey = "iv";
        private const string CiphertextPrefKey = "ciphertext";

        private readonly ILocalizationService _localization;

        public BiometricUnlockService(ILocalizationService localization)
        {
            _localization = localization;
        }

        public Task<bool> IsAvailableAsync()
        {
            if (Build.VERSION.SdkInt < BuildVersionCodes.M)
                return Task.FromResult(false);

            var manager = BiometricManager.From(global::Android.App.Application.Context);
            var canAuthenticate = manager.CanAuthenticate(BiometricManager.Authenticators.BiometricStrong);
            return Task.FromResult(canAuthenticate == BiometricManager.BiometricSuccess);
        }

        public Task<bool> IsEnabledAsync() =>
            Task.FromResult(GetPrefs() is { } prefs && prefs.Contains(CiphertextPrefKey));

        public async Task<bool> StoreKeyAsync(byte[] derivedKey)
        {
            if (GetActivity() is not { } activity)
                return false;

            try
            {
                Cipher? cipher;
                try
                {
                    cipher = CreateEncryptCipher();
                }
                catch (Exception ex) when (IsKeyLost(ex))
                {
                    // A chave antiga morreu (cadastro novo) ou estragou: apaga, junto do segredo que
                    // ela selava, e cria outra.
                    await DisableAsync();
                    cipher = CreateEncryptCipher();
                }

                if (cipher is null)
                    return false;

                var authenticatedCipher = await AuthenticateAsync(
                    activity, cipher, _localization.Get("Platform_BiometricActivateSubtitle"), _localization.Get("Platform_BiometricNegativeButton"));
                if (authenticatedCipher is null)
                    return false;

                var ciphertext = authenticatedCipher.DoFinal(derivedKey);
                var iv = authenticatedCipher.GetIV();

                // Sem ciphertext ou sem IV não há segredo selado utilizável: melhor não gravar
                // nada e deixar a biometria desligada do que guardar metade do par.
                if (ciphertext is null || iv is null)
                    return false;

                var editor = GetPrefs()?.Edit();
                if (editor is null)
                    return false;

                editor.PutString(IvPrefKey, Convert.ToBase64String(iv));
                editor.PutString(CiphertextPrefKey, Convert.ToBase64String(ciphertext));
                editor.Apply();

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public async Task<BiometricUnlockResult> TryUnlockAsync()
        {
            if (GetActivity() is not { } activity)
                return BiometricUnlockResult.Unavailable;

            var prefs = GetPrefs();
            if (prefs is null)
                return BiometricUnlockResult.Unavailable;

            var ivBase64 = prefs.GetString(IvPrefKey, null);
            var ciphertextBase64 = prefs.GetString(CiphertextPrefKey, null);
            if (ivBase64 is null || ciphertextBase64 is null)
                return BiometricUnlockResult.Unavailable;

            try
            {
                var keyStore = KeyStore.GetInstance(KeystoreProvider);
                if (keyStore is null)
                    return BiometricUnlockResult.Unavailable;

                keyStore.Load(null);

                // Há segredo guardado, mas a chave que o abre sumiu: nunca mais vai abrir.
                if (keyStore.GetKey(KeyAlias, null) is not { } key)
                {
                    await DisableAsync();
                    return BiometricUnlockResult.Invalidated;
                }

                var cipher = Cipher.GetInstance(Transformation);
                if (cipher is null)
                    return BiometricUnlockResult.Unavailable;

                var iv = Convert.FromBase64String(ivBase64);
                cipher.Init(CipherMode.DecryptMode, key, new GCMParameterSpec(GcmTagLengthBits, iv));

                var authenticatedCipher = await AuthenticateAsync(
                    activity, cipher, _localization.Get("Platform_BiometricUnlockSubtitle"), _localization.Get("Platform_BiometricNegativeButton"));
                if (authenticatedCipher is null)
                    return BiometricUnlockResult.Unavailable;

                var ciphertext = Convert.FromBase64String(ciphertextBase64);
                return authenticatedCipher.DoFinal(ciphertext) is { } secret
                    ? BiometricUnlockResult.Success(secret)
                    : BiometricUnlockResult.Unavailable;
            }
            catch (Exception ex) when (IsKeyLost(ex))
            {
                // Chave invalidada (ex.: nova digital cadastrada) ou estragada - o segredo selado já
                // ficou inútil pra sempre; limpa e a tela inicial explica.
                await DisableAsync();
                return BiometricUnlockResult.Invalidated;
            }
            catch (Exception)
            {
                return BiometricUnlockResult.Unavailable;
            }
        }

        public Task DisableAsync()
        {
            ClearSealedSecret();

            try
            {
                var keyStore = KeyStore.GetInstance(KeystoreProvider);
                if (keyStore is not null)
                {
                    keyStore.Load(null);
                    if (keyStore.IsKeyEntry(KeyAlias))
                        keyStore.DeleteEntry(KeyAlias);
                }
            }
            catch (Exception)
            {
                // Nada a fazer se o Keystore já não tiver a entrada - o objetivo é só garantir
                // que não sobra segredo selado utilizável.
            }

            return Task.CompletedTask;
        }

        // Só o que não tem volta. O Keystore também usa UnrecoverableKeyException para falha
        // passageira do serviço dele, e do Android 13 em diante diz qual é o caso.
        private static bool IsKeyLost(Exception exception) => exception switch
        {
            KeyPermanentlyInvalidatedException => true,
            UnrecoverableKeyException unrecoverable =>
                !(OperatingSystem.IsAndroidVersionAtLeast(33)
                    && unrecoverable.Cause is global::Android.Security.KeyStoreException { IsTransientFailure: true }),
            _ => false,
        };

        private static void ClearSealedSecret()
        {
            // Mesmo padrão do StoreKeyAsync: uma guarda só no editor. Encadear ?. depois do
            // Clear() seria checagem redundante - ele devolve o próprio editor.
            var editor = GetPrefs()?.Edit();
            if (editor is null)
                return;

            editor.Clear();
            editor.Apply();
        }

        private static FragmentActivity? GetActivity() => Platform.CurrentActivity as FragmentActivity;

        // Devolve null quando a plataforma não entrega as preferências (ou o Keystore não abre):
        // quem chama trata como "biometria indisponível" e cai de volta pro campo de senha, o
        // mesmo caminho de um cancelamento no prompt.
        private static global::Android.Content.ISharedPreferences? GetPrefs() =>
            global::Android.App.Application.Context.GetSharedPreferences(PrefsName, FileCreationMode.Private);

        private static Cipher? CreateEncryptCipher()
        {
            var key = GetOrCreateKey();
            var cipher = Cipher.GetInstance(Transformation);
            if (key is null || cipher is null)
                return null;

            cipher.Init(CipherMode.EncryptMode, key);
            return cipher;
        }

        private static IKey? GetOrCreateKey()
        {
            var keyStore = KeyStore.GetInstance(KeystoreProvider);
            if (keyStore is null)
                return null;

            keyStore.Load(null);

            if (keyStore.IsKeyEntry(KeyAlias) && keyStore.GetKey(KeyAlias, null) is { } existingKey)
                return existingKey;

            var keyGenerator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, KeystoreProvider);
            if (keyGenerator is null)
                return null;

            // O que a chave que sumiu selava não abre com a nova: se a pessoa cancelar o prompt, não
            // pode sobrar um atalho que falha sempre.
            ClearSealedSecret();

            var builder = new KeyGenParameterSpec.Builder(KeyAlias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
                .SetBlockModes(KeyProperties.BlockModeGcm)
                .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
                .SetUserAuthenticationRequired(true);

            // Já é o padrão de chave que exige autenticação (as criadas antes também morrem com
            // digital nova); explícito porque a tela promete isso.
            if (OperatingSystem.IsAndroidVersionAtLeast(24))
                builder.SetInvalidatedByBiometricEnrollment(true);

            keyGenerator.Init(builder.Build());
            return keyGenerator.GenerateKey();
        }

        // Devolve o Cipher já autorizado (mesma instância passada em CryptoObject) depois de uma
        // biometria bem-sucedida, ou null se o usuário cancelar/errar ou o prompt der erro.
        // negativeButtonText entra como parâmetro (em vez de ler _localization aqui) só para poder
        // continuar static, como o resto dos métodos auxiliares desta classe.
        private static async Task<Cipher?> AuthenticateAsync(FragmentActivity activity, Cipher cipher, string subtitle, string negativeButtonText)
        {
            // BiometricPrompt.Authenticate chamado antes da janela ter foco (ex.: disparado sozinho
            // assim que a UnlockPage aparece, seja na abertura do app ou voltando de background)
            // falha silenciosamente ou nunca chega a aparecer - só funcionava de verdade quando o
            // usuário tocava no botão manualmente, porque a essa altura a janela já tinha foco há
            // tempo. Esperar aqui cobre os dois casos com o mesmo código.
            await WindowFocus.WaitAsync(activity, WindowFocusTimeout);

            var tcs = new TaskCompletionSource<Cipher?>();

            activity.RunOnUiThread(() =>
            {
                var executor = ContextCompat.GetMainExecutor(activity);
                if (executor is null)
                {
                    // Sem executor não há como o BiometricPrompt entregar o resultado: resolve a
                    // task aqui mesmo, senão o chamador esperaria pra sempre por um prompt que
                    // nunca vai aparecer.
                    tcs.TrySetResult(null);
                    return;
                }

                var prompt = new BiometricPrompt(activity, executor, new AuthCallback(tcs));

                var promptInfo = new BiometricPrompt.PromptInfo.Builder()
                    .SetTitle("GDSB")
                    .SetSubtitle(subtitle)
                    .SetNegativeButtonText(negativeButtonText)
                    .SetAllowedAuthenticators((int)BiometricManager.Authenticators.BiometricStrong)
                    .Build();

                prompt.Authenticate(promptInfo, new BiometricPrompt.CryptoObject(cipher));
            });

            return await tcs.Task;
        }

        private static readonly TimeSpan WindowFocusTimeout = TimeSpan.FromSeconds(5);

        private sealed class AuthCallback : BiometricPrompt.AuthenticationCallback
        {
            private readonly TaskCompletionSource<Cipher?> _tcs;

            public AuthCallback(TaskCompletionSource<Cipher?> tcs) => _tcs = tcs;

            public override void OnAuthenticationSucceeded(BiometricPrompt.AuthenticationResult result) =>
                _tcs.TrySetResult(result.CryptoObject?.Cipher);

            // errorCode/errString não são usados: qualquer erro (cancelamento, timeout, bloqueio
            // por tentativas) tem o mesmo tratamento aqui - falha e deixa o chamador cair pro
            // campo de senha. Assinatura imposta pela classe base do AndroidX.Biometric (override),
            // então os parâmetros não podem ser removidos - o prefixo "_" não basta pro Sonar, daí a
            // supressão explícita abaixo.
#pragma warning disable S1172
            public override void OnAuthenticationError(int _errorCode, Java.Lang.ICharSequence _errString) =>
                _tcs.TrySetResult(null);
#pragma warning restore S1172

            // Não resolve a task aqui: uma tentativa falha (dedo errado) deixa o prompt aberto pro
            // usuário tentar de novo - só OnAuthenticationSucceeded/OnAuthenticationError encerram.
            // Corpo vazio é intencional: não há ação de sistema a tomar numa falha recuperável.
            public override void OnAuthenticationFailed()
            {
                // Intencionalmente vazio: falha recuperável, o prompt continua aberto e o
                // usuário pode tentar de novo sem nenhuma ação de sistema aqui.
            }
        }
    }
}
