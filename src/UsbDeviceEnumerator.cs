using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace UsbValidatorCN
{
    public sealed class UsbDiskInfo
    {
        public int DiskNumber;
        public string PhysicalPath;
        public string FriendlyName;
        public string ScsiVendor;
        public string ScsiProduct;
        public string ScsiRevision;
        public string SerialNumber;
        public string PnpDeviceId;
        public string UsbParentPnpId;
        public string Vid;
        public string Pid;
        public string UsbSpeedText;
        public int UsbSpeedCode; // -1 unknown, 0 low, 1 full, 2 high (2.0), 3 super (3.0+)
        public string UsbVersionBcd;

        public long SizeBytes;
        public int BytesPerSector;
        public string PartitionStyle; // MBR / GPT / RAW
        public bool IsReadOnly;

        public List<string> DriveLetters;
        public string PrimaryDriveLetter; // e.g. "E:" or ""
        public string VolumeLabel;
        public string FileSystem; // exFAT / FAT32 / NTFS / RAW 未格式化
        public long VolumeTotalBytes;
        public long VolumeFreeBytes;
        public bool HasFoundFragments;

        public ControllerMatch Controller;

        public UsbDiskInfo()
        {
            DriveLetters = new List<string>();
            PhysicalPath = "";
            FriendlyName = "";
            ScsiVendor = "";
            ScsiProduct = "";
            ScsiRevision = "";
            SerialNumber = "";
            PnpDeviceId = "";
            UsbParentPnpId = "";
            Vid = "";
            Pid = "";
            UsbSpeedText = "USB (速度未知)";
            UsbSpeedCode = -1;
            UsbVersionBcd = "";
            BytesPerSector = 512;
            PartitionStyle = "未知";
            PrimaryDriveLetter = "";
            VolumeLabel = "";
            FileSystem = "RAW 未格式化";
            Controller = new ControllerMatch();
        }

        public string DisplayTitle
        {
            get
            {
                string letterPart = string.IsNullOrEmpty(PrimaryDriveLetter)
                    ? "无盘符"
                    : (PrimaryDriveLetter + (string.IsNullOrEmpty(VolumeLabel) ? "" : " " + VolumeLabel));
                string fsPart = string.IsNullOrEmpty(FileSystem) ? "RAW" : FileSystem;
                return string.Format("[磁盘 {0}] {1} ({2}) | {3} | 标称 {4} ({5})",
                    DiskNumber,
                    letterPart,
                    fsPart,
                    string.IsNullOrEmpty(FriendlyName) ? "USB 存储设备" : FriendlyName,
                    NativeWin32.FormatDecimalGB(SizeBytes),
                    NativeWin32.FormatBytes(SizeBytes));
            }
        }
    }

    public static class UsbDeviceEnumerator
    {
        private static readonly Regex VidRegex = new Regex(@"VID_([0-9A-Fa-f]{4})", RegexOptions.Compiled);
        private static readonly Regex PidRegex = new Regex(@"PID_([0-9A-Fa-f]{4})", RegexOptions.Compiled);
        private static readonly Regex ScsiVenRegex = new Regex(@"VEN_([^&\\]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex ScsiProdRegex = new Regex(@"PROD_([^&\\]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex ScsiRevRegex = new Regex(@"REV_([^&\\]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string GetSystemDriveLetter()
        {
            try
            {
                string sys = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (!string.IsNullOrEmpty(sys) && sys.Length >= 2)
                {
                    return sys.Substring(0, 2).ToUpperInvariant();
                }
            }
            catch { }
            return "C:";
        }

        public static List<UsbDiskInfo> EnumerateUsbDisks()
        {
            List<UsbDiskInfo> results = new List<UsbDiskInfo>();
            string sysDrive = GetSystemDriveLetter();

            // 1. Collect storage-namespace metadata (BusType, IsSystem, IsBoot, PartitionStyle, Exact Size)
            Dictionary<int, MsftDiskMeta> msftMap = QueryMsftDisks();

            // 2. Map every logical drive letter to its physical disk number via Win32 IOCTL (catches RAW volumes too!)
            Dictionary<int, List<string>> diskToLetters = MapDriveLettersToDisks();

            // 3. Enumerate physical disks from Win32_DiskDrive
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Index, DeviceID, Model, Manufacturer, InterfaceType, MediaType, Size, BytesPerSector, SerialNumber, PNPDeviceID FROM Win32_DiskDrive"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        try
                        {
                            int index = Convert.ToInt32(obj["Index"]);
                            string iface = Convert.ToString(obj["InterfaceType"] ?? "").Trim();
                            string pnp = Convert.ToString(obj["PNPDeviceID"] ?? "").Trim();
                            string model = Convert.ToString(obj["Model"] ?? "").Trim();
                            string media = Convert.ToString(obj["MediaType"] ?? "").Trim();

                            MsftDiskMeta meta;
                            bool hasMeta = msftMap.TryGetValue(index, out meta);

                            // STRICT SAFETY FILTER: USB ONLY, NEVER BOOT/SYSTEM!
                            if (hasMeta && (meta.IsBoot || meta.IsSystem))
                                continue;

                            bool isUsb =
                                string.Equals(iface, "USB", StringComparison.OrdinalIgnoreCase) ||
                                pnp.StartsWith("USBSTOR\\", StringComparison.OrdinalIgnoreCase) ||
                                pnp.StartsWith("SCSI\\DISK&VEN_", StringComparison.OrdinalIgnoreCase) && hasMeta && meta.BusType == 7 ||
                                (hasMeta && meta.BusType == 7);

                            if (!isUsb)
                                continue;

                            // Check mapped letters and ensure system drive (C:) is NEVER touched
                            List<string> letters;
                            if (!diskToLetters.TryGetValue(index, out letters))
                                letters = new List<string>();

                            // Also supplement from WMI association in case IOCTL couldn't open a letter
                            AddWmiDriveLetters(index, letters);

                            bool containsSystemDrive = false;
                            foreach (string dl in letters)
                            {
                                if (string.Equals(dl, sysDrive, StringComparison.OrdinalIgnoreCase))
                                {
                                    containsSystemDrive = true;
                                    break;
                                }
                            }
                            if (containsSystemDrive)
                                continue;

                            UsbDiskInfo info = new UsbDiskInfo();
                            info.DiskNumber = index;
                            info.PhysicalPath = string.Format(@"\\.\PhysicalDrive{0}", index);
                            info.PnpDeviceId = pnp;
                            info.FriendlyName = model.Replace(" USB Device", "").Trim();
                            if (hasMeta && !string.IsNullOrEmpty(meta.FriendlyName))
                            {
                                info.FriendlyName = meta.FriendlyName.Trim();
                            }

                            info.SerialNumber = Convert.ToString(obj["SerialNumber"] ?? "").Trim();
                            if (string.IsNullOrEmpty(info.SerialNumber) && hasMeta && !string.IsNullOrEmpty(meta.SerialNumber))
                                info.SerialNumber = meta.SerialNumber.Trim();

                            long wmiSize = 0;
                            if (obj["Size"] != null) wmiSize = Convert.ToInt64(obj["Size"]);
                            info.SizeBytes = (hasMeta && meta.Size > 0) ? meta.Size : wmiSize;

                            int bps = 512;
                            if (obj["BytesPerSector"] != null) bps = Convert.ToInt32(obj["BytesPerSector"]);
                            if (hasMeta && meta.LogicalSectorSize > 0) bps = meta.LogicalSectorSize;
                            info.BytesPerSector = bps > 0 ? bps : 512;

                            if (hasMeta)
                            {
                                info.IsReadOnly = meta.IsReadOnly;
                                if (meta.PartitionStyle == 1) info.PartitionStyle = "MBR";
                                else if (meta.PartitionStyle == 2) info.PartitionStyle = "GPT";
                                else info.PartitionStyle = "RAW / 未初始化";
                            }

                            // Parse SCSI Vendor/Product/Revision from PNPDeviceID
                            ParseScsiFromPnp(pnp, info);

                            // Refine exact physical disk size & SCSI inquiry via IOCTL if accessible
                            TryQueryPhysicalDriveIoctl(info);

                            // Walk PnP parent tree to get USB\VID_XXXX&PID_YYYY and USB negotiated speed!
                            ResolveUsbParentAndSpeed(pnp, info);

                            // Attach drive letters & volume details
                            info.DriveLetters = letters;
                            if (letters.Count > 0)
                            {
                                info.PrimaryDriveLetter = letters[0];
                                PopulateVolumeDetails(info);
                            }
                            else
                            {
                                info.FileSystem = "无分配盘符 / 未分区";
                            }

                            // Run Controller & Risk Database matching
                            info.Controller = ControllerDatabase.Analyze(
                                info.Vid, info.Pid,
                                info.ScsiVendor, info.ScsiProduct, info.ScsiRevision,
                                info.SizeBytes, info.HasFoundFragments);

                            if (info.SizeBytes > 0)
                            {
                                results.Add(info);
                            }
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }

            results.Sort(delegate(UsbDiskInfo a, UsbDiskInfo b) { return a.DiskNumber.CompareTo(b.DiskNumber); });
            return results;
        }

        public static bool VerifyDiskIsStillSafeUsb(UsbDiskInfo expected, out string reason)
        {
            reason = "";
            if (expected == null)
            {
                reason = "未选择目标 U 盘。";
                return false;
            }
            string sysDrive = GetSystemDriveLetter();
            if (!string.IsNullOrEmpty(expected.PrimaryDriveLetter) &&
                string.Equals(expected.PrimaryDriveLetter, sysDrive, StringComparison.OrdinalIgnoreCase))
            {
                reason = "安全拦截：禁止对系统盘执行任何写入操作！";
                return false;
            }

            List<UsbDiskInfo> current = EnumerateUsbDisks();
            UsbDiskInfo match = null;
            foreach (UsbDiskInfo d in current)
            {
                if (d.DiskNumber == expected.DiskNumber)
                {
                    match = d;
                    break;
                }
            }
            if (match == null)
            {
                reason = string.Format("安全拦截：磁盘 {0} 已断开或不再是 USB 移动存储设备。", expected.DiskNumber);
                return false;
            }
            if (Math.Abs(match.SizeBytes - expected.SizeBytes) > 10485760L)
            {
                reason = "安全拦截：目标磁盘容量发生变化（可能已被更换为其他磁盘），请重新刷新设备列表。";
                return false;
            }
            if (!string.IsNullOrEmpty(expected.SerialNumber) && !string.IsNullOrEmpty(match.SerialNumber) &&
                !string.Equals(expected.SerialNumber, match.SerialNumber, StringComparison.OrdinalIgnoreCase))
            {
                reason = "安全拦截：目标磁盘序列号不匹配，已终止写入以防误操作！";
                return false;
            }
            return true;
        }

        private sealed class MsftDiskMeta
        {
            public int Number;
            public string FriendlyName;
            public int BusType;
            public long Size;
            public int LogicalSectorSize;
            public int PartitionStyle;
            public bool IsBoot;
            public bool IsSystem;
            public bool IsReadOnly;
            public string SerialNumber;
        }

        private static Dictionary<int, MsftDiskMeta> QueryMsftDisks()
        {
            Dictionary<int, MsftDiskMeta> map = new Dictionary<int, MsftDiskMeta>();
            try
            {
                ManagementScope scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                scope.Connect();
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(scope,
                    new ObjectQuery("SELECT Number, FriendlyName, BusType, Size, LogicalSectorSize, PartitionStyle, IsBoot, IsSystem, IsReadOnly, SerialNumber FROM MSFT_Disk")))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        try
                        {
                            MsftDiskMeta m = new MsftDiskMeta();
                            m.Number = Convert.ToInt32(o["Number"]);
                            m.FriendlyName = Convert.ToString(o["FriendlyName"] ?? "");
                            m.BusType = o["BusType"] != null ? Convert.ToInt32(o["BusType"]) : 0;
                            m.Size = o["Size"] != null ? Convert.ToInt64(o["Size"]) : 0;
                            m.LogicalSectorSize = o["LogicalSectorSize"] != null ? Convert.ToInt32(o["LogicalSectorSize"]) : 512;
                            m.PartitionStyle = o["PartitionStyle"] != null ? Convert.ToInt32(o["PartitionStyle"]) : 0;
                            m.IsBoot = o["IsBoot"] != null && Convert.ToBoolean(o["IsBoot"]);
                            m.IsSystem = o["IsSystem"] != null && Convert.ToBoolean(o["IsSystem"]);
                            m.IsReadOnly = o["IsReadOnly"] != null && Convert.ToBoolean(o["IsReadOnly"]);
                            m.SerialNumber = Convert.ToString(o["SerialNumber"] ?? "");
                            map[m.Number] = m;
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return map;
        }

        private static Dictionary<int, List<string>> MapDriveLettersToDisks()
        {
            Dictionary<int, List<string>> map = new Dictionary<int, List<string>>();
            try
            {
                DriveInfo[] drives = DriveInfo.GetDrives();
                foreach (DriveInfo di in drives)
                {
                    try
                    {
                        if (di.DriveType != DriveType.Removable && di.DriveType != DriveType.Fixed)
                            continue;
                        string letter = di.Name.Substring(0, 2).ToUpperInvariant(); // "E:"
                        int diskNum = QueryVolumeDiskNumber(letter);
                        if (diskNum >= 0)
                        {
                            List<string> list;
                            if (!map.TryGetValue(diskNum, out list))
                            {
                                list = new List<string>();
                                map[diskNum] = list;
                            }
                            if (!list.Contains(letter))
                                list.Add(letter);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return map;
        }

        public static int QueryVolumeDiskNumber(string driveLetterColon)
        {
            string volPath = @"\\.\" + driveLetterColon;
            // Opening with access 0 (metadata query) works WITHOUT Administrator rights!
            using (SafeFileHandle h = NativeWin32.CreateFileW(
                volPath,
                0,
                NativeWin32.FILE_SHARE_READ | NativeWin32.FILE_SHARE_WRITE,
                IntPtr.Zero,
                NativeWin32.OPEN_EXISTING,
                0,
                IntPtr.Zero))
            {
                if (h.IsInvalid) return -1;

                // Try IOCTL_STORAGE_GET_DEVICE_NUMBER first
                int structSize = Marshal.SizeOf(typeof(NativeWin32.STORAGE_DEVICE_NUMBER));
                IntPtr buf = Marshal.AllocHGlobal(structSize);
                try
                {
                    uint bytesReturned;
                    if (NativeWin32.DeviceIoControl(h, NativeWin32.IOCTL_STORAGE_GET_DEVICE_NUMBER,
                        IntPtr.Zero, 0, buf, (uint)structSize, out bytesReturned, IntPtr.Zero))
                    {
                        NativeWin32.STORAGE_DEVICE_NUMBER sdn = (NativeWin32.STORAGE_DEVICE_NUMBER)
                            Marshal.PtrToStructure(buf, typeof(NativeWin32.STORAGE_DEVICE_NUMBER));
                        return (int)sdn.DeviceNumber;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }

                // Fallback: IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS
                IntPtr extBuf = Marshal.AllocHGlobal(1024);
                try
                {
                    uint bytesReturned;
                    if (NativeWin32.DeviceIoControl(h, NativeWin32.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS,
                        IntPtr.Zero, 0, extBuf, 1024, out bytesReturned, IntPtr.Zero) && bytesReturned >= 16)
                    {
                        uint numExtents = (uint)Marshal.ReadInt32(extBuf, 0);
                        if (numExtents > 0)
                        {
                            // DISK_EXTENT starts at offset 8 on 64-bit (NumberOfDiskExtents is DWORD + 4B padding for LARGE_INTEGER)
                            int diskNum = Marshal.ReadInt32(extBuf, 8);
                            return diskNum;
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(extBuf);
                }
            }
            return -1;
        }

        private static void AddWmiDriveLetters(int diskIndex, List<string> letters)
        {
            try
            {
                string q = string.Format("ASSOCIATORS OF {{Win32_DiskDrive.DeviceID='\\\\.\\PHYSICALDRIVE{0}'}} WHERE AssocClass = Win32_DiskDriveToDiskPartition", diskIndex);
                using (ManagementObjectSearcher ps = new ManagementObjectSearcher(q))
                {
                    foreach (ManagementObject part in ps.Get())
                    {
                        string partId = Convert.ToString(part["DeviceID"] ?? "").Replace("'", "\\'");
                        string lq = string.Format("ASSOCIATORS OF {{Win32_DiskPartition.DeviceID='{0}'}} WHERE AssocClass = Win32_LogicalDiskToPartition", partId);
                        using (ManagementObjectSearcher ls = new ManagementObjectSearcher(lq))
                        {
                            foreach (ManagementObject ld in ls.Get())
                            {
                                string devId = Convert.ToString(ld["DeviceID"] ?? "").Trim().ToUpperInvariant();
                                if (devId.Length == 2 && devId[1] == ':' && !letters.Contains(devId))
                                {
                                    letters.Add(devId);
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private static void PopulateVolumeDetails(UsbDiskInfo info)
        {
            string root = info.PrimaryDriveLetter + @"\";
            try
            {
                DriveInfo di = new DriveInfo(info.PrimaryDriveLetter);
                if (di.IsReady)
                {
                    info.FileSystem = string.IsNullOrEmpty(di.DriveFormat) ? "未知文件系统" : di.DriveFormat;
                    info.VolumeLabel = di.VolumeLabel ?? "";
                    info.VolumeTotalBytes = di.TotalSize;
                    info.VolumeFreeBytes = di.AvailableFreeSpace;
                    try
                    {
                        if (Directory.Exists(Path.Combine(root, "FOUND.000")) ||
                            Directory.Exists(Path.Combine(root, "FOUND.001")))
                        {
                            info.HasFoundFragments = true;
                        }
                    }
                    catch { }
                }
                else
                {
                    info.FileSystem = "RAW 未格式化";
                    info.VolumeLabel = "";
                    info.VolumeTotalBytes = 0;
                    info.VolumeFreeBytes = 0;
                }
            }
            catch
            {
                info.FileSystem = "RAW 未格式化";
                info.VolumeTotalBytes = 0;
                info.VolumeFreeBytes = 0;
            }
        }

        private static void ParseScsiFromPnp(string pnp, UsbDiskInfo info)
        {
            if (string.IsNullOrEmpty(pnp)) return;
            Match mv = ScsiVenRegex.Match(pnp);
            if (mv.Success) info.ScsiVendor = mv.Groups[1].Value.Replace('_', ' ').Trim();
            Match mp = ScsiProdRegex.Match(pnp);
            if (mp.Success) info.ScsiProduct = mp.Groups[1].Value.Replace('_', ' ').Trim();
            Match mr = ScsiRevRegex.Match(pnp);
            if (mr.Success) info.ScsiRevision = mr.Groups[1].Value.Replace('_', ' ').Trim();
        }

        private static void TryQueryPhysicalDriveIoctl(UsbDiskInfo info)
        {
            try
            {
                // Access = 0 works even without Admin for query IOCTLs!
                using (SafeFileHandle h = NativeWin32.CreateFileW(
                    info.PhysicalPath,
                    0,
                    NativeWin32.FILE_SHARE_READ | NativeWin32.FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    NativeWin32.OPEN_EXISTING,
                    0,
                    IntPtr.Zero))
                {
                    if (h.IsInvalid) return;

                    // Query exact disk length
                    IntPtr lenBuf = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeWin32.GET_LENGTH_INFORMATION)));
                    try
                    {
                        uint ret;
                        if (NativeWin32.DeviceIoControl(h, NativeWin32.IOCTL_DISK_GET_LENGTH_INFO,
                            IntPtr.Zero, 0, lenBuf, (uint)Marshal.SizeOf(typeof(NativeWin32.GET_LENGTH_INFORMATION)), out ret, IntPtr.Zero))
                        {
                            long len = Marshal.ReadInt64(lenBuf, 0);
                            if (len > 0) info.SizeBytes = len;
                        }
                    }
                    finally { Marshal.FreeHGlobal(lenBuf); }

                    // Query SCSI StorageDeviceProperty
                    int querySize = 12;
                    IntPtr qBuf = Marshal.AllocHGlobal(querySize);
                    IntPtr outBuf = Marshal.AllocHGlobal(1024);
                    try
                    {
                        Marshal.WriteInt32(qBuf, 0, 0); // StorageDeviceProperty
                        Marshal.WriteInt32(qBuf, 4, 0); // PropertyStandardQuery
                        Marshal.WriteInt32(qBuf, 8, 0);
                        uint ret;
                        if (NativeWin32.DeviceIoControl(h, NativeWin32.IOCTL_STORAGE_QUERY_PROPERTY,
                            qBuf, (uint)querySize, outBuf, 1024, out ret, IntPtr.Zero) && ret >= 36)
                        {
                            NativeWin32.STORAGE_DEVICE_DESCRIPTOR_HEADER hdr = (NativeWin32.STORAGE_DEVICE_DESCRIPTOR_HEADER)
                                Marshal.PtrToStructure(outBuf, typeof(NativeWin32.STORAGE_DEVICE_DESCRIPTOR_HEADER));
                            string v = ReadAnsiOffset(outBuf, (int)hdr.VendorIdOffset, (int)ret);
                            string p = ReadAnsiOffset(outBuf, (int)hdr.ProductIdOffset, (int)ret);
                            string r = ReadAnsiOffset(outBuf, (int)hdr.ProductRevisionOffset, (int)ret);
                            string s = ReadAnsiOffset(outBuf, (int)hdr.SerialNumberOffset, (int)ret);
                            if (!string.IsNullOrEmpty(v)) info.ScsiVendor = v;
                            if (!string.IsNullOrEmpty(p)) info.ScsiProduct = p;
                            if (!string.IsNullOrEmpty(r)) info.ScsiRevision = r;
                            if (!string.IsNullOrEmpty(s) && string.IsNullOrEmpty(info.SerialNumber)) info.SerialNumber = s;
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(qBuf);
                        Marshal.FreeHGlobal(outBuf);
                    }
                }
            }
            catch { }
        }

        private static string ReadAnsiOffset(IntPtr basePtr, int offset, int maxLen)
        {
            if (offset <= 0 || offset >= maxLen) return "";
            List<byte> bytes = new List<byte>();
            for (int i = offset; i < maxLen; i++)
            {
                byte b = Marshal.ReadByte(basePtr, i);
                if (b == 0) break;
                if (b >= 32 && b <= 126) bytes.Add(b);
            }
            return Encoding.ASCII.GetString(bytes.ToArray()).Trim();
        }

        private static void ResolveUsbParentAndSpeed(string diskPnpId, UsbDiskInfo info)
        {
            if (string.IsNullOrEmpty(diskPnpId)) return;
            try
            {
                uint devInst;
                if (NativeWin32.CM_Locate_DevNodeW(out devInst, diskPnpId, 0) != 0)
                    return;

                uint usbDevInst = 0;
                uint hubDevInst = 0;
                uint current = devInst;

                // Walk up max 5 levels to find USB\VID_xxxx&PID_yyyy node and its parent Hub
                for (int depth = 0; depth < 5; depth++)
                {
                    uint parent;
                    if (NativeWin32.CM_Get_Parent(out parent, current, 0) != 0)
                        break;

                    StringBuilder sb = new StringBuilder(512);
                    if (NativeWin32.CM_Get_Device_IDW(parent, sb, sb.Capacity, 0) == 0)
                    {
                        string pidStr = sb.ToString();
                        if (string.IsNullOrEmpty(info.Vid))
                        {
                            Match mv = VidRegex.Match(pidStr);
                            Match mp = PidRegex.Match(pidStr);
                            if (mv.Success && mp.Success)
                            {
                                info.Vid = mv.Groups[1].Value.ToUpperInvariant();
                                info.Pid = mp.Groups[1].Value.ToUpperInvariant();
                                info.UsbParentPnpId = pidStr;
                                usbDevInst = parent;
                                // Next parent should be the USB Hub
                                uint maybeHub;
                                if (NativeWin32.CM_Get_Parent(out maybeHub, parent, 0) == 0)
                                {
                                    hubDevInst = maybeHub;
                                }
                                break;
                            }
                        }
                    }
                    current = parent;
                }

                // Query negotiated USB speed from the parent USB Hub via IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX
                if (usbDevInst != 0 && hubDevInst != 0)
                {
                    QueryUsbSpeedFromHub(usbDevInst, hubDevInst, info);
                }
            }
            catch { }
        }

        private static void QueryUsbSpeedFromHub(uint usbDevInst, uint hubDevInst, UsbDiskInfo info)
        {
            try
            {
                // Get USB port number (CM_DRP_ADDRESS) of the USB device
                uint regType;
                uint len = 4;
                IntPtr addrBuf = Marshal.AllocHGlobal(8);
                uint portNumber = 0;
                try
                {
                    if (NativeWin32.CM_Get_DevNode_Registry_PropertyW(
                        usbDevInst, NativeWin32.CM_DRP_ADDRESS, out regType, addrBuf, ref len, 0) == 0)
                    {
                        portNumber = (uint)Marshal.ReadInt32(addrBuf, 0);
                    }
                }
                finally { Marshal.FreeHGlobal(addrBuf); }

                if (portNumber == 0) return;

                StringBuilder hubSb = new StringBuilder(512);
                if (NativeWin32.CM_Get_Device_IDW(hubDevInst, hubSb, hubSb.Capacity, 0) != 0)
                    return;

                // Convert PnP ID (USB\ROOT_HUB30\...) to USB Hub interface symlink
                string hubPath = @"\\?\" + hubSb.ToString().Replace('\\', '#') + "#{f18a0e88-c30c-11d0-8815-00a0c906bed8}";
                using (SafeFileHandle hHub = NativeWin32.CreateFileW(
                    hubPath,
                    NativeWin32.GENERIC_WRITE,
                    NativeWin32.FILE_SHARE_WRITE | NativeWin32.FILE_SHARE_READ,
                    IntPtr.Zero,
                    NativeWin32.OPEN_EXISTING,
                    0,
                    IntPtr.Zero))
                {
                    if (hHub.IsInvalid) return;

                    int bufSize = 4096;
                    IntPtr buf = Marshal.AllocHGlobal(bufSize);
                    try
                    {
                        // Zero buffer and write ConnectionIndex = portNumber at offset 0
                        byte[] zeros = new byte[bufSize];
                        Marshal.Copy(zeros, 0, buf, bufSize);
                        Marshal.WriteInt32(buf, 0, (int)portNumber);

                        uint bytesReturned;
                        if (NativeWin32.DeviceIoControl(
                            hHub,
                            NativeWin32.IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX,
                            buf, (uint)bufSize,
                            buf, (uint)bufSize,
                            out bytesReturned,
                            IntPtr.Zero) && bytesReturned >= 35)
                        {
                            // Packed struct layout:
                            // 0..3: ConnectionIndex (4)
                            // 4..21: USB_DEVICE_DESCRIPTOR (18): offset 6..7 = bcdUSB (ushort)
                            // 22: CurrentConfigurationValue (1)
                            // 23: Speed (1): 0=Low, 1=Full, 2=High (USB 2.0), 3=SuperSpeed (USB 3.0+)
                            ushort bcdUsb = (ushort)Marshal.ReadInt16(buf, 6);
                            byte speed = Marshal.ReadByte(buf, 23);

                            int major = (bcdUsb >> 8) & 0xFF;
                            int minor = (bcdUsb >> 4) & 0x0F;
                            info.UsbVersionBcd = string.Format("USB {0}.{1}", major, minor);
                            info.UsbSpeedCode = speed;

                            switch (speed)
                            {
                                case 0: info.UsbSpeedText = "USB 1.1 低速 (1.5 Mbps)"; break;
                                case 1: info.UsbSpeedText = "USB 1.1 全速 (12 Mbps)"; break;
                                case 2: info.UsbSpeedText = "USB 2.0 高速 (上限 ~40 MB/s)"; break;
                                case 3: info.UsbSpeedText = string.Format("USB 3.0+ 超高速 ({0})", info.UsbVersionBcd); break;
                                default: info.UsbSpeedText = info.UsbVersionBcd; break;
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            catch { }
        }
    }
}
