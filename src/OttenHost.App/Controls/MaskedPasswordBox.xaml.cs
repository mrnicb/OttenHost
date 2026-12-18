using System.Windows;
using System.Windows.Controls;

namespace OttenHost.Controls;

public partial class MaskedPasswordBox : UserControl
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(
            nameof(Text),
            typeof(string),
            typeof(MaskedPasswordBox),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextChanged));

    private bool _isSyncing;
    private bool _isRevealed;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public MaskedPasswordBox()
    {
        InitializeComponent();
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not MaskedPasswordBox ctrl || ctrl._isSyncing)
            return;

        var val = e.NewValue as string ?? string.Empty;
        ctrl._isSyncing = true;
        try
        {
            if (ctrl.HiddenBox.Password != val)
                ctrl.HiddenBox.Password = val;
            if (ctrl.PlainBox.Text != val)
                ctrl.PlainBox.Text = val;
        }
        finally
        {
            ctrl._isSyncing = false;
        }
    }

    private void HiddenBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        _isSyncing = true;
        try
        {
            PlainBox.Text = HiddenBox.Password;
            Text = HiddenBox.Password;
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void PlainBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncing) return;
        _isSyncing = true;
        try
        {
            HiddenBox.Password = PlainBox.Text;
            Text = PlainBox.Text;
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void ToggleButton_OnClick(object sender, RoutedEventArgs e)
    {
        _isRevealed = !_isRevealed;
        HiddenBox.Visibility = _isRevealed ? Visibility.Collapsed : Visibility.Visible;
        PlainBox.Visibility = _isRevealed ? Visibility.Visible : Visibility.Collapsed;
        ToggleButton.ToolTip = _isRevealed ? "Passwort verbergen" : "Passwort anzeigen";
    }
}
