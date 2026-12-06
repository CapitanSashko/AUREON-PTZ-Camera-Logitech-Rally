using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.Json;
using Microsoft.Win32;

namespace PTZ_Camera_Logitech_Rally
{
    public partial class Form1 : Form
    {
        // --- ПАЛІТРА AUREON COBALT / DEEP BLUE ---
        private static readonly Color ColBgObsidian = Color.FromArgb(9, 13, 22);         // #090D16 Глибокий темно-синій фон
        private static readonly Color ColCardSurface = Color.FromArgb(16, 23, 38);      // #101726 Картки блоків
        private static readonly Color ColControlDark = Color.FromArgb(24, 35, 56);      // #182338 Неактивні кнопки
        private static readonly Color ColControlHover = Color.FromArgb(33, 48, 77);     // #21304D Наведення
        private static readonly Color ColBlueAccent = Color.FromArgb(37, 99, 235);      // #2563EB Насичений кобальт
        private static readonly Color ColBlueBright = Color.FromArgb(56, 189, 248);     // #38BDF8 Яскравий крижаний блакитний
        private static readonly Color ColBlueActiveFill = Color.FromArgb(22, 46, 84);   // #162E54 Фон активних кнопок
        private static readonly Color ColBorderSubtle = Color.FromArgb(36, 50, 77);     // #24324D Тонкі контури
        private static readonly Color ColTextPrimary = Color.FromArgb(241, 245, 249);   // #F1F5F9 Основний текст
        private static readonly Color ColTextMuted = Color.FromArgb(148, 163, 184);     // #94A3B8 Вторинний текст

        // WinAPI для перетягування вікна та глобальних гарячих клавіш
        [DllImport("user32.dll")] private static extern int SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION = 0x2;
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;

        // DirectShow інтерфейси керування та рендерингу відео
        private IAMCameraControl? _cameraControl;
        private IAMVideoProcAmp? _videoProcAmp;
        private IGraphBuilder? _graphBuilder;
        private IMediaControl? _mediaControl;
        private IVideoWindow? _videoWindow;
        private List<CameraDevice> _devices = new();

        // Діапазони параметрів
        private ParamRange _panRange, _tiltRange, _zoomRange, _focusRange, _exposureRange, _wbRange;
        private int _speedMultiplier = 2; // 1 = ТОЧНО, 2 = НОРМА, 5 = ШВИДКО

        // Елементи UI
        private TableLayoutPanel _rootGrid = null!;
        private TableLayoutPanel _titleBar = null!;
        private TableLayoutPanel _leftColumn = null!;
        private RoundedPanel _pnlVideoContainer = null!;
        private Panel _pnlScreenFrame = null!;
        private Panel _pnlVideoScreen = null!;

        private DarkComboBox cmbCameras = null!;
        private ModernSlider trkZoom = null!, trkFocus = null!, trkExposure = null!, trkWb = null!;
        private Label lblZoomVal = null!, lblFocusVal = null!, lblExpVal = null!, lblWbVal = null!;
        private ModernButton btnFocusAuto = null!, btnExpAuto = null!, btnWbAuto = null!, btnFlicker = null!;
        private ModernButton btnSpeedFine = null!, btnSpeedNorm = null!, btnSpeedFast = null!;
        private ModernButton btnPin = null!, btnPreviewToggle = null!, btnKeepAlive = null!;
        private Label lblStatus = null!, lblTelemetry = null!;
        private ModernButton btnUp = null!, btnDown = null!, btnLeft = null!, btnRight = null!, btnHome = null!;
        private ModernButton btnZoomIn = null!, btnZoomOut = null!;
        private readonly ModernButton[] _presetBtns = new ModernButton[4];
        private readonly ModernButton[] _storeBtns = new ModernButton[4];

        private bool _isPreviewOpen = false;
        private float _uiScale = 1.0f;
        private int _leftColWidth;

        // Системний трей
        private NotifyIcon _trayIcon = null!;

        // Таймери
        private readonly System.Windows.Forms.Timer _holdTimer = new() { Interval = 80 };
        private Action? _currentHoldAction;

        private readonly System.Windows.Forms.Timer _glideTimer = new() { Interval = 25 };
        private int _glideStep, _glideTotalSteps = 18;
        private PtzPosition _glideStart = new(0, 0, 100);
        private PtzPosition _glideTarget = new(0, 0, 100);

        private readonly System.Windows.Forms.Timer _keepAliveTimer = new() { Interval = 2000 };
        private bool _keepAliveActive = true;

        private readonly string _settingsFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ptz_state.json");
        private AppState _currentState = new();

        public Form1()
        {
            InitializeComponent();
            this.DoubleBuffered = true;
            this.KeyPreview = true;
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            _holdTimer.Tick += (s, e) => _currentHoldAction?.Invoke();
            _glideTimer.Tick += GlideTimer_Tick;
            _keepAliveTimer.Tick += KeepAliveTimer_Tick;

            LoadAppIcon();
            SetupTrayIcon();
            BuildResponsiveUI();
            RegisterGlobalHotkeys();
            LoadCameras();

            if (_keepAliveActive)
                _keepAliveTimer.Start();
        }

        private float ComputeEffectiveScale()
        {
            float dpiScale = this.DeviceDpi / 96f;
            float textScale = 1.0f;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility");
                if (key?.GetValue("TextScaleFactor") is int factor && factor >= 100)
                    textScale = factor / 100f;
            }
            catch { }

            return Math.Max(1.0f, dpiScale * Math.Max(1.0f, textScale * 0.92f));
        }

        private int S(int basePx) => (int)Math.Round(basePx * _uiScale);

        private Padding SPad(int left, int top, int right, int bottom) =>
            new(S(left), S(top), S(right), S(bottom));

        private Font UiFont(float sizePt, FontStyle style = FontStyle.Regular, string family = "Segoe UI") =>
            new(family, sizePt, style, GraphicsUnit.Point);

        private void LoadAppIcon()
        {
            string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icon.ico");
            if (File.Exists(iconPath))
            {
                try { this.Icon = new Icon(iconPath); } catch { }
            }
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            RebuildLayoutForCurrentScale();
        }

        private void RebuildLayoutForCurrentScale()
        {
            bool wasPreviewOpen = _isPreviewOpen;
            if (wasPreviewOpen) StopLivePreview();

            this.SuspendLayout();
            this.Controls.Clear();
            BuildResponsiveUI();
            if (_devices.Count > 0 && cmbCameras.SelectedIndex >= 0)
                SyncWithCameraAndLoadPresets();
            this.ResumeLayout(true);
            FitWindowToContent();

            if (wasPreviewOpen) StartLivePreview();
        }

        // --- 1. АДАПТИВНИЙ ІНТЕРФЕЙС AUREON BLUE ---
        private void BuildResponsiveUI()
        {
            _uiScale = ComputeEffectiveScale();

            this.Text = "AUREON PTZ PRO";
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = ColBgObsidian;
            this.ForeColor = ColTextPrimary;
            this.Font = UiFont(9F);

            this.Paint -= Form1_Paint;
            this.Paint += Form1_Paint;

            // Коренева таблиця (1 або 2 колонки залежно від того, чи відкрито відео)
            _rootGrid = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = ColBgObsidian,
                Padding = new Padding(S(14), S(8), S(14), S(12)),
                Margin = Padding.Empty
            };
            _rootGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _rootGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _rootGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _leftColWidth = S(432);

