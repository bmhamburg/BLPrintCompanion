using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace JnlpLauncher
{
    /// <summary>
    /// Farbschema hell/dunkel nach der Windows-Einstellung "App-Modus", plus hoher Kontrast.
    /// Die Farben werden als Ressourcen gesetzt und ueber DynamicResource verwendet,
    /// so dass ein Wechsel in Windows sofort uebernommen wird.
    /// </summary>
    internal static class Theme
    {
        public static bool IsDark { get; private set; }

        // Stil "Papier": ruhiger, kuehler Grund, weisse Karten mit weichem Schatten, Tinte als Hauptfarbe.
        // Alle Textfarben erreichen auf ihrem Hintergrund mindestens 4.5:1.
        private static readonly Dictionary<string, (uint Light, uint Dark)> Palette = new()
        {
            ["WindowFill"] = (0xFFF3F4F7, 0xFF0D0F13),
            ["CardFill"] = (0xFFFFFFFF, 0xFF171A21),
            ["CardStroke"] = (0x140F1218, 0x1FFFFFFF),
            ["FlyoutFill"] = (0xFFFFFFFF, 0xFF1A1D25),
            ["LayerFill"] = (0xFFF6F7F9, 0xFF20242C),
            ["DividerStroke"] = (0xFFEEF0F4, 0xFF282C35),

            ["TextPrimary"] = (0xFF0F1218, 0xFFF2F4F8),
            ["TextSecondary"] = (0xFF555D6E, 0xFFABB3C2),
            ["TextTertiary"] = (0xFF656D7F, 0xFF939BAD),
            ["TextDisabled"] = (0xFFA3A9B6, 0xFF5E6675),

            ["ControlFill"] = (0xFFFFFFFF, 0xFF20242C),
            ["ControlFillHover"] = (0xFFF6F7F9, 0xFF282C35),
            ["ControlFillPressed"] = (0xFFEEF0F4, 0xFF1B1E26),
            ["ControlFillDisabled"] = (0xFFE9EBF0, 0xFF1C1F27),
            ["ControlStroke"] = (0x1F0F1218, 0x24FFFFFF),
            ["SubtleFillHover"] = (0x0B0F1218, 0x14FFFFFF),
            ["SubtleFillPressed"] = (0x140F1218, 0x0CFFFFFF),
            ["InputFill"] = (0xFFF6F7F9, 0xFF13161C),
            ["InputFillFocused"] = (0xFFFFFFFF, 0xFF101217),
            ["ScrollThumb"] = (0x590F1218, 0x66FFFFFF),

            // Hauptschaltflaeche: Tinte (hell) bzw. fast Weiss (dunkel)
            ["PrimaryFill"] = (0xFF0F1218, 0xFFF2F4F8),
            ["PrimaryFillHover"] = (0xFF2A303C, 0xFFFFFFFF),
            ["PrimaryFillPressed"] = (0xFF000000, 0xFFD5DAE3),
            ["OnPrimary"] = (0xFFFFFFFF, 0xFF0F1218),

            // Akzent (Auswahl, Links, Ablegen)
            ["AccentFill"] = (0xFF2B50E8, 0xFF7C9BFF),
            ["AccentFillHover"] = (0xFF1F40C8, 0xFF98B1FF),
            ["AccentFillPressed"] = (0xFF1A36B0, 0xFF6584F0),
            ["OnAccent"] = (0xFFFFFFFF, 0xFF0F1218),
            ["AccentText"] = (0xFF2B50E8, 0xFF9CB3FF),
            ["AccentSubtle"] = (0xFFEEF2FF, 0xFF1D2442),
            ["AccentStroke"] = (0xFFDCE3FF, 0xFF2E3A6B),
            ["FocusStroke"] = (0xFF2B50E8, 0xFF9CB3FF),
            ["DropStroke"] = (0xFFC4C9D4, 0xFF3A404C),

            ["SuccessFill"] = (0xFF16A34A, 0xFF22C55E),
            ["SuccessText"] = (0xFF166534, 0xFF7EE2A8),
            ["SuccessSubtle"] = (0xFFF0FDF4, 0xFF10261A),
            ["DangerFill"] = (0xFFDC2626, 0xFFF0524F),
            ["DangerText"] = (0xFFB42318, 0xFFFFA19A),
            ["DangerSubtle"] = (0xFFFEF3F2, 0xFF2D1617),
            ["OnStatus"] = (0xFFFFFFFF, 0xFF0D0F13),
            ["WarningText"] = (0xFF8A5300, 0xFFFCD34D),
            ["WarningSubtle"] = (0xFFFFF7E6, 0xFF2B2210),
            ["InfoText"] = (0xFF2B50E8, 0xFF9CB3FF),
            ["InfoSubtle"] = (0xFFEEF2FF, 0xFF1D2442),
            ["Scrim"] = (0x660F1218, 0xB3000000),
        };

        public static void Apply(ResourceDictionary resources)
        {
            IsDark = ReadAppsUseDarkTheme();
            if (SystemParameters.HighContrast)
            {
                ApplyHighContrast(resources);
                return;
            }
            foreach (var (key, (light, dark)) in Palette)
                resources[key] = Brush(IsDark ? dark : light);
            // Weicher Kartenschatten; im dunklen Modus kraeftiger, damit er sichtbar bleibt
            resources["ShadowOpacity"] = IsDark ? 0.45 : 0.10;
        }

        /// <summary>Bei hohem Kontrast ausschliesslich Systemfarben verwenden.</summary>
        private static void ApplyHighContrast(ResourceDictionary r)
        {
            r["ShadowOpacity"] = 0.0;
            foreach (var key in Palette.Keys) r[key] = SystemColors.WindowTextBrush;
            foreach (var key in new[] { "WindowFill", "CardFill", "FlyoutFill", "LayerFill", "ControlFill", "ControlFillDisabled",
                                         "InputFill", "InputFillFocused", "SuccessSubtle", "DangerSubtle", "WarningSubtle",
                                         "InfoSubtle", "AccentSubtle", "Scrim", "SubtleFillPressed" })
                r[key] = SystemColors.WindowBrush;
            foreach (var key in new[] { "ControlFillHover", "SubtleFillHover", "AccentFill", "AccentFillHover", "AccentFillPressed",
                                         "PrimaryFill", "PrimaryFillHover", "PrimaryFillPressed" })
                r[key] = SystemColors.HighlightBrush;
            r["OnAccent"] = SystemColors.HighlightTextBrush;
            r["OnPrimary"] = SystemColors.HighlightTextBrush;
            r["OnStatus"] = SystemColors.WindowBrush;
            r["TextDisabled"] = SystemColors.GrayTextBrush;
            r["AccentText"] = SystemColors.HotTrackBrush;
        }

        private static bool ReadAppsUseDarkTheme()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
            {
                return false;
            }
        }

        private static SolidColorBrush Brush(uint argb)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
            b.Freeze();
            return b;
        }

        public static Brush Get(string key) => (Brush)Application.Current.Resources[key];

        // ---------------- Dunkle Titelleiste (Windows 10 20H1+ / Windows 11) ----------------

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void ApplyTitleBar(Window window)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                var dark = IsDark && !SystemParameters.HighContrast ? 1 : 0;
                // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE; aeltere Windows-Versionen ignorieren den Aufruf
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        }
    }
}
