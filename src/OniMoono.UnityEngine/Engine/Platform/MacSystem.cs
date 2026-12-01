using System;
using System.Runtime.InteropServices;
using System.Text;

namespace OniMoono.Engine.Platform
{
    /// macOS system values by name (sysctlbyname(3)): the CPU's brand string, the model
    /// identifier, the physical memory, for SystemInfo.
    internal static class MacSysctl
    {
        const string LibSystem = "/usr/lib/libSystem.B.dylib";

        [DllImport(LibSystem, EntryPoint = "sysctlbyname")]
        static extern unsafe int SysctlByName([MarshalAs(UnmanagedType.LPUTF8Str)] string name, void* oldp, nuint* oldlenp, void* newp, nuint newlen);

        /// A string value ("machdep.cpu.brand_string", "hw.model"), or null.
        public static unsafe string String(string name)
        {
            if (!OperatingSystem.IsMacOS()) return null;
            nuint length = 0;
            if (SysctlByName(name, null, &length, null, 0) != 0 || length == 0) return null;
            var buffer = new byte[(int)length];
            fixed (byte* p = buffer)
                if (SysctlByName(name, p, &length, null, 0) != 0) return null;
            var text = Encoding.UTF8.GetString(buffer, 0, (int)Math.Min(length, (nuint)buffer.Length)).TrimEnd('\0').Trim();
            return text.Length > 0 ? text : null;
        }

        /// An integer value ("hw.memsize"), or -1.
        public static unsafe long Int64(string name)
        {
            if (!OperatingSystem.IsMacOS()) return -1;
            long value = 0;
            nuint length = sizeof(long);
            if (SysctlByName(name, &value, &length, null, 0) != 0) return -1;
            return length switch { 8 => value, 4 => (int)value, _ => -1 };
        }
    }

    internal static class OperatingSystemName
    {
        /// Unity's SystemInfo.operatingSystem on macOS: "Mac OS X" and the three-part version
        /// ("Mac OS X 15.7.2"; a missing part reads 0). To verify against the original on a Mac.
        public static string MacOS(Version version)
            => $"Mac OS X {version.Major}.{Math.Max(version.Minor, 0)}.{Math.Max(version.Build, 0)}";
    }
}
