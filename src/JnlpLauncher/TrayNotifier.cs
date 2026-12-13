using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace JnlpLauncher
{
    /// <summary>
    /// Windows-Benachrichtigung ueber ein Symbol im Infobereich (Shell_NotifyIcon mit Sprechblase).
    /// Windows 10/11 zeigt sie als normale Benachrichtigung unten rechts an - auch wenn ein anderes
    /// Fenster (z.B. die Druckanwendung) im Vordergrund ist und Windows das Hervorholen des eigenen
    /// Fensters verhindert. Ohne zusaetzliche Bibliotheken; das Symbol verschwindet nach einem Klick
    /// auf die Meldung oder mit dem Programm.
    /// </summary>
    internal sealed class TrayNotifier : IDisposable
    {
        public enum Level { Info = 1, Warning = 2, Error = 3 }

        private const int CallbackMessage = 0x8000 + 0x42; // WM_APP + n
        private const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4;
        private const uint NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10;
        private const uint NiifRespectQuietTime = 0x80;
        private const uint NotifyIconVersion4 = 4;
        private const int NinSelect = 0x400, NinBalloonUserClick = 0x405, NinKeySelect = 0x401;
        private const int WmLButtonUp = 0x202;

        private readonly Window _window;
        private readonly string _tooltip;
        private HwndSource? _source;
        private IntPtr _icon;
        private bool _added;

        public TrayNotifier(Window window, string tooltip)
        {
            _window = window;
            _tooltip = tooltip;
        }

        /// <summary>Zeigt eine Benachrichtigung. Fehler werden geschluckt: Sie ist nur ein Zusatz.</summary>
        public bool Show(string title, string text, Level level)
        {
            try
            {
                var hwnd = new WindowInteropHelper(_window).Handle;
                if (hwnd == IntPtr.Zero) return false;
                if (_source == null)
                {
                    _source = HwndSource.FromHwnd(hwnd);
                    _source?.AddHook(WndProc);
                }
                if (_icon == IntPtr.Zero && Environment.ProcessPath is { } exe)
                    _icon = ExtractIcon(IntPtr.Zero, exe, 0);

                var data = NewData(hwnd);
                if (!_added)
                {
                    data.uFlags = NifMessage | NifIcon | NifTip;
                    if (!Shell_NotifyIcon(NimAdd, ref data)) return false;
                    _added = true;
                    data.uTimeoutOrVersion = NotifyIconVersion4;
                    Shell_NotifyIcon(NimSetVersion, ref data);
                }
                data.uFlags = NifInfo;
                data.szInfoTitle = Truncate(title, 63);
                data.szInfo = Truncate(text, 255);
                data.dwInfoFlags = (uint)level | NiifRespectQuietTime;
                return Shell_NotifyIcon(NimModify, ref data);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ExternalException)
            {
                return false;
            }
        }

        private void RemoveIcon()
        {
            if (!_added) return;
            var data = NewData(new WindowInteropHelper(_window).Handle);
            Shell_NotifyIcon(NimDelete, ref data);
            _added = false;
        }

        public void Dispose()
        {
            RemoveIcon();
            _source?.RemoveHook(WndProc);
            _source = null;
            if (_icon != IntPtr.Zero) { DestroyIcon(_icon); _icon = IntPtr.Zero; }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != CallbackMessage) return IntPtr.Zero;
            var ev = (int)((long)lParam & 0xFFFF);
            if (ev is NinBalloonUserClick or NinSelect or NinKeySelect or WmLButtonUp)
            {
                if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
                _window.Activate();
                RemoveIcon(); // Meldung gelesen: Symbol entfernen
                handled = true;
            }
            return IntPtr.Zero;
        }

        private NotifyIconData NewData(IntPtr hwnd) => new()
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = hwnd,
            uID = 1,
            uCallbackMessage = CallbackMessage,
            hIcon = _icon,
            szTip = Truncate(_tooltip, 127),
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };

        private static string Truncate(string text, int max)
        {
            text = text.Replace("\r", string.Empty).Trim();
            return text.Length <= max ? text : text.Substring(0, max - 1) + "…";
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NotifyIconData
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconW")]
        private static extern IntPtr ExtractIcon(IntPtr hInst, string exeFileName, int iconIndex);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);
    }
}
