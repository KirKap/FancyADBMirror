using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FancyADBMirror.Core;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using Microsoft.Win32;

namespace FancyADBMirror.App;

/// <summary>
/// Значок в области уведомлений и компактное светлое меню 175×81 DIP:
/// «Открыть окно», «Настройки», разделитель, «Выход». Без пиктограмм, Segoe UI Regular 12 DIP, #000000.
/// Светлое на обеих панелях задач; системная высокая контрастность использует системные цвета.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private static readonly int[] IconSizes = { 16, 20, 24, 32 };

    private readonly Forms.NotifyIcon _notify;
    private readonly TrayListener _listener;
    private Forms.ContextMenuStrip _menu;
    private Drawing.Icon? _icon;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    public TrayIcon()
    {
        _menu = BuildMenu();
        _notify = new Forms.NotifyIcon
        {
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notify.MouseClick += (_, _) =>
        {
            // Одиночный левый клик строго ничего не делает.
        };
        _notify.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke();
        };
        // После перезапуска Проводника Windows рассылает TaskbarCreated — возвращаем значок.
        _listener = new TrayListener(RegisterWindowMessage("TaskbarCreated"), RestoreAfterExplorerRestart);

        RefreshLanguage();
        UpdateTaskbarIcon();
        try
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }
        catch { }
    }

    /// <summary>Обновляет подсказку и подписи меню на текущем языке.</summary>
    public void RefreshLanguage()
    {
        if (_disposed) return;
        var title = Loc.T("app.title");
        _notify.Text = title.Length > 63 ? title[..63] : title;
        RebuildMenu();
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Desktop))
            return;
        Dispatch(RefreshSystemAppearance);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Dispatch(RefreshSystemAppearance);

    private static void Dispatch(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        if (dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    private void RefreshSystemAppearance()
    {
        if (_disposed) return;
        UpdateTaskbarIcon();
        RebuildMenu();
    }

    private void RestoreAfterExplorerRestart()
    {
        if (_disposed) return;
        try
        {
            _notify.Visible = false;
            _notify.Visible = true;
            _notify.ContextMenuStrip = _menu;
        }
        catch { }
        UpdateTaskbarIcon();
    }

    private sealed class TrayListener : Forms.NativeWindow
    {
        private readonly int _taskbarCreated;
        private readonly Action _callback;

        public TrayListener(int taskbarCreated, Action callback)
        {
            _taskbarCreated = taskbarCreated;
            _callback = callback;
            CreateHandle(new Forms.CreateParams { Caption = "FancyADBMirror.TrayListener" });
        }

        protected override void WndProc(ref Forms.Message m)
        {
            if (m.Msg == _taskbarCreated)
            {
                try { _callback(); } catch { }
            }
            base.WndProc(ref m);
        }

        public void Destroy() { DestroyHandle(); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);

    // ───────────────────────── иконка панели задач ─────────────────────────

    /// <summary>Иконка следует системной теме панели задач и её DPI, независимо от темы приложения.</summary>
    public void UpdateTaskbarIcon()
    {
        if (_disposed) return;
        var highContrast = System.Windows.SystemParameters.HighContrast;
        var lightTaskbar = IsLightTaskbar();
        // dark-* — белый контур для тёмной панели, light-* — тёмный контур для светлой панели.
        var prefix = lightTaskbar ? "light" : "dark";
        var target = GetTrayIconSizePx();
        var hcColor = highContrast ? SystemColors.WindowText : (Color?)null;
        Drawing.Icon next;
        try
        {
            next = LoadTrayIcon(prefix, target, hcColor);
        }
        catch
        {
            return;
        }
        _notify.Icon = next;
        var old = _icon;
        _icon = next;
        old?.Dispose();
    }

    private static Drawing.Icon LoadTrayIcon(string prefix, int targetPx, Color? solidColor)
    {
        var size = IconSizes.FirstOrDefault(s => s >= targetPx);
        if (size == 0) size = IconSizes[^1];
        var uri = new Uri($"pack://application:,,,/Assets/Tray/{prefix}-{size}.png", UriKind.Absolute);
        var resource = System.Windows.Application.GetResourceStream(uri);
        if (resource is null) throw new InvalidOperationException("Tray icon resource not found");
        using var stream = resource.Stream;
        using var source = new Bitmap(stream);

        using var bitmap = new Bitmap(targetPx, targetPx, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(source, new Rectangle(0, 0, targetPx, targetPx), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
        }

        if (solidColor is Color tint)
        {
            // Высокая контрастность: системный цвет текста панели, форма контура сохраняется.
            for (var y = 0; y < bitmap.Height; y++)
            {
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    bitmap.SetPixel(x, y, Color.FromArgb(pixel.A, tint.R, tint.G, tint.B));
                }
            }
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var temp = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static int GetTrayIconSizePx()
    {
        try
        {
            var dpi = GetDpiForSystem();
            var metric = (int)GetSystemMetricsForDpi(49, dpi); // SM_CXSMICON
            if (metric >= 12 && metric <= 64) return metric;
        }
        catch (EntryPointNotFoundException) { }
        try
        {
            var metric = GetSystemMetrics(49);
            if (metric >= 12) return metric;
        }
        catch { }
        return 16;
    }

    private static bool IsLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("SystemUsesLightTheme") is int taskbar) return taskbar != 0;
            if (key?.GetValue("AppsUseLightTheme") is int apps) return apps != 0;
        }
        catch { }
        return true;
    }

    // ───────────────────────── компактное меню 175×81 DIP ─────────────────────────

    private sealed class TrayMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        private readonly Forms.ToolStripMenuItem[] _entries;
        private readonly float _scale;
        private readonly Drawing.Font _font;
        private readonly bool _highContrast;
        public TrayMenuRenderer(Forms.ToolStripMenuItem[] entries, float scale, Drawing.Font font, bool highContrast)
        {
            _entries = entries;
            _scale = scale;
            _font = font;
            _highContrast = highContrast;
            RoundedEdges = false;
        }

        protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var width = e.ToolStrip.Width;
            var height = e.ToolStrip.Height;
            var bg = _highContrast ? SystemColors.Menu : Color.FromArgb(255, 249, 249, 249);
            using (var brush = new SolidBrush(bg)) g.FillRectangle(brush, 0, 0, width, height);

            // Подсветка выбранной строки (в покое выделения нет).
            var centers = new[] { 13f, 36f, 67f };
            for (var i = 0; i < _entries.Length; i++)
            {
                var item = _entries[i];
                if (!item.Selected && !item.Pressed) continue;
                var inset = (int)Math.Round(4 * _scale);
                var rowHeight = (int)Math.Round(25 * _scale);
                var rect = new Rectangle(inset, (int)Math.Round(centers[i] * _scale) - rowHeight / 2, width - inset * 2, rowHeight);
                if (_highContrast)
                {
                    using var hb = new SolidBrush(SystemColors.Highlight);
                    g.FillRectangle(hb, rect);
                }
                else
                {
                    using var path = RoundedRect(new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), 3f * _scale);
                    using var hb = new SolidBrush(Color.FromArgb(255, 232, 240, 239));
                    g.FillPath(hb, path);
                }
            }

            // Тонкий разделитель #DEDEDE: y=51, отступы по 9 DIP, толщина 1 DIP.
            var sepColor = _highContrast ? SystemColors.ControlDark : Color.FromArgb(255, 222, 222, 222);
            var sepY = (int)Math.Round(51 * _scale);
            var sepX = (int)Math.Round(9 * _scale);
            var sepW = width - sepX * 2;
            var sepH = Math.Max(1, (int)Math.Round(_scale));
            using (var sb = new SolidBrush(sepColor)) g.FillRectangle(sb, sepX, sepY, sepW, sepH);

            // Тексты: x=38 DIP, центры строк 13 / 36 / 67 DIP от верха меню.
            for (var i = 0; i < _entries.Length; i++)
            {
                var item = _entries[i];
                var selected = item.Selected || item.Pressed;
                var color = _highContrast
                    ? (selected ? SystemColors.HighlightText : SystemColors.MenuText)
                    : Color.Black;
                var textX = (int)Math.Round(38 * _scale);
                var centerY = centers[i] * _scale;
                var boxHeight = (int)Math.Round(20 * _scale);
                var box = new Rectangle(textX, (int)Math.Round(centerY - boxHeight / 2f), width - textX, boxHeight);
                Forms.TextRenderer.DrawText(g, item.Text, _font, box, color,
                    Forms.TextFormatFlags.Left | Forms.TextFormatFlags.VerticalCenter | Forms.TextFormatFlags.NoPadding | Forms.TextFormatFlags.SingleLine | Forms.TextFormatFlags.NoPrefix);
            }
        }


        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e) { }
        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e) { }
        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e) { }
        protected override void OnRenderItemImage(Forms.ToolStripItemImageRenderEventArgs e) { }
        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e) { }
        protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e) { }
        protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e) { }
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        if (d <= 0) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static float SystemScale()
    {
        try
        {
            var dpi = GetDpiForSystem();
            if (dpi >= 48) return dpi / 96f;
        }
        catch (EntryPointNotFoundException) { }
        try
        {
            using var g = Graphics.FromHwnd(IntPtr.Zero);
            return g.DpiX / 96f;
        }
        catch { return 1f; }
    }

    private Forms.ContextMenuStrip BuildMenu()
    {
        var scale = SystemScale();
        var highContrast = System.Windows.SystemParameters.HighContrast;
        var font = new Drawing.Font("Segoe UI", 12f * scale, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Pixel);

        var labels = new[] { Loc.T("tray.open"), Loc.T("tray.settings"), Loc.T("tray.exit") };
        var maxTextWidth = 0;
        foreach (var label in labels)
            maxTextWidth = Math.Max(maxTextWidth, Forms.TextRenderer.MeasureText(label, font, Drawing.Size.Empty, Forms.TextFormatFlags.NoPadding | Forms.TextFormatFlags.SingleLine | Forms.TextFormatFlags.NoPrefix).Width);
        // 38 DIP слева + текст + 8 DIP справа; при увеличенном тексте меню расширяется по содержимому.
        var widthPx = Math.Max((int)Math.Round(175 * scale), (int)Math.Round(38 * scale) + maxTextWidth + (int)Math.Round(8 * scale));
        var heightPx = (int)Math.Round(81 * scale);

        // AutoSize по фактическим строкам исключает прокрутку и обрезку; ширина 175 DIP — через MinimumSize.
        var menu = new Forms.ContextMenuStrip
        {
            AutoSize = true,
            MinimumSize = new Drawing.Size(widthPx, 0),
            ShowImageMargin = false,
            ShowCheckMargin = false,
            DropShadowEnabled = true,
            BackColor = highContrast ? SystemColors.Menu : Color.FromArgb(255, 249, 249, 249),
            ForeColor = HighContrastText(),
            Font = font,
        };

        var rowHeight = Math.Max(1, (int)Math.Round(24 * scale));
        Forms.ToolStripMenuItem Item(string text, Action action)
        {
            var item = new Forms.ToolStripMenuItem(text)
            {
                AutoSize = false,
                Size = new Drawing.Size(widthPx, rowHeight),
                Margin = Forms.Padding.Empty,
                Padding = Forms.Padding.Empty,
                DisplayStyle = Forms.ToolStripItemDisplayStyle.None,
                BackColor = Color.Transparent,
            };
            item.Click += (_, _) => action();
            return item;
        }

        var open = Item(labels[0], () => OpenRequested?.Invoke());
        var settings = Item(labels[1], () => SettingsRequested?.Invoke());
        var exit = Item(labels[2], () => ExitRequested?.Invoke());
        var separator = new Forms.ToolStripSeparator
        {
            AutoSize = false,
            Size = new Drawing.Size(widthPx, Math.Max(1, (int)Math.Round(5 * scale))),
            Margin = Forms.Padding.Empty,
        };

        // 24 + 24 + 5 + 24 = 77 DIP строк + внутренние поля 2+2 = 81 DIP при 100%; высота считается самим ToolStrip.
        var entries = new[] { open, settings, exit };
        menu.Items.Add(open);
        menu.Items.Add(settings);
        menu.Items.Add(separator);
        menu.Items.Add(exit);
        menu.Renderer = new TrayMenuRenderer(entries, scale, font, highContrast);
        menu.HandleCreated += (_, _) => ApplyRoundedRegion(menu, SystemScale());
        menu.Opening += (_, _) => ApplyRoundedRegion(menu, SystemScale());
        menu.Opened += (_, _) =>
        {
            ApplyRoundedRegion(menu, SystemScale());
            FitToWorkingArea(menu);
        };
        return menu;
    }

    private static Color HighContrastText() => System.Windows.SystemParameters.HighContrast ? SystemColors.MenuText : Color.Black;

    private static void ApplyRoundedRegion(Forms.ContextMenuStrip menu, float scale)
    {
        if (menu.Width <= 0 || menu.Height <= 0) return;
        using var path = RoundedRect(new RectangleF(0, 0, menu.Width, menu.Height), 4f * scale);
        var old = menu.Region;
        menu.Region = new Drawing.Region(path);
        old?.Dispose();
    }

    private static void FitToWorkingArea(Forms.Control menu)
    {
        var screen = Forms.Screen.FromPoint(Forms.Cursor.Position);
        var work = screen.WorkingArea;
        var bounds = menu.Bounds;
        var x = bounds.X;
        var y = bounds.Y;
        if (x + bounds.Width > work.Right) x = Math.Max(work.Left, work.Right - bounds.Width);
        if (y + bounds.Height > work.Bottom) y = Math.Max(work.Top, work.Bottom - bounds.Height);
        if (x < work.Left) x = work.Left;
        if (y < work.Top) y = work.Top;
        if (x != bounds.X || y != bounds.Y) menu.Location = new Drawing.Point(x, y);
    }

    private void RebuildMenu()
    {
        if (_disposed) return;
        var next = BuildMenu();
        var old = _menu;
        _menu = next;
        _notify.ContextMenuStrip = next;
        old?.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        }
        catch { }
        try { _listener.Destroy(); } catch { }
        _notify.Visible = false;
        _notify.ContextMenuStrip = null;
        _notify.Dispose();
        _menu.Dispose();
        _icon?.Dispose();
        _icon = null;
    }
}
