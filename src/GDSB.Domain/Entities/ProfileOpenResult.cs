namespace GDSB.Domain.Entities
{
    // WasLegacyFormat sinaliza que o arquivo lido ainda está no formato v1 (fraco) — quem abriu
    // deve chamar IProfileFileService.Save logo em seguida para migrar para v2 de forma transparente.
    // Signature identifica os bytes lidos: é o que se devolve em SaveOptions.ExpectedSignature.
    public sealed record ProfileOpenResult(Profile Profile, bool WasLegacyFormat, string Signature = "")
    {
        // O Profile carrega senhas: o record não pode imprimi-lo.
        public override string ToString() => nameof(ProfileOpenResult);
    }
}
