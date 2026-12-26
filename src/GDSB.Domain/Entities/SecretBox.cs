using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace GDSB.Domain.Entities
{
    public class SecretBox
    {
        public bool Favorito { get; set; }
        public string BoxName { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string User { get; set; } = string.Empty;
        public string Pass {  get; set; } = string.Empty;
        public string Obs {  get; set; } = string.Empty;

        // Quando foi para a Lixeira, em UTC; nulo é item normal. Fica por último e some do JSON quando
        // nulo, para um cofre sem lixeira continuar com o mesmo conteúdo que a versão 1.1.0 grava.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        [JsonConverter(typeof(TrashMarkJsonConverter))]
        public DateTime? ExcluidoEm { get; set; }
    }
}
