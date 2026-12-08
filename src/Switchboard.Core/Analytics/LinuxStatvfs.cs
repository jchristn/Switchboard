namespace Switchboard.Core.Analytics
{
    using System;
    using System.Runtime.InteropServices;

    /// <summary>
    /// Free and total bytes of a Linux file system from statvfs, scaled by f_frsize (the block unit), not f_bsize.
    /// </summary>
    internal static class LinuxStatvfs
    {
        #region Internal-Methods

        /// <summary>
        /// Read the space available to an unprivileged process and the total size of the file system holding a path.
        /// </summary>
        /// <param name="path">A path on the file system.</param>
        /// <param name="freeBytes">Bytes available to an unprivileged process (f_bavail * f_frsize).</param>
        /// <param name="totalBytes">Size of the file system (f_blocks * f_frsize).</param>
        /// <returns>True when read; false on another platform, a 32-bit process, or a failed call.</returns>
        internal static bool TryRead(string path, out long freeBytes, out long totalBytes)
        {
            freeBytes = 0;
            totalBytes = 0;
            if (!OperatingSystem.IsLinux() || IntPtr.Size != 8) return false;

            // 64-bit glibc and musl: f_bsize, f_frsize, f_blocks, f_bfree, f_bavail, ... each 8 bytes; 112 bytes in all.
            IntPtr buffer = Marshal.AllocHGlobal(256);
            try
            {
                if (statvfs(path, buffer) != 0) return false;
                long frsize = Marshal.ReadInt64(buffer, 8);
                long blocks = Marshal.ReadInt64(buffer, 16);
                long bavail = Marshal.ReadInt64(buffer, 32);
                if (frsize <= 0 || blocks < 0 || bavail < 0) return false;
                totalBytes = blocks * frsize;
                freeBytes = bavail * frsize;
                return true;
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is OverflowException)
            {
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        #endregion

        #region Private-Methods

        [DllImport("libc", SetLastError = true)]
        private static extern int statvfs([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr buffer);

        #endregion
    }
}
