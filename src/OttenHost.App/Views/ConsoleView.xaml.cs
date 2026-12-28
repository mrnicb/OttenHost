using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OttenHost.Core.Models;
using OttenHost.ViewModels;

namespace OttenHost.Views;

public partial class ConsoleView : UserControl
{
    public ConsoleView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ServerCardViewModel oldVm)
            oldVm.FilteredLogs.CollectionChanged -= OnLogsChanged;

        if (e.NewValue is ServerCardViewModel newVm)
            newVm.FilteredLogs.CollectionChanged += OnLogsChanged;

        CopySelectedButton.IsEnabled = LogListBox.SelectedItems.Count > 0;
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

    private void LogListBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CopySelectedButton.IsEnabled = LogListBox.SelectedItems.Count > 0;
    }

    private void LogListBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (CopySelectedLogLines())
                e.Handled = true;
        }
    }

    private void CopySelectedButton_OnClick(object sender, RoutedEventArgs e)
    {
        CopySelectedLogLines();
    }

    private bool CopySelectedLogLines()
    {
        if (LogListBox.SelectedItems.Count == 0)
            return false;

        List<LogLine> lines;
        if (DataContext is ServerCardViewModel vm)
        {
            var selectedSet = new HashSet<LogLine>(LogListBox.SelectedItems.OfType<LogLine>());
            lines = vm.FilteredLogs.Where(selectedSet.Contains).ToList();
        }
        else
        {
            lines = LogListBox.SelectedItems.OfType<LogLine>().ToList();
        }

        if (lines.Count == 0)
            return false;

        var text = string.Join(Environment.NewLine, lines.Select(l => l.Formatted));
        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            return false;
        }

        if (DataContext is ServerCardViewModel cardVm)
            cardVm.NotifyLogLinesCopied(lines.Count);

        return true;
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
