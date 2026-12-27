using System.Windows.Input;

namespace DeskFerry.App;

/// <summary>Connects a button to a method of the view model.</summary>
public sealed class Command(Func<Task> run, Func<bool>? canRun = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => canRun?.Invoke() ?? true;

    public async void Execute(object? parameter)
    {
        if (CanExecute(parameter))
            await run();
    }

    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
