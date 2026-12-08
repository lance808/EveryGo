using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace EveryGo
{
    /// <summary>
    /// 工具栏图标按钮：默认 35% 不透明，悬停 90%，150ms ease-out。
    /// 24×24 命中区域与布局尺寸严格一致，静止时也用 1/255 黑色填充，
    /// 保证整个方块都能命中，点击位置与看到的图标中心一致。
    /// </summary>
    internal sealed class ToolbarIcon : Border
    {
        /// <summary>命中区域边长（DIP）。</summary>
        public const double HitSize = 24;
        private const double IdleOpacity = 0.35;
        private const double HoverOpacity = 0.9;
        private bool _active;

        public ToolbarIcon(string tooltip, IconKind kind)
        {
            Width = HitSize;
            Height = HitSize;
            Background = Theme.TransparentHitBrush;
            CornerRadius = new CornerRadius(6);
            Tag = "interactive";
            Opacity = IdleOpacity;
            ToolTip = UiControls.MakeToolTip(tooltip);
            Cursor = Cursors.Hand;
            ToolTipService.SetInitialShowDelay(this, 350);
            ToolTipService.SetShowDuration(this, 5000);
            UseLayoutRounding = false;

            // 显式 24×24 容器 + 16×16 居中图标，保证视觉中心与点击区域中心一致。
            Grid hitArea = new Grid
            {
                Width = HitSize,
                Height = HitSize,
                Background = Theme.TransparentHitBrush
            };
            FrameworkElement icon = IconFactory.Create(kind, 16);
            // 图标不做矩形命中，点击统一由外层 24×24 方块处理。
            icon.IsHitTestVisible = false;
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            hitArea.Children.Add(icon);
            Child = hitArea;

            // 子元素铺满 24×24 时不一定撑开父 Border，这里显式兜底尺寸。
            Measure(new System.Windows.Size(HitSize, HitSize));
            Arrange(new System.Windows.Rect(0, 0, HitSize, HitSize));
        }

        public void SetActive(bool active)
        {
            _active = active;
            AnimateTo(active ? HoverOpacity : IdleOpacity);
        }

        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            Background = Theme.IconHoverBrush;
            AnimateTo(HoverOpacity);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            Background = Theme.TransparentHitBrush;
            AnimateTo(_active ? HoverOpacity : IdleOpacity);
        }

        private void AnimateTo(double target)
        {
            DoubleAnimation animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(150));
            animation.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            animation.FillBehavior = FillBehavior.HoldEnd;
            BeginAnimation(OpacityProperty, animation);
        }
    }

    internal static class UiControls
    {
        private static Style _menuItemStyle;
        private static Style _contextMenuStyle;
        private static readonly object MenuStyleLock = new object();

        public static ContextMenu CreateContextMenu()
        {
            ContextMenu menu = new ContextMenu
            {
                Background = Theme.ToastBackgroundBrush,
                BorderBrush = Theme.CardBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4),
                FontFamily = Theme.Font,
                FontSize = 11,
                HasDropShadow = false
            };
            // 深色模板延迟到首次打开时解析，避免拖慢启动。
            menu.Loaded += delegate { ApplyMenuStyles(menu); };
            menu.Opened += delegate { ApplyMenuStyles(menu); };
            return menu;
        }

        public static void ApplyMenuStyles(ContextMenu menu)
        {
            if (menu == null) return;
            if (string.Equals(menu.Tag as string, "styled", StringComparison.Ordinal)) return;

            Style menuStyle = ContextMenuStyle();
            if (menuStyle != null) menu.Style = menuStyle;
            Style itemStyle = MenuItemStyle();
            if (itemStyle != null)
            {
                menu.Resources[typeof(MenuItem)] = itemStyle;
                foreach (object item in menu.Items)
                {
                    MenuItem menuItem = item as MenuItem;
                    if (menuItem != null) menuItem.Style = itemStyle;
                }
            }
            menu.Tag = "styled";
        }

        public static Style ContextMenuStyle()
        {
            if (_contextMenuStyle != null) return _contextMenuStyle;
            lock (MenuStyleLock)
            {
                if (_contextMenuStyle != null) return _contextMenuStyle;
                try
                {
                    string xaml =
                        @"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' "
                        + @"xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' "
                        + @"TargetType='{x:Type ContextMenu}'>"
                        + @"<Setter Property='OverridesDefaultStyle' Value='True'/>"
                        + @"<Setter Property='Template'>"
                        + @"<Setter.Value>"
                        + @"<ControlTemplate TargetType='{x:Type ContextMenu}'>"
                        + @"<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' "
                        + @"BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='10' "
                        + @"Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>"
                        + @"<ScrollViewer VerticalScrollBarVisibility='Disabled' HorizontalScrollBarVisibility='Disabled' "
                        + @"Background='Transparent' Focusable='False'>"
                        + @"<ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle'/>"
                        + @"</ScrollViewer>"
                        + @"</Border>"
                        + @"</ControlTemplate>"
                        + @"</Setter.Value>"
                        + @"</Setter>"
                        + @"</Style>";
                    _contextMenuStyle = (Style)XamlReader.Parse(xaml);
                }
                catch (Exception ex)
                {
                    Logger.Error("创建深色右键菜单样式失败", ex);
                }
                return _contextMenuStyle;
            }
        }

        public static MenuItem CreateMenuItem(string header)
        {
            MenuItem item = new MenuItem { Header = header, Foreground = Theme.TextPrimaryBrush };
            return item;
        }

        public static Style MenuItemStyle()
        {
            if (_menuItemStyle != null) return _menuItemStyle;
            lock (MenuStyleLock)
            {
                if (_menuItemStyle != null) return _menuItemStyle;
                try
                {
                    string xaml =
                        @"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' "
                        + @"xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' "
                        + @"TargetType='{x:Type MenuItem}'>"
                        + @"<Setter Property='Foreground' Value='#E8EAF0'/>"
                        + @"<Setter Property='FontFamily' Value='Segoe UI Variable Text, Microsoft YaHei UI'/>"
                        + @"<Setter Property='FontSize' Value='11'/>"
                        + @"<Setter Property='Padding' Value='10,6'/>"
                        + @"<Setter Property='Template'>"
                        + @"<Setter.Value>"
                        + @"<ControlTemplate TargetType='{x:Type MenuItem}'>"
                        + @"<Border x:Name='Bd' Background='Transparent' CornerRadius='6' Padding='{TemplateBinding Padding}'>"
                        + @"<ContentPresenter ContentSource='Header' RecognizesAccessKey='True' VerticalAlignment='Center'/>"
                        + @"</Border>"
                        + @"<ControlTemplate.Triggers>"
                        + @"<Trigger Property='IsHighlighted' Value='True'>"
                        + @"<Setter TargetName='Bd' Property='Background' Value='#1FFFFFFF'/>"
                        + @"</Trigger>"
                        + @"<Trigger Property='IsEnabled' Value='False'>"
                        + @"<Setter Property='Foreground' Value='#66FFFFFF'/>"
                        + @"</Trigger>"
                        + @"</ControlTemplate.Triggers>"
                        + @"</ControlTemplate>"
                        + @"</Setter.Value>"
                        + @"</Setter>"
                        + @"</Style>";
                    _menuItemStyle = (Style)XamlReader.Parse(xaml);
                }
                catch (Exception ex)
                {
                    Logger.Error("创建深色菜单样式失败", ex);
                }
                return _menuItemStyle;
            }
        }

        public static ToolTip MakeToolTip(string text)
        {
            TextBlock content = new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = Theme.TextPrimaryBrush,
                TextWrapping = TextWrapping.NoWrap
            };
            return new ToolTip
            {
                Content = content,
                FontFamily = Theme.Font,
                Background = Theme.ToastBackgroundBrush,
                BorderBrush = Theme.CardBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5),
                HasDropShadow = false
            };
        }

        public static CheckBox ToggleSwitch(bool isChecked, Action<bool> onChange)
        {
            CheckBox box = new CheckBox
            {
                IsChecked = isChecked,
                Width = 38,
                Height = 22,
                Cursor = Cursors.Hand,
                Focusable = false,
                Tag = "interactive",
                VerticalAlignment = VerticalAlignment.Center
            };

            FrameworkElementFactory grid = new FrameworkElementFactory(typeof(Grid));
            grid.SetValue(FrameworkElement.WidthProperty, 38.0);
            grid.SetValue(FrameworkElement.HeightProperty, 22.0);

            FrameworkElementFactory track = new FrameworkElementFactory(typeof(Border));
            track.Name = "track";
            track.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            track.SetValue(Border.BackgroundProperty, Theme.ToggleOffBrush);

            FrameworkElementFactory knob = new FrameworkElementFactory(typeof(Border));
            knob.Name = "knob";
            knob.SetValue(FrameworkElement.WidthProperty, 18.0);
            knob.SetValue(FrameworkElement.HeightProperty, 18.0);
            knob.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            knob.SetValue(Border.BackgroundProperty, Theme.KnobBrush);
            knob.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            knob.SetValue(FrameworkElement.MarginProperty, new Thickness(2));

            grid.AppendChild(track);
            grid.AppendChild(knob);

            ControlTemplate template = new ControlTemplate(typeof(CheckBox));
            template.VisualTree = grid;

            Trigger trigger = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            Setter trackOn = new Setter();
            trackOn.Property = Border.BackgroundProperty;
            trackOn.Value = Theme.AccentBrush;
            trackOn.TargetName = "track";
            Setter knobOn = new Setter();
            knobOn.Property = FrameworkElement.HorizontalAlignmentProperty;
            knobOn.Value = HorizontalAlignment.Right;
            knobOn.TargetName = "knob";
            trigger.Setters.Add(trackOn);
            trigger.Setters.Add(knobOn);
            template.Triggers.Add(trigger);
            box.Template = template;

            if (onChange != null)
            {
                box.Checked += delegate { onChange(true); };
                box.Unchecked += delegate { onChange(false); };
            }
            return box;
        }

        public static FrameworkElement PillGroup(string[] labels, int selectedIndex, Action<int> onSelect)
        {
            Border track = new Border
            {
                Background = Theme.PillTrackBrush,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(2),
                Tag = "interactive",
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            StackPanel panel = new StackPanel { Orientation = Orientation.Horizontal };
            track.Child = panel;

            Border[] pills = new Border[labels.Length];
            TextBlock[] texts = new TextBlock[labels.Length];
            int current = selectedIndex;

            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                TextBlock text = new TextBlock
                {
                    Text = labels[i],
                    FontSize = 11,
                    Foreground = Theme.TextSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Border pill = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(9, 4, 9, 4),
                    Cursor = Cursors.Hand,
                    Background = Brushes.Transparent,
                    Child = text,
                    Tag = "interactive"
                };
                pill.MouseLeftButtonUp += delegate
                {
                    if (current == index) return;
                    current = index;
                    RefreshPills(pills, texts, current);
                    if (onSelect != null) onSelect(index);
                };
                pill.MouseEnter += delegate
                {
                    if (current != index) pill.Background = Theme.PillHoverBrush;
                };
                pill.MouseLeave += delegate
                {
                    if (current != index) pill.Background = Brushes.Transparent;
                };
                pills[i] = pill;
                texts[i] = text;
                panel.Children.Add(pill);
            }

            RefreshPills(pills, texts, current);
            return track;
        }

        private static void RefreshPills(Border[] pills, TextBlock[] texts, int current)
        {
            for (int i = 0; i < pills.Length; i++)
            {
                bool active = i == current;
                pills[i].Background = active ? Theme.PillActiveBrush : Brushes.Transparent;
                texts[i].Foreground = active ? Theme.TextPrimaryBrush : Theme.TextSecondaryBrush;
            }
        }

        /// <summary>
        /// 折叠模式上下翻页箭头：24×24 命中方块 + 16×16 居中实心箭头，
        /// 视觉与命中区同心；到页首/页尾时变淡且不可点击。
        /// </summary>
        public static FrameworkElement PageArrow(bool up, Action onClick)
        {
            Grid hitArea = new Grid { Width = ToolbarIcon.HitSize, Height = ToolbarIcon.HitSize };

            FrameworkElement icon = IconFactory.Create(up ? IconKind.ChevronUp : IconKind.ChevronDown, 14);
            icon.IsHitTestVisible = false;
            hitArea.Children.Add(icon);

            Border button = new Border
            {
                Width = ToolbarIcon.HitSize,
                Height = ToolbarIcon.HitSize,
                CornerRadius = new CornerRadius(6),
                Background = Theme.TransparentHitBrush,
                Child = hitArea,
                Cursor = Cursors.Hand,
                Tag = "interactive",
                Opacity = 0.9,
                UseLayoutRounding = false
            };
            button.ToolTip = MakeToolTip(up ? "上一行" : "下一行");
            ToolTipService.SetInitialShowDelay(button, 350);
            ToolTipService.SetShowDuration(button, 5000);

            button.MouseEnter += delegate
            {
                if (button.IsEnabled) button.Background = Theme.IconHoverBrush;
            };
            button.MouseLeave += delegate
            {
                button.Background = Theme.TransparentHitBrush;
            };
            button.MouseLeftButtonUp += delegate
            {
                if (button.IsEnabled && onClick != null) onClick();
            };
            return button;
        }

        public static void SetPageArrowEnabled(FrameworkElement arrow, bool isEnabled)
        {
            Border button = arrow as Border;
            if (button == null) return;
            button.IsEnabled = isEnabled;
            button.Cursor = isEnabled ? Cursors.Hand : Cursors.Arrow;
            button.Opacity = isEnabled ? 0.9 : 0.28;
            button.Background = Theme.TransparentHitBrush;
        }

        public static FrameworkElement LinkButton(string label, Action onClick)
        {
            TextBlock text = new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = Theme.AccentBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Border button = new Border
            {
                Padding = new Thickness(0, 2, 0, 2),
                Cursor = Cursors.Hand,
                Background = Theme.TransparentHitBrush,
                Child = text,
                Tag = "interactive",
                HorizontalAlignment = HorizontalAlignment.Left
            };
            // 换深色背景时恢复为透明（文字本身仍可命中）。
            TextBlock linkText = text;
            Border linkButton = button;
            linkButton.MouseEnter += delegate
            {
                linkText.Opacity = 1.0;
                linkButton.Background = Theme.PillHoverBrush;
            };
            linkButton.MouseLeave += delegate
            {
                linkText.Opacity = 0.8;
                linkButton.Background = Theme.TransparentHitBrush;
            };
            text.Opacity = 0.8;
            button.MouseLeftButtonUp += delegate
            {
                if (onClick != null) onClick();
            };
            return button;
        }

        public static FrameworkElement SmallButton(string label, Action onClick)
        {
            TextBlock text = new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = Theme.TextPrimaryBrush
            };
            Border button = new Border
            {
                Background = Theme.PillActiveBrush,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 5, 12, 5),
                Cursor = Cursors.Hand,
                Child = text,
                Tag = "interactive",
                VerticalAlignment = VerticalAlignment.Center
            };
            button.MouseEnter += delegate { button.Background = Theme.PillHoverBrush; };
            button.MouseLeave += delegate { button.Background = Theme.PillActiveBrush; };
            if (onClick != null)
            {
                button.MouseLeftButtonUp += delegate { onClick(); };
            }
            return button;
        }

        public static TextBlock SectionLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 10.5,
                Foreground = Theme.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
        }

        public static Grid SettingRow(string label, FrameworkElement control)
        {
            Grid row = new Grid { Height = 32, Margin = new Thickness(0, 0, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock text = new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = Theme.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(text, 0);
            row.Children.Add(text);

            if (control != null)
            {
                control.VerticalAlignment = VerticalAlignment.Center;
                control.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(control, 1);
                row.Children.Add(control);
            }
            return row;
        }

        public static FrameworkElement Gap(double height)
        {
            return new Border { Height = height, Background = Brushes.Transparent };
        }

        public static bool IsInteractive(object source)
        {
            DependencyObject node = source as DependencyObject;
            while (node != null)
            {
                FrameworkElement element = node as FrameworkElement;
                if (element != null)
                {
                    string tag = element.Tag as string;
                    if (tag == "interactive") return true;
                }
                if (node is ButtonBase) return true;
                node = GetParent(node);
            }
            return false;
        }

        private static DependencyObject GetParent(DependencyObject node)
        {
            try
            {
                return VisualTreeHelper.GetParent(node);
            }
            catch
            {
                return null;
            }
        }
    }
}
