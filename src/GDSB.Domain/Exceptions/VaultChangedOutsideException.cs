namespace GDSB.Domain.Exceptions
{
    // O destino não tem o conteúdo que o app leu ou gravou por último (outro aparelho, pela
    // sincronização): gravar apagaria o que a pessoa nunca viu. Nada foi gravado. Não deriva de
    // IOException para não ser tratada como falha de leitura.
    public class VaultChangedOutsideException(string location)
        : Exception($"O cofre em {location} mudou fora do app; nada foi gravado.");
}
