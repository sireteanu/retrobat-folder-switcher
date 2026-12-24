using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace RetroBatFolderSwitcher
{
    /// <summary>
    /// Sync inputs can be a .vhdx (or .vhd) disk image instead of a folder: it is attached read-only
    /// with Windows' virtual disk API, mirrored like a folder, then detached. Attaching needs admin
    /// rights, so when the app isn't elevated it starts one elevated copy of itself (--vhdx-helper)
    /// for the whole sync run: one UAC prompt. The helper holds the disks open; if it (or the app)
    /// goes away, Windows detaches them by itself.
    /// </summary>
    internal static class Vhdx
    {
        public static bool IsImage(string path)
        {
            string ext = Path.GetExtension((path ?? "").Trim().Trim('"'));
            return ext.Equals(".vhdx", StringComparison.OrdinalIgnoreCase) || ext.Equals(".vhd", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        // ---------- Windows virtual disk API ----------

        [StructLayout(LayoutKind.Sequential)]
        private struct VIRTUAL_STORAGE_TYPE { public uint DeviceId; public Guid VendorId; }

        [StructLayout(LayoutKind.Sequential)]
        private struct OPEN_VIRTUAL_DISK_PARAMETERS_V2
        {
            public int Version;              // 2
            public int GetInfoOnly;          // BOOL
            public int ReadOnly;             // BOOL
            public Guid ResiliencyGuid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ATTACH_VIRTUAL_DISK_PARAMETERS_V1 { public int Version; public uint Reserved; }

        private const uint OPEN_VIRTUAL_DISK_FLAG_NONE = 0;
        private const uint VIRTUAL_DISK_ACCESS_NONE = 0;
        private const uint ATTACH_VIRTUAL_DISK_FLAG_READ_ONLY = 0x1;
        private const uint DETACH_VIRTUAL_DISK_FLAG_NONE = 0;

        [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
        private static extern int OpenVirtualDisk(ref VIRTUAL_STORAGE_TYPE type, string path, uint access, uint flags,
            ref OPEN_VIRTUAL_DISK_PARAMETERS_V2 parameters, out SafeFileHandle handle);

        [DllImport("virtdisk.dll")]
        private static extern int AttachVirtualDisk(SafeFileHandle handle, IntPtr securityDescriptor, uint flags,
            uint providerSpecificFlags, ref ATTACH_VIRTUAL_DISK_PARAMETERS_V1 parameters, IntPtr overlapped);

        [DllImport("virtdisk.dll")]
        private static extern int DetachVirtualDisk(SafeFileHandle handle, uint flags, uint providerSpecificFlags);

        [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
        private static extern int GetVirtualDiskPhysicalPath(SafeFileHandle handle, ref int sizeInBytes, StringBuilder path);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstVolume(StringBuilder name, int len);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool FindNextVolume(IntPtr find, StringBuilder name, int len);

        [DllImport("kernel32.dll")]
        private static extern bool FindVolumeClose(IntPtr find);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetVolumePathNamesForVolumeName(string volume, [Out] char[] names, int len, out int returned);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetVolumeMountPoint(string mountPoint, string volume);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool DeleteVolumeMountPoint(string mountPoint);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle dev, uint code, IntPtr inBuf, int inLen, byte[] outBuf, int outLen, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll")]
        private static extern uint GetLogicalDrives();

        private const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
        private const uint FILE_SHARE_READ_WRITE = 0x3, OPEN_EXISTING = 3;

        private static string ErrorText(int code) => new Win32Exception(code).Message + " (" + code + ")";

        /// <summary>An attached image. Dispose detaches it (if this app attached it) and frees the handle.</summary>
        internal sealed class Mount : IDisposable
        {
            public string Image, Root;
            public bool Ours;              // attached by us (detached again by us)
            public string AddedLetter;     // drive letter we gave it (removed again by us)
            internal SafeFileHandle Handle;

            public void Dispose()
            {
                if (Handle == null) return;
                if (AddedLetter != null) { try { DeleteVolumeMountPoint(AddedLetter); } catch { } }
                if (Ours) DetachVirtualDisk(Handle, DETACH_VIRTUAL_DISK_FLAG_NONE, 0);
                Handle.Dispose();
                Handle = null;
            }
        }

        /// <summary>Attaches read-only (or uses it if it's already attached) and finds its drive.</summary>
        private static Mount Attach(string image, out string error)
        {
            error = null;
            var type = new VIRTUAL_STORAGE_TYPE();          // unknown type + vendor: Windows works it out from the file
            var open = new OPEN_VIRTUAL_DISK_PARAMETERS_V2 { Version = 2, ReadOnly = 1 };
            int rc = OpenVirtualDisk(ref type, image, VIRTUAL_DISK_ACCESS_NONE, OPEN_VIRTUAL_DISK_FLAG_NONE, ref open, out SafeFileHandle h);
            if (rc != 0) { error = "can't open the image: " + ErrorText(rc); return null; }
            var m = new Mount { Image = image, Handle = h };
            try
            {
                string phys = PhysicalPath(h);
                if (phys == null)
                {
                    var attach = new ATTACH_VIRTUAL_DISK_PARAMETERS_V1 { Version = 1 };
                    rc = AttachVirtualDisk(h, IntPtr.Zero, ATTACH_VIRTUAL_DISK_FLAG_READ_ONLY, 0, ref attach, IntPtr.Zero);
                    if (rc != 0) { error = "Windows couldn't attach the image: " + ErrorText(rc); m.Dispose(); return null; }
                    m.Ours = true;
                    for (int i = 0; i < 50 && (phys = PhysicalPath(h)) == null; i++) Thread.Sleep(100);
                    if (phys == null) { error = "the image attached but Windows gave it no disk"; m.Dispose(); return null; }
                }
                int disk;
                if (!int.TryParse(new string(phys.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray()), out disk))
                { error = "unexpected disk path " + phys; m.Dispose(); return null; }

                // wait for its volume to show up (Windows needs a moment after attaching)
                string volume = null, root = null;
                for (int i = 0; i < 100 && volume == null; i++) { volume = VolumeOnDisk(disk); if (volume == null) Thread.Sleep(150); }
                if (volume == null) { error = "no readable partition found in the image (is it NTFS/exFAT/FAT?)"; m.Dispose(); return null; }
                for (int i = 0; i < 20 && root == null; i++) { root = DriveLetterOf(volume); if (root == null) Thread.Sleep(150); }
                if (root == null)
                {
                    // Windows didn't give it a letter (automount off?): give it a free one, removed again afterwards
                    string free = FreeLetter();
                    if (free == null) { error = "no free drive letter for the image"; m.Dispose(); return null; }
                    if (!SetVolumeMountPoint(free, volume)) { error = "couldn't give the image a drive letter: " + ErrorText(Marshal.GetLastWin32Error()); m.Dispose(); return null; }
                    m.AddedLetter = free;
                    root = free;
                }
                m.Root = root;
                return m;
            }
            catch (Exception ex) { error = ex.Message; m.Dispose(); return null; }
        }

        private static string PhysicalPath(SafeFileHandle h)
        {
            int size = 260 * 2;
            var sb = new StringBuilder(260);
            return GetVirtualDiskPhysicalPath(h, ref size, sb) == 0 && sb.Length > 0 ? sb.ToString() : null;
        }

        /// <summary>The first volume ("\\?\Volume{...}\") that lives on the given disk number.</summary>
        private static string VolumeOnDisk(int disk)
        {
            var name = new StringBuilder(260);
            IntPtr find = FindFirstVolume(name, name.Capacity);
            if (find == new IntPtr(-1)) return null;
            try
            {
                do
                {
                    string vol = name.ToString();
                    using (var dev = CreateFile(vol.TrimEnd('\\'), 0, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                    {
                        if (dev.IsInvalid) continue;
                        var buf = new byte[256];
                        if (DeviceIoControl(dev, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, IntPtr.Zero, 0, buf, buf.Length, out int got, IntPtr.Zero)
                            && got >= 16 && BitConverter.ToUInt32(buf, 0) > 0 && BitConverter.ToUInt32(buf, 8) == (uint)disk)
                            return vol;
                    }
                } while (FindNextVolume(find, name, name.Capacity));
            }
            finally { FindVolumeClose(find); }
            return null;
        }

        private static string DriveLetterOf(string volume)
        {
            var buf = new char[1024];
            if (!GetVolumePathNamesForVolumeName(volume, buf, buf.Length, out int n)) return null;
            return new string(buf, 0, Math.Max(0, n)).Split('\0').FirstOrDefault(p => p.Length == 3 && p[1] == ':');
        }

        private static string FreeLetter()
        {
            uint used = GetLogicalDrives();
            for (char c = 'Z'; c >= 'G'; c--)
                if ((used & (1u << (c - 'A'))) == 0) return c + ":\\";
            return null;
        }

        // ---------- a mount session for one sync run ----------

        public sealed class Session : IDisposable
        {
            /// <summary>image path -> root ("X:\") for the images that mounted.</summary>
            public readonly Dictionary<string, string> Roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            /// <summary>image path -> why it didn't mount.</summary>
            public readonly Dictionary<string, string> Errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal readonly List<Mount> Mounts = new List<Mount>();
            internal string DoneFile;
            internal Process Helper;
            internal Action<string> Log;

            public void Dispose()
            {
                if (DoneFile != null)
                {
                    try { File.WriteAllText(DoneFile, "done"); } catch { }
                    try { Helper?.WaitForExit(60000); } catch { }
                    string baseName = Path.ChangeExtension(DoneFile, null);
                    foreach (var f in new[] { DoneFile, baseName + ".out", baseName + ".req" })
                        try { File.Delete(f); } catch { }
                    DoneFile = null;
                    Log?.Invoke("Disk image(s) unmounted.");
                }
                foreach (var m in Mounts)
                {
                    if (m.Ours) Log?.Invoke("Unmounting " + m.Image);
                    try { m.Dispose(); } catch (Exception ex) { Log?.Invoke("Couldn't unmount " + m.Image + ": " + ex.Message); }
                }
                Mounts.Clear();
            }
        }

        private static void MountAll(IEnumerable<string> images, Session s, Action<string> log)
        {
            foreach (var img in images)
            {
                log?.Invoke("Mounting " + img + " (read-only)...");
                var m = Attach(img, out string err);
                if (m == null) { s.Errors[img] = err; log?.Invoke("  couldn't: " + err); continue; }
                s.Mounts.Add(m);
                s.Roots[img] = m.Root;
                log?.Invoke("  mounted at " + m.Root + (m.Ours ? "" : " (it was already mounted - it stays mounted afterwards)"));
            }
        }

        /// <summary>Mounts every image read-only. Asks for admin rights once when the app isn't elevated.</summary>
        public static Session Open(IEnumerable<string> images, Action<string> log, Func<bool> stop)
        {
            var list = images.Select(i => i.Trim().Trim('"')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var s = new Session { Log = log };
            if (list.Count == 0) return s;

            if (IsAdmin()) { MountAll(list, s, log); return s; }

            string baseName = Path.Combine(Path.GetTempPath(), "rbfs-vhdx-" + Guid.NewGuid().ToString("N"));
            string req = baseName + ".req", outFile = baseName + ".out";
            File.WriteAllLines(req, new[] { Process.GetCurrentProcess().Id.ToString() }.Concat(list));
            log("Mounting " + list.Count + " disk image(s) needs admin rights - answer the Windows prompt...");
            Process helper;
            try
            {
                helper = Process.Start(new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location,
                    "--vhdx-helper \"" + req + "\"") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            }
            catch (Win32Exception)
            {
                try { File.Delete(req); } catch { }
                foreach (var img in list) s.Errors[img] = "admin rights were refused";
                return s;
            }
            s.Helper = helper;
            s.DoneFile = baseName + ".done";

            // wait for the helper's READY (or its exit)
            var sw = Stopwatch.StartNew();
            while (true)
            {
                string[] lines = null;
                try { if (File.Exists(outFile)) lines = ReadShared(outFile); } catch { }
                if (lines != null && lines.Contains("READY"))
                {
                    foreach (var l in lines)
                    {
                        var p = l.Split('\t');
                        if (p[0] == "OK" && p.Length >= 4)
                        {
                            s.Roots[p[1]] = p[2];
                            log("Mounted " + p[1] + " at " + p[2] + (p[3] == "1" ? "" : " (it was already mounted - it stays mounted afterwards)"));
                        }
                        else if (p[0] == "ERR" && p.Length >= 3) { s.Errors[p[1]] = p[2]; log("Couldn't mount " + p[1] + ": " + p[2]); }
                    }
                    break;
                }
                if (helper.HasExited || stop() || sw.Elapsed > TimeSpan.FromMinutes(5))
                {
                    foreach (var img in list.Where(i => !s.Roots.ContainsKey(i)))
                        s.Errors[img] = helper.HasExited ? "the admin helper stopped before mounting" : "stopped";
                    break;
                }
                Thread.Sleep(300);
            }
            return s;
        }

        private static string[] ReadShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs, Encoding.UTF8))
                return r.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>The elevated helper: mounts, reports, holds the disks until the app is done, unmounts.</summary>
        public static int RunHelper(string req)
        {
            string baseName = Path.ChangeExtension(req, null);
            string outFile = baseName + ".out", done = baseName + ".done";
            string[] lines;
            try { lines = File.ReadAllLines(req); } catch { return 1; }
            int.TryParse(lines.FirstOrDefault(), out int parentPid);
            var s = new Session();
            var report = new StringBuilder();
            foreach (var img in lines.Skip(1).Where(l => l.Trim().Length > 0))
            {
                var m = Attach(img, out string err);
                if (m == null) { report.Append("ERR\t").Append(img).Append('\t').Append((err ?? "").Replace('\t', ' ')).Append("\r\n"); continue; }
                s.Mounts.Add(m);
                report.Append("OK\t").Append(img).Append('\t').Append(m.Root).Append('\t').Append(m.Ours ? "1" : "0").Append("\r\n");
            }
            report.Append("READY\r\n");
            File.WriteAllText(outFile, report.ToString(), Encoding.UTF8);

            Process parent = null;
            try { parent = Process.GetProcessById(parentPid); } catch { }
            while (!File.Exists(done))
            {
                try { if (parent == null || parent.HasExited) break; } catch { break; }
                Thread.Sleep(500);
            }
            s.Dispose();
            return 0;
        }
    }
}
