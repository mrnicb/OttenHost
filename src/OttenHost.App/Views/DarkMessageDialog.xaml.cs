using System.Media;
using System.Windows;
using System.Windows.Media;
using OttenHost.Localization;

namespace OttenHost.Views;

public partial class DarkMessageDialog : Window
{
    private MessageBoxResult _result;
    private readonly MessageBoxResult _closeDefaultResult;
    private MessageBoxResult _primaryResult = MessageBoxResult.OK;
    private MessageBoxResult _secondaryResult = MessageBoxResult.Cancel;
    private MessageBoxResult _cancelOrNoResult = MessageBoxResult.Cancel;

    public DarkMessageDialog(
        string message,
        string title = "OttenHost",
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None)
    {
        InitializeComponent();
        OttenHost.Controls.DarkTitleBarHelper.Enable(this);

        MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 80);
        MaxWidth = Math.Max(520, Math.Min(760, SystemParameters.WorkArea.Width - 80));
        Loaded += (_, _) =>
        {
            if (ActualHeight >= MaxHeight - 1)
                SizeToContent = SizeToContent.Manual;
        };

        var safeTitle = string.IsNullOrWhiteSpace(title) ? "OttenHost" : title.Trim();
        Title = safeTitle.Contains("OttenHost", StringComparison.OrdinalIgnoreCase)
            ? safeTitle
            : $"{safeTitle} – OttenHost";
        HeaderText.Text = safeTitle;
        MessageText.Text = message ?? string.Empty;

        ConfigureIcon(icon);
        _closeDefaultResult = ConfigureButtons(buttons, icon);
        _result = _closeDefaultResult;
    }

    public static MessageBoxResult Show(
        string message,
        string title = "OttenHost",
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None,
        Window? owner = null)
    {
        var app = Application.Current;
        if (app is null || app.Dispatcher is null || app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
            return MessageBox.Show(message, string.IsNullOrWhiteSpace(title) ? "OttenHost" : title, buttons, icon);

        if (!app.Dispatcher.CheckAccess())
            return app.Dispatcher.Invoke(() => ShowOnUiThread(app, message, title, buttons, icon, owner));

        return ShowOnUiThread(app, message, title, buttons, icon, owner);
    }

    public static MessageBoxResult Show(
        Window? owner,
        string message,
        string title = "OttenHost",
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None)
        => Show(message, title, buttons, icon, owner);

    private static MessageBoxResult ShowOnUiThread(
        Application app,
        string message,
        string title,
        MessageBoxButton buttons,
        MessageBoxImage icon,
        Window? explicitOwner)
    {
        var dlg = new DarkMessageDialog(message, title, buttons, icon);

        Window? resolvedOwner = null;
        if (explicitOwner is { IsLoaded: true, IsVisible: true })
        {
            resolvedOwner = explicitOwner;
        }
        else
        {
            resolvedOwner = app.Windows
                .OfType<Window>()
                .Where(w => !ReferenceEquals(w, dlg) && w.IsLoaded && w.IsVisible)
                .LastOrDefault(w => w.IsActive)
                ?? (app.MainWindow is { IsLoaded: true, IsVisible: true } mainWin && !ReferenceEquals(mainWin, dlg)
                    ? mainWin
                    : null);
        }

        if (resolvedOwner is not null)
        {
            try
            {
                dlg.Owner = resolvedOwner;
            }
            catch (InvalidOperationException)
            {
                resolvedOwner = null;
            }
        }

        if (resolvedOwner is null)
        {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.ShowInTaskbar = true;
            dlg.Topmost = true;
        }

        dlg.ShowDialog();
        return dlg._result;
    }

    private void ConfigureIcon(MessageBoxImage icon)
    {
        // Note: In WPF MessageBoxImage, Warning == Exclamation, Error == Hand == Stop, Information == Asterisk
        switch (icon)
        {
            case MessageBoxImage.Information:
                ApplyBadge("#1D3557", "#60A5FA", "i", SystemSounds.Asterisk);
                break;
            case MessageBoxImage.Warning:
                ApplyBadge("#3B2609", "#FBBF24", "!", SystemSounds.Exclamation);
                break;
            case MessageBoxImage.Error:
                ApplyBadge("#3B1219", "#F87171", "✕", SystemSounds.Hand);
                break;
            case MessageBoxImage.Question:
                ApplyBadge("#1E2B4A", "#93C5FD", "?", SystemSounds.Question);
                break;
            default:
                IconBadge.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void ApplyBadge(string bgHex, string fgHex, string glyph, SystemSound sound)
    {
        IconBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgHex));
        IconGlyph.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fgHex));
        IconGlyph.Text = glyph;
        IconBadge.Visibility = Visibility.Visible;

        try
        {
            sound.Play();
        }
        catch
        {
            // Audio device or sound scheme unavailable
        }
    }

    private MessageBoxResult ConfigureButtons(MessageBoxButton buttons, MessageBoxImage icon)
    {
        switch (buttons)
        {
            case MessageBoxButton.OKCancel:
                _secondaryResult = MessageBoxResult.Cancel;
                SecondaryButton.Content = Loc.Get("Dialog_Cancel");
                SecondaryButton.IsCancel = true;
                SecondaryButton.Visibility = Visibility.Visible;

                _primaryResult = MessageBoxResult.OK;
                PrimaryButton.Content = Loc.Get("Dialog_OK");
                PrimaryButton.IsDefault = true;
                return MessageBoxResult.Cancel;

            case MessageBoxButton.YesNo:
                _secondaryResult = MessageBoxResult.No;
                SecondaryButton.Content = Loc.Get("Dialog_No");
                SecondaryButton.IsCancel = true;
                SecondaryButton.Visibility = Visibility.Visible;

                _primaryResult = MessageBoxResult.Yes;
                PrimaryButton.Content = Loc.Get("Dialog_Yes");
                PrimaryButton.IsDefault = true;
                if (icon == MessageBoxImage.Error)
                    PrimaryButton.Style = (Style)FindResource("DangerButtonStyle");
                return MessageBoxResult.No;

            case MessageBoxButton.YesNoCancel:
                _cancelOrNoResult = MessageBoxResult.Cancel;
                CancelOrNoButton.Content = Loc.Get("Dialog_Cancel");
                CancelOrNoButton.IsCancel = true;
                CancelOrNoButton.Visibility = Visibility.Visible;

                _secondaryResult = MessageBoxResult.No;
                SecondaryButton.Content = Loc.Get("Dialog_No");
                SecondaryButton.IsCancel = false;
                SecondaryButton.Visibility = Visibility.Visible;

                _primaryResult = MessageBoxResult.Yes;
                PrimaryButton.Content = Loc.Get("Dialog_Yes");
                PrimaryButton.IsDefault = true;
                return MessageBoxResult.Cancel;

            case MessageBoxButton.OK:
            default:
                _primaryResult = MessageBoxResult.OK;
                PrimaryButton.Content = Loc.Get("Dialog_OK");
                PrimaryButton.IsDefault = true;
                PrimaryButton.IsCancel = true;
                return MessageBoxResult.OK;
        }
    }

    private void PrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        _result = _primaryResult;
        DialogResult = _primaryResult is MessageBoxResult.OK or MessageBoxResult.Yes;
        Close();
    }

    private void SecondaryButton_Click(object sender, RoutedEventArgs e)
    {
        _result = _secondaryResult;
        DialogResult = false;
        Close();
    }

    private void CancelOrNoButton_Click(object sender, RoutedEventArgs e)
    {
        _result = _cancelOrNoResult;
        DialogResult = false;
        Close();
    }
}
