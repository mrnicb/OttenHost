using System.Reflection;
using System.Windows;
using System.Xml;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace OttenHost.Controls;

/// <summary>
/// Provides bindable DocumentText and embedded .xshd dark syntax highlighting for AvalonEdit (single-file safe).
/// </summary>
public static class AvalonEditBindingHelper
{
    private static readonly Lazy<IHighlightingDefinition?> IniHighlight = new(() => LoadEmbeddedXshd("OttenHost.Assets.Syntax.IniDark.xshd"));
    private static readonly Lazy<IHighlightingDefinition?> XmlHighlight = new(() => LoadEmbeddedXshd("OttenHost.Assets.Syntax.XmlDark.xshd"));

    public static readonly DependencyProperty BindableTextProperty =
        DependencyProperty.RegisterAttached(
            "BindableText",
            typeof(string),
            typeof(AvalonEditBindingHelper),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBindableTextChanged));

    public static readonly DependencyProperty SyntaxModeProperty =
        DependencyProperty.RegisterAttached(
            "SyntaxMode",
            typeof(string),
            typeof(AvalonEditBindingHelper),
            new PropertyMetadata(string.Empty, OnSyntaxModeChanged));

    private static readonly DependencyProperty IsUpdatingProperty =
        DependencyProperty.RegisterAttached("IsUpdating", typeof(bool), typeof(AvalonEditBindingHelper), new PropertyMetadata(false));

    private static readonly DependencyProperty IsHookedProperty =
        DependencyProperty.RegisterAttached("IsHooked", typeof(bool), typeof(AvalonEditBindingHelper), new PropertyMetadata(false));

    public static string GetBindableText(DependencyObject obj) => (string)obj.GetValue(BindableTextProperty);
    public static void SetBindableText(DependencyObject obj, string value) => obj.SetValue(BindableTextProperty, value);

    public static string GetSyntaxMode(DependencyObject obj) => (string)obj.GetValue(SyntaxModeProperty);
    public static void SetSyntaxMode(DependencyObject obj, string value) => obj.SetValue(SyntaxModeProperty, value);

    private static void OnBindableTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextEditor editor)
            return;

        if (!(bool)editor.GetValue(IsHookedProperty))
        {
            editor.SetValue(IsHookedProperty, true);
            editor.TextChanged += (_, _) =>
            {
                if ((bool)editor.GetValue(IsUpdatingProperty))
                    return;

                editor.SetValue(IsUpdatingProperty, true);
                SetBindableText(editor, editor.Text);
                editor.SetValue(IsUpdatingProperty, false);
            };
        }

        if ((bool)editor.GetValue(IsUpdatingProperty))
            return;

        var incoming = e.NewValue as string ?? string.Empty;
        if (!string.Equals(editor.Text, incoming, StringComparison.Ordinal))
        {
            editor.SetValue(IsUpdatingProperty, true);
            editor.Text = incoming;
            editor.SetValue(IsUpdatingProperty, false);
        }
    }

    private static void OnSyntaxModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextEditor editor)
            return;

        var mode = (e.NewValue as string ?? "INI").ToUpperInvariant();
        editor.SyntaxHighlighting = mode switch
        {
            "XML" => XmlHighlight.Value,
            "INI" => IniHighlight.Value,
            _ => null
        };
    }

    private static IHighlightingDefinition? LoadEmbeddedXshd(string resourceName)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(resourceName);
        if (stream is null)
            return null;

        using var reader = new XmlTextReader(stream);
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}
