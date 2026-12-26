// Cópia literal de src/GDSB.Domain/Entities/SecretBox.cs no commit fdc8b94 (versão publicada 1.1.0).
// Congelada: só o namespace mudou. Não atualize junto com o app.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace GDSB.Infrastructure.Tests.Published110
{
    public class SecretBox
    {
        public bool Favorito { get; set; }
        public string BoxName { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string User { get; set; } = string.Empty;
        public string Pass {  get; set; } = string.Empty;
        public string Obs {  get; set; } = string.Empty;
    }
}
