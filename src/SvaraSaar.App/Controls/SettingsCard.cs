using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SvaraSaar.App.Controls;

/// <summary>
/// One row of a settings group, as in Windows 11 Settings: icon, header and description on the left, the
/// control on the right (or below it, for wide controls such as multi-line text). Styled in Themes/Styles.xaml.
/// </summary>
public sealed partial class SettingsCard : ContentControl
{
    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingsCard), new PropertyMetadata(""));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingsCard), new PropertyMetadata("", (d, _) => ((SettingsCard)d).UpdateParts()));

    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(SettingsCard), new PropertyMetadata("", (d, _) => ((SettingsCard)d).UpdateParts()));

    public static readonly DependencyProperty ContentBelowProperty =
        DependencyProperty.Register(nameof(ContentBelow), typeof(bool), typeof(SettingsCard), new PropertyMetadata(false, (d, _) => ((SettingsCard)d).UpdateParts()));

    public SettingsCard()
    {
        DefaultStyleKey = typeof(SettingsCard);
    }

    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>A Segoe Fluent Icons glyph, for example "" (microphone).</summary>
    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    /// <summary>Put the control under the text, full width (multi-line text boxes, rows of fields).</summary>
    public bool ContentBelow
    {
        get => (bool)GetValue(ContentBelowProperty);
        set => SetValue(ContentBelowProperty, value);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        UpdateParts();
    }

    private void UpdateParts()
    {
        if (GetTemplateChild("DescriptionText") is FrameworkElement description)
        {
            description.Visibility = string.IsNullOrEmpty(Description) ? Visibility.Collapsed : Visibility.Visible;
        }

        if (GetTemplateChild("IconHost") is FrameworkElement icon)
        {
            icon.Visibility = string.IsNullOrEmpty(Glyph) ? Visibility.Collapsed : Visibility.Visible;
        }

        if (GetTemplateChild("ContentHost") is FrameworkElement content)
        {
            Grid.SetRow(content, ContentBelow ? 1 : 0);
            Grid.SetColumn(content, ContentBelow ? 1 : 2);
            Grid.SetColumnSpan(content, ContentBelow ? 2 : 1);
            content.HorizontalAlignment = ContentBelow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        }
    }
}
