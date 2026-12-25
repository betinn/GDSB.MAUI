using Android.Content;
using GDSB.MAUI.Services;

namespace GDSB.MAUI.Platforms.Android
{
    // "Abrir com GDSB": traduz o intent VIEW num PickedFile e o deixa na caixa de entrada, de onde a
    // tela de desbloqueio o retira. Aqui não se olha nome nem MIME: quem decide se é um cofre é a
    // leitura do conteúdo.
    internal static class IncomingVaultIntent
    {
        public static void Publish(Context context, Intent? intent)
        {
            if (intent is null || intent.Action != Intent.ActionView || intent.Data is not { } uri)
                return;

            if (IPlatformApplication.Current?.Services.GetService<IIncomingVaultFileService>() is not { } incomingFiles)
                return;

            // Sem esta flag o remetente só emprestou o acesso enquanto o app viver, e pedir a
            // persistência lançaria.
            if (intent.Flags.HasFlag(ActivityFlags.GrantPersistableUriPermission))
                SafDocument.TryTakePersistablePermission(context.ContentResolver, uri, intent.Flags);

            if (SafDocument.Describe(context, uri) is { } file)
                incomingFiles.Publish(file);
        }
    }
}
