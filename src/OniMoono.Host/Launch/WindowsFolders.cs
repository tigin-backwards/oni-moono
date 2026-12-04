using System;

namespace OniMoono.Host
{
    /// Windows known folders .NET's SpecialFolder does not name.
    internal static class WindowsFolders
    {
        static readonly Guid LocalAppDataLowId = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");

        [System.Runtime.InteropServices.DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);

        [System.Runtime.InteropServices.DllImport("ole32.dll")]
        static extern void CoTaskMemFree(IntPtr p);

        /// %USERPROFILE%\AppData\LocalLow, where Unity's Windows player keeps persistent data.
        public static string LocalAppDataLow()
        {
            int hr = SHGetKnownFolderPath(LocalAppDataLowId, 0, IntPtr.Zero, out var p);
            if (hr != 0) throw new InvalidOperationException($"The LocalLow folder could not be found (0x{hr:X8}).");
            try { return System.Runtime.InteropServices.Marshal.PtrToStringUni(p)!; }
            finally { CoTaskMemFree(p); }
        }
    }
}
