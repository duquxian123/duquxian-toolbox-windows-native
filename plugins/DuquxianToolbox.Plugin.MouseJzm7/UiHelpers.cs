using System.Windows;
using System.Windows.Controls;

namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>在代码里构建动态界面用的小工厂，统一套用工具箱主题资源。</summary>
internal static class Ui
{
    public static TextBlock MakeText(
        string text,
        double fontSize = 13,
        string? brushKey = null,
        FontWeight? weight = null,
        bool wrap = false,
        bool trim = false)
    {
        var block = new TextBlock { Text = text, FontSize = fontSize };
        if (weight is { } w)
        {
            block.FontWeight = w;
        }

        if (wrap)
        {
            block.TextWrapping = TextWrapping.Wrap;
        }

        if (trim)
        {
            block.TextTrimming = TextTrimming.CharacterEllipsis;
        }

        if (brushKey != null)
        {
            block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        }

        return block;
    }

    public static TextBlock MakeHint(string text, string brushKey = "TextTertiaryBrush")
    {
        var block = MakeText(text, 11.5, brushKey, wrap: true);
        return block;
    }

    /// <summary>小号标签：传入 backgroundKey 为实底徽标，否则为描边标签（“已修改”等）。</summary>
    public static Border MakeTag(string text, string brushKey, string? backgroundKey = null)
    {
        var block = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold };
        block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        var border = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 1, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = block,
        };
        if (backgroundKey != null)
        {
            border.SetResourceReference(Border.BackgroundProperty, backgroundKey);
        }
        else
        {
            border.BorderThickness = new Thickness(1);
            border.SetResourceReference(Border.BorderBrushProperty, brushKey);
        }

        return border;
    }

    public static Button MakeButton(string content, string styleKey, RoutedEventHandler click, string? toolTip = null)
    {
        var button = new Button { Content = content };
        button.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        button.Click += click;
        if (toolTip != null)
        {
            button.ToolTip = toolTip;
            System.Windows.Controls.ToolTipService.SetShowOnDisabled(button, true);
        }

        return button;
    }

    public static RadioButton MakePill(
        string content,
        string groupName,
        bool isChecked,
        RoutedEventHandler? changed,
        string? toolTip = null)
    {
        var pill = new RadioButton
        {
            Content = content,
            GroupName = groupName,
            IsChecked = isChecked,
            VerticalAlignment = VerticalAlignment.Center,
        };
        pill.SetResourceReference(FrameworkElement.StyleProperty, "PillRadioButtonStyle");
        if (toolTip != null)
        {
            pill.ToolTip = toolTip;
        }

        if (changed != null)
        {
            pill.Checked += changed;
        }

        return pill;
    }

    public static StackPanel MakeStat(string label, string value, string valueBrushKey)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 26, 0) };
        var valueBlock = MakeText(value, 15, valueBrushKey, FontWeights.SemiBold);
        stack.Children.Add(valueBlock);
        var caption = MakeText(label, 11.5, "TextTertiaryBrush");
        caption.Margin = new Thickness(0, 1, 0, 0);
        stack.Children.Add(caption);
        return stack;
    }
}
