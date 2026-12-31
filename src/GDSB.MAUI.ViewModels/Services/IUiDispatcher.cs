namespace GDSB.MAUI.Services
{
    /// <summary>Leva um trabalho para a thread de tela, de onde quer que se chame.</summary>
    public interface IUiDispatcher
    {
        void Post(Func<Task> work);
    }
}
