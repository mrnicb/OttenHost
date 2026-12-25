using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OttenHost.ViewModels;

namespace OttenHost.Views;

public partial class ServerDetailView : UserControl
{
    public ServerDetailView()
    {
        InitializeComponent();
    }

    private void ProfileSetting_OnChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && sender is UIElement el && el.IsKeyboardFocusWithin && DataContext is ServerCardViewModel vm)
        {
            vm.MarkProfileDirty();
            if (e.OriginalSource is CheckBox)
                vm.RefreshBackupStatus();
        }
    }

    private void MapComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && sender is ComboBox cb && (cb.IsKeyboardFocusWithin || cb.IsDropDownOpen) && DataContext is ServerCardViewModel vm)
            vm.MarkProfileDirty();
    }

    private void BrowseCustomBackupDir_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ServerCardViewModel vm)
            return;

        var dialog = new OpenFolderDialog
        {
            Title = "Benutzerdefinierten Backup-Ordner auswählen (z.B. zweite Festplatte oder NAS)"
        };
        if (dialog.ShowDialog() == true)
        {
            vm.Profile.CustomBackupDirectory = dialog.FolderName;
            vm.PersistProfileOnly();
            vm.RefreshBackups();
        }
    }

    private void ClearAsaModSearch_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is ServerCardViewModel vm)
            vm.AsaModSearch = string.Empty;
    }

    private void ClearMinecraftModSearch_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is ServerCardViewModel vm)
            vm.MinecraftModSearch = string.Empty;
    }

    private void ServerIcon_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DataContext is ServerCardViewModel vm)
            vm.ChangeCustomIcon();
    }

    private void MinecraftMods_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            var hasModFile = files?.Any(f =>
                f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)) == true;
            e.Effects = hasModFile ? DragDropEffects.Copy : DragDropEffects.None;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void MinecraftMods_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is not ServerCardViewModel vm || !e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            try
            {
                vm.AddMinecraftModFilesFromPaths(files);
            }
            catch (Exception ex)
            {
                DarkMessageDialog.Show($"Mod-Dateien konnten nicht kopiert werden:\n{ex.Message}", "Minecraft-Mods", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        e.Handled = true;
    }
}
