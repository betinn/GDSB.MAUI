namespace GDSB.Domain.Entities
{
    public enum BiometricUnlockStatus
    {
        Success,

        /// <summary>Cancelado, errado ou sensor fora do ar: o atalho continua valendo.</summary>
        Unavailable,

        /// <summary>A biometria do aparelho mudou e o segredo selado não abre mais.</summary>
        Invalidated,
    }

    public sealed record BiometricUnlockResult(BiometricUnlockStatus Status, byte[]? Secret)
    {
        public static BiometricUnlockResult Unavailable { get; } = new(BiometricUnlockStatus.Unavailable, null);

        public static BiometricUnlockResult Invalidated { get; } = new(BiometricUnlockStatus.Invalidated, null);

        public static BiometricUnlockResult Success(byte[] secret) => new(BiometricUnlockStatus.Success, secret);
    }
}
