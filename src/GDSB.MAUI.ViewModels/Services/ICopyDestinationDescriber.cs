namespace GDSB.MAUI.Services
{
    /// <summary>
    /// O que a plataforma sabe dizer de um lugar escolhido no seletor. Label vazio e IsOffDevice
    /// nulo querem dizer que ela não sabe; FileName nulo, que não deu para descobrir o nome.
    /// </summary>
    public sealed record CopyDestination(string Label, bool? IsOffDevice, string? FileName);

    public interface ICopyDestinationDescriber
    {
        CopyDestination Describe(string location);
    }
}
