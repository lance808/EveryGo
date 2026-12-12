using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace EveryGo
{
    internal sealed class MainWindow : Window
    {
        private readonly ConfigStore _store;
        private readonly Config _config;
        private string _startupNotice;

        private Border _card;
        private Grid _cardContent;
        private Border _baseLayer;
        private Image _backgroundImage;
        private Border _tintLayer;
        private Border _bottomShade;
        private Grid _gridHost;
        private ScrollViewer _gridScroll;
        private Border _pager;
        private FrameworkElement _pagerUp;
        private FrameworkElement _pagerDown;
        private TextBlock _pagerText;
        private int _visibleRow;
        private ToolbarIcon _pinIcon;
        private SettingsWindow _settings;
        private TrayService _tray;
        private string _loadedBackgroundPath;
        private bool _backgroundNoticeShown;
        private bool _glassFallbackLogged;

        private DispatcherTimer _saveTimer;
        private DispatcherTimer _toastTimer;
        private DispatcherTimer _iconRefreshTimer;
        private Border _toast;
        private TextBlock _toastText;

        private readonly Dictionary<string, AppTile> _tiles =
            new Dictionary<string, AppTile>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _iconFallbackNotified =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private string _pendingAppearId;
        private bool _readyForSave;
        private bool _exiting;

        // ---- 拖动排序状态（同排 / 跨行）----
        /// <summary>按住后移动超过该距离（DIP）才进入拖动，低于阈值仍是单击启动。</summary>
        private const double DragThreshold = 6.0;
        private AppTile _dragCandidate;
        private bool _dragArmed;
        private Point _dragStartPoint;
        private bool _dragActive;
        private AppTile _dragTile;
        private int _dragSourceIndex = -1;
        private int _dragTargetIndex = -1;
        private Point _dragGrab;
        private Point _dragTileOrigin;
        private Canvas _dragLayer;
        private Rectangle _dragPlaceholder;
        private DispatcherTimer _autoScrollTimer;
        private long _lastAutoRowTicks;
        private static readonly Brush DropFillBrush = CreateDropFillBrush();

        public MainWindow(ConfigStore store, Config config, string loadNotice)
        {
            _store = store;
            _config = config;
            _startupNotice = loadNotice;
            _config.Normalize();

            InitializeWindow();
            BuildUi();

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _saveTimer.Tick += OnSaveTimerTick;

            _autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            _autoScrollTimer.Tick += OnAutoScrollTick;

            PreviewMouseMove += OnWindowPreviewMouseMove;
            PreviewMouseLeftButtonUp += OnWindowPreviewMouseLeftButtonUp;
            PreviewKeyDown += OnWindowPreviewKeyDown;
            LostMouseCapture += OnWindowLostMouseCapture;
            Deactivated += OnWindowDeactivated;

            _iconRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _iconRefreshTimer.Tick += delegate
            {
                if (IsVisible) RefreshTiles();
            };
            _iconRefreshTimer.Start();

            ApplyConfig();
            ApplyAppearance();
            RebuildPanel();
            RestorePosition();
            ApplyTrayAtStartup();

            Loaded += OnLoaded;
            LocationChanged += OnLocationChanged;
            Activated += delegate { RefreshTiles(); };
            Closing += OnClosing;
            Closed += OnClosed;
        }

        public Config Config { get { return _config; } }
        public ConfigStore Store { get { return _store; } }
        public string DataDirectory { get { return _store.Paths.DataDir; } }
        public string ExePath { get { return _store.Paths.ExePath; } }

        private void InitializeWindow()
        {
            Title = "EveryGo";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            // CanMinimize 而非 NoResize：无标题栏外观不变，但会带上 WS_MINIMIZEBOX，
            // 任务栏点击当前窗口图标的最小化/还原手势才会生效。
            ResizeMode = ResizeMode.CanMinimize;
            ShowInTaskbar = true;
            Background = Brushes.Transparent;
            FontFamily = Theme.Font;
            UseLayoutRounding = true;
            SnapsToDevicePixels = false;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            ApplyWindowIcon();
        }

        /// <summary>从自身 exe 提取 64px 图标，保证任务栏与 Alt+Tab 显示新图标。</summary>
        private void ApplyWindowIcon()
        {
            try
            {
                string exePath = _store.Paths.ExePath;
                if (string.IsNullOrEmpty(exePath) || !System.IO.File.Exists(exePath)) return;

                IntPtr[] handles = new IntPtr[1];
                uint[] ids = new uint[1];
                uint count = NativeMethods.PrivateExtractIcons(exePath, 0, 64, 64, handles, ids, 1, 0);
                if (count == 0 || handles[0] == IntPtr.Zero) return;
                try
                {
                    BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                        handles[0],
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());
                    source.Freeze();
                    Icon = source;
                }
                finally
                {
                    NativeMethods.DestroyIcon(handles[0]);
                }
            }
            catch
            {
                // 图标不是功能必需项，失败时保持系统默认。
            }
        }

        private void BuildUi()
        {
            Grid root = new Grid { Background = Brushes.Transparent };
            root.Children.Add(BuildCard());
            BuildToast(root);
            Content = root;
        }

        private FrameworkElement BuildCard()
        {
            _card = new Border
            {
                Margin = new Thickness(LayoutMetrics.WindowShadowMargin),
                CornerRadius = new CornerRadius(Theme.CardRadius),
                BorderThickness = new Thickness(LayoutMetrics.CardBorderWidth),
                BorderBrush = Theme.CardRimBrush,
                Background = Brushes.Transparent,
                Effect = Theme.CardShadow()
            };

            _cardContent = new Grid { Background = Brushes.Transparent };
            _cardContent.SizeChanged += delegate { UpdateCardClip(); };

            _baseLayer = new Border { IsHitTestVisible = false };
            _cardContent.Children.Add(_baseLayer);

            _backgroundImage = new Image
            {
                Stretch = Stretch.UniformToFill,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapScalingMode(_backgroundImage, BitmapScalingMode.HighQuality);
            _cardContent.Children.Add(_backgroundImage);

            _tintLayer = new Border { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            _cardContent.Children.Add(_tintLayer);

            _bottomShade = new Border
            {
                Visibility = Visibility.Collapsed,
                Background = Theme.BottomShadeBrush,
                IsHitTestVisible = false
            };
            _cardContent.Children.Add(_bottomShade);

            Grid layout = new Grid
            {
                Margin = new Thickness(
                    LayoutMetrics.CardPaddingX,
                    LayoutMetrics.ContentTopPadding,
                    LayoutMetrics.CardPaddingX,
                    LayoutMetrics.ContentBottomPadding)
            };
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            layout.Children.Add(BuildToolbar());

            _gridHost = new Grid();
            _gridHost.ClipToBounds = true;
            _gridHost.SizeChanged += delegate { UpdatePagerUi(); };
            // 滚动只由折叠模式接管；先挂到这里，网格铺满可见区域时仍能收到滚轮。
            _gridHost.PreviewMouseWheel += OnGridPreviewMouseWheel;
            _gridHost.PreviewMouseLeftButtonDown += OnGridPreviewMouseLeftButtonDown;
            _gridScroll = new ScrollViewer
            {
                Content = _gridHost,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false,
                Focusable = false,
                IsTabStop = false,
                Background = Brushes.Transparent,
                Margin = new Thickness(0, LayoutMetrics.ToolbarToGridGap, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            _gridScroll.PreviewMouseWheel += OnGridPreviewMouseWheel;
            Grid.SetRow(_gridScroll, 1);
            layout.Children.Add(_gridScroll);

            _pager = BuildPager();
            Grid.SetRow(_pager, 2);
            layout.Children.Add(_pager);

            _cardContent.Children.Add(layout);
            _card.Child = _cardContent;
            _card.MouseLeftButtonDown += OnCardMouseDown;
            _card.ContextMenu = BuildPanelMenu();
            return _card;
        }

        private void UpdateCardClip()
        {
            if (_cardContent == null) return;
            double width = _cardContent.ActualWidth;
            double height = _cardContent.ActualHeight;
            if (width <= 0 || height <= 0)
            {
                _cardContent.Clip = null;
                return;
            }
            _cardContent.Clip = new RectangleGeometry(
                new Rect(0, 0, width, height),
                Theme.CardRadius,
                Theme.CardRadius);
        }

        private FrameworkElement BuildToolbar()
        {
            Grid bar = new Grid
            {
                Height = LayoutMetrics.ToolbarHeight,
                VerticalAlignment = VerticalAlignment.Top
            };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FrameworkElement handle = BuildDragHandle();
            handle.HorizontalAlignment = HorizontalAlignment.Left;
            handle.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(handle, 0);
            bar.Children.Add(handle);

            StackPanel icons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Grid.SetColumn(icons, 2);

            _pinIcon = new ToolbarIcon("窗口置顶", IconKind.Pin);
            _pinIcon.MouseLeftButtonUp += delegate { ToggleTopmost(); };

            ToolbarIcon settingsIcon = new ToolbarIcon("设置", IconKind.Gear);
            settingsIcon.MouseLeftButtonUp += delegate { OpenSettings(); };

            ToolbarIcon minimizeIcon = new ToolbarIcon("最小化", IconKind.Minimize);
            minimizeIcon.MouseLeftButtonUp += delegate { WindowState = WindowState.Minimized; };

            ToolbarIcon closeIcon = new ToolbarIcon("关闭", IconKind.Close);
            closeIcon.MouseLeftButtonUp += delegate { RequestClose(); };

            ToolbarIcon[] all = new ToolbarIcon[] { _pinIcon, settingsIcon, minimizeIcon, closeIcon };
            for (int i = 0; i < all.Length; i++)
            {
                all[i].Margin = new Thickness(0, 0, i < all.Length - 1 ? 4 : 0, 0);
                icons.Children.Add(all[i]);
            }

            bar.Children.Add(icons);
            return bar;
        }

        /// <summary>折叠模式翻页条：左侧「行序号」，右侧向上 / 向下箭头。</summary>
        private Border BuildPager()
        {
            Grid bar = new Grid { Height = LayoutMetrics.PagerHeight };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _pagerText = new TextBlock
            {
                Text = "",
                FontSize = 10,
                Foreground = Theme.TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            bar.Children.Add(_pagerText);

            _pagerUp = UiControls.PageArrow(true, delegate { StepRow(-1); });
            _pagerUp.VerticalAlignment = VerticalAlignment.Center;
            _pagerUp.Margin = new Thickness(0, 0, 2, 0);
            Grid.SetColumn(_pagerUp, 1);
            bar.Children.Add(_pagerUp);

            _pagerDown = UiControls.PageArrow(false, delegate { StepRow(1); });
            _pagerDown.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_pagerDown, 2);
            bar.Children.Add(_pagerDown);

            Border host = new Border
            {
                Height = LayoutMetrics.PagerHeight,
                Margin = new Thickness(0, LayoutMetrics.PagerGap, 0, 0),
                Background = Theme.TransparentHitBrush,
                Child = bar,
                Visibility = Visibility.Collapsed
            };
            // 翻页条自身吃下滚轮，避免被主面板拖动逻辑吞掉。
            host.PreviewMouseWheel += OnGridPreviewMouseWheel;
            return host;
        }

        private FrameworkElement BuildDragHandle()
        {
            Canvas canvas = new Canvas { Width = 18, Height = 18, Cursor = Cursors.SizeAll };
            for (int row = 0; row < 3; row++)
            {
                for (int column = 0; column < 2; column++)
                {
                    Ellipse dot = new Ellipse
                    {
                        Width = 2.6,
                        Height = 2.6,
                        Fill = Theme.HandleDotBrush
                    };
                    Canvas.SetLeft(dot, 5 + column * 6);
                    Canvas.SetTop(dot, 4 + row * 5.5);
                    canvas.Children.Add(dot);
                }
            }
            Border wrapper = new Border
            {
                Child = canvas,
                Background = Brushes.Transparent,
                ToolTip = UiControls.MakeToolTip("拖动面板")
            };
            ToolTipService.SetInitialShowDelay(wrapper, 350);
            return wrapper;
        }

        private void ApplyConfig()
        {
            Topmost = _config.window.topmost;
            if (_pinIcon != null) _pinIcon.SetActive(_config.window.topmost);
        }

        /// <summary>外观实时预览：改配置 → 立刻重绘 → 400ms 防抖保存。</summary>
        public void UpdateAppearance(Action<AppearanceConfig> mutate)
        {
            if (mutate == null) return;
            mutate(_config.appearance);
            _config.appearance.Normalize();
            ApplyAppearance();
            ScheduleSave();
        }

        public void ResetAppearance()
        {
            _config.appearance = new AppearanceConfig();
            _loadedBackgroundPath = null;
            _backgroundNoticeShown = false;
            ApplyAppearance();
            ScheduleSave();
            Logger.Info("外观已恢复默认");
        }

        public bool ImportBackgroundImage(string sourcePath, out string error)
        {
            error = "";
            if (string.IsNullOrEmpty(sourcePath) || !System.IO.File.Exists(sourcePath))
            {
                error = "图片文件不存在。";
                return false;
            }
            string extension = System.IO.Path.GetExtension(sourcePath);
            if (!IsSupportedImageExtension(extension))
            {
                error = "不支持的图片格式，请选择 png/jpg/jpeg/bmp。";
                return false;
            }

            string tempFile = null;
            try
            {
                BitmapSource frame;
                using (System.IO.FileStream stream = new System.IO.FileStream(
                    sourcePath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read))
                {
                    BitmapDecoder decoder = BitmapDecoder.Create(
                        stream,
                        BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.OnLoad);
                    if (decoder.Frames.Count == 0) throw new Exception("图片没有可用帧。");
                    frame = decoder.Frames[0];
                    if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0) throw new Exception("图片尺寸无效。");
                }

                string backgroundDir = _store.Paths.BackgroundDir;
                System.IO.Directory.CreateDirectory(backgroundDir);
                string targetFile = System.IO.Path.Combine(backgroundDir, "bg.png");
                tempFile = targetFile + ".tmp";
                PngBitmapEncoder encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(frame));
                using (System.IO.FileStream output = new System.IO.FileStream(
                    tempFile, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.None))
                {
                    encoder.Save(output);
                }
                if (System.IO.File.Exists(targetFile)) System.IO.File.Delete(targetFile);
                System.IO.File.Move(tempFile, targetFile);

                _config.appearance.imagePath = "background\\bg.png";
                _config.appearance.type = Config.AppearanceImage;
                _config.appearance.Normalize();
                _loadedBackgroundPath = null;
                _backgroundNoticeShown = false;
                ApplyAppearance();
                SaveNow();
                Logger.Info("已导入背景图片：" + sourcePath);
                return true;
            }
            catch (Exception ex)
            {
                error = "图片导入失败：" + ex.Message;
                Logger.Error("导入背景图片失败：" + sourcePath, ex);
                if (tempFile != null && System.IO.File.Exists(tempFile))
                {
                    try { System.IO.File.Delete(tempFile); } catch { }
                }
                return false;
            }
        }

        public void ClearBackgroundImage()
        {
            _config.appearance.imagePath = "";
            _config.appearance.type = Config.AppearanceSolid;
            _config.appearance.Normalize();
            _loadedBackgroundPath = null;
            _backgroundImage.Source = null;
            _backgroundNoticeShown = false;
            ApplyAppearance();
            SaveNow();
            Logger.Info("已清除背景图片");
        }

        private static bool IsSupportedImageExtension(string extension)
        {
            return string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".bmp", StringComparison.OrdinalIgnoreCase);
        }

        private void ApplyAppearance()
        {
            if (_card == null) return;
            AppearanceConfig appearance = _config.appearance;

            _baseLayer.Background = Theme.CardBackground(appearance.color, appearance.opacity);

            bool imageMode = appearance.type == Config.AppearanceImage
                && !string.IsNullOrEmpty(appearance.imagePath);
            if (imageMode)
            {
                ApplyBackgroundImage(appearance);
                bool hasImage = _backgroundImage.Source != null;
                _backgroundImage.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
                _tintLayer.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
                _bottomShade.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
                _backgroundImage.Opacity = appearance.imageOpacity / 100.0;
                if (appearance.imageBlur > 0)
                {
                    _backgroundImage.Effect = new BlurEffect
                    {
                        Radius = appearance.imageBlur,
                        RenderingBias = RenderingBias.Performance
                    };
                }
                else
                {
                    _backgroundImage.Effect = null;
                }
                _tintLayer.Background = CreateTintBrush(appearance.color, appearance.tintOpacity);
            }
            else
            {
                _backgroundImage.Visibility = Visibility.Collapsed;
                _tintLayer.Visibility = Visibility.Collapsed;
                _bottomShade.Visibility = Visibility.Collapsed;
                _backgroundImage.Effect = null;
            }

            _card.BorderBrush = appearance.glass ? Theme.CardRimBrush : Theme.CardBorderBrush;
            _card.Effect = appearance.glass ? Theme.CardShadow() : null;

            if (appearance.glass && !_glassFallbackLogged)
            {
                _glassFallbackLogged = true;
                Logger.Info("分层透明窗口使用内部磨砂；系统 Acrylic 与 AllowsTransparency 不兼容，按规格回退。");
            }
        }

        private void ApplyBackgroundImage(AppearanceConfig appearance)
        {
            if (string.IsNullOrEmpty(appearance.imagePath))
            {
                _backgroundImage.Source = null;
                _loadedBackgroundPath = null;
                return;
            }

            string fullPath = System.IO.Path.Combine(
                _store.Paths.DataDir,
                appearance.imagePath.Replace('/', '\\'));
            if (!System.IO.File.Exists(fullPath))
            {
                _backgroundImage.Source = null;
                _loadedBackgroundPath = null;
                if (!_backgroundNoticeShown)
                {
                    _backgroundNoticeShown = true;
                    string message = "背景图片不存在，已使用纯色背景。";
                    Logger.Warn(message + " " + fullPath);
                    ShowToast(message, true);
                }
                return;
            }

            if (string.Equals(_loadedBackgroundPath, fullPath, StringComparison.OrdinalIgnoreCase)
                && _backgroundImage.Source != null)
            {
                return;
            }

            try
            {
                BitmapImage image = new BitmapImage();
                using (System.IO.FileStream stream = new System.IO.FileStream(
                    fullPath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                }
                image.Freeze();
                _backgroundImage.Source = image;
                _loadedBackgroundPath = fullPath;
                _backgroundNoticeShown = false;
            }
            catch (Exception ex)
            {
                Logger.Error("背景图片解码失败：" + fullPath, ex);
                _backgroundImage.Source = null;
                _loadedBackgroundPath = null;
                if (!_backgroundNoticeShown)
                {
                    _backgroundNoticeShown = true;
                    ShowToast("背景图片解码失败，已使用纯色背景。", true);
                }
            }
        }

        private static Brush CreateTintBrush(string colorHex, int tintOpacity)
        {
            Color color = Theme.ParseColor(colorHex);
            int opacity = Config.ClampInt(tintOpacity, 0, 100);
            byte alpha = (byte)(opacity * 255 / 100);
            SolidColorBrush brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }

        private void RebuildPanel()
        {
            // 先按数据钳制当前行，避免删减应用后停在越界行显示空白。
            _visibleRow = LayoutMetrics.ClampRow(_visibleRow, TotalItemCount, _config.gridColumns);
            ApplyWindowSize();
            RenderGrid();
            SnapGridOffset();
            UpdatePagerUi();
        }

        private void ApplyWindowSize()
        {
            int columns = _config.gridColumns;
            int totalItems = Math.Max(1, _config.apps.Count + 1);
            bool collapsed = _config.collapsed;
            int rows = LayoutMetrics.RowCount(totalItems, columns);
            bool withLabels = _config.apps.Count > 0;

            double fullGridHeight = LayoutMetrics.GridHeight(rows, columns, withLabels);
            double chromeHeight = LayoutMetrics.ChromeHeight();
            if (collapsed) chromeHeight += LayoutMetrics.PagerChromeHeight();
            double maxWindowHeight = SystemParameters.WorkArea.Height * 0.8;
            double maxGridHeight = Math.Max(0, maxWindowHeight - chromeHeight);
            double collapsedHeight = LayoutMetrics.ItemHeight(columns, withLabels);
            double shownGridHeight = collapsed
                ? Math.Min(collapsedHeight, maxGridHeight)
                : Math.Min(fullGridHeight, maxGridHeight);

            Width = LayoutMetrics.WindowWidth(columns);
            _gridHost.Width = LayoutMetrics.GridWidth(columns);
            _gridHost.Height = fullGridHeight;
            _gridScroll.Height = shownGridHeight;
            MaxHeight = maxWindowHeight;
            Height = chromeHeight + shownGridHeight;
            ClampToWorkArea();
        }

        /// <summary>当前是否处于折叠模式（只看一屏一行）。</summary>
        private bool IsCollapsed
        {
            get { return _config != null && _config.collapsed; }
        }

        private int TotalItemCount
        {
            get { return Math.Max(1, _config.apps.Count + 1); }
        }

        /// <summary>折叠模式翻页：正数向下、负数向上，到边界即停。</summary>
        private void StepRow(int delta)
        {
            if (!IsCollapsed || delta == 0) return;
            int totalItems = TotalItemCount;
            int columns = _config.gridColumns;
            int target = LayoutMetrics.ClampRow(_visibleRow + delta, totalItems, columns);
            if (target == _visibleRow)
            {
                if (_gridHost != null) SnapGridOffset();
                UpdatePagerUi();
                return;
            }
            _visibleRow = target;
            AnimateGridOffset();
            UpdatePagerUi();
        }

        private void OnGridPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_dragActive)
            {
                // 拖动排序期间滚轮交给自动翻行/滚动，避免面板跟着滚动导致落点跳动。
                e.Handled = true;
                return;
            }
            if (!IsCollapsed) return;
            if (e.Delta == 0) return;
            StepRow(e.Delta > 0 ? -1 : 1);
            e.Handled = true;
        }

        /// <summary>把网格整体上移，让当前行对齐网格区域顶部。</summary>
        private void ApplyGridOffset(bool animate)
        {
            if (_gridHost == null) return;
            if (!IsCollapsed)
            {
                _gridHost.RenderTransform = null;
                return;
            }

            int columns = _config.gridColumns;
            bool withLabels = _config.apps.Count > 0;
            double offset = -LayoutMetrics.CollapsedOffset(_visibleRow, columns, withLabels);

            TranslateTransform transform = _gridHost.RenderTransform as TranslateTransform;
            if (transform == null)
            {
                transform = new TranslateTransform(0, 0);
                _gridHost.RenderTransform = transform;
            }

            if (!animate)
            {
                transform.BeginAnimation(TranslateTransform.YProperty, null);
                transform.Y = offset;
                return;
            }

            DoubleAnimation slide = new DoubleAnimation(offset, TimeSpan.FromMilliseconds(170));
            slide.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            slide.FillBehavior = FillBehavior.HoldEnd;
            transform.BeginAnimation(TranslateTransform.YProperty, slide);
        }

        private void AnimateGridOffset()
        {
            ApplyGridOffset(true);
        }

        private void SnapGridOffset()
        {
            ApplyGridOffset(false);
        }

        private void UpdatePagerUi()
        {
            if (_pager == null || _pagerUp == null || _pagerDown == null) return;
            if (!IsCollapsed)
            {
                _pager.Visibility = Visibility.Collapsed;
                _pagerText.Text = "";
                return;
            }

            _pager.Visibility = Visibility.Visible;
            int columns = _config.gridColumns;
            int totalItems = TotalItemCount;
            int pages = LayoutMetrics.PageCount(totalItems, columns);
            _visibleRow = LayoutMetrics.ClampRow(_visibleRow, totalItems, columns);

            bool canUp = _visibleRow > 0;
            bool canDown = _visibleRow < pages - 1;
            UiControls.SetPageArrowEnabled(_pagerUp, canUp);
            UiControls.SetPageArrowEnabled(_pagerDown, canDown);

            int first = _visibleRow * columns + 1;
            int last = Math.Min(totalItems, first + columns - 1);
            _pagerText.Text = pages > 1
                ? "第 " + (_visibleRow + 1) + "/" + pages + " 行 · " + first + "-" + last + " / " + totalItems
                : "共 " + totalItems + " 项";
        }

        public void SetCollapsed(bool collapsed)
        {
            if (_config.collapsed == collapsed) return;
            _config.collapsed = collapsed;
            if (collapsed)
            {
                _visibleRow = 0;
            }
            RebuildPanel();
            ScheduleSave();
            Logger.Info("面板显示模式：" + (collapsed ? "折叠（单行 + 翻页）" : "展开（完整网格）"));
        }

        private void RenderGrid()
        {
            if (_gridHost == null) return;

            // 复用旧方块：拖动排序 / 增删后不重建控件，避免图标异步重载造成一帧空白。
            Dictionary<string, AppTile> previous =
                new Dictionary<string, AppTile>(_tiles, StringComparer.OrdinalIgnoreCase);
            _gridHost.Children.Clear();
            _gridHost.RowDefinitions.Clear();
            _tiles.Clear();

            int columns = _config.gridColumns;
            double tileSize = LayoutMetrics.TileSize(columns);
            bool withLabels = _config.apps.Count > 0;
            double itemHeight = LayoutMetrics.ItemHeight(columns, withLabels);

            int totalItems = _config.apps.Count + 1;
            // 折叠模式按整行翻页：把最后一行补齐到整列，换行时不会出现半行错位。
            int layoutItems = LayoutMetrics.LayoutItems(totalItems, columns, IsCollapsed);
            int rows = Math.Max(1, (int)Math.Ceiling(layoutItems / (double)columns));
            for (int i = 0; i < rows; i++)
            {
                double rowHeight = itemHeight + (i < rows - 1 ? LayoutMetrics.GridGap : 0);
                _gridHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowHeight) });
            }

            bool centerRows = totalItems < columns;
            for (int row = 0; row < rows; row++)
            {
                int rowStart = row * columns;
                int rowCount = Math.Min(columns, layoutItems - rowStart);
                // 折叠模式补齐整行只是为了换行偏移，补位槽不能再渲染「＋」。
                int visibleCount = Math.Min(rowCount, Math.Max(0, totalItems - rowStart));
                if (visibleCount <= 0) continue;

                StackPanel rowPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = centerRows ? HorizontalAlignment.Center : HorizontalAlignment.Left
                };

                for (int column = 0; column < visibleCount; column++)
                {
                    int index = rowStart + column;
                    FrameworkElement item;
                    if (index < _config.apps.Count)
                    {
                        AppEntry app = _config.apps[index];
                        AppTile tile;
                        AppTile reused;
                        if (previous.TryGetValue(app.id, out reused) && reused.CanReuse(columns))
                        {
                            tile = reused;
                            DetachFromParent(tile);
                            tile.ResetVisualState();
                        }
                        else
                        {
                            tile = new AppTile(app, columns);
                            tile.LaunchRequested += OnTileLaunchRequested;
                            tile.IconKey = IconCache.CacheKeyFor(app.path);
                            if (!tile.IsMissing) LoadIcon(tile);
                            if (!string.IsNullOrEmpty(_pendingAppearId)
                                && string.Equals(_pendingAppearId, app.id, StringComparison.OrdinalIgnoreCase))
                            {
                                tile.PlayAppear();
                            }
                        }
                        tile.RefreshMissing();
                        tile.ContextMenu = BuildTileMenu(tile);
                        _tiles[app.id] = tile;
                        item = tile;
                    }
                    else
                    {
                        item = CreateAddTile(tileSize);
                    }

                    item.Margin = new Thickness(0, 0, column < visibleCount - 1 ? LayoutMetrics.GridGap : 0, 0);
                    rowPanel.Children.Add(item);
                }

                Grid.SetRow(rowPanel, row);
                _gridHost.Children.Add(rowPanel);
            }

            _pendingAppearId = null;
        }

        private static void DetachFromParent(FrameworkElement element)
        {
            Panel panel = element == null ? null : element.Parent as Panel;
            if (panel != null) panel.Children.Remove(element);
        }

        // ==================== 拖动排序（同排 / 跨行） ====================

        /// <summary>按下时记录候选方块；真正的拖动要等指针移动超过阈值，避免影响单击启动。</summary>
        private void OnGridPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragArmed = false;
            _dragCandidate = null;
            if (e.ChangedButton != MouseButton.Left) return;
            if (_dragActive) return;
            if (_config.apps.Count < 2) return;
            if (_card != null && _card.ContextMenu != null && _card.ContextMenu.IsOpen) return;

            AppTile tile = FindAncestorTile(e.OriginalSource);
            if (tile == null || tile.Entry == null) return;
            if (IndexOfApp(tile.Entry.id) < 0) return;

            _dragCandidate = tile;
            _dragStartPoint = e.GetPosition(this);
            _dragArmed = true;
        }

        private void OnWindowPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragArmed && !_dragActive) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                if (_dragActive) EndTileDrag(false);
                _dragArmed = false;
                _dragCandidate = null;
                return;
            }

            Point windowPoint = e.GetPosition(this);
            if (!_dragActive)
            {
                double dx = Math.Abs(windowPoint.X - _dragStartPoint.X);
                double dy = Math.Abs(windowPoint.Y - _dragStartPoint.Y);
                if (dx < DragThreshold && dy < DragThreshold) return;
                BeginTileDrag(windowPoint);
                if (!_dragActive) return;
            }

            Point gridPoint = e.GetPosition(_gridHost);
            UpdateDragVisual(gridPoint);
            UpdateDropTarget(gridPoint);
            e.Handled = true;
        }

        private void OnWindowPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragActive)
            {
                _dragArmed = false;
                _dragCandidate = null;
                return;
            }
            e.Handled = true;
            EndTileDrag(true);
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_dragActive) return;
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            EndTileDrag(false);
            ShowToast("已取消排序", false);
        }

        private void OnWindowLostMouseCapture(object sender, MouseEventArgs e)
        {
            if (!_dragActive) return;
            EndTileDrag(false);
        }

        private void OnWindowDeactivated(object sender, EventArgs e)
        {
            if (!_dragActive) return;
            EndTileDrag(false);
        }

        private void BeginTileDrag(Point windowPoint)
        {
            AppTile tile = _dragCandidate;
            if (tile == null || tile.Entry == null)
            {
                _dragArmed = false;
                return;
            }
            int index = IndexOfApp(tile.Entry.id);
            if (index < 0)
            {
                _dragArmed = false;
                _dragCandidate = null;
                return;
            }

            _dragActive = true;
            _dragArmed = false;
            _dragCandidate = null;
            _dragSourceIndex = index;
            _dragTargetIndex = index;
            _dragTile = tile;
            tile.CancelPress();
            tile.BeginDragVisual();

            // 整行提到其它行之上，幽灵才能跨行显示而不被后续行盖住。
            FrameworkElement rowPanel = tile.Parent as FrameworkElement;
            if (rowPanel != null) Panel.SetZIndex(rowPanel, 20);
            Panel.SetZIndex(tile, 10);

            Point gridPoint = TranslatePoint(windowPoint, _gridHost);
            Point origin = tile.TranslatePoint(new Point(0, 0), _gridHost);
            if (double.IsNaN(gridPoint.X) || double.IsNaN(gridPoint.Y)
                || double.IsNaN(origin.X) || double.IsNaN(origin.Y))
            {
                Logger.Warn("拖动排序：坐标换算失败，放弃本次拖动");
                EndTileDrag(false);
                return;
            }

            _dragTileOrigin = origin;
            _dragGrab = new Point(gridPoint.X - origin.X, gridPoint.Y - origin.Y);

            CreateDragLayer();
            UpdateDragVisual(gridPoint);
            UpdateDropTarget(gridPoint);

            // 拖动期间网格不参与命中测试，避免下方方块闪出悬停态。
            _gridHost.IsHitTestVisible = false;
            Mouse.OverrideCursor = Cursors.SizeAll;
            Focus();
            if (!CaptureMouse())
            {
                Logger.Warn("拖动排序：鼠标捕获失败，指针离开窗口后可能中断拖动");
            }
            _lastAutoRowTicks = 0;
            if (_autoScrollTimer != null) _autoScrollTimer.Start();
            Logger.Info("开始拖动排序：「" + tile.Entry.name + "」当前第 " + (index + 1) + " 位");
        }

        /// <summary>幽灵跟随指针：保持按下时指针在方块内的相对位置。</summary>
        private void UpdateDragVisual(Point gridPoint)
        {
            if (_dragTile == null) return;
            double dx = gridPoint.X - _dragGrab.X - _dragTileOrigin.X;
            double dy = gridPoint.Y - _dragGrab.Y - _dragTileOrigin.Y;
            _dragTile.SetMotion(dx, dy, false, 0);
        }

        /// <summary>换算落点并更新虚线空位与其它方块的让位动画。</summary>
        private void UpdateDropTarget(Point gridPoint)
        {
            if (!_dragActive || _dragTile == null) return;
            int columns = _config.gridColumns;
            int appCount = _config.apps.Count;
            if (appCount <= 0) return;

            bool withLabels = appCount > 0;
            int itemCount = appCount + 1;
            int layoutItems = LayoutMetrics.LayoutItems(itemCount, columns, IsCollapsed);
            bool centeredRows = itemCount < columns;
            int target = ReorderMath.ResolveInsertIndex(
                gridPoint.X, gridPoint.Y, columns, itemCount, appCount, withLabels, layoutItems, centeredRows);

            if (target == _dragTargetIndex && _dragPlaceholder != null) return;
            _dragTargetIndex = target;
            PositionDropMark(target, columns, withLabels, layoutItems, centeredRows);
            AnimateGiveWay(target, columns, withLabels, layoutItems, centeredRows);
        }

        private void PositionDropMark(int target, int columns, bool withLabels, int layoutItems, bool centeredRows)
        {
            if (_dragPlaceholder == null) return;
            Canvas.SetLeft(_dragPlaceholder, LayoutMetrics.SlotLeft(target, columns, layoutItems, centeredRows));
            Canvas.SetTop(_dragPlaceholder, LayoutMetrics.SlotTop(target, columns, withLabels));
        }

        /// <summary>其余方块按新顺序滑到相邻槽位：拖动项原地留空，形成插入位置。</summary>
        private void AnimateGiveWay(int target, int columns, bool withLabels, int layoutItems, bool centeredRows)
        {
            int count = _config.apps.Count;
            for (int i = 0; i < count; i++)
            {
                AppEntry app = _config.apps[i];
                if (app == null) continue;
                AppTile tile = FindTile(app.id);
                if (tile == null || tile == _dragTile) continue;

                int newIndex = ReorderMath.ShiftedIndex(i, _dragSourceIndex, target);
                double oldX = LayoutMetrics.SlotLeft(i, columns, layoutItems, centeredRows);
                double oldY = LayoutMetrics.SlotTop(i, columns, withLabels);
                double newX = LayoutMetrics.SlotLeft(newIndex, columns, layoutItems, centeredRows);
                double newY = LayoutMetrics.SlotTop(newIndex, columns, withLabels);
                tile.SetMotion(newX - oldX, newY - oldY, true, 140);
            }
        }

        private void CreateDragLayer()
        {
            RemoveDragLayer();
            int columns = _config.gridColumns;
            bool withLabels = _config.apps.Count > 0;
            int rows = Math.Max(1, _gridHost.RowDefinitions.Count);
            int itemCount = _config.apps.Count + 1;
            int layoutItems = LayoutMetrics.LayoutItems(itemCount, columns, IsCollapsed);
            bool centeredRows = itemCount < columns;

            _dragLayer = new Canvas
            {
                Width = LayoutMetrics.GridWidth(columns),
                Height = _gridHost.Height,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false
            };
            Grid.SetRowSpan(_dragLayer, rows);
            Panel.SetZIndex(_dragLayer, 15);

            _dragPlaceholder = new Rectangle
            {
                Width = LayoutMetrics.TileSize(columns),
                Height = LayoutMetrics.ItemHeight(columns, withLabels),
                RadiusX = LayoutMetrics.TileRadius,
                RadiusY = LayoutMetrics.TileRadius,
                Fill = DropFillBrush,
                Stroke = Theme.AccentBrush,
                StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                IsHitTestVisible = false
            };
            _dragLayer.Children.Add(_dragPlaceholder);
            _gridHost.Children.Add(_dragLayer);

            PositionDropMark(
                _dragTargetIndex < 0 ? 0 : _dragTargetIndex,
                columns, withLabels, layoutItems, centeredRows);
        }

        private void RemoveDragLayer()
        {
            if (_dragLayer != null && _gridHost != null)
            {
                _dragLayer.Children.Clear();
                _gridHost.Children.Remove(_dragLayer);
            }
            _dragLayer = null;
            _dragPlaceholder = null;
        }

        private void EndTileDrag(bool commit)
        {
            if (!_dragActive) return;
            _dragActive = false;
            _dragArmed = false;
            _dragCandidate = null;
            if (_autoScrollTimer != null) _autoScrollTimer.Stop();
            Mouse.OverrideCursor = null;
            try
            {
                if (Mouse.Captured == this) ReleaseMouseCapture();
            }
            catch (InvalidOperationException)
            {
            }

            int source = _dragSourceIndex;
            int target = _dragTargetIndex;
            AppTile tile = _dragTile;
            _dragTile = null;
            _dragSourceIndex = -1;
            _dragTargetIndex = -1;

            if (commit && source >= 0 && target >= 0) CommitReorder(source, target);

            RemoveDragLayer();
            if (tile != null) tile.EndDragVisual();
            if (_gridHost != null) _gridHost.IsHitTestVisible = true;
            RebuildPanel();
        }

        /// <summary>把应用从 source 移到 target 并立即落盘；顺序变化在配置里就是最终顺序。</summary>
        private void CommitReorder(int source, int target)
        {
            int count = _config.apps.Count;
            if (count < 2) return;
            if (source < 0 || source >= count) return;
            int to = Config.ClampInt(target, 0, count - 1);
            if (to == source) return;

            AppEntry moving = _config.apps[source];
            if (moving == null) return;
            _config.apps.RemoveAt(source);
            _config.apps.Insert(to, moving);
            SaveNow();
            Logger.Info("拖动排序：「" + moving.name + "」第 " + (source + 1) + " 位 → 第 " + (to + 1) + " 位");
        }

        /// <summary>指针停在视口上下边缘时自动翻行（折叠）或滚动（展开），保证跨行拖得到。</summary>
        private void OnAutoScrollTick(object sender, EventArgs e)
        {
            if (!_dragActive) return;
            Point viewPoint = Mouse.GetPosition(_gridScroll);
            if (double.IsNaN(viewPoint.X) || double.IsNaN(viewPoint.Y)) return;

            double viewportHeight = Math.Max(1.0, _gridScroll.ViewportHeight);
            double edge = Math.Min(22.0, viewportHeight * 0.3);
            bool up = viewPoint.Y < edge;
            bool down = viewPoint.Y > viewportHeight - edge;
            if (!up && !down) return;

            if (IsCollapsed)
            {
                // 折叠模式一行一翻，太快会跳过目标行。
                long now = DateTime.UtcNow.Ticks;
                if (now - _lastAutoRowTicks < TimeSpan.TicksPerMillisecond * 260) return;
                int before = _visibleRow;
                StepRow(up ? -1 : 1);
                if (before == _visibleRow) return;
                _lastAutoRowTicks = now;
            }
            else
            {
                double offset = _gridScroll.VerticalOffset + (down ? 9.0 : -9.0);
                double max = Math.Max(0.0, _gridScroll.ScrollableHeight);
                if (offset < 0) offset = 0;
                if (offset > max) offset = max;
                if (Math.Abs(offset - _gridScroll.VerticalOffset) < 0.5) return;
                _gridScroll.ScrollToVerticalOffset(offset);
            }

            Point gridPoint = Mouse.GetPosition(_gridHost);
            if (double.IsNaN(gridPoint.X) || double.IsNaN(gridPoint.Y)) return;
            UpdateDragVisual(gridPoint);
            UpdateDropTarget(gridPoint);
        }

        private int IndexOfApp(string appId)
        {
            if (string.IsNullOrEmpty(appId)) return -1;
            for (int i = 0; i < _config.apps.Count; i++)
            {
                AppEntry app = _config.apps[i];
                if (app != null && string.Equals(app.id, appId, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private static AppTile FindAncestorTile(object source)
        {
            DependencyObject node = source as DependencyObject;
            while (node != null)
            {
                AppTile tile = node as AppTile;
                if (tile != null) return tile;
                try
                {
                    node = VisualTreeHelper.GetParent(node);
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
            }
            return null;
        }

        private static Brush CreateDropFillBrush()
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromArgb(38, 0x7F, 0xB2, 0xFF));
            brush.Freeze();
            return brush;
        }

        private FrameworkElement CreateAddTile(double size)
        {
            Grid visual = new Grid { Width = size, Height = size };

            Rectangle dash = new Rectangle
            {
                RadiusX = LayoutMetrics.TileRadius,
                RadiusY = LayoutMetrics.TileRadius,
                Stroke = Theme.PlusBorderBrush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 4, 3 }
            };
            visual.Children.Add(dash);

            FrameworkElement plus = IconFactory.Create(IconKind.Plus, 24);
            plus.Opacity = 0.85;
            plus.HorizontalAlignment = HorizontalAlignment.Center;
            plus.VerticalAlignment = VerticalAlignment.Center;
            visual.Children.Add(plus);

            Border hit = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(LayoutMetrics.TileRadius),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = visual,
                ToolTip = UiControls.MakeToolTip("添加应用"),
                VerticalAlignment = VerticalAlignment.Top,
                Tag = "interactive"
            };
            ToolTipService.SetInitialShowDelay(hit, 350);

            hit.MouseEnter += delegate
            {
                hit.Background = Theme.PlusHoverBrush;
                plus.Effect = new DropShadowEffect
                {
                    Color = Colors.White,
                    BlurRadius = 12,
                    ShadowDepth = 0,
                    Opacity = 0.16,
                    RenderingBias = RenderingBias.Performance
                };
                AnimateOpacity(plus, 1.0);
            };
            hit.MouseLeave += delegate
            {
                hit.Background = Brushes.Transparent;
                plus.Effect = null;
                AnimateOpacity(plus, 0.85);
            };
            hit.MouseLeftButtonUp += delegate { AddApp(); };
            return hit;
        }

        private ContextMenu BuildPanelMenu()
        {
            ContextMenu menu = UiControls.CreateContextMenu();
            MenuItem add = UiControls.CreateMenuItem("添加应用");
            add.Click += delegate { AddApp(); };
            menu.Items.Add(add);
            return menu;
        }

        private ContextMenu BuildTileMenu(AppTile tile)
        {
            ContextMenu menu = UiControls.CreateContextMenu();

            MenuItem launch = UiControls.CreateMenuItem("启动");
            launch.Click += delegate
            {
                if (tile.IsMissing)
                {
                    ShowToast("文件不存在：" + tile.Entry.path, true);
                }
                else
                {
                    LaunchApp(tile.Entry);
                }
            };
            menu.Items.Add(launch);

            MenuItem openLocation = UiControls.CreateMenuItem("打开文件位置");
            openLocation.Click += delegate { OpenAppLocation(tile.Entry); };
            menu.Items.Add(openLocation);

            MenuItem remove = UiControls.CreateMenuItem("移除");
            remove.Click += delegate { RemoveApp(tile); };
            menu.Items.Add(remove);

            return menu;
        }

        private void OnTileLaunchRequested(object sender, EventArgs e)
        {
            AppTile tile = sender as AppTile;
            if (tile == null) return;
            if (tile.IsMissing)
            {
                ShowToast("文件不存在：" + tile.Entry.path, true);
                return;
            }
            LaunchApp(tile.Entry);
        }

        private void AddApp()
        {
            Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "添加应用",
                Filter = "应用程序 (*.exe;*.bat;*.cmd)|*.exe;*.bat;*.cmd",
                FilterIndex = 1,
                CheckFileExists = true,
                CheckPathExists = true,
                Multiselect = false
            };
            if (!string.IsNullOrEmpty(_config.lastBrowseDir) && System.IO.Directory.Exists(_config.lastBrowseDir))
            {
                dialog.InitialDirectory = _config.lastBrowseDir;
            }

            bool? result = dialog.ShowDialog(this);
            if (result != true) return;

            string path = dialog.FileName;
            if (!System.IO.File.Exists(path) || !LaunchCommand.IsSupportedAppFile(path))
            {
                ShowToast("不支持的文件类型：" + path, true);
                return;
            }

            string directory = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) _config.lastBrowseDir = directory;

            AppTile existing = FindTileByPath(path);
            if (existing != null || Config.ContainsPath(_config.apps, path))
            {
                if (existing != null)
                {
                    existing.BringIntoView();
                    existing.PlayAttention();
                }
                SaveNow();
                ShowToast("已添加", false);
                return;
            }

            AppEntry app = new AppEntry(Config.CreateId(), path, Config.NameFromPath(path));
            _config.apps.Add(app);
            _pendingAppearId = app.id;
            SaveNow();
            RebuildPanel();
            Logger.Info("已添加应用：" + path);
        }

        private void RemoveApp(AppTile tile)
        {
            if (tile == null || tile.Entry == null) return;
            MessageBoxResult result = MessageBox.Show(
                this,
                "确定要从面板移除「" + tile.Entry.name + "」吗？",
                "EveryGo",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes) return;

            string appId = tile.Entry.id;
            for (int i = _config.apps.Count - 1; i >= 0; i--)
            {
                AppEntry app = _config.apps[i];
                if (app != null && string.Equals(app.id, appId, StringComparison.OrdinalIgnoreCase))
                {
                    _config.apps.RemoveAt(i);
                }
            }
            _tiles.Remove(appId);
            SaveNow();
            Logger.Info("已移除应用：" + tile.Entry.path);
            tile.PlayDisappear(delegate { RebuildPanel(); });
        }

        private void LaunchApp(AppEntry app)
        {
            if (app == null) return;
            if (!System.IO.File.Exists(app.path))
            {
                ShowToast("文件不存在：" + app.path, true);
                return;
            }
            try
            {
                ProcessStartInfo info = LaunchCommand.CreateStartInfo(app.path, _config.consoleMode);
                Process.Start(info);
                Logger.Info("启动应用：" + app.path);
            }
            catch (Exception ex)
            {
                Logger.Error("启动应用失败：" + app.path, ex);
                ShowToast("启动失败：" + app.name, true);
            }
        }

        private void OpenAppLocation(AppEntry app)
        {
            if (app == null) return;
            if (!System.IO.File.Exists(app.path))
            {
                ShowToast("文件不存在：" + app.path, true);
                return;
            }
            try
            {
                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = "explorer.exe";
                info.Arguments = "/select,\"" + app.path + "\"";
                info.UseShellExecute = true;
                Process.Start(info);
            }
            catch (Exception ex)
            {
                Logger.Error("打开文件位置失败：" + app.path, ex);
                ShowToast("无法打开文件位置：" + app.name, true);
            }
        }

        private AppTile FindTile(string appId)
        {
            if (string.IsNullOrEmpty(appId)) return null;
            AppTile tile;
            return _tiles.TryGetValue(appId, out tile) ? tile : null;
        }

        private AppTile FindTileByPath(string path)
        {
            string target = Config.NormalizePathForCompare(path);
            foreach (AppTile tile in _tiles.Values)
            {
                if (tile == null || tile.Entry == null) continue;
                if (string.Equals(Config.NormalizePathForCompare(tile.Entry.path), target, StringComparison.OrdinalIgnoreCase))
                {
                    return tile;
                }
            }
            return null;
        }

        private void LoadIcon(AppTile tile)
        {
            if (tile == null || tile.Entry == null) return;
            string appId = tile.Entry.id;
            string appName = tile.Entry.name;
            IconCache.LoadAsync(tile.Entry.path, delegate(BitmapSource icon, bool usedFallback)
            {
                AppTile current = FindTile(appId);
                if (current == null) return;
                current.SetIcon(icon);
                if (usedFallback && !current.IsMissing && !_iconFallbackNotified.Contains(appId))
                {
                    _iconFallbackNotified.Add(appId);
                    ShowToast("无法提取图标：" + appName + "，已使用通用图标", true);
                }
            });
        }

        private void RefreshTiles()
        {
            if (_tiles.Count == 0) return;
            foreach (AppEntry app in _config.apps)
            {
                if (app == null) continue;
                AppTile tile = FindTile(app.id);
                if (tile == null) continue;
                tile.RefreshMissing();
                string key = IconCache.CacheKeyFor(app.path);
                if (!tile.IsMissing && !string.Equals(tile.IconKey, key, StringComparison.Ordinal))
                {
                    tile.IconKey = key;
                    LoadIcon(tile);
                }
            }
        }

        public void ApplyTopmost(bool topmost)
        {
            _config.window.topmost = topmost;
            Topmost = topmost;
            if (_pinIcon != null) _pinIcon.SetActive(topmost);
            ScheduleSave();
        }

        public void SetGridColumns(int columns)
        {
            if (!Config.IsValidGridColumnCount(columns) || columns == _config.gridColumns) return;
            _config.gridColumns = columns;
            _visibleRow = 0;
            RebuildPanel();
            ScheduleSave();
        }

        public void SetConsoleMode(string mode)
        {
            if (!Config.IsValidConsoleMode(mode) || mode == _config.consoleMode) return;
            _config.consoleMode = mode;
            ScheduleSave();
            Logger.Info("脚本控制台模式：" + mode);
        }

        public bool SetCloseAction(string action, out string error)
        {
            error = "";
            if (action != Config.CloseTray && action != Config.CloseExit)
            {
                error = "非法的关闭行为。";
                return false;
            }
            if (action == Config.CloseTray)
            {
                if (!EnsureTray())
                {
                    error = "托盘图标创建失败。";
                    return false;
                }
            }
            else
            {
                if (!IsVisible) ShowPanel();
                DisposeTray();
            }
            _config.closeAction = action;
            SaveNow();
            Logger.Info("关闭行为：" + action);
            return true;
        }

        public void ScheduleSave()
        {
            if (_saveTimer == null) return;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        public void SaveNow()
        {
            if (_saveTimer != null) _saveTimer.Stop();
            try
            {
                _store.Save(_config);
            }
            catch (Exception ex)
            {
                Logger.Error("保存配置失败", ex);
                ShowToast("配置保存失败：" + ex.Message, true);
            }
        }

        private void OnSaveTimerTick(object sender, EventArgs e)
        {
            _saveTimer.Stop();
            SaveNow();
        }

        public void OpenSettings()
        {
            if (_settings != null)
            {
                if (_settings.WindowState == WindowState.Minimized)
                {
                    _settings.WindowState = WindowState.Normal;
                }
                _settings.Activate();
                return;
            }

            _settings = new SettingsWindow(this);
            _settings.Closed += delegate { _settings = null; };
            _settings.Show();
        }

        public void ShowPanel()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
            {
                NativeMethods.ShowWindow(handle, NativeMethods.SW_SHOW);
                NativeMethods.SetForegroundWindow(handle);
            }
        }

        public void ShowNotice(string message, bool warning)
        {
            ShowToast(message, warning);
        }

        public void ExitApplication()
        {
            if (_exiting) return;
            _exiting = true;
            SaveNow();
            DisposeTray();
            if (Application.Current != null)
            {
                Application.Current.Shutdown();
            }
            else
            {
                Close();
            }
        }

        private void RequestClose()
        {
            if (_config.closeAction == Config.CloseTray)
            {
                HideToTray();
            }
            else
            {
                ExitApplication();
            }
        }

        private void HideToTray()
        {
            if (_config.closeAction == Config.CloseTray)
            {
                if (!EnsureTray())
                {
                    _config.closeAction = Config.CloseExit;
                    SaveNow();
                    ShowToast("托盘图标创建失败，关闭行为已改为直接退出。", true);
                    return;
                }
            }
            SaveNow();
            Hide();
        }

        private bool EnsureTray()
        {
            if (_tray != null) return true;
            try
            {
                _tray = new TrayService(this, _store.Paths.ExePath);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error("创建托盘图标失败", ex);
                return false;
            }
        }

        private void DisposeTray()
        {
            if (_tray != null)
            {
                _tray.Dispose();
                _tray = null;
            }
        }

        private void ApplyTrayAtStartup()
        {
            if (_config.closeAction != Config.CloseTray) return;
            if (EnsureTray()) return;

            _config.closeAction = Config.CloseExit;
            try
            {
                _store.Save(_config);
            }
            catch (Exception ex)
            {
                Logger.Error("托盘失败后保存配置失败", ex);
            }
            AppendStartupNotice("托盘图标创建失败，关闭行为已改为直接退出。");
        }

        private void AppendStartupNotice(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            _startupNotice = string.IsNullOrEmpty(_startupNotice) ? message : _startupNotice + " " + message;
        }

        private void ToggleTopmost()
        {
            ApplyTopmost(!_config.window.topmost);
        }

        /// <summary>长按拖动窗口（六点手柄）与「鼠标中键拖动」滚轮：折叠模式下左右拖动换行。</summary>
        private void OnCardMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle)
            {
                if (IsCollapsed) BeginWheelDrag(e);
                return;
            }
            if (e.ButtonState != MouseButtonState.Pressed) return;
            if (UiControls.IsInteractive(e.OriginalSource)) return;
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
            }
        }

        /// <summary>中键拖动翻行：按下后记录下来，左右每移动 24 DIP 翻一行，松开结束。</summary>
        private void BeginWheelDrag(MouseButtonEventArgs e)
        {
            FrameworkElement source = e.OriginalSource as FrameworkElement;
            Window window = source == null ? this : Window.GetWindow(source);
            if (window == null) return;

            double startX = e.GetPosition(window).X;
            int step = 0;
            MouseEventHandler onMove = null;
            MouseButtonEventHandler onUp = null;

            onMove = delegate(object s, MouseEventArgs args)
            {
                if (args.MiddleButton != MouseButtonState.Pressed) return;
                double dx = args.GetPosition(window).X - startX;
                int targetStep = (int)(dx / 24.0);
                if (targetStep == step) return;
                StepRow(targetStep > step ? 1 : -1);
                step = targetStep;
            };
            onUp = delegate(object s, MouseButtonEventArgs args)
            {
                if (args.ChangedButton != MouseButton.Middle) return;
                window.MouseMove -= onMove;
                window.MouseUp -= onUp;
                if (window.IsMouseCaptured) window.ReleaseMouseCapture();
            };

            window.MouseMove += onMove;
            window.MouseUp += onUp;
            try
            {
                window.CaptureMouse();
            }
            catch (InvalidOperationException)
            {
            }
            e.Handled = true;
        }

        private void OnLocationChanged(object sender, EventArgs e)
        {
            if (!_readyForSave) return;
            if (WindowState != WindowState.Normal) return;
            if (!IsVisible) return;
            if (double.IsNaN(Left) || double.IsNaN(Top)) return;

            // 最小化/隐藏到托盘的过渡瞬间会短暂报告 -21333 一类离屏坐标，
            // 只有窗口仍有足够面积落在虚拟屏幕内才认为是真实的用户拖动。
            Rect windowRect = new Rect(Left, Top, Width, Height);
            Rect virtualRect = new Rect(
                SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth,
                SystemParameters.VirtualScreenHeight);
            Rect visible = Rect.Intersect(windowRect, virtualRect);
            double visibleArea = visible.IsEmpty ? 0 : visible.Width * visible.Height;
            if (visibleArea < windowRect.Width * windowRect.Height * 0.35) return;

            _config.window.x = (int)Math.Round(Left);
            _config.window.y = (int)Math.Round(Top);
            ScheduleSave();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _readyForSave = true;
            if (!string.IsNullOrEmpty(_startupNotice))
            {
                ShowToast(_startupNotice, true);
            }

            // 启动完成后再预热菜单/滑杆/滚动条样式，首次右键与设置窗口不闪白。
            Dispatcher.BeginInvoke(new Action(delegate
            {
                UiControls.MenuItemStyle();
                UiControls.ContextMenuStyle();
                AppearanceStyles.SliderStyle();
                AppearanceStyles.ScrollBarStyle();
            }), DispatcherPriority.ApplicationIdle);
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_exiting) return;
            if (_config.closeAction == Config.CloseTray)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            SaveNow();
        }

        private void OnClosed(object sender, EventArgs e)
        {
            if (_saveTimer != null) _saveTimer.Stop();
            if (_toastTimer != null) _toastTimer.Stop();
            if (_iconRefreshTimer != null) _iconRefreshTimer.Stop();
            DisposeTray();
            if (Application.Current != null)
            {
                Application.Current.Shutdown();
            }
        }

        private void RestorePosition()
        {
            if (double.IsNaN(Width) || double.IsNaN(Height)) return;

            bool hasPosition = _config.window.x.HasValue && _config.window.y.HasValue;
            if (hasPosition)
            {
                Left = _config.window.x.Value;
                Top = _config.window.y.Value;

                Rect windowRect = new Rect(Left, Top, Width, Height);
                Rect virtualRect = new Rect(
                    SystemParameters.VirtualScreenLeft,
                    SystemParameters.VirtualScreenTop,
                    SystemParameters.VirtualScreenWidth,
                    SystemParameters.VirtualScreenHeight);
                Rect intersection = Rect.Intersect(windowRect, virtualRect);
                double visibleArea = intersection.IsEmpty ? 0 : intersection.Width * intersection.Height;
                double windowArea = windowRect.Width * windowRect.Height;

                if (visibleArea < windowArea * 0.35)
                {
                    CenterInWorkArea();
                }
                else
                {
                    ClampToWorkArea();
                }
                return;
            }

            CenterInWorkArea();
        }

        private void CenterInWorkArea()
        {
            Rect area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Top + (area.Height - Height) / 2;
        }

        private void ClampToWorkArea()
        {
            if (double.IsNaN(Left) || double.IsNaN(Top)) return;
            Rect area = SystemParameters.WorkArea;

            if (Left + Width > area.Right) Left = area.Right - Width;
            if (Top + Height > area.Bottom) Top = area.Bottom - Height;
            if (Left < area.Left) Left = area.Left;
            if (Top < area.Top) Top = area.Top;
        }

        private void BuildToast(Grid root)
        {
            _toastText = new TextBlock
            {
                Foreground = Theme.TextPrimaryBrush,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.None
            };
            _toast = new Border
            {
                Background = Theme.ToastBackgroundBrush,
                BorderBrush = Theme.CardBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 7, 12, 7),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(26, 0, 26, 26),
                MaxWidth = 300,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Opacity = 0,
                Child = _toastText
            };
            root.Children.Add(_toast);

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
            _toastTimer.Tick += delegate
            {
                _toastTimer.Stop();
                FadeOutToast();
            };
        }

        private void ShowToast(string message, bool warning)
        {
            if (_toast == null) return;
            _toastText.Text = message;
            _toastText.Foreground = warning ? Theme.AccentBrush : Theme.TextPrimaryBrush;
            if (!double.IsNaN(Width))
            {
                _toast.MaxWidth = Math.Max(220, Width - 60);
            }
            _toast.Visibility = Visibility.Visible;

            _toast.BeginAnimation(UIElement.OpacityProperty, null);
            _toast.Opacity = 0;
            DoubleAnimation fadeIn = new DoubleAnimation(1, TimeSpan.FromMilliseconds(160));
            fadeIn.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            fadeIn.FillBehavior = FillBehavior.HoldEnd;
            _toast.BeginAnimation(UIElement.OpacityProperty, fadeIn);

            if (_toastTimer != null)
            {
                _toastTimer.Stop();
                _toastTimer.Start();
            }
        }

        private void FadeOutToast()
        {
            if (_toast == null) return;
            DoubleAnimation fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
            fadeOut.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            fadeOut.FillBehavior = FillBehavior.HoldEnd;
            fadeOut.Completed += delegate
            {
                _toast.Visibility = Visibility.Collapsed;
            };
            _toast.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }

        private static void AnimateOpacity(UIElement element, double target)
        {
            DoubleAnimation animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(150));
            animation.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            animation.FillBehavior = FillBehavior.HoldEnd;
            element.BeginAnimation(UIElement.OpacityProperty, animation);
        }
    }
}
