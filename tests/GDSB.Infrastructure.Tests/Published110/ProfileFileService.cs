// Trecho v2 de Open e Save de src/GDSB.Infrastructure/ProfileFileService.cs no commit fdc8b94
// (versão publicada 1.1.0). Congelado: ficaram de fora o backup e o leitor v1; a desserialização e a
// serialização são as mesmas. Não atualize junto com o app.
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using System.Text.Json;

namespace GDSB.Infrastructure.Tests.Published110
{
    public class ProfileFileService(
        IFileCryptoServiceV2 fileCryptoServiceV2,
        IVaultFileSystem fileSystem)
    {
        public Profile Open(string location, string password)
        {
            var fileBytes = fileSystem.ReadAllBytes(location);

            var json = fileCryptoServiceV2.Decrypt(fileBytes, password);
            var profile = JsonSerializer.Deserialize<Profile>(json)
                ?? throw new InvalidPasswordOrCorruptFileException();

            return profile;
        }

        public void Save(string location, Profile profile, string password)
        {
            var json = JsonSerializer.Serialize(profile);
            var fileBytes = fileCryptoServiceV2.Encrypt(json, password);
            fileSystem.WriteAllBytes(location, fileBytes);
        }
    }
}
