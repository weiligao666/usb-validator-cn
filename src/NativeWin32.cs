using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UsbValidatorCN
{
    public static class NativeWin32
    {
        public const uint GENERIC_READ = 0x80000000;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 0x00000001;
        public const uint FILE_SHARE_WRITE = 0x00000002;
        public const uint FILE_SHARE_DELETE = 0x00000004;

        public const uint CREATE_ALWAYS = 2;
        public const uint OPEN_EXISTING = 3;

        public const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
        public const uint FILE_FLAG_WRITE_THROUGH = 0x80000000;
        public const uint FILE_FLAG_NO_BUFFERING = 0x20000000;
        public const uint FILE_FLAG_DELETE_ON_CLOSE = 0x04000000;

        public const uint MEM_COMMIT = 0x1000;
        public const uint MEM_RESERVE = 0x2000;
        public const uint MEM_RELEASE = 0x8000;
        public const uint PAGE_READWRITE = 0x04;

        public const uint FILE_BEGIN = 0;

        public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;
        public const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;
        public const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
        public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;

        public const uint FSCTL_LOCK_VOLUME = 0x00090018;
        public const uint FSCTL_UNLOCK_VOLUME = 0x0009001C;
        public const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
        public const uint FSCTL_ALLOW_EXTENDED_DASD_IO = 0x00090083;

        public const uint IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX = 0x00220448;
        public const uint CM_DRP_ADDRESS = 0x0000001D;

        public const int WM_DEVICECHANGE = 0x0219;
        public const int DBT_DEVICEARRIVAL = 0x8000;
        public const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
        public const int DBT_DEVNODES_CHANGED = 0x0007;

        public const int ERROR_WRITE_PROTECT = 19;
        public const int ERROR_ACCESS_DENIED = 5;
        public const int ERROR_SHARING_VIOLATION = 32;
        public const int ERROR_LOCK_VIOLATION = 33;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(
            SafeFileHandle hFile,
            IntPtr lpBuffer,
            uint nNumberOfBytesToRead,
            out uint lpNumberOfBytesRead,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(
            SafeFileHandle hFile,
            IntPtr lpBuffer,
            uint nNumberOfBytesToWrite,
            out uint lpNumberOfBytesWritten,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetFilePointerEx(
            SafeFileHandle hFile,
            long liDistanceToMove,
            out long lpNewFilePointer,
            uint dwMoveMethod);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool FlushFileBuffers(SafeFileHandle hFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            uint nInBufferSize,
            IntPtr lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualAlloc(
            IntPtr lpAddress,
            UIntPtr dwSize,
            uint flAllocationType,
            uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualFree(
            IntPtr lpAddress,
            UIntPtr dwSize,
            uint dwFreeType);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

        [DllImport("cfgmgr32.dll")]
        public static extern uint CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern uint CM_Get_Device_IDW(uint dnDevInst, StringBuilder Buffer, int BufferLen, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern uint CM_Get_DevNode_Registry_PropertyW(
            uint dnDevInst,
            uint ulProperty,
            out uint pulRegDataType,
            IntPtr Buffer,
            ref uint pulLength,
            uint ulFlags);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [StructLayout(LayoutKind.Sequential)]
        public struct STORAGE_DEVICE_NUMBER
        {
            public uint DeviceType;
            public uint DeviceNumber;
            public uint PartitionNumber;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct STORAGE_PROPERTY_QUERY
        {
            public uint PropertyId;
            public uint QueryType;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 1)]
            public byte[] AdditionalParameters;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct STORAGE_DEVICE_DESCRIPTOR_HEADER
        {
            public uint Version;
            public uint Size;
            public byte DeviceType;
            public byte DeviceTypeModifier;
            public byte RemovableMedia;
            public byte CommandQueueing;
            public uint VendorIdOffset;
            public uint ProductIdOffset;
            public uint ProductRevisionOffset;
            public uint SerialNumberOffset;
            public uint BusType;
            public uint RawPropertiesLength;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GET_LENGTH_INFORMATION
        {
            public long Length;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DISK_GEOMETRY
        {
            public long Cylinders;
            public uint MediaType;
            public uint TracksPerCylinder;
            public uint SectorsPerTrack;
            public uint BytesPerSector;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DISK_GEOMETRY_EX
        {
            public DISK_GEOMETRY Geometry;
            public long DiskSize;
            public byte Data;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DISK_EXTENT
        {
            public uint DiskNumber;
            public long StartingOffset;
            public long ExtentLength;
        }

        public static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        public static void EnableDarkTitleBar(IntPtr hwnd)
        {
            try
            {
                int useDark = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(hwnd, 19, ref useDark, sizeof(int));
                }
            }
            catch
            {
            }
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) return "0 B";
            double b = (double)bytes;
            if (b >= 1099511627776.0) return string.Format("{0:F2} TB", b / 1099511627776.0);
            if (b >= 1073741824.0) return string.Format("{0:F2} GB", b / 1073741824.0);
            if (b >= 1048576.0) return string.Format("{0:F1} MB", b / 1048576.0);
            if (b >= 1024.0) return string.Format("{0:F1} KB", b / 1024.0);
            return string.Format("{0} B", bytes);
        }

        public static string FormatDecimalGB(long bytes)
        {
            if (bytes <= 0) return "0 GB";
            double gb = (double)bytes / 1000000000.0;
            if (gb >= 1000.0) return string.Format("{0:F2} TB", gb / 1000.0);
            return string.Format("{0:F1} GB", gb);
        }

        public static string GetWin32ErrorChinese(int err)
        {
            switch (err)
            {
                case 5: return "拒绝访问（需要管理员权限，或 U 盘正被资源管理器/杀毒软件占用）";
                case 19: return "介质受写保护（U 盘已锁定只读，或闪存颗粒寿命耗尽进入只读保护）";
                case 21: return "设备未就绪（请确认 U 盘已插牢）";
                case 23: return "数据错误（循环冗余校验 CRC 失败，存在坏块）";
                case 31: return "连到系统上的设备没有发挥作用（U 盘掉盘或主控假死）";
                case 32: return "文件或卷正被其他进程占用（请关闭打开该 U 盘的文件夹窗口）";
                case 55: return "指定的网络/设备资源不可用（U 盘已意外断开）";
                case 87: return "参数对齐错误（驱动拒绝了该扇区读写请求）";
                case 1117: return "由于 I/O 设备错误，无法运行此项请求（严重坏块或主控报错）";
                case 1167: return "设备未连接（U 盘已被拔出或掉盘）";
                default: return string.Format("Win32 错误代码 {0}", err);
            }
        }
    }

    public sealed class AlignedBuffer : IDisposable
    {
        private IntPtr _ptr;
        private int _size;

        public IntPtr Pointer { get { return _ptr; } }
        public int Size { get { return _size; } }

        public AlignedBuffer(int size)
        {
            if (size <= 0) throw new ArgumentOutOfRangeException("size");
            _size = size;
            _ptr = NativeWin32.VirtualAlloc(
                IntPtr.Zero,
                new UIntPtr((uint)size),
                NativeWin32.MEM_COMMIT | NativeWin32.MEM_RESERVE,
                NativeWin32.PAGE_READWRITE);
            if (_ptr == IntPtr.Zero)
            {
                throw new OutOfMemoryException("无法分配 4KB 页对齐直接 I/O 缓冲区。");
            }
        }

        public void CopyFrom(byte[] source, int sourceOffset, int count)
        {
            Marshal.Copy(source, sourceOffset, _ptr, count);
        }

        public void CopyTo(byte[] dest, int destOffset, int count)
        {
            Marshal.Copy(_ptr, dest, destOffset, count);
        }

        public void Dispose()
        {
            if (_ptr != IntPtr.Zero)
            {
                NativeWin32.VirtualFree(_ptr, UIntPtr.Zero, NativeWin32.MEM_RELEASE);
                _ptr = IntPtr.Zero;
            }
            GC.SuppressFinalize(this);
        }

        ~AlignedBuffer()
        {
            Dispose();
        }
    }
}
