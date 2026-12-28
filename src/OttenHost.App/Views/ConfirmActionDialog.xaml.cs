using System.Windows;
using OttenHost.Localization;

namespace OttenHost.Views;

public partial class ConfirmActionDialog : Window
{
    public bool IsConfirmed { get; private set; }
    public bool IsOptionChecked => OptionCheckBox.IsChecked == true;

    public ConfirmActionDialog(
        string title,
        string header,
        string message,
        string confirmButtonText,
        bool isDanger = false,
        string? cancelButtonText = null,
        string? warningText = null,
        string? checkBoxLabel = null,
        bool defaultCheckBoxValue = false)
    {
        InitializeComponent();
        OttenHost.Controls.DarkTitleBarHelper.Enable(this);

        MaxHeight = Math.Max(360, SystemParameters.WorkArea.Height - 80);
        MaxWidth = Math.Max(540, Math.Min(760, SystemParameters.WorkArea.Width - 80));
        Loaded += (_, _) =>
        {
            if (ActualHeight >= MaxHeight - 1)
                SizeToContent = SizeToContent.Manual;
        };

        Title = $"{title} – OttenHost";
        HeaderText.Text = header;
        MessageText.Text = message;
        ConfirmButton.Content = confirmButtonText;
        CancelButton.Content = string.IsNullOrWhiteSpace(cancelButtonText)
            ? Loc.Get("Common_Cancel")
            : cancelButtonText;

        if (isDanger)
        {
            ConfirmButton.Style = (Style)FindResource("DangerButtonStyle");
        }

        if (!string.IsNullOrWhiteSpace(warningText))
        {
            WarningTextBlock.Text = warningText;
            WarningBanner.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(checkBoxLabel))
        {
            OptionCheckBox.Content = checkBoxLabel;
            OptionCheckBox.IsChecked = defaultCheckBoxValue;
            OptionContainer.Visibility = Visibility.Visible;
        }
    }

    public static (bool Confirmed, bool CheckBoxChecked) Show(
        Window? owner,
        string title,
        string header,
        string message,
        string confirmButtonText,
        bool isDanger = false,
        string? cancelButtonText = null,
        string? warningText = null,
        string? checkBoxLabel = null,
        bool defaultCheckBoxValue = false)
    {
        var dlg = new ConfirmActionDialog(
            title,
            header,
            message,
            confirmButtonText,
            isDanger,
            cancelButtonText,
            warningText,
            checkBoxLabel,
            defaultCheckBoxValue);

        if (owner is not null && owner.IsLoaded)
            dlg.Owner = owner;

        var ok = dlg.ShowDialog() == true && dlg.IsConfirmed;
        return (ok, dlg.IsOptionChecked);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        IsConfirmed = true;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        IsConfirmed = false;
        DialogResult = false;
        Close();
    }
}
