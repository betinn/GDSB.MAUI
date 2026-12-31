namespace GDSB.MAUI.Services
{
    public interface IAlertService
    {
        Task DisplayAlertAsync(string? title, string message, string cancel);

        /// <summary>Pergunta de sim ou não; true só quando a pessoa escolhe "accept".</summary>
        Task<bool> ConfirmAsync(string? title, string message, string accept, string cancel);
    }
}
