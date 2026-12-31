// Cópia literal de src/GDSB.Domain/Entities/Profile.cs no commit fdc8b94 (versão publicada 1.1.0).
// Congelada: só o namespace mudou. Não atualize junto com o app.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace GDSB.Infrastructure.Tests.Published110
{
    public class Profile
    {
        public string Nome { get; set; } = string.Empty;
        public List<SecretBox> Boxes { get; set; } = new List<SecretBox>();
        public VaultSettings Settings { get; set; } = new();

    }
}
