namespace GamerUtilityTool.ViewModels;

/// <summary>
/// One row in the Smart Process Pauser list: a user-facing process name plus a
/// checkbox. Toggling notifies the parent so the selection persists to config.
/// </summary>
public sealed class ProcessItemViewModel : ViewModelBase
{
    private readonly Action<ProcessItemViewModel> _onToggled;
    private bool _isSelected;

    public string Name { get; }

    public ProcessItemViewModel(string name, bool isSelected, Action<ProcessItemViewModel> onToggled)
    {
        Name = name;
        _isSelected = isSelected;
        _onToggled = onToggled;
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (SetProperty(ref _isSelected, value) && !_quiet) _onToggled(this); }
    }

    private bool _quiet;

    /// <summary>Updates the checkbox from code without firing the toggle callback
    /// (used to re-sync the list after the backing collection changed elsewhere).</summary>
    public void SetSelectedQuiet(bool value)
    {
        _quiet = true;
        IsSelected = value;
        _quiet = false;
    }
}
