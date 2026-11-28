using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;
using ScriptManager.App.ViewModels;

namespace ScriptManager.App.Views;

public partial class LogsView : UserControl
{
    private LogsViewModel? _vm;

    public LogsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.FilteredEntries.CollectionChanged -= OnEntriesChanged;
        }

        _vm = DataContext as LogsViewModel;
        if (_vm is not null)
        {
            _vm.FilteredEntries.CollectionChanged += OnEntriesChanged;
        }
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_vm is null || !_vm.AutoScroll || e.Action != NotifyCollectionChangedAction.Add)
            return;

        if (_vm.FilteredEntries.Count > 0)
        {
            var last = _vm.FilteredEntries[^1];
            Dispatcher.UIThread.Post(() => LogListBox.ScrollIntoView(last));
        }
    }
}
