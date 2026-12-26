using System.Runtime.InteropServices;
using GDSB.MAUI.Services;
using Microsoft.Win32.SafeHandles;

namespace GDSB.MAUI.Platforms.Windows.Services
{
    // Consulta o disco em que a cópia ficou; a decisão está em CopyDestinationRules.
    public sealed class CopyDestinationDescriber : ICopyDestinationDescriber
    {
        private const uint ShareReadWrite = 3;
        private const uint OpenExisting = 3;
        private const uint QueryStorageProperty = 0x002D1400;

        // Posição de BusType em STORAGE_DEVICE_DESCRIPTOR.
        private const int BusTypeOffset = 28;

        // STORAGE_BUS_TYPE: 1394, USB, SD e MMC.
        private static readonly int[] ExternalBuses = [4, 7, 12, 13];

        private static readonly string[] OneDriveVariables = ["OneDrive", "OneDriveConsumer", "OneDriveCommercial"];

        public CopyDestination Describe(string location)
        {
            string? fileName = null;
            try
            {
                var fullPath = WithoutDevicePrefix(Path.GetFullPath(location));
                fileName = Path.GetFileName(fullPath);

                var driveType = DriveType.Unknown;
                string? volumeLabel = null;
                var isExternal = false;

                // O rótulo só decide em disco fixo, e lê-lo numa unidade de rede fora do ar demora.
                if (CopyDestinationRules.HasDriveLetter(fullPath))
                {
                    var drive = new DriveInfo(fullPath[..3]);
                    driveType = drive.DriveType;
                    if (driveType == DriveType.Fixed)
                    {
                        volumeLabel = drive.VolumeLabel;
                        isExternal = IsOnExternalBus(fullPath[0]);
                    }
                }

                return CopyDestinationRules.ForWindowsPath(
                    fullPath,
                    driveType,
                    isExternal,
                    volumeLabel,
                    OneDriveVariables.Select(Environment.GetEnvironmentVariable).ToList(),
                    Environment.MachineName);
            }
            catch (Exception)
            {
                // A cópia já está gravada e conferida: sem resposta, só não se afirma onde ela ficou.
                return new(string.Empty, null, fileName);
            }
        }

        // HD externo se apresenta como disco fixo; o barramento é o que o distingue. Sem resposta conta
        // como interno: o erro fica do lado de manter o aviso.
        private static bool IsOnExternalBus(char driveLetter)
        {
            // Acesso zero: só consulta, sem ler o disco e sem exigir administrador.
            using var volume = CreateFile(
                $@"\\.\{driveLetter}:", 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (volume.IsInvalid)
                return false;

            // STORAGE_PROPERTY_QUERY zerado pede a descrição padrão do dispositivo.
            var query = new byte[12];
            var descriptor = new byte[1024];
            return DeviceIoControl(
                    volume, QueryStorageProperty, query, query.Length, descriptor, descriptor.Length, out var read, IntPtr.Zero)
                && read >= BusTypeOffset + sizeof(int)
                && ExternalBuses.Contains(BitConverter.ToInt32(descriptor, BusTypeOffset));
        }

        private static string WithoutDevicePrefix(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                return @"\\" + path[8..];

            return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(
            string fileName, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(
            SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
    }
}
