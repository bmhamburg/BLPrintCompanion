using System;
using System.IO;
using System.Runtime.InteropServices;

namespace JnlpLauncher
{
    /// <summary>Papierkorb und Download-Ordner der Windows-Shell (ohne Dialoge).</summary>
    internal static class RecycleBin
    {
        /// <summary>Verschiebt eine Datei in den Papierkorb. Gibt null bei Erfolg zurueck, sonst den Fehler.</summary>
        public static string? TrySend(string path)
        {
            if (!File.Exists(path)) return "file not found";
            var op = new SHFILEOPSTRUCTW
            {
                wFunc = FO_DELETE,
                pFrom = Path.GetFullPath(path) + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
            };
            var rc = SHFileOperationW(ref op);
            if (rc != 0) return $"SHFileOperation error 0x{rc:X}";
            return op.fAnyOperationsAborted ? "aborted" : null;
        }

        /// <summary>Download-Ordner des Benutzers (auch wenn er verschoben wurde).</summary>
        public static string? DownloadsFolder()
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var ptr) == 0)
            {
                try { return Marshal.PtrToStringUni(ptr); }
                finally { Marshal.FreeCoTaskMem(ptr); }
            }
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return string.IsNullOrEmpty(profile) ? null : Path.Combine(profile, "Downloads");
        }

        private const uint FO_DELETE = 3;
        private const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCTW
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string? pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string? lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperationW(ref SHFILEOPSTRUCTW lpFileOp);

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
    }
}
