using System.Collections.Specialized;
using System.Windows.Controls;
using System.Windows.Input;
using OttenHost.ViewModels;

namespace OttenHost.Views;

public partial class ConsoleView : UserControl
{
    public ConsoleView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ServerCardViewModel oldVm)
            oldVm.FilteredLogs.CollectionChanged -= OnLogsChanged;

        if (e.NewValue is ServerCardViewModel newVm)
            newVm.FilteredLogs.CollectionChanged += OnLogsChanged;
    }

    private bool _scrollScheduled;

    private void OnLogsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_scrollScheduled || DataContext is not ServerCardViewModel vm || !vm.AutoScrollLogs || LogListBox.Items.Count == 0)
            return;

        _scrollScheduled = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            _scrollScheduled = false;
            if (DataContext is ServerCardViewModel current && current.AutoScrollLogs && LogListBox.Items.Count > 0)
                LogListBox.ScrollIntoView(LogListBox.Items[^1]);
        }));
    }

    private void CommandInputBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ServerCardViewModel vm)
            return;

        if (e.Key == Key.Enter)
        {
            vm.SendConsoleCommandCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            var prev = vm.ConsoleHistory.NavigateUp(vm.ConsoleInput);
            if (prev is not null)
            {
                vm.ConsoleInput = prev;
                CommandInputBox.CaretIndex = prev.Length;
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Down)
        {
            var next = vm.ConsoleHistory.NavigateDown();
            if (next is not null)
            {
                vm.ConsoleInput = next;
                CommandInputBox.CaretIndex = next.Length;
                e.Handled = true;
            }
        }
    }
}
