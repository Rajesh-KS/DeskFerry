using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DeskFerry.App;

/// <summary>Tells the window when a property changes.</summary>
public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        Changed(name);
        return true;
    }

    protected virtual void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
