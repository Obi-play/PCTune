using System.Windows.Input;

namespace PCTune.App.ViewModels;

public sealed class RelayCommand(Func<Task> execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    public async void Execute(object? parameter) => await execute();
}

/// <summary>Comando con parámetro entero (navegación).</summary>
public sealed class NavCommand(Action<int> action) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter)
    {
        if (int.TryParse(parameter?.ToString(), out var i)) action(i);
    }
}

/// <summary>Comando con un parámetro cualquiera (p. ej. el perfil pulsado).</summary>
public sealed class ParamCommand(Action<object?> action) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => action(parameter);
}
