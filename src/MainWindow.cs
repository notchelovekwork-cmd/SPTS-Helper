using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SptsHelper {
    public class MainWindow : Window {
        readonly AutomationEngine _engine;
        readonly AppConfig _cfg;
        readonly bool _previewMode;
        IntPtr _hwnd = IntPtr.Zero;
        DispatcherTimer _uiTimer;
        DispatcherTimer _toastTimer;

        // Dynamic theme resource keys (updated live on Dark <-> Light switch!)
        readonly Dictionary<string, SolidColorBrush> _brushes = new Dictionary<string, SolidColorBrush>();
        readonly List<Action> _themeRefreshers = new List<Action>();
        readonly List<Action> _langRefreshers = new List<Action>();

        // Keycap registry so rebinding updates EVERY badge & label across all tabs instantly
        readonly List<KeycapEntry> _keycaps = new List<KeycapEntry>();
        readonly Dictionary<string, List<TextBlock>> _bindTextRefs = new Dictionary<string, List<TextBlock>>(StringComparer.OrdinalIgnoreCase);
        string _rebindTarget = null;

        // Top-level shells
        Grid _rootGrid;
        Border _mainShell;
        Border _compactShell;
        Border _workspaceBorder;

        // Header & Compact Bar refs
        Border _hdrDot;
        TextBlock _hdrStatus;
        TextBlock _collapseHint;
        Border _cbDot;
        TextBlock _cbMode, _cbHp, _cbGfxTxt, _cbPauseTxt, _cbAfkTxt;
        System.Windows.Shapes.Path _cbPauseIcon;
        Border _cbPauseBtn, _cbAfkBtn;

        // Tabs
        string _activeTab = "bath";
        readonly Dictionary<string, Border> _tabBtns = new Dictionary<string, Border>();
        readonly Dictionary<string, Border> _tabUnderlines = new Dictionary<string, Border>();
        readonly Dictionary<string, TextBlock> _tabLabels = new Dictionary<string, TextBlock>();
        readonly Dictionary<string, Border> _tabDots = new Dictionary<string, Border>();
        readonly Dictionary<string, FrameworkElement> _tabPanes = new Dictionary<string, FrameworkElement>();

        // Farm tab controls
        ToggleSwitchControl _swAfk, _swClk, _swNpc;
        Border _cfgAfk, _cfgClk, _cfgMoveAd, _cfgNpc;
        TextBlock _afkInlineMeta, _clkInlineMeta;
        TextBox _inAfkSec, _inClkMs, _inStepMs, _inNpcAcc, _inNpcAimY;
        SegmentedControl _segAfkMethod, _segClkBtn, _segMoveMode;
        Border _btnSkillR, _btnSkillB, _btnSkillClk;
        CustomCheckbox _chkMoveJump, _chkDead, _chkRetreat, _chkRot;

        // Auto-Bath tab controls
        TextBlock _bathMeta, _bathLogTxt, _ddEnterLbl, _ddExitLbl, _ddHealLbl;
        Border _btnBathToggle, _ddEnterBtn, _ddExitBtn, _ddHealBtn;
        TextBlock _btnBathToggleTxt;
        SegmentedControl _segBathMethod;
        FrameworkElement _bathMacroBox, _bathPresetBox;
        TextBox _inEnterHold, _inExitHold, _inPanic, _inExit, _inEnter, _inCycles;
        ColumnDefinition _colPanic, _colExit, _colBath, _colEnter;
        Canvas _hpNeedleCanvas;
        Border _hpNeedle;
        CustomCheckbox _chkHealGuard, _chkVerifyOut, _chkBathStopDead, _chkBgMode;

        // Macros tab controls
        Border _btnRec, _btnPlay;
        TextBlock _lblRec, _lblPlay, _macSelLbl;
        StackPanel _macListPanel;
        StackPanel _macBarStd, _macBarDel;
        TextBox _inLoops, _inSpeed;
        readonly List<Border> _loopPresetBtns = new List<Border>();
        CustomCheckbox _chkTrimStart, _chkKeepEndWait, _chkKeysOnly;
        List<MacroInfo> _macrosCache = new List<MacroInfo>();
        string _selectedMacroFile = "";
        string _renamingMacroFile = null;

        // Keys & Tools tab controls
        TextBlock _lblGfx;
        UniformGrid _gfxBar;
        SegmentedControl _segTheme, _segLang;
        ToggleSwitchControl _swTg;
        Border _tgBox;
        PasswordBox _inTgToken;

        // Support tab controls
        TextBlock _hcRobloxVal, _hcHpVal, _hcScaleVal, _hcCtrlVal;
        HealthCheckResult _lastHealthCheck;

        // Footer
        TextBlock _ftHp, _ftMeta, _btnStopLbl;
        Border _ftBarTrack, _ftBarFill;

        // Toast & Popups (Hover ? Tooltip + In-Window Dropdown Overlay)
        Popup _toastPopup;
        TextBlock _toastText;
        Popup _tipPopup;
        TextBlock _tipTitle, _tipKey, _tipBody;
        Grid _ddOverlay;
        Canvas _ddCanvas;
        Border _ddCard;
        StackPanel _ddPanel;
        UIElement _ddCurrentAnchor;

        // Drag vs click state for Titlebar collapse & Compact Bar expand
        Point _dragStart;
        bool _isTrackingDrag;
        bool _didDrag;

        class KeycapEntry {
            public string Id;
            public Border Btn;
            public TextBlock Txt;
        }

        class ToggleSwitchControl {
            public Border Track;
            public Border Thumb;
            public bool IsOn;
            public Action<bool> Changed;
        }

        class CustomCheckbox {
            public StackPanel Root;
            public Border Box;
            public System.Windows.Shapes.Path Check;
            public TextBlock Label;
            public bool IsChecked;
            public Action<bool> Changed;
        }

        class SegmentedControl {
            public Border Root;
            public List<Border> Items = new List<Border>();
            public List<TextBlock> Labels = new List<TextBlock>();
            public List<string> Values = new List<string>();
            public string SelectedValue;
            public Action<string> Changed;
        }

        public MainWindow(AutomationEngine engine, bool previewMode) {
            _engine = engine;
            _cfg = engine.Config;
            _previewMode = previewMode;

            Title = "SPTS Helper v2.0";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Topmost = !previewMode;
            ShowInTaskbar = !previewMode;
            FontFamily = new FontFamily("Segoe UI");
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            InitBrushes();
            BuildUi();
            ApplyTheme(_cfg.theme == "light" ? false : true);
            ApplyLanguage();
            LoadConfigToUi();
            RefreshMacrosList();
            SwitchTab(string.IsNullOrEmpty(_cfg.activeTab) ? "bath" : _cfg.activeTab);
            SetCollapsed(_cfg.collapsed, false);

            // Clamp saved position onto visible virtual screen
            double vx = SystemParameters.VirtualScreenLeft;
            double vy = SystemParameters.VirtualScreenTop;
            double vw = SystemParameters.VirtualScreenWidth;
            double vh = SystemParameters.VirtualScreenHeight;
            Left = Math.Max(vx + 8, Math.Min(vx + vw - 320, _cfg.winX));
            Top = Math.Max(vy + 8, Math.Min(vy + vh - 120, _cfg.winY));

            if (!previewMode) {
                SourceInitialized += OnSourceInitialized;
                Closing += (s, e) => { SaveWindowPosition(); };
                PreviewKeyDown += OnWindowPreviewKeyDown;

                _engine.InvokeOnUi = act => {
                    if (Dispatcher.CheckAccess()) act();
                    else Dispatcher.Invoke(act);
                };
                _engine.GetPanelRect = GetPanelScreenRect;
                _engine.OnMacrosChanged = () => Dispatcher.BeginInvoke(new Action(() => { RefreshMacrosList(); SyncBathMacroLabels(); }));
                _engine.OnToggleCompactRequested = () => Dispatcher.BeginInvoke(new Action(() => SetCollapsed(!_cfg.collapsed, true)));
                _engine.OnToastRequested = msg => Dispatcher.BeginInvoke(new Action(() => ShowToast(msg)));

                _uiTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(160) };
                _uiTimer.Tick += (s, e) => RefreshLiveState();
                _uiTimer.Start();

                RunHealthCheckUi(false);
            }
        }

        void OnSourceInitialized(object sender, EventArgs e) {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.ApplyNoActivateStyle(_hwnd);
        }

        void BeginTextEdit() {
            if (_hwnd != IntPtr.Zero) {
                Native.SetNoActivate(_hwnd, false);
                Activate();
            }
        }

        void EndTextEdit() {
            if (_hwnd != IntPtr.Zero && _rebindTarget == null) {
                Native.SetNoActivate(_hwnd, true);
            }
        }

        void SaveWindowPosition() {
            _cfg.winX = (int)Math.Round(Left);
            _cfg.winY = (int)Math.Round(Top);
            _engine.SaveConfig();
        }

        System.Drawing.Rectangle GetPanelScreenRect() {
            try {
                if (!Dispatcher.CheckAccess()) return (System.Drawing.Rectangle)Dispatcher.Invoke(new Func<System.Drawing.Rectangle>(GetPanelScreenRect));
                var src = PresentationSource.FromVisual(this);
                double sx = 1.0, sy = 1.0;
                if (src != null && src.CompositionTarget != null) {
                    sx = src.CompositionTarget.TransformToDevice.M11;
                    sy = src.CompositionTarget.TransformToDevice.M22;
                }
                return new System.Drawing.Rectangle((int)(Left * sx), (int)(Top * sy), (int)(ActualWidth * sx), (int)(ActualHeight * sy));
            } catch { return System.Drawing.Rectangle.Empty; }
        }

        // ==================== DYNAMIC OBSIDIAN DARK / ALABASTER LIGHT PALETTE ====================
        static Color Hex(string h) { return (Color)ColorConverter.ConvertFromString(h); }

        void InitBrushes() {
            string[] keys = {
                "bg", "bar", "surface", "surfaceHi", "well", "hover", "border", "borderHi",
                "text", "sub", "muted", "priBg", "priFg", "accent", "accentSoft", "accentBd",
                "ok", "okSoft", "okBd", "danger", "dangerSoft", "dangerBd", "stripe", "sheen"
            };
            foreach (var k in keys) _brushes[k] = new SolidColorBrush(Colors.Transparent);
        }

        SolidColorBrush Br(string key) { return _brushes[key]; }

        void SetBr(string key, string hex) { _brushes[key].Color = Hex(hex); }

        void ApplyTheme(bool dark) {
            _cfg.theme = dark ? "dark" : "light";
            if (dark) {
                SetBr("bg", "#0E0F12");
                SetBr("bar", "#131419");
                SetBr("surface", "#17181E");
                SetBr("surfaceHi", "#20222A");
                SetBr("well", "#0B0C0F");
                SetBr("hover", "#282B35");
                SetBr("border", "#262832");
                SetBr("borderHi", "#3B3E4C");
                SetBr("text", "#F3F4F6");
                SetBr("sub", "#B4B8C4");
                SetBr("muted", "#767B8A");
                SetBr("priBg", "#F3F4F6");
                SetBr("priFg", "#0B0C0F");
                SetBr("accent", "#DDA13B");
                SetBr("accentSoft", "#22DDA13B");
                SetBr("accentBd", "#6BDDA13B");
                SetBr("ok", "#22C55E");
                SetBr("okSoft", "#1F22C55E");
                SetBr("okBd", "#5C22C55E");
                SetBr("danger", "#E5484D");
                SetBr("dangerSoft", "#22E5484D");
                SetBr("dangerBd", "#6BE5484D");
                SetBr("stripe", "#0BFFFFFF");
                SetBr("sheen", "#0EFFFFFF");
            } else {
                SetBr("bg", "#ECEDF2");
                SetBr("bar", "#F7F7FA");
                SetBr("surface", "#FFFFFF");
                SetBr("surfaceHi", "#F1F2F6");
                SetBr("well", "#E7E8EE");
                SetBr("hover", "#E3E5EE");
                SetBr("border", "#D5D8E2");
                SetBr("borderHi", "#B8BCCB");
                SetBr("text", "#111216");
                SetBr("sub", "#474B58");
                SetBr("muted", "#717686");
                SetBr("priBg", "#14151A");
                SetBr("priFg", "#FFFFFF");
                SetBr("accent", "#B87D14");
                SetBr("accentSoft", "#1CB87D14");
                SetBr("accentBd", "#5CB87D14");
                SetBr("ok", "#16A34A");
                SetBr("okSoft", "#1A16A34A");
                SetBr("okBd", "#5916A34A");
                SetBr("danger", "#DC2626");
                SetBr("dangerSoft", "#17DC2626");
                SetBr("dangerBd", "#57DC2626");
                SetBr("stripe", "#0D111216");
                SetBr("sheen", "#E5FFFFFF");
            }

            if (_workspaceBorder != null) _workspaceBorder.Background = BuildWorkspaceStripeBrush();
            foreach (var r in _themeRefreshers) r();
            UpdateTabVisuals();
            UpdateMacroListVisuals();
            UpdateGfxVisuals();
            UpdateLoopPresetVisuals();
        }

        // Seamless -45deg diagonal micro-stripes (5px stripe / 10px gap -> period = 15 * sqrt(2) = 21.213px)
        DrawingBrush BuildWorkspaceStripeBrush() {
            double tile = 21.2132;
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Br("bg"), null, new RectangleGeometry(new Rect(0, 0, tile, tile))));
            var pen = new Pen(Br("stripe"), 5.0) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(-tile, tile), new Point(tile, -tile))));
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, tile), new Point(tile, 0))));
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, 2 * tile), new Point(2 * tile, 0))));
            group.ClipGeometry = new RectangleGeometry(new Rect(0, 0, tile, tile));

            return new DrawingBrush(group) {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, tile, tile),
                ViewportUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, tile, tile),
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None
            };
        }

        // Bespoke Custom Geometric Octagonal S-Prism Emblem (NO lightning bolt!)
        UIElement BuildSptsLogo(double size, bool detailed) {
            var vb = new Viewbox { Width = size, Height = size, Stretch = Stretch.Uniform };
            var c = new Canvas { Width = 24, Height = 24 };

            if (detailed) {
                c.Children.Add(new Polygon {
                    Points = new PointCollection { new Point(7, 1.5), new Point(17, 1.5), new Point(22.5, 7), new Point(22.5, 17), new Point(17, 22.5), new Point(7, 22.5), new Point(1.5, 17), new Point(1.5, 7) },
                    Fill = Br("well"), Stroke = Br("borderHi"), StrokeThickness = 1.3
                });
                c.Children.Add(new Polygon {
                    Points = new PointCollection { new Point(8, 4), new Point(16, 4), new Point(20, 8), new Point(20, 16), new Point(16, 20), new Point(8, 20), new Point(4, 16), new Point(4, 8) },
                    Fill = Br("accentSoft"), Stroke = Br("accent"), StrokeThickness = 1.0
                });
                c.Children.Add(new Polyline {
                    Points = new PointCollection { new Point(15.2, 8.2), new Point(9.8, 8.2), new Point(8.4, 10.6), new Point(15.6, 13.4), new Point(14.2, 15.8), new Point(8.8, 15.8) },
                    Stroke = Br("text"), StrokeThickness = 2.0, StrokeStartLineCap = PenLineCap.Square, StrokeEndLineCap = PenLineCap.Square, StrokeLineJoin = PenLineJoin.Miter
                });
                var r1 = new Rectangle { Width = 2.1, Height = 2.1, Fill = Br("accent") };
                Canvas.SetLeft(r1, 15.1); Canvas.SetTop(r1, 7.1);
                var r2 = new Rectangle { Width = 2.1, Height = 2.1, Fill = Br("accent") };
                Canvas.SetLeft(r2, 6.8); Canvas.SetTop(r2, 14.8);
                c.Children.Add(r1); c.Children.Add(r2);
            } else {
                c.Children.Add(new Polygon {
                    Points = new PointCollection { new Point(7, 2), new Point(17, 2), new Point(22, 7), new Point(22, 17), new Point(17, 22), new Point(7, 22), new Point(2, 17), new Point(2, 7) },
                    Fill = Br("surfaceHi"), Stroke = Br("accent"), StrokeThickness = 1.6
                });
                c.Children.Add(new Polyline {
                    Points = new PointCollection { new Point(15.5, 7.5), new Point(10, 7.5), new Point(8.5, 10.5), new Point(14.5, 10.5), new Point(13, 13.5), new Point(8.5, 13.5), new Point(10, 16.5), new Point(15.5, 16.5) },
                    Stroke = Br("text"), StrokeThickness = 1.9, StrokeStartLineCap = PenLineCap.Square, StrokeEndLineCap = PenLineCap.Square, StrokeLineJoin = PenLineJoin.Miter
                });
            }
            vb.Child = c;
            return vb;
        }

        // ==================== LOCALIZATION HELPER ====================
        string Tr(string key) { return Strings.T(_cfg.lang, key); }

        TextBlock LocText(string key, double size = 12, FontWeight? weight = null, string colorKey = "text") {
            var tb = new TextBlock {
                Text = Tr(key), FontSize = size, FontWeight = weight ?? FontWeights.Normal,
                Foreground = Br(colorKey), VerticalAlignment = VerticalAlignment.Center
            };
            _langRefreshers.Add(() => tb.Text = Tr(key));
            return tb;
        }

        void ApplyLanguage() {
            foreach (var act in _langRefreshers) act();
            SyncKeycapLabels();
            SyncInlineMeta();
            SyncBathMacroLabels();
            RefreshLiveState();
        }

        // ==================== CUSTOM COMPONENT FACTORIES ====================
        DockPanel MakeRowDock(Thickness? margin = null) {
            var d = new DockPanel { LastChildFill = false };
            if (margin.HasValue) d.Margin = margin.Value;
            return d;
        }

        Border MakeCard(UIElement child, Thickness? pad = null) {
            return new Border {
                Background = Br("surface"),
                BorderBrush = Br("border"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = pad ?? new Thickness(0),
                Child = child
            };
        }

        Border MakeRowDivider() {
            return new Border { Height = 1, Background = Br("border"), SnapsToDevicePixels = true };
        }

        Border MakeButton(string textOrKey, bool isLocKey, string style, Action onClick, double height = 26, double padH = 9, FontWeight? fw = null) {
            var tb = new TextBlock {
                Text = isLocKey ? Tr(textOrKey) : textOrKey,
                FontSize = 11.5,
                FontWeight = fw ?? FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            if (isLocKey) _langRefreshers.Add(() => tb.Text = Tr(textOrKey));
            return MakeButtonElement(tb, style, onClick, height, padH);
        }

        Border MakeButtonElement(UIElement content, string style, Action onClick, double height = 26, double padH = 9) {
            var b = new Border {
                Height = height,
                Padding = new Thickness(padH, 0, padH, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = content,
                Tag = style
            };
            Action apply = () => ApplyBtnStyle(b, Convert.ToString(b.Tag), b.IsMouseOver);
            apply();
            _themeRefreshers.Add(apply);
            b.MouseEnter += (s, e) => ApplyBtnStyle(b, Convert.ToString(b.Tag), true);
            b.MouseLeave += (s, e) => ApplyBtnStyle(b, Convert.ToString(b.Tag), false);
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; if (onClick != null) onClick(); };
            return b;
        }

        void ApplyBtnStyle(Border b, string style, bool hover) {
            Brush bg, bd, fg;
            if (style == "pri") { bg = Br("priBg"); bd = Br("priBg"); fg = Br("priFg"); b.Opacity = hover ? 0.90 : 1.0; }
            else if (style == "accent") { bg = Br("accentSoft"); bd = Br("accentBd"); fg = Br("accent"); b.Opacity = hover ? 0.92 : 1.0; }
            else if (style == "ok") { bg = Br("okSoft"); bd = Br("okBd"); fg = Br("ok"); b.Opacity = hover ? 0.92 : 1.0; }
            else if (style == "danger") { bg = Br("dangerSoft"); bd = Br("dangerBd"); fg = Br("danger"); b.Opacity = hover ? 0.92 : 1.0; }
            else if (style == "ghost") { bg = hover ? Br("hover") : Brushes.Transparent; bd = Brushes.Transparent; fg = hover ? Br("text") : Br("sub"); b.Opacity = 1.0; }
            else { bg = hover ? Br("hover") : Br("surfaceHi"); bd = hover ? Br("borderHi") : Br("border"); fg = Br("text"); b.Opacity = 1.0; }

            b.Background = bg; b.BorderBrush = bd;
            var tb = b.Child as TextBlock;
            if (tb != null) tb.Foreground = fg;
        }

        void SetBtnStyle(Border b, string style) {
            b.Tag = style;
            ApplyBtnStyle(b, style, b.IsMouseOver);
        }

        Border MakeKeycap(string bindId) {
            var tb = new TextBlock {
                Text = _cfg.GetBind(bindId),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Br("sub"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var b = new Border {
                MinWidth = 24, Height = 20, Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(4),
                Background = Br("well"),
                BorderBrush = Br("borderHi"),
                BorderThickness = new Thickness(1, 1, 1, 2),
                Cursor = Cursors.Hand,
                Child = tb
            };
            var entry = new KeycapEntry { Id = bindId, Btn = b, Txt = tb };
            _keycaps.Add(entry);
            b.MouseEnter += (s, e) => { if (_rebindTarget != bindId) { b.BorderBrush = Br("accentBd"); tb.Foreground = Br("text"); b.Background = Br("surfaceHi"); } };
            b.MouseLeave += (s, e) => { if (_rebindTarget != bindId) { b.BorderBrush = Br("borderHi"); tb.Foreground = Br("sub"); b.Background = Br("well"); } };
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; StartKeybindCapture(bindId); };
            return b;
        }

        Border MakeHelpTip(string tipId) {
            var tb = new TextBlock {
                Text = "?", FontSize = 11, FontWeight = FontWeights.SemiBold,
                Foreground = Br("muted"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
            };
            var b = new Border {
                Width = 17, Height = 17, CornerRadius = new CornerRadius(4),
                Background = Br("well"), BorderBrush = Br("border"), BorderThickness = new Thickness(1),
                Cursor = Cursors.Help, Child = tb
            };
            b.MouseEnter += (s, e) => {
                b.Background = Br("accentSoft"); b.BorderBrush = Br("accentBd"); tb.Foreground = Br("accent");
                ShowHoverTip(b, tipId);
            };
            b.MouseLeave += (s, e) => {
                b.Background = Br("well"); b.BorderBrush = Br("border"); tb.Foreground = Br("muted");
                if (_tipPopup != null) _tipPopup.IsOpen = false;
            };
            return b;
        }

        ToggleSwitchControl MakeSwitch(bool initial, Action<bool> onChange) {
            var thumb = new Border {
                Width = 13, Height = 13, CornerRadius = new CornerRadius(3),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0)
            };
            var track = new Border {
                Width = 36, Height = 19, CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Child = thumb
            };
            var sw = new ToggleSwitchControl { Track = track, Thumb = thumb, IsOn = initial, Changed = onChange };
            Action render = () => {
                track.Background = sw.IsOn ? Br("ok") : Br("well");
                track.BorderBrush = sw.IsOn ? Br("ok") : Br("borderHi");
                thumb.Background = sw.IsOn ? Brushes.White : Br("muted");
                thumb.Margin = sw.IsOn ? new Thickness(19, 0, 0, 0) : new Thickness(2, 0, 0, 0);
                track.InvalidateVisual();
            };
            render();
            _themeRefreshers.Add(render);
            track.PreviewMouseLeftButtonDown += (s, e) => {
                e.Handled = true;
                sw.IsOn = !sw.IsOn;
                render();
                if (sw.Changed != null) sw.Changed(sw.IsOn);
            };
            return sw;
        }

        void SetSwitch(ToggleSwitchControl sw, bool on) {
            if (sw == null) return;
            sw.IsOn = on;
            sw.Track.Background = on ? Br("ok") : Br("well");
            sw.Track.BorderBrush = on ? Br("ok") : Br("borderHi");
            sw.Thumb.Background = on ? Brushes.White : Br("muted");
            sw.Thumb.Margin = on ? new Thickness(19, 0, 0, 0) : new Thickness(2, 0, 0, 0);
        }

        CustomCheckbox MakeCheckbox(string locKey, bool initial, Action<bool> onChange) {
            var path = new System.Windows.Shapes.Path {
                Data = Geometry.Parse("M 2.5,6.5 L 5.5,9.5 L 10.5,3.5"),
                Stroke = new SolidColorBrush(Hex("#0B0C0F")), StrokeThickness = 2.0,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                Width = 12, Height = 12, Stretch = Stretch.Uniform, IsHitTestVisible = false
            };
            var box = new Border {
                Width = 14, Height = 14, CornerRadius = new CornerRadius(3.5),
                BorderThickness = new Thickness(1), Child = path, Margin = new Thickness(0, 0, 6, 0)
            };
            var lbl = LocText(locKey, 11.5, FontWeights.Normal, "sub");
            var sp = new StackPanel {
                Orientation = Orientation.Horizontal, Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent
            };
            sp.Children.Add(box); sp.Children.Add(lbl);

            var chk = new CustomCheckbox { Root = sp, Box = box, Check = path, Label = lbl, IsChecked = initial, Changed = onChange };
            Action render = () => {
                box.Background = chk.IsChecked ? Br("accent") : Br("well");
                box.BorderBrush = chk.IsChecked ? Br("accent") : Br("borderHi");
                path.Visibility = chk.IsChecked ? Visibility.Visible : Visibility.Hidden;
                box.InvalidateVisual();
                path.InvalidateVisual();
            };
            render();
            _themeRefreshers.Add(render);
            sp.MouseEnter += (s, e) => lbl.Foreground = Br("text");
            sp.MouseLeave += (s, e) => lbl.Foreground = Br("sub");
            sp.PreviewMouseLeftButtonDown += (s, e) => {
                e.Handled = true;
                chk.IsChecked = !chk.IsChecked;
                render();
                if (chk.Changed != null) chk.Changed(chk.IsChecked);
            };
            return chk;
        }

        void SetCheckbox(CustomCheckbox chk, bool on) {
            if (chk == null) return;
            chk.IsChecked = on;
            chk.Box.Background = on ? Br("accent") : Br("well");
            chk.Box.BorderBrush = on ? Br("accent") : Br("borderHi");
            chk.Check.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        }

        SegmentedControl MakeSegmented(string[] values, string[] locKeys, bool areLocKeys, string selected, Action<string> onChange) {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var root = new Border {
                Background = Br("well"), BorderBrush = Br("border"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(2), Child = sp
            };
            var seg = new SegmentedControl { Root = root, SelectedValue = selected, Changed = onChange };

            Action render = () => {
                for (int i = 0; i < seg.Items.Count; i++) {
                    bool act = string.Equals(seg.Values[i], seg.SelectedValue, StringComparison.OrdinalIgnoreCase);
                    seg.Items[i].Background = act ? Br("surfaceHi") : Brushes.Transparent;
                    seg.Labels[i].Foreground = act ? Br("text") : Br("muted");
                    seg.Labels[i].FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal;
                }
            };

            for (int i = 0; i < values.Length; i++) {
                string val = values[i];
                string lk = locKeys[i];
                var tb = areLocKeys ? LocText(lk, 11, FontWeights.Normal, "muted") : new TextBlock { Text = lk, FontSize = 11, Foreground = Br("muted"), VerticalAlignment = VerticalAlignment.Center };
                var item = new Border {
                    Padding = new Thickness(7, 2.5, 7, 2.5), CornerRadius = new CornerRadius(4),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand, Child = tb, Margin = new Thickness(i > 0 ? 2 : 0, 0, 0, 0)
                };
                item.PreviewMouseLeftButtonDown += (s, e) => {
                    e.Handled = true;
                    seg.SelectedValue = val;
                    render();
                    root.InvalidateVisual();
                    if (seg.Changed != null) seg.Changed(val);
                };
                seg.Items.Add(item); seg.Labels.Add(tb); seg.Values.Add(val);
                sp.Children.Add(item);
            }
            render();
            _themeRefreshers.Add(render);
            return seg;
        }

        void SetSegmented(SegmentedControl seg, string value) {
            if (seg == null) return;
            seg.SelectedValue = value;
            for (int i = 0; i < seg.Items.Count; i++) {
                bool act = string.Equals(seg.Values[i], seg.SelectedValue, StringComparison.OrdinalIgnoreCase);
                seg.Items[i].Background = act ? Br("surfaceHi") : Brushes.Transparent;
                seg.Labels[i].Foreground = act ? Br("text") : Br("muted");
                seg.Labels[i].FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        Border MakeNumField(out TextBox box, string initial, double inputW, string unitKey, bool isLocUnit, Action<string> onCommit, bool centerText = false) {
            var tb = new TextBox {
                Text = initial, Width = inputW, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = Br("text"), CaretBrush = Br("accent"), FontSize = 12, FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI"),
                TextAlignment = centerText ? TextAlignment.Center : TextAlignment.Right,
                VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0)
            };
            box = tb;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(tb);
            if (!string.IsNullOrEmpty(unitKey)) {
                var u = isLocUnit ? LocText(unitKey, 11.5, FontWeights.Normal, "muted") : new TextBlock { Text = unitKey, FontSize = 11.5, Foreground = Br("muted"), VerticalAlignment = VerticalAlignment.Center };
                u.Margin = new Thickness(3, 0, 0, 0);
                sp.Children.Add(u);
            }
            var wrap = new Border {
                Background = Br("well"), BorderBrush = Br("border"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5), Height = 24, Padding = new Thickness(6, 0, 6, 0), Child = sp
            };
            tb.PreviewMouseDown += (s, e) => BeginTextEdit();
            tb.GotKeyboardFocus += (s, e) => { BeginTextEdit(); wrap.BorderBrush = Br("accentBd"); tb.SelectAll(); };
            tb.LostKeyboardFocus += (s, e) => { wrap.BorderBrush = Br("border"); if (onCommit != null) onCommit(tb.Text); EndTextEdit(); };
            tb.KeyDown += (s, e) => {
                if (e.Key == Key.Enter || e.Key == Key.Escape) {
                    if (e.Key == Key.Enter && onCommit != null) onCommit(tb.Text);
                    Keyboard.ClearFocus();
                    EndTextEdit();
                    e.Handled = true;
                }
            };
            return wrap;
        }

        // ==================== BUILD FULL V5 UI ====================
        void BuildUi() {
            _rootGrid = new Grid();
            Content = _rootGrid;

            BuildCompactBar();
            BuildMainWindowShell();
            BuildHoverTooltipPopup();
            BuildDropdownPopup();
            BuildToastOverlay();
        }

        void BuildCompactBar() {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            // Clickable left SPTS status body — expands window (NO tiny chevron!)
            var expandSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            expandSp.Children.Add(BuildSptsLogo(16, false));
            _cbDot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Background = Br("ok"), Margin = new Thickness(8, 0, 6, 0) };
            expandSp.Children.Add(_cbDot);
            _cbMode = new TextBlock { Text = "Idle", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Br("text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            expandSp.Children.Add(_cbMode);
            _cbHp = new TextBlock { Text = "100%", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Br("ok"), VerticalAlignment = VerticalAlignment.Center };
            expandSp.Children.Add(_cbHp);

            var expandZone = new Border {
                CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 4, 10, 4),
                Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = expandSp
            };
            expandZone.MouseEnter += (s, e) => expandZone.Background = Br("surfaceHi");
            expandZone.MouseLeave += (s, e) => expandZone.Background = Brushes.Transparent;
            AttachClickOrDrag(expandZone, () => SetCollapsed(false, true));
            sp.Children.Add(expandZone);

            sp.Children.Add(new Border { Width = 1, Height = 16, Background = Br("borderHi"), Margin = new Thickness(4, 0, 6, 0) });

            // 1. Smart Pause / Resume button (pauses ONLY current active mode — Bath/Macro/Farm — WITHOUT killing Anti-AFK!)
            var pauseSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _cbPauseIcon = new System.Windows.Shapes.Path {
                Data = Geometry.Parse("M 3,2 L 12,7 L 3,12 Z"),
                Fill = Br("text"), Width = 9, Height = 9, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 5, 0)
            };
            _cbPauseTxt = LocText("resume", 11.5, FontWeights.SemiBold, "text");
            pauseSp.Children.Add(_cbPauseIcon); pauseSp.Children.Add(_cbPauseTxt);
            _cbPauseBtn = MakeButtonElement(pauseSp, "std", () => {
                string fallback = string.IsNullOrEmpty(_selectedMacroFile) ? "" : System.IO.Path.Combine(_engine.MacrosDir, _selectedMacroFile);
                string res = _engine.TogglePauseCurrentMode(fallback);
                ShowToast(res);
            }, 24, 8);
            _cbPauseBtn.Margin = new Thickness(0, 0, 5, 0);
            sp.Children.Add(_cbPauseBtn);

            // 2. Quick Anti-AFK toggle pill
            _cbAfkTxt = new TextBlock { Text = "AFK", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Br("sub"), VerticalAlignment = VerticalAlignment.Center };
            _cbAfkBtn = MakeButtonElement(_cbAfkTxt, "std", () => { _engine.ToggleAfk(); }, 24, 7);
            _cbAfkBtn.Margin = new Thickness(0, 0, 5, 0);
            sp.Children.Add(_cbAfkBtn);

            // 3. Fixed-width Graphics toggle (1 <-> 10)
            _cbGfxTxt = new TextBlock { Text = "GFX 10", MinWidth = 42, TextAlignment = TextAlignment.Center, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Br("text"), VerticalAlignment = VerticalAlignment.Center };
            var cbGfx = MakeButtonElement(_cbGfxTxt, "std", () => { _engine.ToggleGraphicsMinMax(); ShowToast("Graphics toggled"); }, 24, 7);
            cbGfx.Margin = new Thickness(0, 0, 4, 0);
            sp.Children.Add(cbGfx);

            // 4. Clean Close (X) button right in Compact Bar
            var cbCloseIcon = new System.Windows.Shapes.Path {
                Data = Geometry.Parse("M 3,3 L 11,11 M 11,3 L 3,11"),
                Stroke = Br("sub"), StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Width = 10, Height = 10, Stretch = Stretch.Uniform
            };
            var cbCloseBtn = MakeButtonElement(cbCloseIcon, "ghost", () => Close(), 24, 7);
            cbCloseBtn.MouseEnter += (s, e) => { cbCloseBtn.Background = Br("dangerSoft"); cbCloseBtn.BorderBrush = Br("dangerBd"); cbCloseIcon.Stroke = Br("danger"); };
            cbCloseBtn.MouseLeave += (s, e) => { cbCloseBtn.Background = Brushes.Transparent; cbCloseBtn.BorderBrush = Brushes.Transparent; cbCloseIcon.Stroke = Br("sub"); };
            sp.Children.Add(cbCloseBtn);

            _compactShell = new Border {
                Height = 34, Padding = new Thickness(5, 0, 5, 0),
                CornerRadius = new CornerRadius(7),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Background = Br("bar"), BorderBrush = Br("borderHi"), BorderThickness = new Thickness(1),
                Child = sp, Visibility = Visibility.Collapsed
            };
            _rootGrid.Children.Add(_compactShell);
        }

        void BuildMainWindowShell() {
            var stack = new StackPanel { Width = 476 };

            // 1. TOP TITLEBAR — ENTIRE BAR COLLAPSES WINDOW ON CLICK (drag moves!)
            var tbGrid = new Grid { Height = 36 };
            tbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftHdr = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0) };
            leftHdr.Children.Add(BuildSptsLogo(20, true));
            leftHdr.Children.Add(new TextBlock { Text = "SPTS Helper", FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Br("text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) });
            leftHdr.Children.Add(new Border {
                Background = Br("surfaceHi"), BorderBrush = Br("border"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0.5, 5, 0.5), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "v2.0", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Br("accent") }
            });
            leftHdr.Children.Add(new Border { Width = 1, Height = 12, Background = Br("borderHi"), Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            _hdrDot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(2), Background = Br("muted"), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            leftHdr.Children.Add(_hdrDot);
            _hdrStatus = new TextBlock { Text = "Idle", FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = Br("sub"), VerticalAlignment = VerticalAlignment.Center };
            leftHdr.Children.Add(_hdrStatus);
            tbGrid.Children.Add(leftHdr);

            var rightHdr = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            _collapseHint = LocText("click_minimize", 11, FontWeights.Normal, "muted");
            _collapseHint.Opacity = 0;
            _collapseHint.Margin = new Thickness(0, 0, 8, 0);
            rightHdr.Children.Add(_collapseHint);

            var closeIcon = new System.Windows.Shapes.Path {
                Data = Geometry.Parse("M 3,3 L 11,11 M 11,3 L 3,11"),
                Stroke = Br("sub"), StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Width = 10, Height = 10, Stretch = Stretch.Uniform
            };
            var closeBtn = MakeButtonElement(closeIcon, "ghost", () => Close(), 24, 7);
            rightHdr.Children.Add(closeBtn);
            Grid.SetColumn(rightHdr, 1);
            tbGrid.Children.Add(rightHdr);

            var titleBar = new Border {
                Background = Br("bar"), BorderBrush = Br("border"), BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(9, 9, 0, 0), Cursor = Cursors.Hand, Child = tbGrid
            };
            titleBar.MouseEnter += (s, e) => { titleBar.Background = Br("surfaceHi"); _collapseHint.Opacity = 1; };
            titleBar.MouseLeave += (s, e) => { titleBar.Background = Br("bar"); _collapseHint.Opacity = 0; };
            AttachClickOrDrag(titleBar, () => SetCollapsed(true, true));
            stack.Children.Add(titleBar);

            // 2. TOP NAVIGATION BAR (5 Clean Tabs)
            var navGrid = new Grid { Margin = new Thickness(8, 4, 8, 4) };
            navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            AddTabButton(navGrid, 0, "farm",    "tab_farm",    "M 8,2.5 A 5.5,5.5 0 1 1 7.99,2.5 Z M 8,6 A 2,2 0 1 1 7.99,6 Z", true);
            AddTabButton(navGrid, 1, "bath",    "tab_bath",    "M 8,2.2 C 8,2.2 3.5,7.4 3.5,10.2 A 4.5,4.5 0 0 0 12.5,10.2 C 12.5,7.4 8,2.2 8,2.2 Z", true);
            AddTabButton(navGrid, 2, "macros",  "tab_macros",  "M 8,2.5 A 5.5,5.5 0 1 1 7.99,2.5 Z M 6.8,5.8 L 10.6,8 L 6.8,10.2 Z", true);
            AddTabButton(navGrid, 3, "keys",    "tab_keys",    "M 2,4 L 14,4 L 14,12 L 2,12 Z M 5,7 L 6,7 M 8,7 L 9,7 M 11,7 L 11.2,7 M 5,9.5 L 11,9.5", false);
            AddTabButton(navGrid, 5, "support", "tab_support", "M 8,2 A 6,6 0 1 1 7.99,2 Z M 6.4,6.2 C 6.4,5.2 9.6,5.2 9.6,6.8 C 9.6,8 8,8.3 8,9.2 M 8,11.4 L 8,11.9", false);

            stack.Children.Add(new Border { Background = Br("bar"), BorderBrush = Br("border"), BorderThickness = new Thickness(0, 0, 0, 1), Child = navGrid });

            // 3. RECESSED WORKSPACE CANVAS (DIAGONAL STRIPES BEHIND SOLID MATTE CARDS)
            var panesHost = new Grid { MinHeight = 300 };
            _tabPanes["farm"] = BuildFarmPane();
            _tabPanes["bath"] = BuildBathPane();
            _tabPanes["macros"] = BuildMacrosPane();
            _tabPanes["keys"] = BuildKeysPane();
            _tabPanes["support"] = BuildSupportPane();
            foreach (var p in _tabPanes.Values) panesHost.Children.Add(p);

            _workspaceBorder = new Border { Padding = new Thickness(10), Child = panesHost };
            stack.Children.Add(_workspaceBorder);

            // 4. CLEAN SOLID FOOTER (Live HP + Emergency Stop)
            var ftGrid = new Grid { Margin = new Thickness(11, 8, 11, 8) };
            ftGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ftGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var ftLeft = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 11, 0) };
            var ftTopRow = MakeRowDock(new Thickness(0, 0, 0, 4));
            _ftHp = new TextBlock { Text = "HP 100.0%", FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = Br("text") };
            _ftMeta = new TextBlock { Text = "Roblox · 00:00:00", FontSize = 11, Foreground = Br("muted") };
            DockPanel.SetDock(_ftHp, Dock.Left);
            DockPanel.SetDock(_ftMeta, Dock.Right);
            ftTopRow.Children.Add(_ftHp); ftTopRow.Children.Add(_ftMeta);
            ftLeft.Children.Add(ftTopRow);

            _ftBarTrack = new Border { Height = 5, CornerRadius = new CornerRadius(2), Background = Br("well"), ClipToBounds = true };
            _ftBarFill = new Border { Height = 5, HorizontalAlignment = HorizontalAlignment.Left, Width = 342, Background = Br("ok"), CornerRadius = new CornerRadius(2) };
            _ftBarTrack.Child = _ftBarFill;
            ftLeft.Children.Add(_ftBarTrack);
            ftGrid.Children.Add(ftLeft);

            _btnStopLbl = new TextBlock { Text = "Stop All (F8)", FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = Br("danger"), VerticalAlignment = VerticalAlignment.Center };
            RegisterBindLabel("stop", _btnStopLbl, () => string.Format("{0} ({1})", Tr("stop_all"), _cfg.GetBind("stop")));
            var stopBtn = MakeButtonElement(_btnStopLbl, "danger", StopAllFromUi, 28, 11);
            Grid.SetColumn(stopBtn, 1);
            ftGrid.Children.Add(stopBtn);

            stack.Children.Add(new Border {
                Background = Br("bar"), BorderBrush = Br("border"), BorderThickness = new Thickness(0, 1, 0, 0),
                CornerRadius = new CornerRadius(0, 0, 9, 9), Child = ftGrid
            });

            _mainShell = new Border {
                CornerRadius = new CornerRadius(10),
                Background = Br("bg"),
                BorderBrush = Br("borderHi"),
                BorderThickness = new Thickness(1),
                Child = stack
            };
            _rootGrid.Children.Add(_mainShell);
        }

        void AddTabButton(Grid navGrid, int col, string tabId, string locKey, string svgData, bool hasDot) {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var icon = new System.Windows.Shapes.Path {
                Data = Geometry.Parse(svgData), Stroke = Br("muted"), StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Width = 12, Height = 12, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 5, 0)
            };
            var lbl = LocText(locKey, 11.5, FontWeights.Medium, "muted");
            sp.Children.Add(icon); sp.Children.Add(lbl);

            Border dot = null;
            if (hasDot) {
                dot = new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(1.5), Background = Br("ok"), Margin = new Thickness(5, 0, 0, 0), Visibility = Visibility.Collapsed };
                sp.Children.Add(dot);
                _tabDots[tabId] = dot;
            }

            var underline = new Border { Height = 2, CornerRadius = new CornerRadius(1), Background = Br("accent"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 6, 0), Visibility = Visibility.Hidden };
            var g = new Grid();
            g.Children.Add(new Border { Padding = new Thickness(7, 5, 7, 5), Child = sp });
            g.Children.Add(underline);

            var btn = new Border { CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, Child = g, Margin = new Thickness(0, 0, 2, 0), Tag = icon };
            btn.MouseEnter += (s, e) => { if (_activeTab != tabId) { btn.Background = Br("surfaceHi"); lbl.Foreground = Br("text"); icon.Stroke = Br("text"); } };
            btn.MouseLeave += (s, e) => { if (_activeTab != tabId) { btn.Background = Brushes.Transparent; lbl.Foreground = Br("muted"); icon.Stroke = Br("muted"); } };
            btn.MouseLeftButtonDown += (s, e) => { e.Handled = true; SwitchTab(tabId); };

            _tabBtns[tabId] = btn; _tabUnderlines[tabId] = underline; _tabLabels[tabId] = lbl;
            Grid.SetColumn(btn, col);
            navGrid.Children.Add(btn);
        }

        void SwitchTab(string tabId) {
            if (!_tabPanes.ContainsKey(tabId)) tabId = "bath";
            _activeTab = tabId;
            _cfg.activeTab = tabId;
            CloseDropdown();
            foreach (var kv in _tabPanes) kv.Value.Visibility = (kv.Key == tabId) ? Visibility.Visible : Visibility.Collapsed;
            UpdateTabVisuals();
            if (tabId == "macros") RefreshMacrosList();
            if (!_previewMode) _engine.SaveConfig();
        }

        void UpdateTabVisuals() {
            foreach (var kv in _tabBtns) {
                bool act = (kv.Key == _activeTab);
                kv.Value.Background = act ? Br("surface") : Brushes.Transparent;
                _tabLabels[kv.Key].Foreground = act ? Br("text") : Br("muted");
                _tabLabels[kv.Key].FontWeight = act ? FontWeights.SemiBold : FontWeights.Medium;
                var icon = kv.Value.Tag as System.Windows.Shapes.Path;
                if (icon != null) icon.Stroke = act ? Br("text") : Br("muted");
                _tabUnderlines[kv.Key].Visibility = act ? Visibility.Visible : Visibility.Hidden;
            }
        }

        // ==================== TAB 1: FARM ====================
        FrameworkElement BuildFarmPane() {
            var root = new StackPanel();

            var topBar = MakeRowDock(new Thickness(2, 0, 2, 7));
            var l1 = LocText("training_modules", 11, FontWeights.SemiBold, "sub");
            var l2 = LocText("farm_hint", 11, FontWeights.Normal, "muted");
            DockPanel.SetDock(l1, Dock.Left); DockPanel.SetDock(l2, Dock.Right);
            topBar.Children.Add(l1); topBar.Children.Add(l2);
            root.Children.Add(topBar);

            var cardBody = new StackPanel();

            // 1. Anti-AFK
            var afkBlock = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            var afkHead = MakeRowDock();
            var afkLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            afkLeft.Children.Add(LocText("anti_afk", 12, FontWeights.SemiBold, "text"));
            var kAfk = MakeKeycap("afk"); kAfk.Margin = new Thickness(8, 0, 6, 0); afkLeft.Children.Add(kAfk);
            afkLeft.Children.Add(MakeHelpTip("afk"));
            var afkRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _afkInlineMeta = new TextBlock { Text = "Safe RMB · 180s", FontSize = 12, Foreground = Br("muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _swAfk = MakeSwitch(false, on => { _engine.SetAfk(on); _cfgAfk.Visibility = on ? Visibility.Visible : Visibility.Collapsed; });
            afkRight.Children.Add(_afkInlineMeta); afkRight.Children.Add(_swAfk.Track);
            DockPanel.SetDock(afkLeft, Dock.Left); DockPanel.SetDock(afkRight, Dock.Right);
            afkHead.Children.Add(afkLeft); afkHead.Children.Add(afkRight);
            afkBlock.Children.Add(afkHead);

            var afkSub = MakeRowDock(new Thickness(0, 9, 0, 0));
            _segAfkMethod = MakeSegmented(new[] { "rmb", "wheel", "lmb" }, new[] { "safe_rmb", "wheel", "center_click" }, true, _cfg.afkMethod, v => {
                _cfg.afkMethod = v; SyncInlineMeta(); _engine.SaveConfig();
            });
            var afkSubR = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var afkSecField = MakeNumField(out _inAfkSec, _cfg.afkIntervalSec.ToString(), 34, "sec", true, txt => {
                int v; if (int.TryParse(txt.Trim(), out v)) { _cfg.afkIntervalSec = Math.Max(30, Math.Min(900, v)); _inAfkSec.Text = _cfg.afkIntervalSec.ToString(); SyncInlineMeta(); _engine.SaveConfig(); }
            });
            afkSecField.Margin = new Thickness(0, 0, 8, 0);
            afkSubR.Children.Add(afkSecField);
            afkSubR.Children.Add(MakeButton("test", true, "std", () => { string r = _engine.DoSmartAntiAfkNow(); ShowToast("Anti-AFK test: " + r); }, 26, 10, FontWeights.Medium));
            DockPanel.SetDock(_segAfkMethod.Root, Dock.Left); DockPanel.SetDock(afkSubR, Dock.Right);
            afkSub.Children.Add(_segAfkMethod.Root); afkSub.Children.Add(afkSubR);
            _cfgAfk = new Border { BorderBrush = Br("border"), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 9, 0, 0), Child = afkSub, Visibility = Visibility.Collapsed };
            afkBlock.Children.Add(_cfgAfk);
            cardBody.Children.Add(afkBlock);
            cardBody.Children.Add(MakeRowDivider());

            // 2. Auto-Clicker
            var clkBlock = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            var clkHead = MakeRowDock();
            var clkLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            clkLeft.Children.Add(LocText("auto_clicker", 12, FontWeights.SemiBold, "text"));
            var kClk = MakeKeycap("clicker"); kClk.Margin = new Thickness(8, 0, 6, 0); clkLeft.Children.Add(kClk);
            clkLeft.Children.Add(MakeHelpTip("clicker"));
            var clkRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _clkInlineMeta = new TextBlock { Text = "Left · 250 ms", FontSize = 12, Foreground = Br("muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _swClk = MakeSwitch(false, on => { _engine.SetClicker(on); _cfgClk.Visibility = on ? Visibility.Visible : Visibility.Collapsed; });
            clkRight.Children.Add(_clkInlineMeta); clkRight.Children.Add(_swClk.Track);
            DockPanel.SetDock(clkLeft, Dock.Left); DockPanel.SetDock(clkRight, Dock.Right);
            clkHead.Children.Add(clkLeft); clkHead.Children.Add(clkRight);
            clkBlock.Children.Add(clkHead);

            var clkSub = MakeRowDock(new Thickness(0, 9, 0, 0));
            _segClkBtn = MakeSegmented(new[] { "left", "right" }, new[] { "left_click", "right_click" }, true, _cfg.clickButton, v => {
                _cfg.clickButton = v; SyncInlineMeta(); _engine.SaveConfig();
            });
            var clkSubR = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var evLbl = LocText("every", 12, FontWeights.Normal, "muted"); evLbl.Margin = new Thickness(0, 0, 6, 0);
            clkSubR.Children.Add(evLbl);
            clkSubR.Children.Add(MakeNumField(out _inClkMs, _cfg.clickMs.ToString(), 40, "ms", true, txt => {
                int v; if (int.TryParse(txt.Trim(), out v)) { _cfg.clickMs = Math.Max(40, Math.Min(5000, v)); _inClkMs.Text = _cfg.clickMs.ToString(); SyncInlineMeta(); _engine.SaveConfig(); }
            }));
            DockPanel.SetDock(_segClkBtn.Root, Dock.Left); DockPanel.SetDock(clkSubR, Dock.Right);
            clkSub.Children.Add(_segClkBtn.Root); clkSub.Children.Add(clkSubR);
            _cfgClk = new Border { BorderBrush = Br("border"), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 9, 0, 0), Child = clkSub, Visibility = Visibility.Collapsed };
            clkBlock.Children.Add(_cfgClk);
            cardBody.Children.Add(clkBlock);
            cardBody.Children.Add(MakeRowDivider());

            // 3. Movement
            var mvBlock = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            var mvHead = MakeRowDock();
            var mvLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            mvLeft.Children.Add(LocText("movement", 12, FontWeights.SemiBold, "text"));
            var kWs = MakeKeycap("moveWS"); kWs.Margin = new Thickness(8, 0, 4, 0); mvLeft.Children.Add(kWs);
            var kAd = MakeKeycap("moveAD"); kAd.Margin = new Thickness(0, 0, 6, 0); mvLeft.Children.Add(kAd);
            mvLeft.Children.Add(MakeHelpTip("move"));
            _segMoveMode = MakeSegmented(new[] { "off", "ws", "ad" }, new[] { "Off", "W + Space", "A/D + Jump" }, false, "off", v => {
                int m = v == "ws" ? 1 : (v == "ad" ? 2 : 0);
                _engine.SetMoveMode(m, false);
                _cfgMoveAd.Visibility = (m == 2) ? Visibility.Visible : Visibility.Collapsed;
            });
            DockPanel.SetDock(mvLeft, Dock.Left); DockPanel.SetDock(_segMoveMode.Root, Dock.Right);
            mvHead.Children.Add(mvLeft); mvHead.Children.Add(_segMoveMode.Root);
            mvBlock.Children.Add(mvHead);

            var mvSub = MakeRowDock(new Thickness(0, 9, 0, 0));
            _chkMoveJump = MakeCheckbox("jump_every_step", _cfg.chkJump, on => { _cfg.chkJump = on; _engine.SaveConfig(); });
            var mvSubR = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var stLbl = LocText("step_time", 12, FontWeights.Normal, "muted"); stLbl.Margin = new Thickness(0, 0, 6, 0);
            mvSubR.Children.Add(stLbl);
            mvSubR.Children.Add(MakeNumField(out _inStepMs, _cfg.stepMs.ToString(), 34, "ms", true, txt => {
                int v; if (int.TryParse(txt.Trim(), out v)) { _cfg.stepMs = Math.Max(30, Math.Min(1000, v)); _inStepMs.Text = _cfg.stepMs.ToString(); _engine.SaveConfig(); }
            }));
            DockPanel.SetDock(_chkMoveJump.Root, Dock.Left); DockPanel.SetDock(mvSubR, Dock.Right);
            mvSub.Children.Add(_chkMoveJump.Root); mvSub.Children.Add(mvSubR);
            _cfgMoveAd = new Border { BorderBrush = Br("border"), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 9, 0, 0), Child = mvSub, Visibility = Visibility.Collapsed };
            mvBlock.Children.Add(_cfgMoveAd);
            cardBody.Children.Add(mvBlock);
            cardBody.Children.Add(MakeRowDivider());

            // 4. Auto-NPC
            var npcBlock = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            var npcHead = MakeRowDock();
            var npcLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            npcLeft.Children.Add(LocText("auto_npc", 12, FontWeights.SemiBold, "text"));
            var kNpc = MakeKeycap("npc"); kNpc.Margin = new Thickness(8, 0, 6, 0); npcLeft.Children.Add(kNpc);
            npcLeft.Children.Add(MakeHelpTip("npc"));
            var npcRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var hbl = LocText("health_bar_lock", 12, FontWeights.Normal, "muted"); hbl.Margin = new Thickness(0, 0, 10, 0);
            _swNpc = MakeSwitch(false, on => { _engine.SetNpc(on); _cfgNpc.Visibility = on ? Visibility.Visible : Visibility.Collapsed; });
            npcRight.Children.Add(hbl); npcRight.Children.Add(_swNpc.Track);
            DockPanel.SetDock(npcLeft, Dock.Left); DockPanel.SetDock(npcRight, Dock.Right);
            npcHead.Children.Add(npcLeft); npcHead.Children.Add(npcRight);
            npcBlock.Children.Add(npcHead);

            var npcSub = MakeRowDock(new Thickness(0, 9, 0, 0));
            var atkSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var atkLbl = LocText("attack_with", 12, FontWeights.Normal, "muted"); atkLbl.Margin = new Thickness(0, 0, 6, 0);
            atkSp.Children.Add(atkLbl);
            _btnSkillR = MakeButton("R", false, _cfg.useR ? "accent" : "std", () => { _cfg.useR = !_cfg.useR; SetBtnStyle(_btnSkillR, _cfg.useR ? "accent" : "std"); _engine.SaveConfig(); }, 24, 9, FontWeights.Bold);
            _btnSkillB = MakeButton("B", false, _cfg.useB ? "accent" : "std", () => { _cfg.useB = !_cfg.useB; SetBtnStyle(_btnSkillB, _cfg.useB ? "accent" : "std"); _engine.SaveConfig(); }, 24, 9, FontWeights.Bold);
            _btnSkillClk = MakeButton("click", true, _cfg.chkNpcClk ? "accent" : "std", () => { _cfg.chkNpcClk = !_cfg.chkNpcClk; SetBtnStyle(_btnSkillClk, _cfg.chkNpcClk ? "accent" : "std"); _engine.SaveConfig(); }, 24, 9, FontWeights.Bold);
            _btnSkillR.Margin = new Thickness(0, 0, 5, 0); _btnSkillB.Margin = new Thickness(0, 0, 5, 0);
            atkSp.Children.Add(_btnSkillR); atkSp.Children.Add(_btnSkillB); atkSp.Children.Add(_btnSkillClk);

            var npcNumR = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var accLbl = LocText("accuracy", 12, FontWeights.Normal, "muted"); accLbl.Margin = new Thickness(0, 0, 5, 0);
            npcNumR.Children.Add(accLbl);
            var accField = MakeNumField(out _inNpcAcc, _cfg.npcMinScore.ToString(), 28, "", false, txt => {
                int v; if (int.TryParse(txt.Trim(), out v)) { _cfg.npcMinScore = Math.Max(40, Math.Min(120, v)); _inNpcAcc.Text = _cfg.npcMinScore.ToString(); _engine.SaveConfig(); }
            });
            accField.Margin = new Thickness(0, 0, 8, 0);
            npcNumR.Children.Add(accField);
            var aimLbl = LocText("aim_y", 12, FontWeights.Normal, "muted"); aimLbl.Margin = new Thickness(0, 0, 5, 0);
            npcNumR.Children.Add(aimLbl);
            npcNumR.Children.Add(MakeNumField(out _inNpcAimY, _cfg.npcOffsetY.ToString(), 28, "px", false, txt => {
                int v; if (int.TryParse(txt.Trim(), out v)) { _cfg.npcOffsetY = Math.Max(-40, Math.Min(80, v)); _inNpcAimY.Text = _cfg.npcOffsetY.ToString(); _engine.SaveConfig(); }
            }));
            DockPanel.SetDock(atkSp, Dock.Left); DockPanel.SetDock(npcNumR, Dock.Right);
            npcSub.Children.Add(atkSp); npcSub.Children.Add(npcNumR);
            _cfgNpc = new Border { BorderBrush = Br("border"), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 9, 0, 0), Child = npcSub, Visibility = Visibility.Collapsed };
            npcBlock.Children.Add(_cfgNpc);
            cardBody.Children.Add(npcBlock);

            var modulesCard = MakeCard(cardBody);
            modulesCard.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(modulesCard);

            // Global Safety Strip
            var safetyGrid = MakeRowDock();
            var safSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _chkDead = MakeCheckbox("stop_died_kicked", _cfg.chkDead, on => { _cfg.chkDead = on; _engine.SaveConfig(); });
            _chkRetreat = MakeCheckbox("step_back_30", _cfg.chkHP, on => { _cfg.chkHP = on; _engine.SaveConfig(); });
            _chkRot = MakeCheckbox("switch_slots", _cfg.chkRot, on => { _cfg.chkRot = on; _engine.SaveConfig(); });
            _chkDead.Root.Margin = new Thickness(0, 0, 11, 0);
            _chkRetreat.Root.Margin = new Thickness(0, 0, 11, 0);
            safSp.Children.Add(_chkDead.Root); safSp.Children.Add(_chkRetreat.Root); safSp.Children.Add(_chkRot.Root);
            var tipSaf = MakeHelpTip("farm_safety");
            DockPanel.SetDock(safSp, Dock.Left); DockPanel.SetDock(tipSaf, Dock.Right);
            safetyGrid.Children.Add(safSp); safetyGrid.Children.Add(tipSaf);
            root.Children.Add(MakeCard(safetyGrid, new Thickness(10, 8, 10, 8)));

            return root;
        }

        // ==================== TAB 2: AUTO-BATH ====================
        FrameworkElement BuildBathPane() {
            var root = new StackPanel();

            // 1. Primary Control Card
            var topDock = MakeRowDock();
            var leftInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(LocText("smart_auto_bath", 12.5, FontWeights.Bold, "text"));
            var kBath = MakeKeycap("bath"); kBath.Margin = new Thickness(8, 0, 6, 0); titleRow.Children.Add(kBath);
            titleRow.Children.Add(MakeHelpTip("bath_main"));
            leftInfo.Children.Add(titleRow);
            _bathMeta = new TextBlock { Text = "Paused · 0 cycles done · Lowest HP 100.0%", FontSize = 12, Foreground = Br("sub"), Margin = new Thickness(0, 4, 0, 0) };
            leftInfo.Children.Add(_bathMeta);

            _btnBathToggleTxt = LocText("start_bath", 11.5, FontWeights.Bold, "priFg");
            _btnBathToggle = MakeButtonElement(_btnBathToggleTxt, "pri", () => _engine.ToggleBath(), 28, 13);
            DockPanel.SetDock(leftInfo, Dock.Left); DockPanel.SetDock(_btnBathToggle, Dock.Right);
            topDock.Children.Add(leftInfo); topDock.Children.Add(_btnBathToggle);
            var hdrCard = MakeCard(topDock, new Thickness(11, 9, 11, 9));
            hdrCard.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(hdrCard);

            // 2. Main Config Card
            var cfgStack = new StackPanel();

            // 2A: Enter & Exit Method
            var methBlock = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            var methHead = MakeRowDock(new Thickness(0, 0, 0, 7));
            var mhL = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            mhL.Children.Add(LocText("how_enter_exit", 12, FontWeights.SemiBold, "text"));
            var mTip = MakeHelpTip("bath_method"); mTip.Margin = new Thickness(6, 0, 0, 0); mhL.Children.Add(mTip);
            _segBathMethod = MakeSegmented(new[] { "macro", "preset" }, new[] { "custom_macro", "fly_preset" }, true, _cfg.bathMode, v => {
                _cfg.bathMode = v;
                _bathMacroBox.Visibility = (v == "macro") ? Visibility.Visible : Visibility.Collapsed;
                _bathPresetBox.Visibility = (v == "preset") ? Visibility.Visible : Visibility.Collapsed;
                _engine.SaveConfig();
            });
            DockPanel.SetDock(mhL, Dock.Left); DockPanel.SetDock(_segBathMethod.Root, Dock.Right);
            methHead.Children.Add(mhL); methHead.Children.Add(_segBathMethod.Root);
            methBlock.Children.Add(methHead);

            // Custom Macro Pickers
            var macPickers = new StackPanel();
            macPickers.Children.Add(BuildBathMacroRow("enter", out _ddEnterBtn, out _ddEnterLbl, () => OpenBathMacroDropdown(_ddEnterBtn, "enter"), () => StartBathRec("bath_enter"), () => { _engine.TestBathAction("enter"); ShowToast("Running Bath Enter once..."); }));
            var exitRow = BuildBathMacroRow("exit", out _ddExitBtn, out _ddExitLbl, () => OpenBathMacroDropdown(_ddExitBtn, "exit"), () => StartBathRec("bath_exit"), () => { _engine.TestBathAction("exit"); ShowToast("Running Bath Exit once..."); });
            exitRow.Margin = new Thickness(0, 7, 0, 0);
            macPickers.Children.Add(exitRow);
            _bathMacroBox = macPickers;
            methBlock.Children.Add(_bathMacroBox);

            // Fly Preset Hold Timings
            var preGrid = new UniformGrid { Columns = 2 };
            preGrid.Children.Add(BuildPresetHoldTile("Enter (Q + W)", out _inEnterHold, _cfg.bathEnterHoldMs, v => { _cfg.bathEnterHoldMs = v; _engine.SaveConfig(); }, new Thickness(0, 0, 5, 0)));
            preGrid.Children.Add(BuildPresetHoldTile("Exit (E + W)", out _inExitHold, _cfg.bathExitHoldMs, v => { _cfg.bathExitHoldMs = v; _engine.SaveConfig(); }, new Thickness(5, 0, 0, 0)));
            _bathPresetBox = preGrid;
            _bathPresetBox.Visibility = Visibility.Collapsed;
            methBlock.Children.Add(_bathPresetBox);

            // While Healing action row (always visible — default Dumbbell 6 + Max Weight, or Off, or any custom macro!)
            var healRow = BuildBathMacroRow("heal", out _ddHealBtn, out _ddHealLbl, () => OpenBathHealDropdown(_ddHealBtn), () => StartBathRec("bath_heal"), () => { _engine.TestHealAction(); ShowToast("Running Heal action once..."); }, "bath_heal");
            healRow.Margin = new Thickness(0, 7, 0, 0);
            methBlock.Children.Add(healRow);

            cfgStack.Children.Add(methBlock);
            cfgStack.Children.Add(MakeRowDivider());

            // 2B: HP Limits + Live Visual Bar + Needle
            var hpBlock = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            var hpHead = MakeRowDock(new Thickness(0, 0, 0, 6));
            var hpL = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            hpL.Children.Add(LocText("hp_limits", 12, FontWeights.SemiBold, "text"));
            var hTip = MakeHelpTip("bath_hp"); hTip.Margin = new Thickness(6, 0, 0, 0); hpL.Children.Add(hTip);
            var hpLeg = LocText("hp_legend", 11.5, FontWeights.Normal, "muted");
            DockPanel.SetDock(hpL, Dock.Left); DockPanel.SetDock(hpLeg, Dock.Right);
            hpHead.Children.Add(hpL); hpHead.Children.Add(hpLeg);
            hpBlock.Children.Add(hpHead);

            // 4-Zone visual bar + live white needle
            var barWrap = new Grid { Height = 18, Margin = new Thickness(0, 0, 0, 9) };
            var zonesGrid = new Grid();
            _colPanic = new ColumnDefinition { Width = new GridLength(25, GridUnitType.Star) };
            _colExit  = new ColumnDefinition { Width = new GridLength(20, GridUnitType.Star) };
            _colBath  = new ColumnDefinition { Width = new GridLength(51, GridUnitType.Star) };
            _colEnter = new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) };
            zonesGrid.ColumnDefinitions.Add(_colPanic); zonesGrid.ColumnDefinitions.Add(_colExit);
            zonesGrid.ColumnDefinitions.Add(_colBath);  zonesGrid.ColumnDefinitions.Add(_colEnter);
            var z1 = new Border { Background = new SolidColorBrush(Hex("#DC2626")) }; Grid.SetColumn(z1, 0);
            var z2 = new Border { Background = new SolidColorBrush(Hex("#DDA13B")) }; Grid.SetColumn(z2, 1);
            var z3 = new Border { Background = new SolidColorBrush(Hex("#2E313D")) }; Grid.SetColumn(z3, 2);
            var z4 = new Border { Background = new SolidColorBrush(Hex("#22C55E")) }; Grid.SetColumn(z4, 3);
            zonesGrid.Children.Add(z1); zonesGrid.Children.Add(z2); zonesGrid.Children.Add(z3); zonesGrid.Children.Add(z4);
            var barTrack = new Border {
                Height = 10, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(3),
                BorderBrush = Br("border"), BorderThickness = new Thickness(1), ClipToBounds = true, Child = zonesGrid
            };
            barWrap.Children.Add(barTrack);

            _hpNeedleCanvas = new Canvas { IsHitTestVisible = false };
            _hpNeedle = new Border { Width = 4, Height = 16, CornerRadius = new CornerRadius(2), Background = Br("text") };
            Canvas.SetTop(_hpNeedle, 1); Canvas.SetLeft(_hpNeedle, 442);
            _hpNeedleCanvas.Children.Add(_hpNeedle);
            barWrap.Children.Add(_hpNeedleCanvas);
            hpBlock.Children.Add(barWrap);

            // 4 Threshold Inputs
            var limGrid = new UniformGrid { Columns = 4 };
            limGrid.Children.Add(BuildLimitCell("panic", out _inPanic, ((int)_cfg.bathPanicHp).ToString(), "%", v => {
                double d; if (double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out d)) { _cfg.bathPanicHp = Math.Max(5, Math.Min(65, d)); UpdateHpZoneBar(); _engine.SaveConfig(); }
            }, new Thickness(0, 0, 4, 0)));
            limGrid.Children.Add(BuildLimitCell("exit", out _inExit, ((int)_cfg.bathExitHp).ToString(), "%", v => {
                double d; if (double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out d)) { _cfg.bathExitHp = Math.Max(_cfg.bathPanicHp + 5, Math.Min(88, d)); UpdateHpZoneBar(); _engine.SaveConfig(); }
            }, new Thickness(2, 0, 4, 0)));
            limGrid.Children.Add(BuildLimitCell("enter", out _inEnter, ((int)_cfg.bathEnterHp).ToString(), "%", v => {
                double d; if (double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out d)) { _cfg.bathEnterHp = Math.Max(_cfg.bathExitHp + 5, Math.Min(100, d)); UpdateHpZoneBar(); _engine.SaveConfig(); }
            }, new Thickness(2, 0, 4, 0)));
            limGrid.Children.Add(BuildLimitCell("cycles", out _inCycles, _cfg.bathMaxCycles == 0 ? "∞" : _cfg.bathMaxCycles.ToString(), "", v => {
                string t = (v ?? "").Trim();
                int n;
                if (t == "" || t == "∞" || t == "0") _cfg.bathMaxCycles = 0;
                else if (int.TryParse(Regex.Replace(t, "[^0-9]", ""), out n)) _cfg.bathMaxCycles = Math.Max(0, Math.Min(99999, n));
                _inCycles.Text = _cfg.bathMaxCycles == 0 ? "∞" : _cfg.bathMaxCycles.ToString();
                _engine.SaveConfig();
            }, new Thickness(2, 0, 0, 0)));
            hpBlock.Children.Add(limGrid);

            cfgStack.Children.Add(hpBlock);
            cfgStack.Children.Add(MakeRowDivider());

            // 2C: Safety Guards (2x2 Grid)
            var guardGrid = new UniformGrid { Columns = 2, Margin = new Thickness(10, 8, 10, 8) };
            _chkHealGuard = MakeCheckbox("heal_guard", _cfg.bathHealGuard, on => { _cfg.bathHealGuard = on; _engine.SaveConfig(); });
            _chkVerifyOut = MakeCheckbox("confirm_healing", _cfg.bathVerifyOut, on => { _cfg.bathVerifyOut = on; _engine.SaveConfig(); });
            _chkBathStopDead = MakeCheckbox("stop_if_died", _cfg.bathStopDead, on => { _cfg.bathStopDead = on; _engine.SaveConfig(); });
            _chkBgMode = MakeCheckbox("work_bg", _cfg.bgMode, on => { _cfg.bgMode = on; _engine.SaveConfig(); });

            guardGrid.Children.Add(WrapCheckWithTip(_chkHealGuard, "bath_guard", new Thickness(0, 0, 10, 6)));
            guardGrid.Children.Add(WrapCheckWithTip(_chkVerifyOut, "bath_verify", new Thickness(5, 0, 0, 6)));
            guardGrid.Children.Add(WrapCheckWithTip(_chkBathStopDead, null, new Thickness(0, 0, 10, 0)));
            guardGrid.Children.Add(WrapCheckWithTip(_chkBgMode, "bg_mode", new Thickness(5, 0, 0, 0)));
            cfgStack.Children.Add(guardGrid);

            var cfgCard = MakeCard(cfgStack);
            cfgCard.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(cfgCard);

            // 3. Live Log Strip
            _bathLogTxt = new TextBlock { Text = "Ready — pick or record Enter and Exit actions", FontSize = 11, Foreground = Br("muted"), TextTrimming = TextTrimming.CharacterEllipsis };
            root.Children.Add(MakeCard(_bathLogTxt, new Thickness(10, 6, 10, 6)));

            UpdateHpZoneBar();
            return root;
        }

        DockPanel WrapCheckWithTip(CustomCheckbox chk, string tipKey, Thickness margin) {
            var d = MakeRowDock(margin);
            DockPanel.SetDock(chk.Root, Dock.Left);
            d.Children.Add(chk.Root);
            if (!string.IsNullOrEmpty(tipKey)) {
                var tip = MakeHelpTip(tipKey);
                DockPanel.SetDock(tip, Dock.Right);
                d.Children.Add(tip);
            }
            return d;
        }

        Grid BuildBathMacroRow(string locKey, out Border ddBtn, out TextBlock ddLbl, Action onPick, Action onRec, Action onTest, string tipKey = null) {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            if (string.IsNullOrEmpty(tipKey)) {
                var lbl = LocText(locKey, 12, FontWeights.Medium, "muted");
                g.Children.Add(lbl);
            } else {
                var lsp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                lsp.Children.Add(LocText(locKey, 12, FontWeights.Medium, "muted"));
                var ht = MakeHelpTip(tipKey); ht.Margin = new Thickness(4, 0, 0, 0); lsp.Children.Add(ht);
                g.Children.Add(lsp);
            }

            var ddDock = new DockPanel();
            ddLbl = new TextBlock { Text = "Fly Preset (Q+W)", FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Br("text"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var chev = new System.Windows.Shapes.Path {
                Data = Geometry.Parse("M 2,4 L 6,8 L 10,4"), Stroke = Br("muted"), StrokeThickness = 1.6,
                Width = 10, Height = 10, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0)
            };
            DockPanel.SetDock(chev, Dock.Right);
            ddDock.Children.Add(chev); ddDock.Children.Add(ddLbl);
            ddBtn = MakeButtonElement(ddDock, "std", onPick, 28, 10);
            ddBtn.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(ddBtn, 1); g.Children.Add(ddBtn);

            var recBtn = MakeButton("rec", true, "std", onRec, 28, 10, FontWeights.Medium);
            recBtn.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(recBtn, 2); g.Children.Add(recBtn);

            var tstBtn = MakeButton("test", true, "std", onTest, 28, 10, FontWeights.Medium);
            Grid.SetColumn(tstBtn, 3); g.Children.Add(tstBtn);
            return g;
        }

        Border BuildPresetHoldTile(string label, out TextBox box, int val, Action<int> onSave, Thickness margin) {
            var d = MakeRowDock();
            var l = new TextBlock { Text = label, FontSize = 12, Foreground = Br("sub"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(l, Dock.Left); d.Children.Add(l);
            var nf = MakeNumField(out box, val.ToString(), 40, "ms", true, txt => {
                int v; if (int.TryParse(txt.Trim(), out v)) { v = Math.Max(50, Math.Min(5000, v)); onSave(v); }
            });
            nf.Background = Br("surface");
            DockPanel.SetDock(nf, Dock.Right);
            d.Children.Add(nf);
            return new Border { Background = Br("well"), BorderBrush = Br("border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 8, 6), Margin = margin, Child = d };
        }

        Border BuildLimitCell(string locKey, out TextBox box, string val, string suffix, Action<string> onSave, Thickness margin) {
            var d = MakeRowDock();
            var lbl = LocText(locKey, 11.5, FontWeights.Normal, "muted");
            DockPanel.SetDock(lbl, Dock.Left); d.Children.Add(lbl);

            var rSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var tb = new TextBox {
                Text = val, Width = 28, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = Br("text"), CaretBrush = Br("accent"), FontSize = 12, FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0)
            };
            box = tb;
            rSp.Children.Add(tb);
            if (!string.IsNullOrEmpty(suffix)) rSp.Children.Add(new TextBlock { Text = suffix, FontSize = 11.5, Foreground = Br("muted"), Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            DockPanel.SetDock(rSp, Dock.Right); d.Children.Add(rSp);

            var cell = new Border { Background = Br("well"), BorderBrush = Br("border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Height = 28, Padding = new Thickness(8, 0, 8, 0), Margin = margin, Child = d };
            tb.PreviewMouseDown += (s, e) => BeginTextEdit();
            tb.GotKeyboardFocus += (s, e) => { BeginTextEdit(); cell.BorderBrush = Br("accentBd"); tb.SelectAll(); };
            tb.LostKeyboardFocus += (s, e) => { cell.BorderBrush = Br("border"); onSave(tb.Text); EndTextEdit(); };
            tb.KeyDown += (s, e) => { if (e.Key == Key.Enter || e.Key == Key.Escape) { if (e.Key == Key.Enter) onSave(tb.Text); Keyboard.ClearFocus(); EndTextEdit(); e.Handled = true; } };
            return cell;
        }

        void UpdateHpZoneBar() {
            double p = Math.Max(5, Math.Min(60, _cfg.bathPanicHp));
            double ex = Math.Max(p + 5, Math.Min(88, _cfg.bathExitHp));
            double en = Math.Max(ex + 5, Math.Min(100, _cfg.bathEnterHp));
            if (_colPanic != null) {
                _colPanic.Width = new GridLength(p, GridUnitType.Star);
                _colExit.Width  = new GridLength(ex - p, GridUnitType.Star);
                _colBath.Width  = new GridLength(en - ex, GridUnitType.Star);
                _colEnter.Width = new GridLength(Math.Max(1, 100 - en), GridUnitType.Star);
            }
        }

        // ==================== TAB 3: MACROS ====================
        FrameworkElement BuildMacrosPane() {
            var root = new StackPanel();

            // Action Bar
            var actDock = MakeRowDock();
            var actL = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var recInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            recInner.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(2), Background = Br("danger"), Margin = new Thickness(0, 0, 6, 0) });
            _lblRec = LocText("record", 12, FontWeights.SemiBold, "danger");
            recInner.Children.Add(_lblRec);
            _btnRec = MakeButtonElement(recInner, "danger", ToggleRecordFromUi, 28, 10);
            _btnRec.Margin = new Thickness(0, 0, 6, 0);
            actL.Children.Add(_btnRec);

            var kRec = MakeKeycap("rec"); kRec.Margin = new Thickness(0, 0, 6, 0); actL.Children.Add(kRec);

            _lblPlay = LocText("play", 11.5, FontWeights.Bold, "priFg");
            _btnPlay = MakeButtonElement(_lblPlay, "pri", TogglePlaySelectedMacro, 28, 12);
            _btnPlay.Margin = new Thickness(0, 0, 6, 0);
            actL.Children.Add(_btnPlay);
            actL.Children.Add(MakeHelpTip("macro_main"));

            var openBtn = MakeButton("open_folder", true, "std", () => {
                try { Process.Start("explorer.exe", _engine.MacrosDir); } catch { }
            }, 28, 10, FontWeights.Medium);
            DockPanel.SetDock(actL, Dock.Left); DockPanel.SetDock(openBtn, Dock.Right);
            actDock.Children.Add(actL); actDock.Children.Add(openBtn);
            var actCard = MakeCard(actDock, new Thickness(8));
            actCard.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(actCard);

            // Library Card
            var libStack = new StackPanel();
            _macListPanel = new StackPanel();
            var scroll = new ScrollViewer {
                MaxHeight = 132, MinHeight = 104,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _macListPanel
            };
            // Sleek custom 6px dark/theme scrollbar (zero native Windows white scrollbar!)
            try {
                string xaml = "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ScrollBar'>"
                    + "<Setter Property='Width' Value='6'/><Setter Property='MinWidth' Value='6'/><Setter Property='Background' Value='Transparent'/>"
                    + "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>"
                    + "<Track Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb>"
                    + "<Thumb.Template><ControlTemplate TargetType='Thumb'><Border Background='#3B3E4C' CornerRadius='3' Margin='1,2,1,2'/></ControlTemplate></Thumb.Template>"
                    + "</Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter></Style>";
                var sbStyle = (Style)System.Windows.Markup.XamlReader.Parse(xaml);
                scroll.Resources.Add(typeof(ScrollBar), sbStyle);
            } catch { }
            libStack.Children.Add(scroll);

            // Macro bottom action bar
            var macBarDock = MakeRowDock();
            _macSelLbl = new TextBlock { Text = "—", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Br("text"), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 190, TextTrimming = TextTrimming.CharacterEllipsis };
            DockPanel.SetDock(_macSelLbl, Dock.Left);
            macBarDock.Children.Add(_macSelLbl);

            _macBarStd = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ufbSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            ufbSp.Children.Add(LocText("use_for_bath", 11.5, FontWeights.Medium, "text"));
            ufbSp.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M 2,4 L 5,7 L 8,4"), Stroke = Br("muted"), StrokeThickness = 1.5, Width = 9, Height = 9, Stretch = Stretch.Uniform, Margin = new Thickness(5, 0, 0, 0) });
            Border ufbBtn = null;
            ufbBtn = MakeButtonElement(ufbSp, "std", () => OpenAssignBathDropdown(ufbBtn), 24, 9);
            ufbBtn.Margin = new Thickness(0, 0, 6, 0);
            var renBtn = MakeButton("rename", true, "std", StartInlineMacroRename, 24, 9, FontWeights.Medium);
            renBtn.Margin = new Thickness(0, 0, 6, 0);
            var delBtn = MakeButton("delete", true, "danger", () => SetDeleteConfirmVisible(true), 24, 9, FontWeights.Medium);
            _macBarStd.Children.Add(ufbBtn); _macBarStd.Children.Add(renBtn); _macBarStd.Children.Add(delBtn);

            _macBarDel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed };
            var dq = LocText("delete_macro_q", 11.5, FontWeights.Medium, "danger"); dq.Margin = new Thickness(0, 0, 8, 0);
            var yesBtn = MakeButton("yes", true, "danger", DeleteSelectedMacro, 24, 10, FontWeights.SemiBold); yesBtn.Margin = new Thickness(0, 0, 6, 0);
            var canBtn = MakeButton("cancel", true, "std", () => SetDeleteConfirmVisible(false), 24, 10, FontWeights.Normal);
            _macBarDel.Children.Add(dq); _macBarDel.Children.Add(yesBtn); _macBarDel.Children.Add(canBtn);

            var rightBars = new Grid { HorizontalAlignment = HorizontalAlignment.Right };
            rightBars.Children.Add(_macBarStd); rightBars.Children.Add(_macBarDel);
            DockPanel.SetDock(rightBars, Dock.Right);
            macBarDock.Children.Add(rightBars);

            libStack.Children.Add(new Border {
                Background = Br("bar"), BorderBrush = Br("border"), BorderThickness = new Thickness(0, 1, 0, 0),
                CornerRadius = new CornerRadius(0, 0, 7, 7), Padding = new Thickness(12, 7, 12, 7), Child = macBarDock
            });
            var libCard = MakeCard(libStack);
            libCard.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(libCard);

            // Playback Options Card
            var playStack = new StackPanel();
            var playRow1 = MakeRowDock(new Thickness(10, 8, 10, 8));

            var lpSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var repLbl = LocText("repeat", 12, FontWeights.Normal, "muted"); repLbl.Margin = new Thickness(0, 0, 8, 0);
            lpSp.Children.Add(repLbl);
            var lpField = MakeNumField(out _inLoops, _cfg.macLoops == 0 ? "∞" : _cfg.macLoops.ToString(), 38, "", false, txt => {
                string t = (txt ?? "").Trim();
                int n;
                if (t == "" || t == "∞" || t == "0") SetMacroLoops(0);
                else if (int.TryParse(Regex.Replace(t, "[^0-9]", ""), out n)) SetMacroLoops(n);
            }, true);
            lpField.Margin = new Thickness(0, 0, 6, 0);
            lpSp.Children.Add(lpField);

            int[] presets = new[] { 1, 10, 50, 0 };
            string[] pLabels = new[] { "1", "10", "50", "∞" };
            for (int i = 0; i < presets.Length; i++) {
                int pv = presets[i];
                var pb = MakeButton(pLabels[i], false, "std", () => SetMacroLoops(pv), 26, 8, FontWeights.SemiBold);
                pb.Tag = pv; // temporarily store preset value via Uid
                pb.Uid = pv.ToString();
                pb.Margin = new Thickness(0, 0, 4, 0);
                _loopPresetBtns.Add(pb);
                lpSp.Children.Add(pb);
            }
            DockPanel.SetDock(lpSp, Dock.Left); playRow1.Children.Add(lpSp);

            var spdSp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var spdLbl = LocText("speed", 12, FontWeights.Normal, "muted"); spdLbl.Margin = new Thickness(0, 0, 8, 0);
            spdSp.Children.Add(spdLbl);
            _inSpeed = null;
            spdSp.Children.Add(MakeNumField(out _inSpeed, _cfg.macSpeed.ToString("0.0", CultureInfo.InvariantCulture), 32, "x", false, txt => {
                double d;
                if (double.TryParse((txt ?? "").Replace(",", "."), NumberStyles.Any, CultureInfo.InvariantCulture, out d)) {
                    _cfg.macSpeed = Math.Max(0.2, Math.Min(4.0, Math.Round(d, 1)));
                    MacroEngine.LiveSpeed = _cfg.macSpeed;
                    _inSpeed.Text = _cfg.macSpeed.ToString("0.0", CultureInfo.InvariantCulture);
                    _engine.SaveConfig();
                }
            }));
            DockPanel.SetDock(spdSp, Dock.Right); playRow1.Children.Add(spdSp);
            playStack.Children.Add(playRow1);
            playStack.Children.Add(MakeRowDivider());

            var playRow2 = new UniformGrid { Columns = 3, Margin = new Thickness(10, 7, 10, 8) };
            _chkTrimStart = MakeCheckbox("skip_start_wait", _cfg.macTrimStart, on => { _cfg.macTrimStart = on; _engine.SaveConfig(); });
            _chkKeepEndWait = MakeCheckbox("keep_end_wait", _cfg.macKeepEndWait, on => { _cfg.macKeepEndWait = on; _engine.SaveConfig(); });
            _chkKeysOnly = MakeCheckbox("keyboard_only", _cfg.macKeysOnly, on => { _cfg.macKeysOnly = on; MacroEngine.LiveKeysOnly = on; _engine.SaveConfig(); });
            playRow2.Children.Add(_chkTrimStart.Root);
            playRow2.Children.Add(_chkKeepEndWait.Root);
            playRow2.Children.Add(_chkKeysOnly.Root);
            playStack.Children.Add(playRow2);

            root.Children.Add(MakeCard(playStack));
            UpdateLoopPresetVisuals();
            return root;
        }

        void SetMacroLoops(int loops) {
            _cfg.macLoops = Math.Max(0, Math.Min(99999, loops));
            MacroEngine.LiveLoops = _cfg.macLoops;
            _inLoops.Text = _cfg.macLoops == 0 ? "∞" : _cfg.macLoops.ToString();
            UpdateLoopPresetVisuals();
            _engine.SaveConfig();
        }

        void UpdateLoopPresetVisuals() {
            foreach (var b in _loopPresetBtns) {
                int pv; int.TryParse(b.Uid, out pv);
                SetBtnStyle(b, pv == _cfg.macLoops ? "pri" : "std");
            }
        }

        // ==================== TAB 4: KEYS & TOOLS ====================
        FrameworkElement BuildKeysPane() {
            var root = new StackPanel();

            // 1. Keybindings Card
            var kbStack = new StackPanel();
            var kbHead = MakeRowDock(new Thickness(0, 0, 0, 10));
            var kbL = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            kbL.Children.Add(LocText("hotkeys_title", 12, FontWeights.Bold, "text"));
            var kTip = MakeHelpTip("keybinds"); kTip.Margin = new Thickness(6, 0, 0, 0); kbL.Children.Add(kTip);
            var resetBtn = MakeButton("reset_defaults", true, "std", () => {
                _cfg.ResetBinds();
                _rebindTarget = null;
                _engine.SuppressHotkeys = false;
                _engine.RebuildParsedBinds();
                SyncKeycapLabels();
                _engine.SaveConfig();
                ShowToast("Hotkeys reset to defaults");
            }, 24, 10, FontWeights.Medium);
            DockPanel.SetDock(kbL, Dock.Left); DockPanel.SetDock(resetBtn, Dock.Right);
            kbHead.Children.Add(kbL); kbHead.Children.Add(resetBtn);
            kbStack.Children.Add(kbHead);

            var kbGrid = new UniformGrid { Columns = 2 };
            string[,] rows = {
                {"kb_bath", "bath"}, {"kb_stop", "stop"},
                {"kb_rec", "rec"}, {"kb_afk", "afk"},
                {"kb_clicker", "clicker"}, {"kb_npc", "npc"},
                {"kb_respawn", "respawn"}, {"kb_toggleUi", "toggleUi"}
            };
            for (int i = 0; i < rows.GetLength(0); i++) {
                var d = MakeRowDock(new Thickness(i % 2 == 1 ? 10 : 0, 0, i % 2 == 0 ? 10 : 0, i < 6 ? 8 : 0));
                var lbl = LocText(rows[i, 0], 12, FontWeights.Normal, "sub");
                var cap = MakeKeycap(rows[i, 1]);
                DockPanel.SetDock(lbl, Dock.Left); DockPanel.SetDock(cap, Dock.Right);
                d.Children.Add(lbl); d.Children.Add(cap);
                kbGrid.Children.Add(d);
            }
            kbStack.Children.Add(kbGrid);
            var kbCard = MakeCard(kbStack, new Thickness(10));
            kbCard.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(kbCard);

            // 2. Graphics 1..10 Card
            var gfxStack = new StackPanel();
            var gfxHead = MakeRowDock(new Thickness(0, 0, 0, 7));
            var gfxL = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            gfxL.Children.Add(LocText("gfx_title", 12, FontWeights.SemiBold, "text"));
            var gTip = MakeHelpTip("gfx"); gTip.Margin = new Thickness(6, 0, 0, 0); gfxL.Children.Add(gTip);
            _lblGfx = new TextBlock { Text = "10 / 10", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Br("accent") };
            DockPanel.SetDock(gfxL, Dock.Left); DockPanel.SetDock(_lblGfx, Dock.Right);
            gfxHead.Children.Add(gfxL); gfxHead.Children.Add(_lblGfx);
            gfxStack.Children.Add(gfxHead);

            _gfxBar = new UniformGrid { Columns = 10 };
            for (int lv = 1; lv <= 10; lv++) {
                int level = lv;
                var b = MakeButton(level.ToString(), false, "std", () => {
                    _engine.SetGraphicsLevel(level, false);
                    UpdateGfxVisuals(level);
                    ShowToast(string.Format("Graphics Quality → {0}/10", level));
                }, 28, 0, FontWeights.SemiBold);
                b.Uid = level.ToString();
                b.Margin = new Thickness(lv > 1 ? 4 : 0, 0, 0, 0);
                _gfxBar.Children.Add(b);
            }
            gfxStack.Children.Add(_gfxBar);
            var gfxCard = MakeCard(gfxStack, new Thickness(10));
            gfxCard.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(gfxCard);

            // 3. Theme, Language & Optional Telegram Card
            var prefStack = new StackPanel();
            var row1 = MakeRowDock(new Thickness(10, 8, 10, 8));
            var r1L = LocText("theme_lang", 12, FontWeights.Normal, "sub");
            DockPanel.SetDock(r1L, Dock.Left); row1.Children.Add(r1L);
            var r1Controls = new StackPanel { Orientation = Orientation.Horizontal };
            _segTheme = MakeSegmented(new[] { "dark", "light" }, new[] { "dark", "light" }, true, _cfg.theme, v => { ApplyTheme(v == "dark"); _engine.SaveConfig(); });
            _segTheme.Root.Margin = new Thickness(0, 0, 8, 0);
            _segLang = MakeSegmented(new[] { "en", "ru" }, new[] { "EN", "RU" }, false, _cfg.lang, v => { _cfg.lang = v; ApplyLanguage(); _engine.SaveConfig(); });
            r1Controls.Children.Add(_segTheme.Root); r1Controls.Children.Add(_segLang.Root);
            DockPanel.SetDock(r1Controls, Dock.Right); row1.Children.Add(r1Controls);
            prefStack.Children.Add(row1);
            prefStack.Children.Add(MakeRowDivider());

            var tgWrap = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            var tgHead = MakeRowDock();
            var tgL = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            tgL.Children.Add(LocText("tg_title", 12, FontWeights.Medium, "text"));
            var tgTip = MakeHelpTip("telegram"); tgTip.Margin = new Thickness(6, 0, 0, 0); tgL.Children.Add(tgTip);
            _swTg = MakeSwitch(_cfg.telegramOn, on => {
                _cfg.telegramOn = on;
                _tgBox.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                if (on && _engine.HasTelegramToken()) _engine.StartTelegramBot();
                else if (!on) _engine.StopTelegramBot();
                _engine.SaveConfig();
            });
            DockPanel.SetDock(tgL, Dock.Left); DockPanel.SetDock(_swTg.Track, Dock.Right);
            tgHead.Children.Add(tgL); tgHead.Children.Add(_swTg.Track);
            tgWrap.Children.Add(tgHead);

            var tgInputDock = new DockPanel { Margin = new Thickness(0, 9, 0, 0) };
            var saveTgBtn = MakeButton("save", true, "pri", () => {
                string tok = _inTgToken.Password.Trim();
                if (tok.Length < 15 || !tok.Contains(":")) { ShowToast("Paste a valid @BotFather token (id:secret)"); return; }
                _engine.SaveTelegramToken(tok);
                _cfg.telegramOn = true;
                _engine.SaveConfig();
                bool started = _engine.StartTelegramBot();
                ShowToast(started ? "Telegram bot saved & started locally" : "Token saved locally (start Python to run bot)");
            }, 28, 12, FontWeights.Bold);
            DockPanel.SetDock(saveTgBtn, Dock.Right);
            tgInputDock.Children.Add(saveTgBtn);

            _inTgToken = new PasswordBox {
                Height = 28, Background = Br("well"), BorderBrush = Br("border"), BorderThickness = new Thickness(1),
                Foreground = Br("text"), CaretBrush = Br("accent"), FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 8, 0)
            };
            _inTgToken.PreviewMouseDown += (s, e) => BeginTextEdit();
            _inTgToken.GotKeyboardFocus += (s, e) => { BeginTextEdit(); _inTgToken.BorderBrush = Br("accentBd"); };
            _inTgToken.LostKeyboardFocus += (s, e) => { _inTgToken.BorderBrush = Br("border"); EndTextEdit(); };
            tgInputDock.Children.Add(_inTgToken);
            _tgBox = new Border { Child = tgInputDock, Visibility = _cfg.telegramOn ? Visibility.Visible : Visibility.Collapsed };
            tgWrap.Children.Add(_tgBox);
            prefStack.Children.Add(tgWrap);

            root.Children.Add(MakeCard(prefStack));
            return root;
        }

        // ==================== TAB 5: SUPPORT & BUG REPORTS ====================
        FrameworkElement BuildSupportPane() {
            var root = new StackPanel();

            // 1. Quick Health Check Card
            var hcStack = new StackPanel();
            var hcHdr = MakeRowDock();
            var hcL = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            hcL.Children.Add(LocText("health_check", 12, FontWeights.Bold, "text"));
            var hcTip = MakeHelpTip("diag"); hcTip.Margin = new Thickness(6, 0, 0, 0); hcL.Children.Add(hcTip);
            var runChkBtn = MakeButton("run_check", true, "std", () => RunHealthCheckUi(true), 24, 10, FontWeights.Medium);
            DockPanel.SetDock(hcL, Dock.Left); DockPanel.SetDock(runChkBtn, Dock.Right);
            hcHdr.Children.Add(hcL); hcHdr.Children.Add(runChkBtn);
            hcStack.Children.Add(new Border {
                Background = Br("bar"), BorderBrush = Br("border"), BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(7, 7, 0, 0), Padding = new Thickness(12, 8, 12, 8), Child = hcHdr
            });

            var hcGrid = new UniformGrid { Columns = 4, Margin = new Thickness(10, 8, 10, 8) };
            hcGrid.Children.Add(BuildHealthTile("hc_roblox", out _hcRobloxVal, "Found", "ok", new Thickness(0, 0, 5, 0)));
            hcGrid.Children.Add(BuildHealthTile("hc_hp", out _hcHpVal, "Working", "ok", new Thickness(1, 0, 5, 0)));
            hcGrid.Children.Add(BuildHealthTile("hc_scale", out _hcScaleVal, "100% OK", "text", new Thickness(1, 0, 5, 0)));
            hcGrid.Children.Add(BuildHealthTile("hc_controls", out _hcCtrlVal, "Ready", "ok", new Thickness(1, 0, 0, 0)));
            hcStack.Children.Add(hcGrid);

            var hcCard = MakeCard(hcStack);
            hcCard.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(hcCard);

            // 2. Bug Report Card
            var bugStack = new StackPanel();
            var bugHdr = MakeRowDock(new Thickness(0, 0, 0, 6));
            var bugT = LocText("bug_title", 11.5, FontWeights.Bold, "text");
            DockPanel.SetDock(bugT, Dock.Left); bugHdr.Children.Add(bugT);
            var osLbl = LocText("open_source", 11, FontWeights.Medium, "accent");
            DockPanel.SetDock(osLbl, Dock.Right);
            bugHdr.Children.Add(osLbl);
            bugStack.Children.Add(bugHdr);

            var bugDesc = LocText("bug_desc", 11.5, FontWeights.Normal, "sub");
            bugDesc.TextWrapping = TextWrapping.Wrap;
            bugDesc.LineHeight = 16.5;
            bugDesc.Margin = new Thickness(0, 0, 0, 8);
            bugStack.Children.Add(bugDesc);

            var rowMainBtns = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 6) };
            var ghBtn = MakeButton("report_github", true, "pri", () => OpenExternalUrl(_engine.Links.issuesUrl), 28, 10, FontWeights.Bold);
            ghBtn.Margin = new Thickness(0, 0, 4, 0);
            var cpBtn = MakeButton("copy_debug", true, "std", () => {
                try {
                    string rep = _engine.BuildSafeDiagnosticsReport(_lastHealthCheck);
                    Clipboard.SetText(rep);
                    ShowToast("Safe debug info copied to clipboard!");
                } catch { ShowToast("Could not access clipboard"); }
            }, 28, 10, FontWeights.SemiBold);
            cpBtn.Margin = new Thickness(4, 0, 0, 0);
            rowMainBtns.Children.Add(ghBtn); rowMainBtns.Children.Add(cpBtn);
            bugStack.Children.Add(rowMainBtns);

            var rowLinks = new UniformGrid { Columns = 3 };
            var ytBtn = MakeButton("youtube", true, "std", () => OpenExternalUrl(_engine.Links.youtubeUrl), 25, 6, FontWeights.Medium); ytBtn.Margin = new Thickness(0, 0, 4, 0);
            var cmBtn = MakeButton("community", true, "std", () => OpenExternalUrl(_engine.Links.communityUrl), 25, 6, FontWeights.Medium); cmBtn.Margin = new Thickness(2, 0, 4, 0);
            var upBtn = MakeButton("updates", true, "std", () => OpenExternalUrl(_engine.Links.releasesUrl), 25, 6, FontWeights.Medium); upBtn.Margin = new Thickness(4, 0, 0, 0);
            rowLinks.Children.Add(ytBtn); rowLinks.Children.Add(cmBtn); rowLinks.Children.Add(upBtn);
            bugStack.Children.Add(rowLinks);

            var bugCard = MakeCard(bugStack, new Thickness(11, 9, 11, 9));
            bugCard.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(bugCard);

            // 3. Quick Game Tips Card
            var tipsStack = new StackPanel();
            var tHead = LocText("tips_title", 11.5, FontWeights.SemiBold, "sub"); tHead.Margin = new Thickness(0, 0, 0, 4);
            tipsStack.Children.Add(tHead);
            string[] tKeys = { "tip_1", "tip_2", "tip_3" };
            for (int i = 0; i < tKeys.Length; i++) {
                var tl = LocText(tKeys[i], 11, FontWeights.Normal, "muted");
                tl.TextWrapping = TextWrapping.Wrap;
                tl.Margin = new Thickness(0, 1.5, 0, 0);
                tipsStack.Children.Add(tl);
            }
            root.Children.Add(MakeCard(tipsStack, new Thickness(10, 8, 10, 8)));

            return root;
        }

        Border BuildHealthTile(string locKey, out TextBlock valTxt, string initVal, string valColorKey, Thickness margin) {
            var sp = new StackPanel();
            sp.Children.Add(LocText(locKey, 11.5, FontWeights.Normal, "muted"));
            valTxt = new TextBlock { Text = initVal, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Br(valColorKey), Margin = new Thickness(0, 3, 0, 0) };
            sp.Children.Add(valTxt);
            return new Border { Background = Br("well"), BorderBrush = Br("border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 7), Margin = margin, Child = sp };
        }

        void RunHealthCheckUi(bool showToast) {
            var hc = VisionEngine.RunHealthCheck();
            _lastHealthCheck = hc;
            _hcRobloxVal.Text = hc.RobloxFound ? (hc.RobloxMinimized ? Tr("minimized") : Tr("found")) : Tr("not_found");
            _hcRobloxVal.Foreground = hc.RobloxFound && !hc.RobloxMinimized ? Br("ok") : Br("accent");

            _hcHpVal.Text = hc.HpBarWorking ? Tr("working") : Tr("waiting");
            _hcHpVal.Foreground = hc.HpBarWorking ? Br("ok") : Br("muted");

            _hcScaleVal.Text = string.Format("{0:0}% OK", hc.Scale * 100.0);
            _hcScaleVal.Foreground = hc.ScaleOk ? Br("text") : Br("accent");

            _hcCtrlVal.Text = Tr("ready");
            _hcCtrlVal.Foreground = Br("ok");

            if (showToast) ShowToast("Health Check: " + hc.Summary);
        }

        void OpenExternalUrl(string url) {
            if (string.IsNullOrWhiteSpace(url)) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { ShowToast("Could not open link"); }
        }

        // ==================== POPUPS: HOVER ? TOOLTIP, DROPDOWN & TOAST ====================
        void BuildHoverTooltipPopup() {
            var tipStack = new StackPanel();
            var head = MakeRowDock(new Thickness(0, 0, 0, 5));
            _tipTitle = new TextBlock { FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
            _tipKey = new TextBlock { FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(Hex("#DDA13B")), VerticalAlignment = VerticalAlignment.Center };
            var keyPill = new Border { Background = new SolidColorBrush(Hex("#262932")), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2), Child = _tipKey };
            DockPanel.SetDock(_tipTitle, Dock.Left); DockPanel.SetDock(keyPill, Dock.Right);
            head.Children.Add(_tipTitle); head.Children.Add(keyPill);
            tipStack.Children.Add(head);

            _tipBody = new TextBlock { FontSize = 11.5, Foreground = new SolidColorBrush(Hex("#B4B8C4")), TextWrapping = TextWrapping.Wrap, LineHeight = 16.5 };
            tipStack.Children.Add(_tipBody);

            var topAccent = new Border { Height = 2, Background = new SolidColorBrush(Hex("#DDA13B")), CornerRadius = new CornerRadius(7, 7, 0, 0) };
            var outerStack = new StackPanel();
            outerStack.Children.Add(topAccent);
            outerStack.Children.Add(new Border { Padding = new Thickness(12, 9, 12, 10), Child = tipStack });

            var tipCard = new Border {
                Width = 280, Background = new SolidColorBrush(Hex("#17181E")),
                BorderBrush = new SolidColorBrush(Hex("#3B3E4C")), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Child = outerStack
            };
            _tipPopup = new Popup { AllowsTransparency = true, StaysOpen = true, Placement = PlacementMode.Bottom, VerticalOffset = 6, HorizontalOffset = -18, Child = tipCard };
        }

        void ShowHoverTip(UIElement target, string tipId) {
            var d = Strings.Tip(_cfg.lang, tipId);
            if (d == null) return;
            _tipTitle.Text = d.Title;
            _tipKey.Text = !string.IsNullOrEmpty(d.BindKey) ? _cfg.GetBind(d.BindKey) : d.StaticKey;
            _tipBody.Text = d.Body;
            _tipPopup.PlacementTarget = target;
            _tipPopup.IsOpen = true;
        }

        void BuildDropdownPopup() {
            _ddPanel = new StackPanel();
            _ddCard = new Border {
                MinWidth = 228, MaxWidth = 300, Background = Br("surface"), BorderBrush = Br("borderHi"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(4),
                Child = _ddPanel
            };
            _ddCanvas = new Canvas();
            _ddCanvas.Children.Add(_ddCard);

            // Transparent click-catcher backdrop inside the same window -> 100% immune to WS_EX_NOACTIVATE!
            _ddOverlay = new Grid {
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                Visibility = Visibility.Collapsed
            };
            _ddOverlay.Children.Add(_ddCanvas);
            _ddOverlay.MouseLeftButtonDown += (s, e) => { e.Handled = true; CloseDropdown(); };
            _ddCard.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            _rootGrid.Children.Add(_ddOverlay);
        }

        void CloseDropdown() {
            _ddCurrentAnchor = null;
            if (_ddOverlay != null) _ddOverlay.Visibility = Visibility.Collapsed;
        }

        void OpenDropdown(UIElement anchor, List<Tuple<string, string, bool, Action>> items) {
            if (_ddOverlay.Visibility == Visibility.Visible && _ddCurrentAnchor == anchor) {
                CloseDropdown();
                return;
            }
            _ddCurrentAnchor = anchor;
            _ddPanel.Children.Clear();
            foreach (var it in items) {
                bool isAct = it.Item3;
                Action onPick = it.Item4;
                var d = MakeRowDock();
                var l = new TextBlock { Text = it.Item1, FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = isAct ? Br("text") : Br("sub"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 178 };
                var r = new TextBlock { Text = it.Item2, FontSize = 11, Foreground = Br("muted"), Margin = new Thickness(10, 0, 0, 0) };
                DockPanel.SetDock(l, Dock.Left); DockPanel.SetDock(r, Dock.Right);
                d.Children.Add(l); d.Children.Add(r);

                var row = new Border {
                    Padding = new Thickness(9, 6, 9, 6), CornerRadius = new CornerRadius(5),
                    Background = isAct ? Br("surfaceHi") : Brushes.Transparent, Cursor = Cursors.Hand, Child = d
                };
                row.MouseEnter += (s, e) => { row.Background = Br("hover"); l.Foreground = Br("text"); };
                row.MouseLeave += (s, e) => { row.Background = isAct ? Br("surfaceHi") : Brushes.Transparent; l.Foreground = isAct ? Br("text") : Br("sub"); };
                row.MouseLeftButtonDown += (s, e) => { e.Handled = true; CloseDropdown(); if (onPick != null) onPick(); };
                _ddPanel.Children.Add(row);
            }

            _ddCard.Measure(new Size(320, 400));
            double menuW = Math.Max(228, _ddCard.DesiredSize.Width);
            double menuH = _ddCard.DesiredSize.Height;
            double winW = _mainShell.ActualWidth > 100 ? _mainShell.ActualWidth : 478;
            double winH = _mainShell.ActualHeight > 100 ? _mainShell.ActualHeight : 460;

            Point pos = anchor.TranslatePoint(new Point(0, 0), _mainShell);
            FrameworkElement fe = anchor as FrameworkElement;
            double ancH = fe != null ? fe.ActualHeight : 26;

            double left = pos.X;
            if (left + menuW > winW - 10) left = winW - menuW - 10;
            if (left < 10) left = 10;

            double top = pos.Y + ancH + 4;
            if (top + menuH > winH - 10) top = Math.Max(10, pos.Y - menuH - 4);

            Canvas.SetLeft(_ddCard, left);
            Canvas.SetTop(_ddCard, top);
            _ddOverlay.Visibility = Visibility.Visible;
        }

        void OpenBathMacroDropdown(UIElement anchor, string which) {
            RefreshMacrosList();
            string cur = (which == "enter") ? _cfg.bathEnterAction : _cfg.bathExitAction;
            var items = new List<Tuple<string, string, bool, Action>>();
            items.Add(Tuple.Create("Fly Preset (" + (which == "enter" ? "Q+W" : "E+W") + ")", "Built-in", cur == "preset", new Action(() => {
                if (which == "enter") _cfg.bathEnterAction = "preset"; else _cfg.bathExitAction = "preset";
                SyncBathMacroLabels(); _engine.SaveConfig();
                ShowToast("Bath " + which + " → Fly Preset");
            })));
            foreach (var m in _macrosCache) {
                var mf = m;
                items.Add(Tuple.Create(mf.file, mf.DurationLabel, string.Equals(cur, mf.file, StringComparison.OrdinalIgnoreCase), new Action(() => {
                    if (which == "enter") _cfg.bathEnterAction = mf.file; else _cfg.bathExitAction = mf.file;
                    SyncBathMacroLabels(); _engine.SaveConfig();
                    ShowToast("Bath " + which + " → " + mf.file);
                })));
            }
            OpenDropdown(anchor, items);
        }

        void OpenBathHealDropdown(UIElement anchor) {
            RefreshMacrosList();
            string cur = _cfg.bathHealAction ?? "dumbbell";
            var items = new List<Tuple<string, string, bool, Action>>();
            items.Add(Tuple.Create(Tr("off_idle"), "", cur.Equals("off", StringComparison.OrdinalIgnoreCase), new Action(() => {
                _cfg.bathHealAction = "off"; SyncBathMacroLabels(); _engine.SaveConfig(); ShowToast("While Healing → Off");
            })));
            items.Add(Tuple.Create(Tr("dumbbell_default"), "Default", cur.Equals("dumbbell", StringComparison.OrdinalIgnoreCase), new Action(() => {
                _cfg.bathHealAction = "dumbbell"; SyncBathMacroLabels(); _engine.SaveConfig(); ShowToast("While Healing → Dumbbell (6 + Max)");
            })));
            foreach (var m in _macrosCache) {
                var mf = m;
                items.Add(Tuple.Create(mf.file, mf.DurationLabel, string.Equals(cur, mf.file, StringComparison.OrdinalIgnoreCase), new Action(() => {
                    _cfg.bathHealAction = mf.file; SyncBathMacroLabels(); _engine.SaveConfig(); ShowToast("While Healing → " + mf.file);
                })));
            }
            OpenDropdown(anchor, items);
        }

        void OpenAssignBathDropdown(UIElement anchor) {
            if (string.IsNullOrEmpty(_selectedMacroFile)) return;
            string fn = _selectedMacroFile;
            var items = new List<Tuple<string, string, bool, Action>> {
                Tuple.Create(Tr("set_bath_enter"), "", false, new Action(() => {
                    _cfg.bathMode = "macro"; _cfg.bathEnterAction = fn;
                    SetSegmented(_segBathMethod, "macro");
                    _bathMacroBox.Visibility = Visibility.Visible; _bathPresetBox.Visibility = Visibility.Collapsed;
                    SyncBathMacroLabels(); _engine.SaveConfig(); ShowToast(fn + " → Bath Enter");
                })),
                Tuple.Create(Tr("set_bath_exit"), "", false, new Action(() => {
                    _cfg.bathMode = "macro"; _cfg.bathExitAction = fn;
                    SetSegmented(_segBathMethod, "macro");
                    _bathMacroBox.Visibility = Visibility.Visible; _bathPresetBox.Visibility = Visibility.Collapsed;
                    SyncBathMacroLabels(); _engine.SaveConfig(); ShowToast(fn + " → Bath Exit");
                })),
                Tuple.Create(Tr("set_bath_heal"), "", false, new Action(() => {
                    _cfg.bathHealAction = fn;
                    SyncBathMacroLabels(); _engine.SaveConfig(); ShowToast(fn + " → While Healing");
                }))
            };
            OpenDropdown(anchor, items);
        }

        void BuildToastOverlay() {
            _toastText = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = Brushes.White };
            var toastCard = new Border {
                Background = new SolidColorBrush(Hex("#17181E")),
                BorderBrush = new SolidColorBrush(Hex("#3B3E4C")),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 5, 10, 5),
                IsHitTestVisible = false,
                Child = _toastText
            };
            // Separate floating Popup so showing a toast NEVER resizes or shifts the Compact Bar / Main Window!
            _toastPopup = new Popup {
                AllowsTransparency = true, StaysOpen = true,
                Placement = PlacementMode.Bottom, VerticalOffset = 6,
                Child = toastCard
            };
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2000) };
            _toastTimer.Tick += (s, e) => { _toastTimer.Stop(); _toastPopup.IsOpen = false; };
        }

        void ShowToast(string msg) {
            if (_previewMode || _toastPopup == null) return;
            _toastText.Text = msg;
            _toastPopup.PlacementTarget = _cfg.collapsed ? (UIElement)_compactShell : (UIElement)_mainShell;
            _toastPopup.IsOpen = true;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        // ==================== TITLEBAR COLLAPSE / DRAG HANDLING ====================
        void AttachClickOrDrag(UIElement el, Action onClick) {
            el.MouseLeftButtonDown += (s, e) => {
                if (e.Handled) return;
                _dragStart = e.GetPosition(this);
                _isTrackingDrag = true;
                _didDrag = false;
                el.CaptureMouse();
            };
            el.MouseMove += (s, e) => {
                if (!_isTrackingDrag || e.LeftButton != MouseButtonState.Pressed) return;
                Point cur = e.GetPosition(this);
                if (Math.Abs(cur.X - _dragStart.X) > 4 || Math.Abs(cur.Y - _dragStart.Y) > 4) {
                    _didDrag = true;
                    _isTrackingDrag = false;
                    el.ReleaseMouseCapture();
                    try { DragMove(); SaveWindowPosition(); } catch { }
                }
            };
            el.MouseLeftButtonUp += (s, e) => {
                if (!_isTrackingDrag) return;
                _isTrackingDrag = false;
                el.ReleaseMouseCapture();
                if (!_didDrag && onClick != null) onClick();
            };
        }

        void SetCollapsed(bool collapsed, bool save) {
            _cfg.collapsed = collapsed;
            CloseDropdown();
            if (_tipPopup != null) _tipPopup.IsOpen = false;
            if (_toastPopup != null) _toastPopup.IsOpen = false;
            _mainShell.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            _compactShell.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
            if (save && !_previewMode) _engine.SaveConfig();
        }

        // ==================== KEYBINDINGS LIVE CAPTURE ====================
        void RegisterBindLabel(string bindId, TextBlock tb, Func<string> formatter) {
            if (!_bindTextRefs.ContainsKey(bindId)) _bindTextRefs[bindId] = new List<TextBlock>();
            _bindTextRefs[bindId].Add(tb);
            Action update = () => tb.Text = formatter();
            update();
            _langRefreshers.Add(update);
        }

        void StartKeybindCapture(string bindId) {
            if (_rebindTarget == bindId) {
                CancelKeybindCapture();
                return;
            }
            _rebindTarget = bindId;
            _engine.SuppressHotkeys = true;
            BeginTextEdit();
            SyncKeycapLabels();
            ShowToast("Press any key or combo (Esc to cancel)");
        }

        void CancelKeybindCapture() {
            _rebindTarget = null;
            _engine.SuppressHotkeys = false;
            SyncKeycapLabels();
            EndTextEdit();
        }

        void OnWindowPreviewKeyDown(object sender, KeyEventArgs e) {
            if (_rebindTarget == null) return;
            e.Handled = true;

            Key key = (e.Key == Key.System) ? e.SystemKey : e.Key;
            if (key == Key.Escape) { CancelKeybindCapture(); ShowToast("Keybind cancelled"); return; }
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt || key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return;

            int vk = KeyInterop.VirtualKeyFromKey(key);
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            string combo = KeyBindHelper.FormatCombo(vk, ctrl, alt, shift);

            string err, conf;
            if (!KeyBindHelper.ValidateRebind(_cfg.binds, _rebindTarget, combo, out err, out conf)) {
                if (err == "protected_key") ShowToast(string.Format("Protected Roblox key ({0}) — add Alt/Ctrl or pick another", combo));
                else if (err == "duplicate_key") ShowToast(string.Format("Already used by \"{0}\" ({1})", conf, combo));
                else ShowToast("Unsupported key");
                return;
            }

            _cfg.binds[_rebindTarget] = combo;
            _rebindTarget = null;
            _engine.SuppressHotkeys = false;
            _engine.RebuildParsedBinds();
            SyncKeycapLabels();
            _engine.SaveConfig();
            EndTextEdit();
            ShowToast("Hotkey updated → " + combo);
        }

        void SyncKeycapLabels() {
            foreach (var kc in _keycaps) {
                bool listening = (_rebindTarget == kc.Id);
                kc.Txt.Text = listening ? Tr("press_key") : _cfg.GetBind(kc.Id);
                kc.Btn.Background = listening ? Br("accentSoft") : Br("well");
                kc.Btn.BorderBrush = listening ? Br("accent") : Br("borderHi");
                kc.Txt.Foreground = listening ? Br("accent") : Br("sub");
            }
            if (_btnStopLbl != null) _btnStopLbl.Text = string.Format("{0} ({1})", Tr("stop_all"), _cfg.GetBind("stop"));
        }

        // ==================== MACROS LIST & ACTIONS ====================
        void RefreshMacrosList() {
            _macrosCache = MacroEngine.ListMacros(_engine.MacrosDir);
            if (_macrosCache.Count == 0) _selectedMacroFile = "";
            else if (string.IsNullOrEmpty(_selectedMacroFile) || !_macrosCache.Exists(m => m.file.Equals(_selectedMacroFile, StringComparison.OrdinalIgnoreCase))) {
                _selectedMacroFile = _macrosCache[0].file;
            }
            UpdateMacroListVisuals();
        }

        void UpdateMacroListVisuals() {
            if (_macListPanel == null) return;
            _macListPanel.Children.Clear();

            if (_macrosCache.Count == 0) {
                _macListPanel.Children.Add(new TextBlock { Text = Tr("no_macros"), FontSize = 12, Foreground = Br("muted"), Margin = new Thickness(12, 14, 12, 14) });
                if (_macSelLbl != null) _macSelLbl.Text = Tr("no_macros");
                return;
            }

            bool isPlay = MacroEngine.IsPlaying;
            string playFile = MacroEngine.PlayFile;
            int playPct = MacroEngine.PlayProgressPct;

            for (int i = 0; i < _macrosCache.Count; i++) {
                var m = _macrosCache[i];
                bool sel = string.Equals(m.file, _selectedMacroFile, StringComparison.OrdinalIgnoreCase);
                bool playingThis = isPlay && string.Equals(m.file, playFile, StringComparison.OrdinalIgnoreCase);

                if (i > 0) _macListPanel.Children.Add(MakeRowDivider());

                var rowGrid = new Grid();
                if (_renamingMacroFile != null && _renamingMacroFile.Equals(m.file, StringComparison.OrdinalIgnoreCase)) {
                    var renBox = new TextBox {
                        Text = m.name, Height = 24, Margin = new Thickness(12, 7, 12, 7),
                        Background = Br("well"), BorderBrush = Br("accentBd"), BorderThickness = new Thickness(1),
                        Foreground = Br("text"), CaretBrush = Br("accent"), FontSize = 12, FontWeight = FontWeights.SemiBold,
                        VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0)
                    };
                    Action commit = () => CommitInlineRename(m, renBox.Text);
                    renBox.Loaded += (s, e) => { BeginTextEdit(); renBox.Focus(); renBox.SelectAll(); };
                    renBox.KeyDown += (s, e) => {
                        if (e.Key == Key.Enter) { commit(); e.Handled = true; }
                        else if (e.Key == Key.Escape) { _renamingMacroFile = null; EndTextEdit(); UpdateMacroListVisuals(); e.Handled = true; }
                    };
                    renBox.LostKeyboardFocus += (s, e) => { if (_renamingMacroFile != null) commit(); };
                    rowGrid.Children.Add(renBox);
                } else {
                    var d = new DockPanel { Margin = new Thickness(12, 7, 12, 7) };
                    var dot = new Border {
                        Width = 6, Height = 6, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 9, 0),
                        Background = playingThis ? Br("ok") : (sel ? Br("accent") : Brushes.Transparent)
                    };
                    DockPanel.SetDock(dot, Dock.Left); d.Children.Add(dot);

                    var dur = new TextBlock {
                        Text = playingThis ? string.Format("{0}%", playPct) : m.DurationLabel,
                        FontSize = 12, FontWeight = FontWeights.Medium, Foreground = playingThis ? Br("ok") : Br("sub"),
                        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 0, 0)
                    };
                    DockPanel.SetDock(dur, Dock.Right); d.Children.Add(dur);

                    var infoStack = new StackPanel();
                    infoStack.Children.Add(new TextBlock { Text = m.name, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Br("text"), TextTrimming = TextTrimming.CharacterEllipsis });
                    infoStack.Children.Add(new TextBlock { Text = m.summary, FontSize = 11.5, Foreground = Br("muted"), TextTrimming = TextTrimming.CharacterEllipsis });
                    d.Children.Add(infoStack);

                    rowGrid.Children.Add(d);
                    if (playingThis) {
                        int pClamped = Math.Max(0, Math.Min(100, playPct));
                        var progGrid = new Grid { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
                        progGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.1, pClamped), GridUnitType.Star) });
                        progGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.1, 100 - pClamped), GridUnitType.Star) });
                        var progFill = new Border { Background = Br("accent"), Height = 2 };
                        Grid.SetColumn(progFill, 0);
                        progGrid.Children.Add(progFill);
                        rowGrid.Children.Add(progGrid);
                    }
                }

                var rowBorder = new Border { Background = sel ? Br("surfaceHi") : Brushes.Transparent, Cursor = Cursors.Hand, Child = rowGrid };
                string mf = m.file;
                rowBorder.PreviewMouseLeftButtonDown += (s, e) => {
                    if (_renamingMacroFile != null) return;
                    _selectedMacroFile = mf;
                    SetDeleteConfirmVisible(false);
                    UpdateMacroListVisuals();
                };
                _macListPanel.Children.Add(rowBorder);
            }

            var selObj = _macrosCache.Find(x => x.file.Equals(_selectedMacroFile, StringComparison.OrdinalIgnoreCase));
            if (_macSelLbl != null) _macSelLbl.Text = selObj != null ? selObj.name : "—";
        }

        void StartInlineMacroRename() {
            if (string.IsNullOrEmpty(_selectedMacroFile)) return;
            _renamingMacroFile = _selectedMacroFile;
            UpdateMacroListVisuals();
        }

        void CommitInlineRename(MacroInfo m, string rawName) {
            _renamingMacroFile = null;
            EndTextEdit();
            string clean = Regex.Replace((rawName ?? "").Trim(), @"[^a-zA-Z0-9_\-]", "_");
            if (string.IsNullOrWhiteSpace(clean) || clean.Equals(m.name, StringComparison.OrdinalIgnoreCase)) {
                UpdateMacroListVisuals();
                return;
            }
            string oldPath = System.IO.Path.Combine(_engine.MacrosDir, m.file);
            string newFile = clean + ".json";
            string newPath = System.IO.Path.Combine(_engine.MacrosDir, newFile);
            try {
                if (File.Exists(oldPath) && !File.Exists(newPath)) {
                    File.Move(oldPath, newPath);
                    if (string.Equals(_cfg.bathEnterAction, m.file, StringComparison.OrdinalIgnoreCase)) _cfg.bathEnterAction = newFile;
                    if (string.Equals(_cfg.bathExitAction, m.file, StringComparison.OrdinalIgnoreCase)) _cfg.bathExitAction = newFile;
                    _selectedMacroFile = newFile;
                    _engine.SaveConfig();
                    SyncBathMacroLabels();
                    ShowToast("Renamed → " + newFile);
                }
            } catch { ShowToast("Could not rename macro"); }
            RefreshMacrosList();
        }

        void SetDeleteConfirmVisible(bool show) {
            if (_macBarStd != null) _macBarStd.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            if (_macBarDel != null) _macBarDel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        void DeleteSelectedMacro() {
            SetDeleteConfirmVisible(false);
            if (string.IsNullOrEmpty(_selectedMacroFile)) return;
            string fn = _selectedMacroFile;
            string p = System.IO.Path.Combine(_engine.MacrosDir, fn);
            try {
                if (File.Exists(p)) File.Delete(p);
                if (string.Equals(_cfg.bathEnterAction, fn, StringComparison.OrdinalIgnoreCase)) _cfg.bathEnterAction = "preset";
                if (string.Equals(_cfg.bathExitAction, fn, StringComparison.OrdinalIgnoreCase)) _cfg.bathExitAction = "preset";
                _engine.SaveConfig();
                SyncBathMacroLabels();
                ShowToast("Deleted " + fn);
            } catch { ShowToast("Could not delete macro"); }
            RefreshMacrosList();
        }

        void ToggleRecordFromUi() {
            if (MacroEngine.IsRecording) {
                string saved = _engine.StopRecordingFlow(false);
                if (saved != null) ShowToast("Saved " + saved);
            } else {
                _engine.StartRecordingFlow("library", "", 600.0);
                ShowToast(string.Format("Recording Roblox input ({0} to stop)", _cfg.GetBind("rec")));
            }
        }

        void StartBathRec(string target) {
            if (MacroEngine.IsRecording) {
                string saved = _engine.StopRecordingFlow(false);
                if (saved != null) ShowToast("Saved " + saved);
            } else {
                _engine.StartRecordingFlow(target, "", 180.0);
                string label = target == "bath_enter" ? "Bath Enter" : (target == "bath_exit" ? "Bath Exit" : "While Healing");
                ShowToast(string.Format("Recording {0}... press {1} to stop", label, _cfg.GetBind("rec")));
            }
        }

        void TogglePlaySelectedMacro() {
            if (MacroEngine.IsPlaying) {
                MacroEngine.StopPlay();
                ShowToast("Playback stopped");
                return;
            }
            if (string.IsNullOrEmpty(_selectedMacroFile)) { ShowToast("Select a macro first"); return; }
            string p = System.IO.Path.Combine(_engine.MacrosDir, _selectedMacroFile);
            if (!File.Exists(p)) return;
            _engine.RememberPlayedMacro(p);
            MacroEngine.StartPlayFile(p, _cfg.macSpeed, _cfg.macLoops, _cfg.macTrimStart, _cfg.macKeysOnly, false, _selectedMacroFile, true, false, false);
            ShowToast("Playing " + _selectedMacroFile);
        }

        void StopAllFromUi() {
            _engine.StopAll("Stopped (" + _cfg.GetBind("stop") + ")");
            ShowToast("Stopped everything (" + _cfg.GetBind("stop") + ")");
        }

        // ==================== SYNC CONFIG & LIVE ENGINE SNAPSHOT ====================
        void LoadConfigToUi() {
            SetSegmented(_segBathMethod, _cfg.bathMode);
            _bathMacroBox.Visibility = (_cfg.bathMode == "macro") ? Visibility.Visible : Visibility.Collapsed;
            _bathPresetBox.Visibility = (_cfg.bathMode == "preset") ? Visibility.Visible : Visibility.Collapsed;
            SyncBathMacroLabels();
            SyncInlineMeta();
            UpdateGfxVisuals(_engine.GetSnapshot().GfxLevel);
        }

        void SyncInlineMeta() {
            if (_afkInlineMeta != null) {
                string m = _cfg.afkMethod == "wheel" ? Tr("wheel") : (_cfg.afkMethod == "lmb" ? Tr("center_click") : Tr("safe_rmb"));
                _afkInlineMeta.Text = string.Format("{0} · {1}s", m, _cfg.afkIntervalSec);
            }
            if (_clkInlineMeta != null) {
                string b = string.Equals(_cfg.clickButton, "right", StringComparison.OrdinalIgnoreCase) ? Tr("right_click") : Tr("left_click");
                _clkInlineMeta.Text = string.Format("{0} · {1} ms", b, _cfg.clickMs);
            }
        }

        void SyncBathMacroLabels() {
            if (_ddEnterLbl != null) _ddEnterLbl.Text = FormatBathActionLabel(_cfg.bathEnterAction, "enter");
            if (_ddExitLbl != null)  _ddExitLbl.Text  = FormatBathActionLabel(_cfg.bathExitAction, "exit");
            if (_ddHealLbl != null)  _ddHealLbl.Text  = FormatHealActionLabel(_cfg.bathHealAction);
        }

        string FormatHealActionLabel(string action) {
            if (string.IsNullOrWhiteSpace(action) || action.Equals("off", StringComparison.OrdinalIgnoreCase)) return Tr("off_idle");
            if (action.Equals("dumbbell", StringComparison.OrdinalIgnoreCase)) return Tr("dumbbell_default");
            var found = _macrosCache.Find(x => x.file.Equals(action, StringComparison.OrdinalIgnoreCase));
            return found != null ? string.Format("{0} · {1}", found.file, found.DurationLabel) : action;
        }

        string FormatBathActionLabel(string action, string kind) {
            if (string.IsNullOrWhiteSpace(action) || action == "preset") return kind == "enter" ? "Fly Preset (Q+W)" : "Fly Preset (E+W)";
            var found = _macrosCache.Find(x => x.file.Equals(action, StringComparison.OrdinalIgnoreCase));
            return found != null ? string.Format("{0} · {1}", found.file, found.DurationLabel) : action;
        }

        void UpdateGfxVisuals(int level = -1) {
            if (_gfxBar == null) return;
            int lv = level > 0 ? level : _engine.GetSnapshot().GfxLevel;
            if (_lblGfx != null) _lblGfx.Text = string.Format("{0} / 10", lv);
            if (_cbGfxTxt != null) _cbGfxTxt.Text = "GFX " + lv;
            for (int i = 0; i < _gfxBar.Children.Count; i++) {
                var b = _gfxBar.Children[i] as Border;
                if (b == null) continue;
                int v; int.TryParse(b.Uid, out v);
                SetBtnStyle(b, v == lv ? "accent" : "std");
            }
        }

        bool _lastPlayState = false;
        int _lastPlayPct = -1;

        void RefreshLiveState() {
            var s = _engine.GetSnapshot();

            // Sync switches & progressive disclosure if changed by hotkeys
            if (_swAfk.IsOn != s.AfkOn) { SetSwitch(_swAfk, s.AfkOn); _cfgAfk.Visibility = s.AfkOn ? Visibility.Visible : Visibility.Collapsed; }
            if (_swClk.IsOn != s.ClickerOn) { SetSwitch(_swClk, s.ClickerOn); _cfgClk.Visibility = s.ClickerOn ? Visibility.Visible : Visibility.Collapsed; }
            if (_swNpc.IsOn != s.NpcOn) { SetSwitch(_swNpc, s.NpcOn); _cfgNpc.Visibility = s.NpcOn ? Visibility.Visible : Visibility.Collapsed; }
            string mvVal = s.MoveMode == 1 ? "ws" : (s.MoveMode == 2 ? "ad" : "off");
            if (_segMoveMode.SelectedValue != mvVal) { SetSegmented(_segMoveMode, mvVal); _cfgMoveAd.Visibility = (s.MoveMode == 2) ? Visibility.Visible : Visibility.Collapsed; }

            // Tab active indicator dots
            bool farmOn = s.AfkOn || s.ClickerOn || s.NpcOn || s.MoveMode > 0;
            bool bathOn = s.BathState != "PAUSED";
            _tabDots["farm"].Visibility = farmOn ? Visibility.Visible : Visibility.Collapsed;
            _tabDots["bath"].Visibility = bathOn ? Visibility.Visible : Visibility.Collapsed;
            _tabDots["macros"].Visibility = (s.IsRecording || s.IsPlaying) ? Visibility.Visible : Visibility.Collapsed;
            _tabDots["macros"].Background = s.IsRecording ? Br("danger") : Br("ok");

            // Bath UI
            SetBtnStyle(_btnBathToggle, bathOn ? "ok" : "pri");
            _btnBathToggleTxt.Text = bathOn ? Tr("pause_bath") : Tr("start_bath");
            _btnBathToggleTxt.Foreground = bathOn ? Br("ok") : Br("priFg");
            string bLabel = s.BathState == "PAUSED" ? Tr("paused")
                          : (s.BathState == "IN_BATH" || s.BathState == "VERIFY_IN" ? Tr("in_bath")
                          : (s.BathState == "ENTERING" ? Tr("entering")
                          : (s.BathState == "EXITING" || s.BathState == "SAFE_STOPPING" ? Tr("exiting") : Tr("healing"))));
            _bathMeta.Text = string.Format(CultureInfo.InvariantCulture, "{0} · {1} {2} · {3} {4:0.0}%", bLabel, s.BathOkCycles, Tr("cycles_done"), Tr("lowest_hp"), s.BathMinHp);
            _bathLogTxt.Text = s.BathLog;

            // Macros recording/playing UI
            _lblRec.Text = s.IsRecording ? string.Format("{0} ({1}s)", Tr("stop"), s.RecElapsedSec) : Tr("record");
            _lblPlay.Text = s.IsPlaying ? Tr("stop") : Tr("play");
            if (_activeTab == "macros" && (_lastPlayState != s.IsPlaying || (s.IsPlaying && _lastPlayPct != s.PlayProgressPct))) {
                _lastPlayState = s.IsPlaying;
                _lastPlayPct = s.PlayProgressPct;
                UpdateMacroListVisuals();
            }

            // Header & Compact Bar status tags
            var tags = new List<string>(4);
            if (s.IsRecording) tags.Add(Tr("rec"));
            if (bathOn) tags.Add(bLabel);
            if (s.IsPlaying && !bathOn) tags.Add(Tr("play"));
            if (s.ClickerOn) tags.Add("Click");
            if (s.NpcOn) tags.Add("NPC");
            if (s.MoveMode > 0) tags.Add("Move");
            if (s.AfkOn) tags.Add("Anti-AFK");

            Brush dotCol = s.IsRecording ? Br("danger") : (tags.Count > 0 ? Br("ok") : Br("muted"));
            _hdrDot.Background = dotCol;
            _hdrStatus.Text = tags.Count > 0 ? string.Join(" · ", tags.ToArray()) : Tr("idle");
            _cbDot.Background = dotCol;
            _cbMode.Text = tags.Count > 0 ? tags[0] : Tr("idle");

            // Smart Compact Bar Pause/Play & AFK button live states
            if (_cbPauseBtn != null) {
                bool active = s.HasActiveWorkMode;
                SetBtnStyle(_cbPauseBtn, active ? "accent" : "ok");
                _cbPauseTxt.Text = active ? Tr("pause") : Tr("resume");
                _cbPauseTxt.Foreground = active ? Br("accent") : Br("ok");
                _cbPauseIcon.Fill = active ? Br("accent") : Br("ok");
                _cbPauseIcon.Data = active
                    ? Geometry.Parse("M 2,2 L 5,2 L 5,12 L 2,12 Z M 8,2 L 11,2 L 11,12 L 8,12 Z")
                    : Geometry.Parse("M 3,2 L 12,7 L 3,12 Z");
            }
            if (_cbAfkBtn != null) {
                SetBtnStyle(_cbAfkBtn, s.AfkOn ? "ok" : "std");
                _cbAfkTxt.Foreground = s.AfkOn ? Br("ok") : Br("sub");
            }

            // Footer HP & Timer
            double hp = Math.Max(0.0, Math.Min(100.0, s.HpPct));
            Brush hpCol = hp >= 60.0 ? Br("ok") : (hp >= 35.0 ? Br("accent") : Br("danger"));
            _ftHp.Text = string.Format(CultureInfo.InvariantCulture, "HP {0:0.0}%", hp);
            _ftBarFill.Background = hpCol;
            double ftTrackW = (_ftBarTrack != null && _ftBarTrack.ActualWidth > 20) ? _ftBarTrack.ActualWidth : 342.0;
            _ftBarFill.Width = Math.Max(2.0, ftTrackW * (hp / 100.0));

            _cbHp.Text = string.Format("{0}%", (int)Math.Round(hp));
            _cbHp.Foreground = hpCol;

            double barW = _hpNeedleCanvas.ActualWidth > 20 ? _hpNeedleCanvas.ActualWidth : 446.0;
            Canvas.SetLeft(_hpNeedle, Math.Max(0, Math.Min(barW - 4, barW * (hp / 100.0) - 2)));

            TimeSpan ts = TimeSpan.FromSeconds(s.SessionSec);
            string rbxStr = s.RobloxFound ? (s.RobloxMinimized ? "Roblox (Minimized)" : string.Format("Roblox {0}×{1}", s.ClientW, s.ClientH)) : "Roblox not found";
            _ftMeta.Text = string.Format("{0} · {1:00}:{2:00}:{3:00}", rbxStr, (int)ts.TotalHours, ts.Minutes, ts.Seconds);
            UpdateGfxVisuals(s.GfxLevel);
        }

        // ==================== OFFLINE HEADLESS VISUAL QA RENDERER ====================
        public void RenderAllPreviewScreenshots(string outDir) {
            // Seed clean realistic showcase state for visual QA screenshots
            _cfg.theme = "dark";
            _cfg.lang = "en";
            ApplyTheme(true);
            ApplyLanguage();
            _ftMeta.Text = "Roblox 1366×705 · 00:14:28";
            _bathMeta.Text = "Paused · 47 cycles done · Lowest HP 44.0%";
            _bathLogTxt.Text = "[13:40:40] Cycle #47 OK — HP 44.0% → 48.2% (lowest 44.0%)";
            _hdrDot.Background = Br("ok");
            _hdrStatus.Text = "Anti-AFK";
            _tabDots["farm"].Visibility = Visibility.Visible;
            _ftBarFill.Width = 342.0;
            SetSwitch(_swAfk, true);
            _cfgAfk.Visibility = Visibility.Visible;

            if (_macrosCache.Count == 0) {
                _macrosCache = new List<MacroInfo> {
                    new MacroInfo { file = "bath_enter_5.json", name = "bath_enter_5", summary = "5 + Click (40, 46)", durationMs = 800 },
                    new MacroInfo { file = "bath_exit_5.json",  name = "bath_exit_5",  summary = "5 + 2.2s wait",      durationMs = 2200 },
                    new MacroInfo { file = "bath_enter_v.json", name = "bath_enter_v", summary = "S + 5 + Click + V",  durationMs = 9000 },
                    new MacroInfo { file = "iceberg_loop.json", name = "iceberg_loop", summary = "S + 5 + V + W/A",    durationMs = 120400 }
                };
                _selectedMacroFile = "bath_enter_5.json";
                _cfg.bathEnterAction = "bath_enter_5.json";
                _cfg.bathExitAction = "bath_exit_5.json";
                SyncBathMacroLabels();
                UpdateMacroListVisuals();
            }

            if (_macrosCache.Exists(x => x.file.Equals("bath_enter_5.json", StringComparison.OrdinalIgnoreCase))) {
                _cfg.bathEnterAction = "bath_enter_5.json";
                _cfg.bathExitAction = "bath_exit_5.json";
                SyncBathMacroLabels();
            }
            string[] tabs = { "farm", "bath", "macros", "keys", "support" };
            foreach (var t in tabs) {
                SetCollapsed(false, false);
                SwitchTab(t);
                RenderElementToPng(_mainShell, System.IO.Path.Combine(outDir, "preview_dark_" + t + ".png"));
            }

            // Alabaster Light preview (Auto-Bath tab)
            ApplyTheme(false);
            SwitchTab("bath");
            RenderElementToPng(_mainShell, System.IO.Path.Combine(outDir, "preview_light_bath.png"));

            // Compact Bar preview (Dark)
            ApplyTheme(true);
            SetCollapsed(true, false);
            _cbMode.Text = "Bath"; _cbHp.Text = "78%"; _cbDot.Background = Br("ok");
            if (_cbPauseBtn != null) {
                SetBtnStyle(_cbPauseBtn, "accent");
                _cbPauseTxt.Text = "Pause"; _cbPauseTxt.Foreground = Br("accent");
                _cbPauseIcon.Fill = Br("accent");
                _cbPauseIcon.Data = Geometry.Parse("M 2,2 L 5,2 L 5,12 L 2,12 Z M 8,2 L 11,2 L 11,12 L 8,12 Z");
            }
            if (_cbAfkBtn != null) { SetBtnStyle(_cbAfkBtn, "ok"); _cbAfkTxt.Foreground = Br("ok"); }
            RenderElementToPng(_compactShell, System.IO.Path.Combine(outDir, "preview_dark_compact.png"));
        }

        static void RenderElementToPng(FrameworkElement el, string path) {
            el.InvalidateMeasure();
            el.InvalidateArrange();
            el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size sz = el.DesiredSize;
            el.Arrange(new Rect(new Point(0, 0), sz));
            el.UpdateLayout();
            int w = Math.Max(1, (int)Math.Ceiling(sz.Width));
            int h = Math.Max(1, (int)Math.Ceiling(sz.Height));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(el);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(path)) enc.Save(fs);
        }
    }
}
