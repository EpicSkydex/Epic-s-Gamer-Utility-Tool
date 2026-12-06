using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GamerUtilityTool.ViewModels;

/// <summary>
/// Minimal INotifyPropertyChanged base. Hand-rolled instead of pulling in an MVVM
/// framework — keeping with the "anti-bloat" goal of the project.
/// </summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Sets a backing field and raises change notification if it changed.</summary>
    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
