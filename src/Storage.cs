using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace GtnhMigrator
{
    internal static class Storage
    {
        // Query the actual destination directory to account for mounted volumes,
        // UNC paths and the caller's quota. Unknown free space is not zero.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetDiskFreeSpaceEx(string directory, out ulong free, IntPtr total, IntPtr totalFree);

        static long? Free(string directory)
        {
            ulong free;
            if (!GetDiskFreeSpaceEx(directory.TrimEnd('\\') + "\\", out free, IntPtr.Zero, IntPtr.Zero)) return null;
            return free > Int64.MaxValue ? Int64.MaxValue : (long)free;
        }

        public static string Format(long bytes)
        {
            string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
            double size = bytes;
            int unit = 0;
            while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
            return size.ToString("0.##", CultureInfo.InvariantCulture) + " " + units[unit];
        }

        public static void Measure(Plan plan)
        {
            plan.WriteBytes = plan.Files.Where(f => f.Writes).Sum(f => f.IncomingBytes);
            plan.BackupBytes = plan.Files.Where(f => f.Writes).Sum(f => f.OriginalBytes);
            plan.AvailableBytes = Free(plan.Target.Game);
        }

        public static void RequireSpace(Plan plan)
        {
            plan.AvailableBytes = Free(plan.Target.Game);
            if (plan.InsufficientSpace)
                throw new IOException("目标盘空间不足。预计至少需要 " + Format(plan.RequiredBytes) +
                    "，可用 " + Format(plan.AvailableBytes.Value) + "。请释放空间后重新预览。");
        }
    }
}
