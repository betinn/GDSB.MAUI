using System.Globalization;

namespace GDSB.MAUI.Services
{
    /// <summary>De quanto em quanto tempo a senha mestra volta a ser pedida no lugar da biometria.</summary>
    public sealed class MasterPromptSchedule(IPreferencesService preferencesService)
    {
        public const string DaysPreferenceKey = "gdsb.masterPromptDays";
        public const string LastEntryPreferenceKey = "gdsb.lastMasterEntryUtc";

        /// <summary>Zero é "Nunca".</summary>
        public static IReadOnlyList<int> DayOptions { get; } = [0, 7, 15, 30, 90];

        public int Days =>
            int.TryParse(preferencesService.GetString(DaysPreferenceKey, null), NumberStyles.None, CultureInfo.InvariantCulture, out var days)
                ? days
                : 0;

        // Mudar o intervalo começa a contar de agora.
        public void SetDays(int days, DateTimeOffset now)
        {
            preferencesService.SetString(DaysPreferenceKey, days.ToString(CultureInfo.InvariantCulture));
            RecordEntry(now);
        }

        public void RecordEntry(DateTimeOffset now) =>
            preferencesService.SetString(LastEntryPreferenceKey, now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));

        public bool IsDue(DateTimeOffset now) => DaysUntilDue(now) == 0;

        /// <summary>Dias que faltam, arredondados para cima; null com "Nunca".</summary>
        public int? DaysUntilDue(DateTimeOffset now)
        {
            var days = Days;
            if (days <= 0)
                return null;

            var stored = preferencesService.GetString(LastEntryPreferenceKey, null);
            if (!DateTimeOffset.TryParse(stored, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)
                || now < last)
                return 0;

            var remaining = TimeSpan.FromDays(days) - (now - last);
            return remaining <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(remaining.TotalDays);
        }
    }
}
