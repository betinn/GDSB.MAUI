using System.Text.Json;
using System.Text.Json.Serialization;

namespace GDSB.Domain.Entities
{
    // Só para SecretBox.ExcluidoEm. Um valor que não dá para entender vira "sem marca": o cofre abre
    // e o item volta a ser normal, em vez de o arquivo ser recusado ou o item ser apagado por engano.
    // Data sem fuso conta como ilegível: o app nunca grava assim e adivinhar poderia adiantar a
    // exclusão definitiva.
    internal sealed class TrashMarkJsonConverter : JsonConverter<DateTime?>
    {
        public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                // Objeto ou lista precisam ser consumidos inteiros.
                reader.Skip();
                return null;
            }

            try
            {
                return reader.TryGetDateTime(out var parsed)
                    && parsed.Kind != DateTimeKind.Unspecified
                    && reader.TryGetDateTimeOffset(out var withZone)
                        ? withZone.UtcDateTime
                        : null;
            }
            catch (InvalidOperationException)
            {
                // Texto com escape que não forma UTF-16 válido.
                return null;
            }
        }

        public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
        {
            if (value is not { } date)
            {
                writer.WriteNullValue();
                return;
            }

            // Sem o "Z" a própria leitura descartaria a marca.
            writer.WriteStringValue(date.Kind == DateTimeKind.Local
                ? date.ToUniversalTime()
                : DateTime.SpecifyKind(date, DateTimeKind.Utc));
        }
    }
}
