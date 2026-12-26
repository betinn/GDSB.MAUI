using GDSB.MAUI.Interfaces;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeFilePickerService : IFilePickerService
    {
        public PickedFile? PickFileNameResult { get; set; } = new("content://fake-vault", "cofre.GDSBX");

        public Exception? PickFileNameException { get; set; }

        public string? PickSaveLocationResult { get; set; } = "content://fake-new-vault";

        public Exception? PickSaveLocationException { get; set; }

        public Task<PickedFile?> PickFileNameAsync() =>
            PickFileNameException is not null
                ? throw PickFileNameException
                : Task.FromResult(PickFileNameResult);

        public int PickSaveLocationCallCount { get; private set; }

        // Preenchido, o seletor fica aberto até o teste escolher.
        public TaskCompletionSource<string>? OpenSavePicker { get; set; }

        public Task<string> PickSaveLocationAsync(string suggestedName)
        {
            PickSaveLocationCallCount++;

            if (OpenSavePicker is not null)
                return OpenSavePicker.Task;

            return PickSaveLocationException is not null
                ? throw PickSaveLocationException
                : Task.FromResult(PickSaveLocationResult!);
        }
    }
}
