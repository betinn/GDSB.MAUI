namespace GDSB.MAUI.Services
{
    public sealed class ScreenProtectionService(IPreferencesService preferencesService, IScreenCaptureBlocker blocker)
        : IScreenProtectionService
    {
        public const string PreferenceKey = "gdsb.blockScreenCapture";

        public bool IsSupported => blocker.IsSupported;

        public bool IsEnabled => preferencesService.GetBool(PreferenceKey, true);

        public void SetEnabled(bool enabled)
        {
            preferencesService.SetBool(PreferenceKey, enabled);
            Apply();
        }

        public void Apply()
        {
            if (IsSupported)
                blocker.Apply(IsEnabled);
        }
    }
}
