using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace DuquxianToolbox.Plugin.MouseTsg809.Views;

/// <summary>在代码里构建动态界面用的小工厂，统一套用工具箱主题资源（DynamicResource 以适配明暗主题）。</summary>
internal static class TsgUi
{
    public static TextBlock Text(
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

    public static TextBlock Caption(string text, bool wrap = true, string brushKey = "TextTertiaryBrush")
        => Text(text, 12, brushKey, wrap: wrap);

    public static TextBlock Hint(string text, string brushKey = "TextTertiaryBrush")
        => Text(text, 11.5, brushKey, wrap: true);

    public static TextBlock Icon(string glyph, double size = 14, string brushKey = "TextSecondaryBrush")
    {
        var block = new TextBlock
        {
            Text = glyph,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        block.SetResourceReference(TextBlock.FontFamilyProperty, "IconFontFamily");
        block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return block;
    }

    public static void SetBrush(TextBlock block, string brushKey)
        => block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);

    /// <summary>小号徽标：backgroundKey 非空为浅底徽标，否则为描边标签。</summary>
    public static Border Badge(string text, string brushKey, string? backgroundKey = null)
    {
        var block = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold };
        block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = block,
        };
        if (backgroundKey != null)
        {
            border.SetResourceReference(Border.BackgroundProperty, backgroundKey);
            border.BorderThickness = new Thickness(1);
            border.BorderBrush = Brushes.Transparent;
        }
        else
        {
            border.BorderThickness = new Thickness(1);
            border.SetResourceReference(Border.BorderBrushProperty, brushKey);
        }

        return border;
    }

    public static Border Tag(string text, string brushKey, string? backgroundKey = null)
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

    public static Button Button(string content, string styleKey, RoutedEventHandler click, string? toolTip = null)
    {
        var button = new Button { Content = content };
        button.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        button.Click += click;
        if (toolTip != null)
        {
            button.ToolTip = toolTip;
            ToolTipService.SetShowOnDisabled(button, true);
        }

        return button;
    }

    public static Button IconButton(string glyph, string toolTip, RoutedEventHandler click)
    {
        var button = new Button { Content = glyph };
        button.SetResourceReference(FrameworkElement.StyleProperty, "IconButtonStyle");
        button.ToolTip = toolTip;
        ToolTipService.SetShowOnDisabled(button, true);
        button.Click += click;
        return button;
    }

    public static RadioButton Pill(string content, string groupName, bool isChecked, RoutedEventHandler? changed = null, string? toolTip = null)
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

    /// <summary>概览统计格：大号数值 + 说明文字。</summary>
    public static Border StatTile(string value, string label, string? valueBrushKey = null, string? caption = null)
    {
        var stack = new StackPanel();
        stack.Children.Add(Text(value, 19, valueBrushKey ?? "TextPrimaryBrush", FontWeights.SemiBold, trim: true));
        var labelBlock = Text(label, 12, "TextSecondaryBrush", wrap: true);
        labelBlock.Margin = new Thickness(0, 3, 0, 0);
        stack.Children.Add(labelBlock);
        if (!string.IsNullOrEmpty(caption))
        {
            var captionBlock = Hint(caption!);
            captionBlock.Margin = new Thickness(0, 2, 0, 0);
            stack.Children.Add(captionBlock);
        }

        var border = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(13, 10, 13, 11),
            Margin = new Thickness(0, 0, 10, 10),
            Child = stack,
        };
        border.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");
        border.BorderThickness = new Thickness(1);
        return border;
    }

    /// <summary>说明性页面脚注卡片：左侧图标 + 说明文本。</summary>
    public static Border FootnoteCard(string text, string glyph = "\uE946")
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = Icon(glyph, 13, "TextTertiaryBrush");
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 10, 0);
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);
        var caption = Caption(text);
        caption.LineHeight = 18;
        Grid.SetColumn(caption, 1);
        grid.Children.Add(caption);

        var border = new Border { Child = grid, Padding = new Thickness(16, 11, 18, 11), Margin = new Thickness(0, 12, 0, 0) };
        border.SetResourceReference(FrameworkElement.StyleProperty, "CardBorderStyle");
        return border;
    }

    public static StackPanel FieldLabel(string text, double topMargin = 12)
    {
        var block = new TextBlock { Text = text, FontSize = 12.5, Margin = new Thickness(0, topMargin, 0, 5) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return new StackPanel { Children = { block } };
    }
}