            // --- ЗАГОЛОВОК ВІКНА (TITLE BAR) ---
            _titleBar = new TableLayoutPanel
            {
                Dock = DockStyle.None,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(_leftColWidth, 0),
                MaximumSize = new Size(_leftColWidth, 0),
                ColumnCount = 5,
                RowCount = 1,
                BackColor = ColBgObsidian,
                Margin = new Padding(0, 0, 0, S(8)),
                Padding = new Padding(0, S(2), 0, S(2))
            };
            _titleBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // Бренд
            _titleBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // Бейдж PTZ
            _titleBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // Кнопка ВІДЕО
            _titleBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));  // Гнучкий простір
            _titleBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // Кнопки вікна
            _titleBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _titleBar.MouseDown += DragWindow_MouseDown;

            Label lblBrand = new()
            {
                Text = "A U R E O N",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Font = UiFont(11.5F, FontStyle.Bold),
                ForeColor = ColBlueBright,
                Margin = new Padding(S(2), S(4), S(6), S(4))
            };
            lblBrand.MouseDown += DragWindow_MouseDown;

            Label lblBadge = new()
            {
                Text = "PTZ",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Font = UiFont(7.5F, FontStyle.Bold),
                ForeColor = ColTextPrimary,
                BackColor = ColBlueAccent,
                Padding = new Padding(S(6), S(2), S(6), S(2)),
                Margin = new Padding(0, S(5), S(12), S(4))
            };
            lblBadge.MouseDown += DragWindow_MouseDown;

            btnPreviewToggle = CreateAureonButton("◉ ВІДЕО", S(94), S(30), surfaceBg: ColBgObsidian);
            btnPreviewToggle.Font = UiFont(8F, FontStyle.Bold);
            btnPreviewToggle.Anchor = AnchorStyles.Left;
            btnPreviewToggle.Margin = new Padding(0, S(2), S(8), S(2));
            btnPreviewToggle.Click += BtnPreviewToggle_Click;

            Panel dragSpacer = new()
            {
                Dock = DockStyle.Fill,
                MinimumSize = new Size(0, S(28)),
                BackColor = ColBgObsidian,
                Margin = Padding.Empty
            };
            dragSpacer.MouseDown += DragWindow_MouseDown;

            FlowLayoutPanel winBtnsFlow = new()
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Anchor = AnchorStyles.Right,
                BackColor = ColBgObsidian,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };

            btnPin = CreateWindowButton(ButtonGlyph.Pin);
            btnPin.Click += BtnPin_Click;

            ModernButton btnTray = CreateWindowButton(ButtonGlyph.Tray);
            btnTray.Click += (s, e) => MinimizeToTray();

            ModernButton btnMinimize = CreateWindowButton(ButtonGlyph.Minimize);
            btnMinimize.Click += (s, e) => this.WindowState = FormWindowState.Minimized;

            ModernButton btnClose = CreateWindowButton(ButtonGlyph.Close, isClose: true);
            btnClose.Click += (s, e) => this.Close();

            winBtnsFlow.Controls.AddRange(new Control[] { btnPin, btnTray, btnMinimize, btnClose });

            _titleBar.Controls.Add(lblBrand, 0, 0);
            _titleBar.Controls.Add(lblBadge, 1, 0);
            _titleBar.Controls.Add(btnPreviewToggle, 2, 0);
            _titleBar.Controls.Add(dragSpacer, 3, 0);
            _titleBar.Controls.Add(winBtnsFlow, 4, 0);

            _rootGrid.Controls.Add(_titleBar, 0, 0);

            // --- ЛІВА КОЛОНКА З КАРТКАМИ КЕРУВАННЯ ---
            _leftColumn = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 6,
                MinimumSize = new Size(_leftColWidth, 0),
                MaximumSize = new Size(_leftColWidth, 0),
                BackColor = ColBgObsidian,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            _leftColumn.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int r = 0; r < 6; r++)
                _leftColumn.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // 1. БЛОК: USB-ВІДЕОПРИСТРІЙ
            RoundedPanel pnlCamera = CreateCardPanel(marginBottom: S(10));
            TableLayoutPanel tblCam = CreateCardGrid(2, 2);
            tblCam.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            tblCam.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Label lblCamTitle = CreateSectionTitle("USB-ВІДЕОПРИСТРІЙ");
            lblCamTitle.Anchor = AnchorStyles.Left;

            btnKeepAlive = CreateAureonButton("🔒 УТРИМАТИ", S(116), S(26), isBlueAccent: _keepAliveActive);
            btnKeepAlive.Font = UiFont(7.5F, FontStyle.Bold);
            btnKeepAlive.Anchor = AnchorStyles.Right;
            btnKeepAlive.Margin = new Padding(S(8), 0, 0, S(8));
            btnKeepAlive.Click += BtnKeepAlive_Click;

            cmbCameras = new DarkComboBox
            {
                Dock = DockStyle.Fill,
                Font = UiFont(9.5F),
                BackColor = ColControlDark,
                ForeColor = ColTextPrimary,
                BorderColor = ColBorderSubtle,
                AccentColor = ColBlueBright,
                Margin = new Padding(0, 0, S(8), 0)
            };
            cmbCameras.SelectedIndexChanged += CmbCameras_SelectedIndexChanged;

            int camRowH = Math.Max(S(32), cmbCameras.PreferredHeight + S(4));
            cmbCameras.Height = camRowH;

            ModernButton btnRefresh = CreateAureonButton("", camRowH + S(4), camRowH);
            btnRefresh.Glyph = ButtonGlyph.Refresh;
            btnRefresh.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            btnRefresh.Margin = Padding.Empty;
            btnRefresh.Click += (s, e) => LoadCameras();

            tblCam.Controls.Add(lblCamTitle, 0, 0);
            tblCam.Controls.Add(btnKeepAlive, 1, 0);
            tblCam.Controls.Add(cmbCameras, 0, 1);
            tblCam.Controls.Add(btnRefresh, 1, 1);
            pnlCamera.Controls.Add(tblCam);
            _leftColumn.Controls.Add(pnlCamera, 0, 0);

            // 2. БЛОК: НАВЕДЕННЯ PAN/TILT
            RoundedPanel pnlPad = CreateCardPanel(marginBottom: S(10));
            TableLayoutPanel tblPadRoot = CreateCardGrid(1, 2);
            tblPadRoot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            TableLayoutPanel tblPadHeader = new()
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = ColCardSurface,
                Margin = new Padding(0, 0, 0, S(10))
            };
            tblPadHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            tblPadHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tblPadHeader.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            Label lblPadTitle = CreateSectionTitle("НАВЕДЕННЯ [СТРІЛКИ]");
            lblPadTitle.Anchor = AnchorStyles.Left;

            FlowLayoutPanel speedFlow = new()
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Anchor = AnchorStyles.Right,
                BackColor = ColCardSurface,
                Margin = Padding.Empty
            };

            btnSpeedFine = CreateAureonButton("ТОЧНО", S(68), S(26), isBlueAccent: _speedMultiplier == 1);
            btnSpeedNorm = CreateAureonButton("НОРМА", S(68), S(26), isBlueAccent: _speedMultiplier == 2);
            btnSpeedFast = CreateAureonButton("ШВИДКО", S(74), S(26), isBlueAccent: _speedMultiplier == 5);
            btnSpeedFine.Font = btnSpeedNorm.Font = btnSpeedFast.Font = UiFont(7.3F, FontStyle.Bold);
            btnSpeedFine.Margin = new Padding(0, 0, S(4), 0);
            btnSpeedNorm.Margin = new Padding(0, 0, S(4), 0);
            btnSpeedFast.Margin = Padding.Empty;

            btnSpeedFine.Click += (s, e) => SetSpeedMode(1);
            btnSpeedNorm.Click += (s, e) => SetSpeedMode(2);
            btnSpeedFast.Click += (s, e) => SetSpeedMode(5);

            speedFlow.Controls.AddRange(new Control[] { btnSpeedFine, btnSpeedNorm, btnSpeedFast });
            tblPadHeader.Controls.Add(lblPadTitle, 0, 0);
            tblPadHeader.Controls.Add(speedFlow, 1, 0);

            // Хрестовина 3x3 по центру з чіткими векторними стрілками
            int dpadBtnSize = S(58);
            int dpadGap = S(4);
            TableLayoutPanel dpadGrid = new()
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 3,
                Anchor = AnchorStyles.None,
                BackColor = ColCardSurface,
                Margin = new Padding(0, S(2), 0, S(4))
            };
            for (int c = 0; c < 3; c++) dpadGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (int r = 0; r < 3; r++) dpadGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            btnUp = CreateAureonButton("", dpadBtnSize, dpadBtnSize);
            btnUp.Glyph = ButtonGlyph.ArrowUp;

            btnDown = CreateAureonButton("", dpadBtnSize, dpadBtnSize);
            btnDown.Glyph = ButtonGlyph.ArrowDown;

            btnLeft = CreateAureonButton("", dpadBtnSize, dpadBtnSize);
            btnLeft.Glyph = ButtonGlyph.ArrowLeft;

            btnRight = CreateAureonButton("", dpadBtnSize, dpadBtnSize);
            btnRight.Glyph = ButtonGlyph.ArrowRight;

            btnHome = CreateAureonButton("", dpadBtnSize, dpadBtnSize, isBlueAccent: true);
            btnHome.Glyph = ButtonGlyph.Home;

            btnUp.Margin = new Padding(dpadGap);
            btnDown.Margin = new Padding(dpadGap);
            btnLeft.Margin = new Padding(dpadGap);
            btnRight.Margin = new Padding(dpadGap);
            btnHome.Margin = new Padding(dpadGap);

            BindHoldAction(btnUp, () => MoveCamera(CameraControlProperty.Tilt, 1));
            BindHoldAction(btnDown, () => MoveCamera(CameraControlProperty.Tilt, -1));
            BindHoldAction(btnLeft, () => MoveCamera(CameraControlProperty.Pan, -1));
            BindHoldAction(btnRight, () => MoveCamera(CameraControlProperty.Pan, 1));
            btnHome.Click += BtnHome_Click;

            dpadGrid.Controls.Add(btnUp, 1, 0);
            dpadGrid.Controls.Add(btnLeft, 0, 1);
            dpadGrid.Controls.Add(btnHome, 1, 1);
            dpadGrid.Controls.Add(btnRight, 2, 1);
            dpadGrid.Controls.Add(btnDown, 1, 2);

            tblPadRoot.Controls.Add(tblPadHeader, 0, 0);
            tblPadRoot.Controls.Add(dpadGrid, 0, 1);
            pnlPad.Controls.Add(tblPadRoot);
            pnlPad.MouseWheel += (s, e) => ChangeZoom(e.Delta > 0 ? 1 : -1);
            _leftColumn.Controls.Add(pnlPad, 0, 1);

            // 3. БЛОК: ЗУМ
            RoundedPanel pnlZoom = CreateCardPanel(marginBottom: S(10));
            TableLayoutPanel tblZoom = CreateCardGrid(3, 2);
            tblZoom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tblZoom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            tblZoom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Label lblZoomTitle = CreateSectionTitle("ЗУМ [+/- АБО КОЛІЩАТКО]");
            lblZoomTitle.Anchor = AnchorStyles.Left;

            lblZoomVal = new Label
            {
                Text = "100",
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                BackColor = ColCardSurface,
                Font = UiFont(8.2F, FontStyle.Bold, "Consolas"),
                ForeColor = ColBlueBright,
                Margin = new Padding(0, 0, 0, S(6))
            };

            btnZoomOut = CreateAureonButton("", S(40), S(32));
            btnZoomOut.Glyph = ButtonGlyph.Minus;
            btnZoomOut.Margin = new Padding(0, 0, S(8), 0);

            trkZoom = CreateModernSlider();
            trkZoom.ValueChanged += (s, e) =>
            {
                lblZoomVal.Text = $"{trkZoom.Value}";
                if (trkZoom.IsUserInteracting)
                {
                    _glideTimer.Stop();
                    SetCameraProp(CameraControlProperty.Zoom, trkZoom.Value, CameraControlFlags.Manual);
                }
            };

            btnZoomIn = CreateAureonButton("", S(40), S(32));
            btnZoomIn.Glyph = ButtonGlyph.Plus;
            btnZoomIn.Margin = new Padding(S(8), 0, 0, 0);

            BindHoldAction(btnZoomOut, () => ChangeZoom(-1));
            BindHoldAction(btnZoomIn, () => ChangeZoom(1));

            tblZoom.Controls.Add(lblZoomTitle, 0, 0);
            tblZoom.SetColumnSpan(lblZoomTitle, 2);
            tblZoom.Controls.Add(lblZoomVal, 2, 0);
            tblZoom.Controls.Add(btnZoomOut, 0, 1);
            tblZoom.Controls.Add(trkZoom, 1, 1);
            tblZoom.Controls.Add(btnZoomIn, 2, 1);
            pnlZoom.Controls.Add(tblZoom);
            _leftColumn.Controls.Add(pnlZoom, 0, 2);

            // 4. БЛОК: ОПТИКА ТА ЕКСПОЗИЦІЯ СЕНСОРА
            RoundedPanel pnlOptics = CreateCardPanel(marginBottom: S(10));
            TableLayoutPanel tblOptics = CreateCardGrid(4, 5);
            tblOptics.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // Назва параметра
            tblOptics.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // Кнопка АВТО
            tblOptics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));  // Слайдер
            tblOptics.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // Значення

            Label lblOpticsTitle = CreateSectionTitle("ОПТИКА ТА ЕКСПОЗИЦІЯ СЕНСОРА");
            lblOpticsTitle.Anchor = AnchorStyles.Left;

            btnFlicker = CreateAureonButton("50 Гц", S(62), S(26));
            btnFlicker.Font = UiFont(7.6F, FontStyle.Bold);
            btnFlicker.Anchor = AnchorStyles.Right;
            btnFlicker.Margin = new Padding(S(8), 0, 0, S(8));
            btnFlicker.Click += BtnFlicker_Click;

            tblOptics.Controls.Add(lblOpticsTitle, 0, 0);
            tblOptics.SetColumnSpan(lblOpticsTitle, 3);
            tblOptics.Controls.Add(btnFlicker, 3, 0);

            // Рядок 1: ФОКУС
            btnFocusAuto = CreateAureonButton("АВТО", S(60), S(28), isBlueAccent: true);
            btnFocusAuto.Font = UiFont(7.6F, FontStyle.Bold);
            trkFocus = CreateModernSlider();
            lblFocusVal = CreateValueLabel("AUTO");
            AddOpticsRow(tblOptics, 1, "ФОКУС", btnFocusAuto, trkFocus, lblFocusVal);

            btnFocusAuto.Click += (s, e) => ToggleCameraAuto(CameraControlProperty.Focus, btnFocusAuto, trkFocus, lblFocusVal);
            trkFocus.ValueChanged += (s, e) =>
            {
                if (trkFocus.IsUserInteracting)
                {
                    SetAutoButtonVisual(btnFocusAuto, false);
                    SetCameraProp(CameraControlProperty.Focus, trkFocus.Value, CameraControlFlags.Manual);
                }
                if (!IsButtonActive(btnFocusAuto)) lblFocusVal.Text = trkFocus.Value.ToString();
            };

            // Рядок 2: ЕКСПОЗИЦІЯ
            btnExpAuto = CreateAureonButton("АВТО", S(60), S(28), isBlueAccent: true);
            btnExpAuto.Font = UiFont(7.6F, FontStyle.Bold);
            trkExposure = CreateModernSlider();
            lblExpVal = CreateValueLabel("AUTO");
            AddOpticsRow(tblOptics, 2, "ЕКСПОЗИЦІЯ", btnExpAuto, trkExposure, lblExpVal);

            btnExpAuto.Click += (s, e) => ToggleCameraAuto(CameraControlProperty.Exposure, btnExpAuto, trkExposure, lblExpVal);
            trkExposure.ValueChanged += (s, e) =>
            {
                if (trkExposure.IsUserInteracting)
                {
                    SetAutoButtonVisual(btnExpAuto, false);
                    SetCameraProp(CameraControlProperty.Exposure, trkExposure.Value, CameraControlFlags.Manual);
                }
                if (!IsButtonActive(btnExpAuto)) lblExpVal.Text = trkExposure.Value.ToString();
            };

            // Рядок 3: БІЛИЙ (WB)
            btnWbAuto = CreateAureonButton("АВТО", S(60), S(28), isBlueAccent: true);
            btnWbAuto.Font = UiFont(7.6F, FontStyle.Bold);
            trkWb = CreateModernSlider();
            lblWbVal = CreateValueLabel("AUTO");
            AddOpticsRow(tblOptics, 3, "БІЛИЙ (WB)", btnWbAuto, trkWb, lblWbVal);

            btnWbAuto.Click += (s, e) => ToggleVideoAuto(VideoProcAmpProperty.WhiteBalance, btnWbAuto, trkWb, lblWbVal);
            trkWb.ValueChanged += (s, e) =>
            {
                if (trkWb.IsUserInteracting)
                {
                    SetAutoButtonVisual(btnWbAuto, false);
                    SetVideoProp(VideoProcAmpProperty.WhiteBalance, trkWb.Value, VideoProcAmpFlags.Manual);
                }
                if (!IsButtonActive(btnWbAuto)) lblWbVal.Text = $"{trkWb.Value}K";
            };

            Label lblOpticsHint = new()
            {
                Text = "Ручний режим блокує автопідстройку під час відеозустрічей",
                AutoSize = true,
                BackColor = ColCardSurface,
                Font = UiFont(7.6F, FontStyle.Regular),
                ForeColor = ColTextMuted,
                Margin = new Padding(0, S(6), 0, 0)
            };
            tblOptics.Controls.Add(lblOpticsHint, 0, 4);
            tblOptics.SetColumnSpan(lblOpticsHint, 4);

            pnlOptics.Controls.Add(tblOptics);
            _leftColumn.Controls.Add(pnlOptics, 0, 3);

            // 5. БЛОК: 4 ПРЕСЕТИ
            RoundedPanel pnlPresets = CreateCardPanel(marginBottom: S(8));
            TableLayoutPanel tblPresets = CreateCardGrid(4, 2);
            for (int c = 0; c < 4; c++)
                tblPresets.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));

            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                int rightMargin = i < 3 ? S(6) : 0;

                _presetBtns[i] = CreateAureonButton($"ПОЗ. 0{i + 1}", S(84), S(38), isBlueAccent: true);
                _presetBtns[i].Dock = DockStyle.Fill;
                _presetBtns[i].Font = UiFont(8F, FontStyle.Bold);
                _presetBtns[i].Margin = new Padding(0, 0, rightMargin, S(6));
                _presetBtns[i].Click += (s, e) => StartSmoothGlideToPreset(idx);
                _presetBtns[i].DoubleClick += (s, e) => RenamePreset(idx);

                _storeBtns[i] = CreateAureonButton("ЗБЕРЕГТИ", S(84), S(26));
                _storeBtns[i].Dock = DockStyle.Fill;
                _storeBtns[i].Font = UiFont(7.2F, FontStyle.Bold);
                _storeBtns[i].ForeColor = ColTextMuted;
                _storeBtns[i].Margin = new Padding(0, 0, rightMargin, 0);
                _storeBtns[i].Click += (s, e) => SavePreset(idx);

                tblPresets.Controls.Add(_presetBtns[i], i, 0);
                tblPresets.Controls.Add(_storeBtns[i], i, 1);
            }

            pnlPresets.Controls.Add(tblPresets);
            _leftColumn.Controls.Add(pnlPresets, 0, 4);

            // 6. НИЖНЯ ПАНЕЛЬ ТЕЛЕМЕТРІЇ
            TableLayoutPanel tblStatus = new()
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = ColBgObsidian,
                Margin = new Padding(S(2), S(2), S(2), 0),
                Padding = Padding.Empty
            };
            tblStatus.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            tblStatus.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tblStatus.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            lblStatus = new Label
            {
                Text = "ОЧІКУВАННЯ",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                BackColor = ColBgObsidian,
                ForeColor = ColBlueBright,
                Font = UiFont(8.2F, FontStyle.Bold),
                Margin = Padding.Empty
            };

            lblTelemetry = new Label
            {
                Text = "П:0  Н:0  З:100",
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                BackColor = ColBgObsidian,
                ForeColor = ColTextMuted,
                Font = UiFont(8.5F, FontStyle.Regular, "Consolas"),
                Margin = new Padding(S(12), 0, 0, 0)
            };

            tblStatus.Controls.Add(lblStatus, 0, 0);
            tblStatus.Controls.Add(lblTelemetry, 1, 0);
            _leftColumn.Controls.Add(tblStatus, 0, 5);

            _rootGrid.Controls.Add(_leftColumn, 0, 1);

            // --- ПРАВА ПАНЕЛЬ ЖИВОГО ВІДЕОПОТОКУ (СТВОРЮЄМО І ДОДАЄМО ТІЛЬКИ КОЛИ ВІДКРИТО) ---
            _pnlVideoContainer = CreateCardPanel(marginBottom: 0);
            _pnlVideoContainer.Margin = new Padding(S(12), 0, 0, 0);

            TableLayoutPanel tblVideo = CreateCardGrid(1, 4);
            tblVideo.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Label lblVideoTitle = CreateSectionTitle("МОНІТОР СЕНСОРА // 16:9 LIVE PREVIEW");
            lblVideoTitle.Margin = new Padding(0, 0, 0, S(12));

            int screenW = S(640);
            int screenH = S(360);
            _pnlScreenFrame = new Panel
            {
                Size = new Size(screenW + 2, screenH + 2),
                MinimumSize = new Size(screenW + 2, screenH + 2),
                BackColor = Color.Black,
                Margin = new Padding(0, 0, 0, S(12))
            };
            _pnlScreenFrame.Paint += (s, e) =>
            {
                using Pen p = new(ColBlueAccent, 1);
                e.Graphics.DrawRectangle(p, 0, 0, _pnlScreenFrame.Width - 1, _pnlScreenFrame.Height - 1);
            };

            _pnlVideoScreen = new Panel
            {
                Location = new Point(1, 1),
                Size = new Size(screenW, screenH),
                BackColor = Color.Black
            };
            _pnlScreenFrame.Controls.Add(_pnlVideoScreen);

            Label lblVideoHint = new()
            {
                Text = "Підказка: використовуйте стрілки клавіатури або колесо миші для точного кадрування.",
                AutoSize = true,
                MaximumSize = new Size(screenW, 0),
                BackColor = ColCardSurface,
                Font = UiFont(8.2F, FontStyle.Regular),
                ForeColor = ColTextMuted,
                Margin = new Padding(0, 0, 0, S(10))
            };

            Label lblVideoNote = new()
            {
                Text = "⚠ Вимкніть «◉ ВІДЕО» перед початком дзвінка в Zoom / Teams",
                AutoSize = true,
                MaximumSize = new Size(screenW, 0),
                BackColor = ColCardSurface,
                Font = UiFont(8.2F, FontStyle.Bold),
                ForeColor = ColBlueBright,
                Margin = Padding.Empty
            };

            tblVideo.Controls.Add(lblVideoTitle, 0, 0);
            tblVideo.Controls.Add(_pnlScreenFrame, 0, 1);
            tblVideo.Controls.Add(lblVideoHint, 0, 2);
            tblVideo.Controls.Add(lblVideoNote, 0, 3);
            _pnlVideoContainer.Controls.Add(tblVideo);

            if (_isPreviewOpen)
                AttachVideoPanelToGrid(true);

            this.Controls.Add(_rootGrid);
            FitWindowToContent();
        }

        private void AttachVideoPanelToGrid(bool attach)
        {
            if (_rootGrid == null) return;
            _rootGrid.SuspendLayout();
            if (attach)
            {
                if (_rootGrid.ColumnCount < 2)
                {
                    _rootGrid.ColumnCount = 2;
                    _rootGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                }
                _rootGrid.SetColumnSpan(_titleBar, 2);
                if (!_rootGrid.Controls.Contains(_pnlVideoContainer))
                    _rootGrid.Controls.Add(_pnlVideoContainer, 1, 1);
            }
            else
            {
                if (_rootGrid.Controls.Contains(_pnlVideoContainer))
                    _rootGrid.Controls.Remove(_pnlVideoContainer);
                _rootGrid.SetColumnSpan(_titleBar, 1);
                if (_rootGrid.ColumnStyles.Count > 1)
                    _rootGrid.ColumnStyles.RemoveAt(1);
                _rootGrid.ColumnCount = 1;
            }
            _rootGrid.ResumeLayout(true);
        }

        private void FitWindowToContent()
        {
            if (_rootGrid == null || _leftColumn == null || _titleBar == null) return;

            _leftColumn.PerformLayout();
            int contentWidth = _leftColumn.Width;

            if (_isPreviewOpen && _pnlVideoContainer != null)
            {
                _pnlVideoContainer.PerformLayout();
                contentWidth += _pnlVideoContainer.Margin.Left + _pnlVideoContainer.Width;
            }

            _titleBar.MinimumSize = new Size(contentWidth, 0);
            _titleBar.MaximumSize = new Size(contentWidth, 0);
            _titleBar.PerformLayout();
            _rootGrid.PerformLayout();

            int totalWidth = _rootGrid.Padding.Horizontal + contentWidth;
            int bodyHeight = _isPreviewOpen && _pnlVideoContainer != null
                ? Math.Max(_leftColumn.Height, _pnlVideoContainer.Height)
                : _leftColumn.Height;
            int totalHeight = _rootGrid.Padding.Vertical + _titleBar.Height + _titleBar.Margin.Vertical + bodyHeight;

            this.ClientSize = new Size(totalWidth, totalHeight);
            this.Invalidate();
        }

        private void Form1_Paint(object? sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using Pen borderPen = new(ColBorderSubtle, 1);
            e.Graphics.DrawRectangle(borderPen, 0, 0, this.Width - 1, this.Height - 1);

            if (this.Width > 4)
            {
                using LinearGradientBrush grad = new(
                    new Rectangle(1, 1, this.Width - 2, S(3)),
                    ColBlueAccent,
                    ColBlueBright,
                    LinearGradientMode.Horizontal);
                e.Graphics.FillRectangle(grad, 1, 1, this.Width - 2, S(3));
            }
        }

        private void AddOpticsRow(TableLayoutPanel tbl, int row, string labelText, ModernButton autoBtn, ModernSlider slider, Label valLabel)
        {
            Label lbl = new()
            {
                Text = labelText,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                BackColor = ColCardSurface,
                ForeColor = ColTextMuted,
                Font = UiFont(8F, FontStyle.Bold),
                Margin = new Padding(0, S(6), S(10), S(6))
            };

            autoBtn.Anchor = AnchorStyles.Left;
            autoBtn.Margin = new Padding(0, S(3), S(10), S(3));

            slider.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            slider.Margin = new Padding(0, S(3), S(8), S(3));

            valLabel.Anchor = AnchorStyles.Right;
            valLabel.Margin = new Padding(0, S(6), 0, S(6));

            tbl.Controls.Add(lbl, 0, row);
            tbl.Controls.Add(autoBtn, 1, row);
            tbl.Controls.Add(slider, 2, row);
            tbl.Controls.Add(valLabel, 3, row);
        }

        private Label CreateValueLabel(string initialText) => new()
        {
            Text = initialText,
            AutoSize = true,
            MinimumSize = new Size(S(46), 0),
            TextAlign = ContentAlignment.MiddleRight,
            BackColor = ColCardSurface,
            Font = UiFont(8F, FontStyle.Bold, "Consolas"),
            ForeColor = ColBlueBright
        };

        private ModernSlider CreateModernSlider() => new()
        {
            Height = S(28),
            MinimumSize = new Size(S(130), S(28)),
            SurfaceColor = ColCardSurface,
            TrackColor = ColControlDark,
            FillColor = ColBlueAccent,
            ThumbColor = ColBlueBright,
            ThumbBorderColor = ColBgObsidian
        };

        private TableLayoutPanel CreateCardGrid(int cols, int rows)
        {
            TableLayoutPanel tbl = new()
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = cols,
                RowCount = rows,
                BackColor = ColCardSurface,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            for (int r = 0; r < rows; r++)
                tbl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return tbl;
        }

        private Label CreateSectionTitle(string text) => new()
        {
            Text = text,
            AutoSize = true,
            BackColor = ColCardSurface,
            Font = UiFont(7.8F, FontStyle.Bold),
            ForeColor = ColTextMuted,
            Margin = new Padding(0, 0, 0, S(6))
        };

        private RoundedPanel CreateCardPanel(int marginBottom) => new()
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            CornerRadius = S(10),
            OuterBackColor = ColBgObsidian,
            FillColor = ColCardSurface,
            BorderColor = ColBorderSubtle,
            Padding = SPad(14, 12, 14, 12),
            Margin = new Padding(0, 0, 0, marginBottom)
        };

        private ModernButton CreateWindowButton(ButtonGlyph glyph, bool isClose = false)
        {
            int size = S(32);
            ModernButton btn = new()
            {
                Text = "",
                Glyph = glyph,
                Size = new Size(size, S(30)),
                MinimumSize = new Size(size, S(30)),
                CornerRadius = S(6),
                SurfaceColor = ColBgObsidian,
                NormalBackColor = ColBgObsidian,
                HoverBackColor = isClose ? Color.FromArgb(190, 45, 58) : ColControlHover,
                NormalBorderColor = ColBgObsidian,
                HoverBorderColor = isClose ? Color.FromArgb(220, 60, 75) : ColBorderSubtle,
                NormalForeColor = ColTextMuted,
                HoverForeColor = Color.White,
                Font = UiFont(9.5F, FontStyle.Bold),
                Margin = new Padding(S(2), 0, 0, 0)
            };
            return btn;
        }

        private ModernButton CreateAureonButton(string text, int minW, int minH, bool isBlueAccent = false, Color? surfaceBg = null)
        {
            int finalW = minW;
            int finalH = minH;
            if (!string.IsNullOrEmpty(text))
            {
                Size measured = TextRenderer.MeasureText(text, UiFont(8.5F, FontStyle.Bold));
                finalW = Math.Max(minW, measured.Width + S(18));
                finalH = Math.Max(minH, measured.Height + S(10));
            }

            ModernButton btn = new()
            {
                Text = text,
                Size = new Size(finalW, finalH),
                MinimumSize = new Size(finalW, finalH),
                CornerRadius = S(7),
                SurfaceColor = surfaceBg ?? ColCardSurface,
                IsAccentActive = isBlueAccent,
                NormalBackColor = isBlueAccent ? ColBlueActiveFill : ColControlDark,
                HoverBackColor = isBlueAccent ? Color.FromArgb(28, 60, 110) : ColControlHover,
                NormalBorderColor = isBlueAccent ? ColBlueAccent : ColBorderSubtle,
                HoverBorderColor = ColBlueBright,
                NormalForeColor = isBlueAccent ? ColBlueBright : ColTextPrimary,
                HoverForeColor = Color.White,
                Font = UiFont(8.5F, FontStyle.Bold)
            };
            return btn;
        }

        private static bool IsButtonActive(ModernButton btn) => btn.IsAccentActive;

        private void SetAutoButtonVisual(ModernButton btn, bool isActive)
        {
            btn.IsAccentActive = isActive;
            btn.NormalBackColor = isActive ? ColBlueActiveFill : ColControlDark;
            btn.HoverBackColor = isActive ? Color.FromArgb(28, 60, 110) : ColControlHover;
            btn.NormalForeColor = isActive ? ColBlueBright : ColTextMuted;
            btn.NormalBorderColor = isActive ? ColBlueAccent : ColBorderSubtle;
            btn.Invalidate();
        }

        // --- СИСТЕМНИЙ ТРЕЙ ТА ГАРЯЧІ КЛАВІШІ ---
        private void SetupTrayIcon()
        {
            ContextMenuStrip trayMenu = new();
            trayMenu.Items.Add("Відкрити пульт AUREON", null, (s, e) => RestoreFromTray());
            trayMenu.Items.Add(new ToolStripSeparator());
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                trayMenu.Items.Add($"Позиція 0{i + 1} (Ctrl+Alt+{i + 1})", null, (s, e) => StartSmoothGlideToPreset(idx));
            }
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Вихід", null, (s, e) => this.Close());

            Icon trayIco = SystemIcons.Application;
            string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icon.ico");
            if (File.Exists(iconPath))
            {
                try { trayIco = new Icon(iconPath); } catch { }
            }

            _trayIcon = new NotifyIcon
            {
                Text = "AUREON PTZ PRO — Керування камерою",
                Icon = trayIco,
                ContextMenuStrip = trayMenu,
                Visible = false
            };
            _trayIcon.DoubleClick += (s, e) => RestoreFromTray();
        }

        private void MinimizeToTray()
        {
            if (_isPreviewOpen) StopLivePreview();
            this.Hide();
            _trayIcon.Visible = true;
            _trayIcon.ShowBalloonTip(1500, "AUREON PTZ PRO", "Пульт згорнуто в трей. Гарячі клавіші Ctrl+Alt+1..4 активні.", ToolTipIcon.Info);
        }

        private void RestoreFromTray()
        {
            this.Show();
            this.WindowState = FormWindowState.Normal;
            this.Activate();
            _trayIcon.Visible = false;
        }

        private void RegisterGlobalHotkeys()
        {
            for (int i = 0; i < 4; i++)
                RegisterHotKey(this.Handle, 900 + i, MOD_CONTROL | MOD_ALT, (uint)(Keys.D1 + i));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id >= 900 && id <= 903)
                    StartSmoothGlideToPreset(id - 900);
            }
            base.WndProc(ref m);
        }

        // --- ЖИВИЙ ВІДЕОПОТІК ЧЕРЕЗ DIRECTSHOW (IVideoWindow 16:9) ---
        private void BtnPreviewToggle_Click(object? sender, EventArgs e)
        {
            if (_isPreviewOpen)
                StopLivePreview();
            else
                StartLivePreview();
        }

        private void StartLivePreview()
        {
            if (cmbCameras.SelectedIndex < 0 || cmbCameras.SelectedIndex >= _devices.Count) return;

            try
            {
                var selected = _devices[cmbCameras.SelectedIndex];
                var preview = DirectShowHelper.StartVideoPreview(selected.Moniker, _pnlVideoScreen.Handle, _pnlVideoScreen.Width, _pnlVideoScreen.Height);

                if (preview.Graph != null && preview.MediaControl != null)
                {
                    _graphBuilder = preview.Graph;
                    _mediaControl = preview.MediaControl;
                    _videoWindow = preview.VideoWindow;

                    _isPreviewOpen = true;
                    AttachVideoPanelToGrid(true);
                    FitWindowToContent();
                    SetAutoButtonVisual(btnPreviewToggle, true);
                    lblStatus.Text = "МОНІТОР 16:9 АКТИВНИЙ";
                }
                else
                {
                    lblStatus.Text = "КАМЕРА ЗАЙНЯТА ІНШОЮ ПРОГРАМОЮ";
                }
            }
            catch
            {
                StopLivePreview();
                lblStatus.Text = "ПОМИЛКА ЗАПУСКУ ВІДЕОПОТОКУ";
            }
        }

        private void StopLivePreview()
        {
            if (_mediaControl != null)
            {
                try { _mediaControl.Stop(); } catch { }
                Marshal.ReleaseComObject(_mediaControl);
                _mediaControl = null;
            }
            if (_videoWindow != null)
            {
                try
                {
                    _videoWindow.put_Visible(0);
                    _videoWindow.put_Owner(IntPtr.Zero);
                }
                catch { }
                Marshal.ReleaseComObject(_videoWindow);
                _videoWindow = null;
            }
            if (_graphBuilder != null)
            {
                Marshal.ReleaseComObject(_graphBuilder);
                _graphBuilder = null;
            }

            _isPreviewOpen = false;
            AttachVideoPanelToGrid(false);
            FitWindowToContent();
            SetAutoButtonVisual(btnPreviewToggle, false);
            lblStatus.Text = "ВІДЕОПОТІК ЗВІЛЬНЕНО";
        }

        // --- УТРИМАННЯ ЗУМУ ТА КАДРУ (KEEP-ALIVE) ---
        private void BtnKeepAlive_Click(object? sender, EventArgs e)
        {
            _keepAliveActive = !_keepAliveActive;
            SetAutoButtonVisual(btnKeepAlive, _keepAliveActive);
            if (_keepAliveActive)
            {
                _keepAliveTimer.Start();
                lblStatus.Text = "ФІКСАЦІЯ КАДРУ І ЗУМУ УВІМКНЕНА";
            }
            else
            {
                _keepAliveTimer.Stop();
                lblStatus.Text = "ФІКСАЦІЯ КАДРУ ВИМКНЕНА";
            }
        }

        private void KeepAliveTimer_Tick(object? sender, EventArgs e)
        {
            if (_cameraControl == null || _glideTimer.Enabled) return;

            if (_panRange.Supported && _cameraControl.Get(CameraControlProperty.Pan, out int p, out _) == 0)
                _cameraControl.Set(CameraControlProperty.Pan, p, CameraControlFlags.Manual);
            if (_tiltRange.Supported && _cameraControl.Get(CameraControlProperty.Tilt, out int t, out _) == 0)
                _cameraControl.Set(CameraControlProperty.Tilt, t, CameraControlFlags.Manual);
            if (_zoomRange.Supported && _cameraControl.Get(CameraControlProperty.Zoom, out int z, out _) == 0)
                _cameraControl.Set(CameraControlProperty.Zoom, z, CameraControlFlags.Manual);
        }

        // --- ПЛАВНИЙ НАЇЗД НА ПРЕСЕТ (SMOOTH GLIDE) ---
        private void StartSmoothGlideToPreset(int index)
        {
            if (_cameraControl == null || index < 0 || index >= _currentState.Presets.Length) return;

            _cameraControl.Get(CameraControlProperty.Pan, out int curP, out _);
            _cameraControl.Get(CameraControlProperty.Tilt, out int curT, out _);
            _cameraControl.Get(CameraControlProperty.Zoom, out int curZ, out _);

            _glideStart = new PtzPosition(curP, curT, curZ);
            _glideTarget = _currentState.Presets[index];
            _glideStep = 0;

            lblStatus.Text = $"НАВЕДЕННЯ: {_glideTarget.Name.ToUpper()}";
            _glideTimer.Start();
        }

        private void GlideTimer_Tick(object? sender, EventArgs e)
        {
            if (_cameraControl == null) { _glideTimer.Stop(); return; }

            _glideStep++;
            double t = (double)_glideStep / _glideTotalSteps;
            double ease = t * t * (3.0 - 2.0 * t);

            int nextP = (int)Math.Round(_glideStart.Pan + (_glideTarget.Pan - _glideStart.Pan) * ease);
            int nextT = (int)Math.Round(_glideStart.Tilt + (_glideTarget.Tilt - _glideStart.Tilt) * ease);
            int nextZ = (int)Math.Round(_glideStart.Zoom + (_glideTarget.Zoom - _glideStart.Zoom) * ease);

            if (_panRange.Supported)
                _cameraControl.Set(CameraControlProperty.Pan, Math.Clamp(nextP, _panRange.Min, _panRange.Max), CameraControlFlags.Manual);
            if (_tiltRange.Supported)
                _cameraControl.Set(CameraControlProperty.Tilt, Math.Clamp(nextT, _tiltRange.Min, _tiltRange.Max), CameraControlFlags.Manual);
            if (_zoomRange.Supported)
            {
                int clampedZ = Math.Clamp(nextZ, _zoomRange.Min, _zoomRange.Max);
                _cameraControl.Set(CameraControlProperty.Zoom, clampedZ, CameraControlFlags.Manual);
                trkZoom.Value = clampedZ;
            }

            UpdateTelemetry();

            if (_glideStep >= _glideTotalSteps)
            {
                _glideTimer.Stop();
                lblStatus.Text = $"АКТИВНО: {_glideTarget.Name.ToUpper()}";
            }
        }

        // --- ПЕРЕЙМЕНУВАННЯ ПРЕСЕТІВ ---
        private void RenamePreset(int index)
        {
            string currentName = _currentState.Presets[index].Name;
            using Form prompt = new()
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.CenterParent,
                BackColor = ColCardSurface,
                ForeColor = ColTextPrimary,
                Padding = SPad(16, 14, 16, 14)
            };
            prompt.Paint += (s, e) =>
            {
                using Pen p = new(ColBlueAccent, 1);
                e.Graphics.DrawRectangle(p, 0, 0, prompt.Width - 1, prompt.Height - 1);
            };

            TableLayoutPanel tbl = new()
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 3,
                BackColor = ColCardSurface
            };
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            tbl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            tbl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            tbl.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            Label lbl = new()
            {
                Text = $"НАЗВА ПОЗИЦІЇ 0{index + 1}:",
                AutoSize = true,
                BackColor = ColCardSurface,
                ForeColor = ColBlueBright,
                Font = UiFont(8.5F, FontStyle.Bold),
                Margin = new Padding(0, 0, 0, S(8))
            };
            TextBox txt = new()
            {
                Text = currentName,
                MinimumSize = new Size(S(260), S(28)),
                Dock = DockStyle.Fill,
                MaxLength = 12,
                BackColor = ColControlDark,
                ForeColor = ColTextPrimary,
                Font = UiFont(9.5F),
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 0, 0, S(12))
            };
            ModernButton btnOk = CreateAureonButton("ЗБЕРЕГТИ", S(120), S(32), isBlueAccent: true);
            btnOk.Dock = DockStyle.Fill;
            btnOk.Margin = new Padding(0, 0, S(6), 0);

            ModernButton btnCancel = CreateAureonButton("СКАСУВАТИ", S(120), S(32));
            btnCancel.Dock = DockStyle.Fill;
            btnCancel.Margin = new Padding(S(6), 0, 0, 0);

            btnOk.Click += (s, e) => { prompt.DialogResult = DialogResult.OK; prompt.Close(); };
            btnCancel.Click += (s, e) => { prompt.DialogResult = DialogResult.Cancel; prompt.Close(); };
            prompt.AcceptButton = btnOk;
            prompt.CancelButton = btnCancel;

            tbl.Controls.Add(lbl, 0, 0);
            tbl.SetColumnSpan(lbl, 2);
            tbl.Controls.Add(txt, 0, 1);
            tbl.SetColumnSpan(txt, 2);
            tbl.Controls.Add(btnOk, 0, 2);
            tbl.Controls.Add(btnCancel, 1, 2);
            prompt.Controls.Add(tbl);

            if (prompt.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(txt.Text))
            {
                string newName = txt.Text.Trim().ToUpper();
                var old = _currentState.Presets[index];
                _currentState.Presets[index] = old with { Name = newName };
                _presetBtns[index].Text = newName;
                SaveStateToFile();
                lblStatus.Text = $"ПЕРЕЙМЕНОВАНО НА «{newName}»";
            }
        }

        // --- КЕРУВАННЯ З КЛАВІАТУРИ ---
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Up: MoveCamera(CameraControlProperty.Tilt, 1); return true;
                case Keys.Down: MoveCamera(CameraControlProperty.Tilt, -1); return true;
                case Keys.Left: MoveCamera(CameraControlProperty.Pan, -1); return true;
                case Keys.Right: MoveCamera(CameraControlProperty.Pan, 1); return true;
                case Keys.Add:
                case Keys.Oemplus: ChangeZoom(1); return true;
                case Keys.Subtract:
                case Keys.OemMinus: ChangeZoom(-1); return true;
                case Keys.Home: BtnHome_Click(this, EventArgs.Empty); return true;
                case Keys.D1:
                case Keys.NumPad1: StartSmoothGlideToPreset(0); return true;
                case Keys.D2:
                case Keys.NumPad2: StartSmoothGlideToPreset(1); return true;
                case Keys.D3:
                case Keys.NumPad3: StartSmoothGlideToPreset(2); return true;
                case Keys.D4:
                case Keys.NumPad4: StartSmoothGlideToPreset(3); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void BtnPin_Click(object? sender, EventArgs e)
        {
            this.TopMost = !this.TopMost;
            btnPin.IsAccentActive = this.TopMost;
            btnPin.NormalForeColor = this.TopMost ? ColBlueBright : ColTextMuted;
            btnPin.NormalBackColor = this.TopMost ? ColBlueActiveFill : ColBgObsidian;
            btnPin.NormalBorderColor = this.TopMost ? ColBlueAccent : ColBgObsidian;
            btnPin.Invalidate();
            lblStatus.Text = this.TopMost ? "ЗАКРІПЛЕНО ПОВЕРХ ВІКОН" : "ЗВИЧАЙНИЙ РЕЖИМ ВІКНА";
        }

        private void SetSpeedMode(int multiplier)
        {
            _speedMultiplier = multiplier;
            SetAutoButtonVisual(btnSpeedFine, multiplier == 1);
            SetAutoButtonVisual(btnSpeedNorm, multiplier == 2);
            SetAutoButtonVisual(btnSpeedFast, multiplier == 5);
            lblStatus.Text = multiplier == 1 ? "ШВИДКІСТЬ: ТОЧНО" : multiplier == 2 ? "ШВИДКІСТЬ: НОРМА" : "ШВИДКІСТЬ: ШВИДКО";
        }

        private void DragWindow_MouseDown(object? sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(this.Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
            }
        }

        private void BindHoldAction(ModernButton btn, Action action)
        {
            btn.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                _glideTimer.Stop();
                action();
                _currentHoldAction = action;
                _holdTimer.Start();
            };
            btn.MouseUp += (s, e) => { _holdTimer.Stop(); _currentHoldAction = null; };
            btn.MouseLeave += (s, e) => { _holdTimer.Stop(); _currentHoldAction = null; };
        }

        // --- 2. ПІДКЛЮЧЕННЯ ДО КАМЕРИ ---
        private void LoadCameras()
        {
            _devices = DirectShowHelper.GetVideoInputDevices();
            cmbCameras.Items.Clear();

            foreach (var dev in _devices)
                cmbCameras.Items.Add(dev.Name);

            int logiIdx = _devices.FindIndex(d =>
                d.Name.Contains("Logitech", StringComparison.OrdinalIgnoreCase) ||
                d.Name.Contains("Rally", StringComparison.OrdinalIgnoreCase));

            if (logiIdx >= 0)
                cmbCameras.SelectedIndex = logiIdx;
            else if (cmbCameras.Items.Count > 0)
                cmbCameras.SelectedIndex = 0;
            else
                lblStatus.Text = "USB-СЕНСОР НЕ ЗНАЙДЕНО";
        }

        private void CmbCameras_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (cmbCameras.SelectedIndex < 0) return;
            if (_isPreviewOpen) StopLivePreview();
            ReleaseCameraSafely();

            var selected = _devices[cmbCameras.SelectedIndex];
            var interfaces = DirectShowHelper.GetCameraInterfaces(selected.Moniker);
            _cameraControl = interfaces.CameraControl;
            _videoProcAmp = interfaces.VideoProcAmp;

            if (_cameraControl != null)
            {
                ReadAllCapabilities();
                SyncWithCameraAndLoadPresets();
                lblStatus.Text = "USB-ЗВ'ЯЗОК АКТИВНИЙ";
            }
            else
            {
                lblStatus.Text = "НЕМАЄ ПІДТРИМКИ UVC PTZ";
            }
        }

        private void ReadAllCapabilities()
        {
            _panRange = GetCamRange(CameraControlProperty.Pan);
            _tiltRange = GetCamRange(CameraControlProperty.Tilt);
            _zoomRange = GetCamRange(CameraControlProperty.Zoom);
            _focusRange = GetCamRange(CameraControlProperty.Focus);
            _exposureRange = GetCamRange(CameraControlProperty.Exposure);
            _wbRange = GetVidRange(VideoProcAmpProperty.WhiteBalance);

            ConfigureSlider(trkZoom, _zoomRange);
            ConfigureSlider(trkFocus, _focusRange);
            ConfigureSlider(trkExposure, _exposureRange);
            ConfigureSlider(trkWb, _wbRange);
        }

        private ParamRange GetCamRange(CameraControlProperty prop)
        {
            if (_cameraControl != null && _cameraControl.GetRange(prop, out int min, out int max, out int step, out int def, out var flags) == 0)
                return new ParamRange(true, min, max, Math.Max(1, step), def, flags.HasFlag(CameraControlFlags.Auto));
            return new ParamRange(false, 0, 0, 1, 0, false);
        }

        private ParamRange GetVidRange(VideoProcAmpProperty prop)
        {
            if (_videoProcAmp != null && _videoProcAmp.GetRange(prop, out int min, out int max, out int step, out int def, out var flags) == 0)
                return new ParamRange(true, min, max, Math.Max(1, step), def, flags.HasFlag(VideoProcAmpFlags.Auto));
            return new ParamRange(false, 0, 0, 1, 0, false);
        }

        private static void ConfigureSlider(ModernSlider slider, ParamRange range)
        {
            slider.Enabled = range.Supported && range.Max > range.Min;
            if (slider.Enabled)
            {
                slider.Minimum = range.Min;
                slider.Maximum = range.Max;
                slider.Step = range.Step;
            }
        }

        // --- 3. КЕРУВАННЯ PTZ ТА ОПТИКОЮ ---
        private void MoveCamera(CameraControlProperty prop, int direction)
        {
            if (_cameraControl == null) return;
            var range = prop == CameraControlProperty.Pan ? _panRange : _tiltRange;
            if (!range.Supported) return;

            _cameraControl.Get(prop, out int currentVal, out _);
            int newVal = Math.Clamp(currentVal + (range.Step * direction * _speedMultiplier), range.Min, range.Max);
            _cameraControl.Set(prop, newVal, CameraControlFlags.Manual);
            UpdateTelemetry();
        }

        private void ChangeZoom(int direction)
        {
            if (_cameraControl == null || !_zoomRange.Supported) return;
            _glideTimer.Stop();
            int newVal = Math.Clamp(trkZoom.Value + (_zoomRange.Step * direction * _speedMultiplier), _zoomRange.Min, _zoomRange.Max);
            trkZoom.Value = newVal;
            _cameraControl.Set(CameraControlProperty.Zoom, newVal, CameraControlFlags.Manual);
            UpdateTelemetry();
        }

        private void SetCameraProp(CameraControlProperty prop, int val, CameraControlFlags flags)
        {
            _cameraControl?.Set(prop, val, flags);
            UpdateTelemetry();
        }

        private void SetVideoProp(VideoProcAmpProperty prop, int val, VideoProcAmpFlags flags)
        {
            _videoProcAmp?.Set(prop, val, flags);
        }

        private void ToggleCameraAuto(CameraControlProperty prop, ModernButton btn, ModernSlider slider, Label valLabel)
        {
            if (_cameraControl == null) return;
            _cameraControl.Get(prop, out int val, out var currentFlags);
            bool nextAuto = !currentFlags.HasFlag(CameraControlFlags.Auto);

            _cameraControl.Set(prop, val, nextAuto ? CameraControlFlags.Auto : CameraControlFlags.Manual);
            SetAutoButtonVisual(btn, nextAuto);
            if (!nextAuto && slider.Enabled)
            {
                slider.Value = Math.Clamp(val, slider.Minimum, slider.Maximum);
                valLabel.Text = slider.Value.ToString();
            }
            else
            {
                valLabel.Text = "AUTO";
            }
        }

        private void ToggleVideoAuto(VideoProcAmpProperty prop, ModernButton btn, ModernSlider slider, Label valLabel)
        {
            if (_videoProcAmp == null) return;
            _videoProcAmp.Get(prop, out int val, out var currentFlags);
            bool nextAuto = !currentFlags.HasFlag(VideoProcAmpFlags.Auto);

            _videoProcAmp.Set(prop, val, nextAuto ? VideoProcAmpFlags.Auto : VideoProcAmpFlags.Manual);
            SetAutoButtonVisual(btn, nextAuto);
            if (!nextAuto && slider.Enabled)
            {
                slider.Value = Math.Clamp(val, slider.Minimum, slider.Maximum);
                valLabel.Text = $"{slider.Value}K";
            }
            else
            {
                valLabel.Text = "AUTO";
            }
        }

        private void BtnFlicker_Click(object? sender, EventArgs e)
        {
            if (_videoProcAmp == null) return;
            bool is50 = btnFlicker.Text == "50 Гц";
            int nextMode = is50 ? 2 : 1;
            _videoProcAmp.Set(VideoProcAmpProperty.PowerlineFrequency, nextMode, VideoProcAmpFlags.Manual);
            btnFlicker.Text = is50 ? "60 Гц" : "50 Гц";
            lblStatus.Text = $"АНТИМЕРЕХТІННЯ: {btnFlicker.Text}";
        }

        private void BtnHome_Click(object? sender, EventArgs e)
        {
            if (_cameraControl == null) return;
            _glideTimer.Stop();

            _cameraControl.Get(CameraControlProperty.Pan, out int curP, out _);
            _cameraControl.Get(CameraControlProperty.Tilt, out int curT, out _);
            _cameraControl.Get(CameraControlProperty.Zoom, out int curZ, out _);

            _glideStart = new PtzPosition(curP, curT, curZ);
            _glideTarget = new PtzPosition(_panRange.Default, _tiltRange.Default, _zoomRange.Default, "ЦЕНТР");
            _glideStep = 0;

            lblStatus.Text = "ЦЕНТРУВАННЯ ОПТИКИ...";
            _glideTimer.Start();
        }

        // --- 4. ПРЕСЕТИ ТА ЗБЕРЕЖЕННЯ СТАНУ ЗУМУ ---
        private void UpdateTelemetry()
        {
            if (_cameraControl == null) return;
            _cameraControl.Get(CameraControlProperty.Pan, out int p, out _);
            _cameraControl.Get(CameraControlProperty.Tilt, out int t, out _);
            _cameraControl.Get(CameraControlProperty.Zoom, out int z, out _);

            _currentState.LastPosition = new PtzPosition(p, t, z, "ОСТАННЯ");
            lblTelemetry.Text = $"П:{p}  Н:{t}  З:{z}";
        }

        private void SavePreset(int index)
        {
            if (_cameraControl == null) return;
            _cameraControl.Get(CameraControlProperty.Pan, out int p, out _);
            _cameraControl.Get(CameraControlProperty.Tilt, out int t, out _);
            _cameraControl.Get(CameraControlProperty.Zoom, out int z, out _);

            string existingName = _currentState.Presets[index].Name;
            _currentState.Presets[index] = new PtzPosition(p, t, z, existingName);
            SaveStateToFile();
            lblStatus.Text = $"«{existingName}» ЗБЕРЕЖЕНО";
        }

        private void SyncWithCameraAndLoadPresets()
        {
            if (File.Exists(_settingsFile))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<AppState>(File.ReadAllText(_settingsFile));
                    if (loaded?.Presets is { Length: 4 })
                    {
                        _currentState = loaded;
                        for (int i = 0; i < 4; i++)
                            _presetBtns[i].Text = _currentState.Presets[i].Name;
                    }
                }
                catch { }
            }

            if (_cameraControl != null)
            {
                if (_zoomRange.Supported && _cameraControl.Get(CameraControlProperty.Zoom, out int z, out _) == 0)
                {
                    if (z == _zoomRange.Default && _currentState.LastPosition != null && _currentState.LastPosition.Zoom != _zoomRange.Default)
                    {
                        int savedZoom = Math.Clamp(_currentState.LastPosition.Zoom, _zoomRange.Min, _zoomRange.Max);
                        _cameraControl.Set(CameraControlProperty.Zoom, savedZoom, CameraControlFlags.Manual);
                        trkZoom.Value = savedZoom;
                    }
                    else
                    {
                        trkZoom.Value = Math.Clamp(z, trkZoom.Minimum, trkZoom.Maximum);
                    }
                    lblZoomVal.Text = trkZoom.Value.ToString();
                }

                if (_focusRange.Supported && _cameraControl.Get(CameraControlProperty.Focus, out int f, out var fFlags) == 0)
                {
                    bool isAuto = fFlags.HasFlag(CameraControlFlags.Auto);
                    trkFocus.Value = Math.Clamp(f, trkFocus.Minimum, trkFocus.Maximum);
                    SetAutoButtonVisual(btnFocusAuto, isAuto);
                    lblFocusVal.Text = isAuto ? "AUTO" : trkFocus.Value.ToString();
                }

                if (_exposureRange.Supported && _cameraControl.Get(CameraControlProperty.Exposure, out int exp, out var expFlags) == 0)
                {
                    bool isAuto = expFlags.HasFlag(CameraControlFlags.Auto);
                    trkExposure.Value = Math.Clamp(exp, trkExposure.Minimum, trkExposure.Maximum);
                    SetAutoButtonVisual(btnExpAuto, isAuto);
                    lblExpVal.Text = isAuto ? "AUTO" : trkExposure.Value.ToString();
                }
            }

            if (_videoProcAmp != null)
            {
                if (_wbRange.Supported && _videoProcAmp.Get(VideoProcAmpProperty.WhiteBalance, out int wb, out var wbFlags) == 0)
                {
                    bool isAuto = wbFlags.HasFlag(VideoProcAmpFlags.Auto);
                    trkWb.Value = Math.Clamp(wb, trkWb.Minimum, trkWb.Maximum);
                    SetAutoButtonVisual(btnWbAuto, isAuto);
                    lblWbVal.Text = isAuto ? "AUTO" : $"{trkWb.Value}K";
                }

                if (_videoProcAmp.Get(VideoProcAmpProperty.PowerlineFrequency, out int freq, out _) == 0)
                    btnFlicker.Text = freq == 2 ? "60 Гц" : "50 Гц";
            }

            UpdateTelemetry();
        }

        private void SaveStateToFile()
        {
            string json = JsonSerializer.Serialize(_currentState, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsFile, json);
        }

        private void ReleaseCameraSafely()
        {
            if (_cameraControl != null)
            {
                Marshal.ReleaseComObject(_cameraControl);
                _cameraControl = null;
            }
            if (_videoProcAmp != null)
            {
                Marshal.ReleaseComObject(_videoProcAmp);
                _videoProcAmp = null;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _holdTimer.Stop();
            _glideTimer.Stop();
            _keepAliveTimer.Stop();

            for (int i = 0; i < 4; i++)
                UnregisterHotKey(this.Handle, 900 + i);

            if (_isPreviewOpen) StopLivePreview();
            _trayIcon.Dispose();

            SaveStateToFile();
            ReleaseCameraSafely();
            base.OnFormClosing(e);
        }
    }

    // --- КАСТОМНІ ЕЛЕМЕНТИ ІНТЕРФЕЙСУ (БЕЗ БІЛИХ РАМОК І АРТЕФАКТІВ) ---
    public enum ButtonGlyph
    {
        None,
        ArrowUp,
        ArrowDown,
        ArrowLeft,
        ArrowRight,
        Home,
        Plus,
        Minus,
        Refresh,
        Pin,
        Tray,
        Minimize,
        Close
    }

    public class DarkComboBox : ComboBox
    {
        private const int WM_PAINT = 0x000F;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color BorderColor { get; set; } = Color.FromArgb(36, 50, 77);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color AccentColor { get; set; } = Color.FromArgb(56, 189, 248);

        public DarkComboBox()
        {
            this.DropDownStyle = ComboBoxStyle.DropDownList;
            this.FlatStyle = FlatStyle.Flat;
            this.DrawMode = DrawMode.OwnerDrawFixed;
            this.ItemHeight = 24;
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color bg = selected ? Color.FromArgb(28, 60, 110) : this.BackColor;
            using SolidBrush bgBrush = new(bg);
            e.Graphics.FillRectangle(bgBrush, e.Bounds);

            if (e.Index >= 0 && e.Index < this.Items.Count)
            {
                string text = this.GetItemText(this.Items[e.Index]) ?? string.Empty;
                Rectangle textRect = new(e.Bounds.X + 8, e.Bounds.Y, Math.Max(10, e.Bounds.Width - 16), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, text, this.Font, textRect, this.ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_PAINT)
            {
                using Graphics g = Graphics.FromHwnd(this.Handle);
                g.SmoothingMode = SmoothingMode.AntiAlias;

                Color border = this.DroppedDown || this.Focused ? AccentColor : BorderColor;
                using Pen borderPen = new(border, 1);
                g.DrawRectangle(borderPen, 0, 0, this.Width - 1, this.Height - 1);

                int btnW = SystemInformation.VerticalScrollBarWidth + 4;
                Rectangle btnRect = new(this.Width - btnW - 1, 1, btnW, this.Height - 2);
                using SolidBrush btnBrush = new(Color.FromArgb(30, 44, 70));
                g.FillRectangle(btnBrush, btnRect);

                // Малюємо чітку синю стрілку розкриття списку
                int cx = btnRect.X + btnRect.Width / 2;
                int cy = btnRect.Y + btnRect.Height / 2;
                PointF[] tri =
                {
                    new(cx - 4, cy - 2),
                    new(cx + 4, cy - 2),
                    new(cx, cy + 3)
                };
                using SolidBrush arrowBrush = new(AccentColor);
                g.FillPolygon(arrowBrush, tri);
            }
        }
    }

    public class RoundedPanel : Panel
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int CornerRadius { get; set; } = 10;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color OuterBackColor { get; set; } = Color.FromArgb(9, 13, 22);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color FillColor { get; set; } = Color.FromArgb(16, 23, 38);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color BorderColor { get; set; } = Color.FromArgb(36, 50, 77);

        public RoundedPanel()
        {
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            using SolidBrush outer = new(OuterBackColor);
            e.Graphics.FillRectangle(outer, this.ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new(0, 0, this.Width - 1, this.Height - 1);
            using GraphicsPath path = CreateRoundedPath(rect, CornerRadius);
            using SolidBrush fill = new(FillColor);
            using Pen border = new(BorderColor, 1);

            e.Graphics.FillPath(fill, path);
            e.Graphics.DrawPath(border, path);
        }

        internal static GraphicsPath CreateRoundedPath(Rectangle bounds, int radius)
        {
            int d = Math.Max(1, radius * 2);
            GraphicsPath path = new();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public class ModernButton : Control, IButtonControl
    {
        private bool _isHovered;
        private bool _isPressed;
        private bool _isDefault;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public DialogResult DialogResult { get; set; } = DialogResult.None;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ButtonGlyph Glyph { get; set; } = ButtonGlyph.None;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int CornerRadius { get; set; } = 7;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsAccentActive { get; set; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color SurfaceColor { get; set; } = Color.FromArgb(16, 23, 38);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color NormalBackColor { get; set; } = Color.FromArgb(24, 35, 56);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color HoverBackColor { get; set; } = Color.FromArgb(33, 48, 77);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color NormalBorderColor { get; set; } = Color.FromArgb(36, 50, 77);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color HoverBorderColor { get; set; } = Color.FromArgb(56, 189, 248);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color NormalForeColor { get; set; } = Color.FromArgb(241, 245, 249);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color HoverForeColor { get; set; } = Color.White;

        public void NotifyDefault(bool value)
        {
            if (_isDefault != value)
            {
                _isDefault = value;
                Invalidate();
            }
        }

        public void PerformClick()
        {
            if (CanSelect)
                OnClick(EventArgs.Empty);
        }

        public ModernButton()
        {
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            this.Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _isHovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _isHovered = false; _isPressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _isPressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _isPressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            using SolidBrush surf = new(SurfaceColor);
            e.Graphics.FillRectangle(surf, this.ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Rectangle rect = new(0, 0, this.Width - 1, this.Height - 1);
            using GraphicsPath path = RoundedPanel.CreateRoundedPath(rect, CornerRadius);

            Color bg = !this.Enabled
                ? Color.FromArgb(18, 24, 36)
                : _isPressed
                    ? HoverBorderColor
                    : _isHovered ? HoverBackColor : NormalBackColor;

            Color border = !this.Enabled
                ? Color.FromArgb(30, 40, 58)
                : _isHovered ? HoverBorderColor : NormalBorderColor;

            Color fg = !this.Enabled
                ? Color.FromArgb(90, 105, 130)
                : _isPressed
                    ? Color.FromArgb(9, 13, 22)
                    : _isHovered ? HoverForeColor : NormalForeColor;

            using SolidBrush fillBrush = new(bg);
            using Pen borderPen = new(border, 1);
            e.Graphics.FillPath(fillBrush, path);
            e.Graphics.DrawPath(borderPen, path);

            if (Glyph != ButtonGlyph.None)
            {
                DrawVectorGlyph(e.Graphics, rect, fg, Glyph);
            }
            else if (!string.IsNullOrEmpty(this.Text))
            {
                TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
                TextRenderer.DrawText(e.Graphics, this.Text, this.Font, rect, fg, flags);
            }
        }

        private static void DrawVectorGlyph(Graphics g, Rectangle rect, Color color, ButtonGlyph glyph)
        {
            float cx = rect.X + rect.Width / 2f;
            float cy = rect.Y + rect.Height / 2f;
            float s = Math.Min(rect.Width, rect.Height) * 0.24f;

            using SolidBrush brush = new(color);
            using Pen pen = new(color, Math.Max(1.6f, s * 0.22f))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };

            switch (glyph)
            {
                case ButtonGlyph.ArrowUp:
                    g.FillPolygon(brush, new[] { new PointF(cx, cy - s * 0.75f), new PointF(cx - s * 0.9f, cy + s * 0.65f), new PointF(cx + s * 0.9f, cy + s * 0.65f) });
                    break;
                case ButtonGlyph.ArrowDown:
                    g.FillPolygon(brush, new[] { new PointF(cx, cy + s * 0.75f), new PointF(cx - s * 0.9f, cy - s * 0.65f), new PointF(cx + s * 0.9f, cy - s * 0.65f) });
                    break;
                case ButtonGlyph.ArrowLeft:
                    g.FillPolygon(brush, new[] { new PointF(cx - s * 0.75f, cy), new PointF(cx + s * 0.65f, cy - s * 0.9f), new PointF(cx + s * 0.65f, cy + s * 0.9f) });
                    break;
                case ButtonGlyph.ArrowRight:
                    g.FillPolygon(brush, new[] { new PointF(cx + s * 0.75f, cy), new PointF(cx - s * 0.65f, cy - s * 0.9f), new PointF(cx - s * 0.65f, cy + s * 0.9f) });
                    break;
                case ButtonGlyph.Home:
                    g.DrawLines(pen, new[]
                    {
                        new PointF(cx - s * 0.95f, cy - s * 0.05f),
                        new PointF(cx, cy - s * 0.9f),
                        new PointF(cx + s * 0.95f, cy - s * 0.05f)
                    });
                    g.DrawLines(pen, new[]
                    {
                        new PointF(cx - s * 0.65f, cy - s * 0.1f),
                        new PointF(cx - s * 0.65f, cy + s * 0.85f),
                        new PointF(cx + s * 0.65f, cy + s * 0.85f),
                        new PointF(cx + s * 0.65f, cy - s * 0.1f)
                    });
                    break;
                case ButtonGlyph.Plus:
                    g.DrawLine(pen, cx - s * 0.8f, cy, cx + s * 0.8f, cy);
                    g.DrawLine(pen, cx, cy - s * 0.8f, cx, cy + s * 0.8f);
                    break;
                case ButtonGlyph.Minus:
                    g.DrawLine(pen, cx - s * 0.8f, cy, cx + s * 0.8f, cy);
                    break;
                case ButtonGlyph.Refresh:
                    float r = s * 0.85f;
                    g.DrawArc(pen, cx - r, cy - r, r * 2, r * 2, 35, 290);
                    float ax = cx + (float)(r * Math.Cos(35 * Math.PI / 180.0));
                    float ay = cy + (float)(r * Math.Sin(35 * Math.PI / 180.0));
                    g.FillPolygon(brush, new[] { new PointF(ax + s * 0.25f, ay - s * 0.45f), new PointF(ax - s * 0.45f, ay - s * 0.05f), new PointF(ax + s * 0.2f, ay + s * 0.35f) });
                    break;
                case ButtonGlyph.Pin:
                    g.DrawEllipse(pen, cx - s * 0.35f, cy - s * 0.85f, s * 0.7f, s * 0.7f);
                    g.DrawLine(pen, cx, cy - s * 0.15f, cx, cy + s * 0.9f);
                    break;
                case ButtonGlyph.Tray:
                    g.FillPolygon(brush, new[] { new PointF(cx, cy + s * 0.65f), new PointF(cx - s * 0.8f, cy - s * 0.45f), new PointF(cx + s * 0.8f, cy - s * 0.45f) });
                    break;
                case ButtonGlyph.Minimize:
                    g.DrawLine(pen, cx - s * 0.75f, cy + s * 0.2f, cx + s * 0.75f, cy + s * 0.2f);
                    break;
                case ButtonGlyph.Close:
                    g.DrawLine(pen, cx - s * 0.7f, cy - s * 0.7f, cx + s * 0.7f, cy + s * 0.7f);
                    g.DrawLine(pen, cx + s * 0.7f, cy - s * 0.7f, cx - s * 0.7f, cy + s * 0.7f);
                    break;
            }
        }
    }

    public class ModernSlider : Control
    {
        private int _minimum = 0;
        private int _maximum = 100;
        private int _value = 50;
        private bool _dragging;

        public event EventHandler? ValueChanged;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int Minimum
        {
            get => _minimum;
            set { _minimum = value; if (_value < _minimum) Value = _minimum; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int Maximum
        {
            get => _maximum;
            set { _maximum = value; if (_value > _maximum) Value = _maximum; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int Step { get; set; } = 1;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int Value
        {
            get => _value;
            set
            {
                int clamped = Math.Clamp(value, _minimum, Math.Max(_minimum, _maximum));
                if (_value != clamped)
                {
                    _value = clamped;
                    Invalidate();
                    ValueChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public bool IsUserInteracting => _dragging;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color SurfaceColor { get; set; } = Color.FromArgb(16, 23, 38);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color TrackColor { get; set; } = Color.FromArgb(24, 35, 56);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color FillColor { get; set; } = Color.FromArgb(37, 99, 235);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color ThumbColor { get; set; } = Color.FromArgb(56, 189, 248);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color ThumbBorderColor { get; set; } = Color.FromArgb(9, 13, 22);

        public ModernSlider()
        {
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            this.Cursor = Cursors.Hand;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && this.Enabled)
            {
                _dragging = true;
                UpdateValueFromX(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging && this.Enabled)
                UpdateValueFromX(e.X);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (this.Enabled)
            {
                _dragging = true;
                Value += e.Delta > 0 ? Step : -Step;
                _dragging = false;
            }
            base.OnMouseWheel(e);
        }

        private void UpdateValueFromX(int mouseX)
        {
            int thumbRadius = Math.Max(6, this.Height / 4);
            int trackLeft = thumbRadius + 2;
            int trackRight = this.Width - thumbRadius - 2;
            if (trackRight <= trackLeft || _maximum <= _minimum) return;

            double ratio = Math.Clamp((double)(mouseX - trackLeft) / (trackRight - trackLeft), 0.0, 1.0);
            int raw = _minimum + (int)Math.Round(ratio * (_maximum - _minimum));
            if (Step > 1)
            {
                int offset = raw - _minimum;
                raw = _minimum + (int)Math.Round((double)offset / Step) * Step;
            }
            Value = raw;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            using SolidBrush surf = new(SurfaceColor);
            e.Graphics.FillRectangle(surf, this.ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            int thumbRadius = Math.Max(6, this.Height / 4);
            int trackHeight = Math.Max(4, this.Height / 6);
            int trackLeft = thumbRadius + 2;
            int trackRight = this.Width - thumbRadius - 2;
            int trackWidth = Math.Max(10, trackRight - trackLeft);
            int trackTop = (this.Height - trackHeight) / 2;

            Rectangle trackRect = new(trackLeft, trackTop, trackWidth, trackHeight);
            using GraphicsPath trackPath = RoundedPanel.CreateRoundedPath(trackRect, trackHeight / 2);
            using SolidBrush trackBrush = new(this.Enabled ? TrackColor : Color.FromArgb(20, 28, 44));
            e.Graphics.FillPath(trackBrush, trackPath);

            double ratio = (_maximum > _minimum) ? (double)(_value - _minimum) / (_maximum - _minimum) : 0.0;
            int thumbX = trackLeft + (int)Math.Round(ratio * trackWidth);

            if (this.Enabled && thumbX > trackLeft)
            {
                Rectangle fillRect = new(trackLeft, trackTop, Math.Max(trackHeight, thumbX - trackLeft), trackHeight);
                using GraphicsPath fillPath = RoundedPanel.CreateRoundedPath(fillRect, trackHeight / 2);
                using LinearGradientBrush fillBrush = new(fillRect, FillColor, ThumbColor, LinearGradientMode.Horizontal);
                e.Graphics.FillPath(fillBrush, fillPath);
            }

            int d = thumbRadius * 2;
            Rectangle thumbRect = new(thumbX - thumbRadius, (this.Height - d) / 2, d, d);
            using SolidBrush thumbBrush = new(this.Enabled ? ThumbColor : Color.FromArgb(70, 85, 110));
            using Pen thumbPen = new(ThumbBorderColor, 2);
            e.Graphics.FillEllipse(thumbBrush, thumbRect);
            e.Graphics.DrawEllipse(thumbPen, thumbRect);
        }
    }

    // --- МОДЕЛІ ДАНИХ ---
    public readonly record struct ParamRange(bool Supported, int Min, int Max, int Step, int Default, bool AutoSupported);
    public record PtzPosition(int Pan, int Tilt, int Zoom, string Name = "ПОЗ.");

    public class AppState
    {
        public PtzPosition LastPosition { get; set; } = new(0, 0, 100, "ОСТАННЯ");

        public PtzPosition[] Presets { get; set; } =
        [
            new(0, 0, 100, "ПОЗ. 01"),
            new(0, 0, 150, "ПОЗ. 02"),
            new(0, 0, 200, "ПОЗ. 03"),
            new(0, 0, 250, "ПОЗ. 04")
        ];
    }

    // --- DIRECTSHOW COM INTEROP (PTZ + LIVE VIDEO RENDERER) ---
    public record CameraDevice(string Name, IMoniker Moniker);

    public enum CameraControlProperty { Pan = 0, Tilt = 1, Roll = 2, Zoom = 3, Exposure = 4, Iris = 5, Focus = 6 }

    [Flags]
    public enum CameraControlFlags { Auto = 0x0001, Manual = 0x0002 }

    public enum VideoProcAmpProperty
    {
        Brightness = 0, Contrast = 1, Hue = 2, Saturation = 3, Sharpness = 4,
        Gamma = 5, ColorEnable = 6, WhiteBalance = 7, BacklightCompensation = 8, Gain = 9,
        PowerlineFrequency = 13
    }

    [Flags]
    public enum VideoProcAmpFlags { Auto = 0x0001, Manual = 0x0002 }

    [ComImport, Guid("C6E13370-30AC-11d0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAMCameraControl
    {
        [PreserveSig] int GetRange(CameraControlProperty Property, out int pMin, out int pMax, out int pSteppingDelta, out int pDefault, out CameraControlFlags pCapsFlags);
        [PreserveSig] int Set(CameraControlProperty Property, int lValue, CameraControlFlags Flags);
        [PreserveSig] int Get(CameraControlProperty Property, out int lValue, out CameraControlFlags Flags);
    }

    [ComImport, Guid("C6E13360-30AC-11d0-A18C-00A0C9118956"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAMVideoProcAmp
    {
        [PreserveSig] int GetRange(VideoProcAmpProperty Property, out int pMin, out int pMax, out int pSteppingDelta, out int pDefault, out VideoProcAmpFlags pCapsFlags);
        [PreserveSig] int Set(VideoProcAmpProperty Property, int lValue, VideoProcAmpFlags Flags);
        [PreserveSig] int Get(VideoProcAmpProperty Property, out int lValue, out VideoProcAmpFlags Flags);
    }

    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ICreateDevEnum
    {
        [PreserveSig] int CreateClassEnumerator([In] ref Guid pType, [Out] out IEnumMoniker ppEnumMoniker, [In] int dwFlags);
    }

    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyBag
    {
        [PreserveSig] int Read([In, MarshalAs(UnmanagedType.LPWStr)] string pszPropName, [In, Out, MarshalAs(UnmanagedType.Struct)] ref object pVar, IntPtr pErrorLog);
    }

    [ComImport, Guid("56a86899-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IBaseFilter { }

    [ComImport, Guid("56a868a9-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IGraphBuilder
    {
        [PreserveSig] int AddFilter([In] IBaseFilter pFilter, [In, MarshalAs(UnmanagedType.LPWStr)] string pName);
        [PreserveSig] int RemoveFilter([In] IBaseFilter pFilter);
        [PreserveSig] int EnumFilters([Out] out IntPtr ppEnum);
        [PreserveSig] int FindFilterByName([In, MarshalAs(UnmanagedType.LPWStr)] string pName, [Out] out IBaseFilter ppFilter);
        [PreserveSig] int ConnectDirect([In] IntPtr ppinOut, [In] IntPtr ppinIn, [In] IntPtr pmt);
        [PreserveSig] int Reconnect([In] IntPtr ppin);
        [PreserveSig] int Disconnect([In] IntPtr ppin);
        [PreserveSig] int SetDefaultSyncSource();
        [PreserveSig] int Connect([In] IntPtr ppinOut, [In] IntPtr ppinIn);
        [PreserveSig] int Render([In] IntPtr ppinOut);
        [PreserveSig] int RenderFile([In, MarshalAs(UnmanagedType.LPWStr)] string lpcwstrFile, [In, MarshalAs(UnmanagedType.LPWStr)] string? lpcwstrPlayList);
        [PreserveSig] int AddSourceFilter([In, MarshalAs(UnmanagedType.LPWStr)] string lpcwstrFileName, [In, MarshalAs(UnmanagedType.LPWStr)] string lpcwstrFilterName, [Out] out IBaseFilter ppFilter);
        [PreserveSig] int SetLogFile(IntPtr hFile);
        [PreserveSig] int Abort();
        [PreserveSig] int ShouldOperationContinue();
    }

    [ComImport, Guid("93E5A4E0-2D50-11d2-ABFA-00A0C9C6E38D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ICaptureGraphBuilder2
    {
        [PreserveSig] int SetFiltergraph([In] IGraphBuilder pfg);
        [PreserveSig] int GetFiltergraph([Out] out IGraphBuilder ppfg);
        [PreserveSig] int SetOutputFileName([In] ref Guid pType, [In, MarshalAs(UnmanagedType.LPWStr)] string lpstrFile, [Out] out IBaseFilter ppbf, [Out] out IntPtr ppSink);
        [PreserveSig] int FindInterface([In] ref Guid pCategory, [In] ref Guid pType, [In] IBaseFilter pf, [In] ref Guid riid, [Out, MarshalAs(UnmanagedType.IUnknown)] out object ppint);
        [PreserveSig] int RenderStream([In] ref Guid pCategory, [In] ref Guid pType, [In, MarshalAs(UnmanagedType.IUnknown)] object pSource, [In] IBaseFilter? pfCompressor, [In] IBaseFilter? pfRenderer);
    }

    [ComImport, Guid("56a868b1-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IMediaControl
    {
        [PreserveSig] int Run();
        [PreserveSig] int Pause();
        [PreserveSig] int Stop();
        [PreserveSig] int GetState([In] int msTimeout, [Out] out int pfs);
        [PreserveSig] int RenderFile([In, MarshalAs(UnmanagedType.BStr)] string strFilename);
        [PreserveSig] int AddSourceFilter([In, MarshalAs(UnmanagedType.BStr)] string strFilename, [Out, MarshalAs(UnmanagedType.IDispatch)] out object ppUnk);
        [PreserveSig] int get_FilterCollection([Out, MarshalAs(UnmanagedType.IDispatch)] out object ppUnk);
        [PreserveSig] int get_RegFilterCollection([Out, MarshalAs(UnmanagedType.IDispatch)] out object ppUnk);
        [PreserveSig] int StopWhenReady();
    }

    [ComImport, Guid("56a868b4-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IVideoWindow
    {
        [PreserveSig] int put_Caption([In, MarshalAs(UnmanagedType.BStr)] string strCaption);
        [PreserveSig] int get_Caption([Out, MarshalAs(UnmanagedType.BStr)] out string strCaption);
        [PreserveSig] int put_WindowStyle([In] int WindowStyle);
        [PreserveSig] int get_WindowStyle([Out] out int WindowStyle);
        [PreserveSig] int put_WindowStyleEx([In] int WindowStyleEx);
        [PreserveSig] int get_WindowStyleEx([Out] out int WindowStyleEx);
        [PreserveSig] int put_AutoShow([In] int AutoShow);
        [PreserveSig] int get_AutoShow([Out] out int AutoShow);
        [PreserveSig] int put_WindowState([In] int WindowState);
        [PreserveSig] int get_WindowState([Out] out int WindowState);
        [PreserveSig] int put_BackgroundPalette([In] int BackgroundPalette);
        [PreserveSig] int get_BackgroundPalette([Out] out int BackgroundPalette);
        [PreserveSig] int put_Visible([In] int Visible);
        [PreserveSig] int get_Visible([Out] out int Visible);
        [PreserveSig] int put_Left([In] int Left);
        [PreserveSig] int get_Left([Out] out int Left);
        [PreserveSig] int put_Width([In] int Width);
        [PreserveSig] int get_Width([Out] out int Width);
        [PreserveSig] int put_Top([In] int Top);
        [PreserveSig] int get_Top([Out] out int Top);
        [PreserveSig] int put_Height([In] int Height);
        [PreserveSig] int get_Height([Out] out int Height);
        [PreserveSig] int put_Owner([In] IntPtr Owner);
        [PreserveSig] int get_Owner([Out] out IntPtr Owner);
        [PreserveSig] int put_MessageDrain([In] IntPtr Drain);
        [PreserveSig] int get_MessageDrain([Out] out IntPtr Drain);
        [PreserveSig] int get_BorderColor([Out] out int Color);
        [PreserveSig] int put_BorderColor([In] int Color);
        [PreserveSig] int get_FullScreenMode([Out] out int FullScreenMode);
        [PreserveSig] int put_FullScreenMode([In] int FullScreenMode);
        [PreserveSig] int SetWindowForeground([In] int Focus);
        [PreserveSig] int NotifyOwnerMessage([In] IntPtr hwnd, [In] int uMsg, [In] IntPtr wParam, [In] IntPtr lParam);
        [PreserveSig] int SetWindowPosition([In] int Left, [In] int Top, [In] int Width, [In] int Height);
        [PreserveSig] int GetWindowPosition([Out] out int pLeft, [Out] out int pTop, [Out] out int pWidth, [Out] out int pHeight);
        [PreserveSig] int GetMinIdealImageSize([Out] out int pWidth, [Out] out int pHeight);
        [PreserveSig] int GetMaxIdealImageSize([Out] out int pWidth, [Out] out int pHeight);
        [PreserveSig] int GetRestorePosition([Out] out int pLeft, [Out] out int pTop, [Out] out int pWidth, [Out] out int pHeight);
        [PreserveSig] int HideCursor([In] int HideCursor);
        [PreserveSig] int IsCursorHidden([Out] out int CursorHidden);
    }

    public static class DirectShowHelper
    {
        private static readonly Guid CLSID_SystemDeviceEnum = new("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
        private static readonly Guid CLSID_VideoInputDeviceCategory = new("860BB310-5D01-11d0-BD3B-00A0C911CE86");
        private static readonly Guid CLSID_FilterGraph = new("e436ebb3-524f-11ce-9f53-0020af0ba770");
        private static readonly Guid CLSID_CaptureGraphBuilder2 = new("BF87B6E1-8C27-11d0-B3F0-00AA003761C5");
        private static readonly Guid PIN_CATEGORY_PREVIEW = new("fb6c4282-0353-11d1-905f-0000c0cc16ba");
        private static readonly Guid MEDIATYPE_Video = new("73646976-0000-0010-8000-00AA00389B71");
        private static readonly Guid IID_IBaseFilter = new("56a86895-0ad4-11ce-b03a-0020af0ba770");
        private static readonly Guid IID_IPropertyBag = new("55272A00-42CB-11CE-8135-00AA004BB851");

        private const int WS_CHILD = 0x40000000;
        private const int WS_CLIPSIBLINGS = 0x04000000;

        public static List<CameraDevice> GetVideoInputDevices()
        {
            var list = new List<CameraDevice>();
            Type? devEnumType = Type.GetTypeFromCLSID(CLSID_SystemDeviceEnum);
            if (devEnumType == null) return list;

            ICreateDevEnum? devEnum = Activator.CreateInstance(devEnumType) as ICreateDevEnum;
            if (devEnum == null) return list;

            Guid category = CLSID_VideoInputDeviceCategory;
            if (devEnum.CreateClassEnumerator(ref category, out IEnumMoniker enumMoniker, 0) == 0 && enumMoniker != null)
            {
                IMoniker[] monikers = new IMoniker[1];
                while (enumMoniker.Next(1, monikers, IntPtr.Zero) == 0)
                {
                    Guid bagId = IID_IPropertyBag;
                    monikers[0].BindToStorage(null!, null!, ref bagId, out object bagObj);
                    if (bagObj is IPropertyBag bag)
                    {
                        object nameObj = "";
                        if (bag.Read("FriendlyName", ref nameObj, IntPtr.Zero) == 0 && nameObj is string name)
                            list.Add(new CameraDevice(name, monikers[0]));
                        Marshal.ReleaseComObject(bag);
                    }
                }
                Marshal.ReleaseComObject(enumMoniker);
            }
            Marshal.ReleaseComObject(devEnum);
            return list;
        }

        public static (IAMCameraControl? CameraControl, IAMVideoProcAmp? VideoProcAmp) GetCameraInterfaces(IMoniker moniker)
        {
            Guid filterId = IID_IBaseFilter;
            moniker.BindToObject(null!, null!, ref filterId, out object filterObj);
            return (filterObj as IAMCameraControl, filterObj as IAMVideoProcAmp);
        }

        public static (IGraphBuilder? Graph, IMediaControl? MediaControl, IVideoWindow? VideoWindow) StartVideoPreview(IMoniker moniker, IntPtr hostHandle, int width, int height)
        {
            Type? graphType = Type.GetTypeFromCLSID(CLSID_FilterGraph);
            Type? capType = Type.GetTypeFromCLSID(CLSID_CaptureGraphBuilder2);
            if (graphType == null || capType == null) return (null, null, null);

            var graph = Activator.CreateInstance(graphType) as IGraphBuilder;
            var capBuilder = Activator.CreateInstance(capType) as ICaptureGraphBuilder2;
            if (graph == null || capBuilder == null) return (null, null, null);

            capBuilder.SetFiltergraph(graph);

            Guid filterId = IID_IBaseFilter;
            moniker.BindToObject(null!, null!, ref filterId, out object sourceObj);
            if (sourceObj is not IBaseFilter sourceFilter) return (null, null, null);

            graph.AddFilter(sourceFilter, "Video Source");

            Guid cat = PIN_CATEGORY_PREVIEW;
            Guid type = MEDIATYPE_Video;
            int hr = capBuilder.RenderStream(ref cat, ref type, sourceFilter, null, null);

            Marshal.ReleaseComObject(sourceFilter);
            Marshal.ReleaseComObject(capBuilder);

            if (hr < 0)
            {
                Marshal.ReleaseComObject(graph);
                return (null, null, null);
            }

            var videoWin = graph as IVideoWindow;
            if (videoWin != null)
            {
                videoWin.put_Owner(hostHandle);
                videoWin.put_WindowStyle(WS_CHILD | WS_CLIPSIBLINGS);
                videoWin.SetWindowPosition(0, 0, width, height);
                videoWin.put_Visible(-1); // OATRUE
            }

            var mediaCtrl = graph as IMediaControl;
            if (mediaCtrl != null && mediaCtrl.Run() < 0)
            {
                Marshal.ReleaseComObject(graph);
                return (null, null, null);
            }

            return (graph, mediaCtrl, videoWin);
        }
    }
}
