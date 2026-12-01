using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace UsbValidatorCN
{
    public enum CellState
    {
        Pending = 0,
        WrittenWaiting = 1,
        PassFast = 2,      // < 15ms
        PassNormal = 3,    // 15..80ms
        PassSlow = 4,      // > 80ms
        FailWrapped = 5,   // Alias / overwrite
        FailAllZero = 6,   // Blackhole 0x00 or 0xFF
        FailCorrupt = 7,   // Bit flip / garbage
        FailIoError = 8    // Read/Write Win32 error
    }

    public sealed class ProbePointResult
    {
        public int Index;
        public long OffsetBytes;
        public long Lba;
        public CellState State;
        public double ReadMs;
        public double WriteMs;
        public int AliasedToIndex;
        public long AliasedToOffset;
        public string Detail;

        public ProbePointResult()
        {
            AliasedToIndex = -1;
            Detail = "等待检测";
        }
    }

    public enum OverallVerdict
    {
        Idle,
        Running,
        PassGenuine,
        PassSlowWarning,
        FailExpandedFake,
        FailBadSectors,
        FailWriteProtected,
        Cancelled,
        Error
    }

    public sealed class Quick576Summary
    {
        public UsbDiskInfo Disk;
        public OverallVerdict Verdict;
        public string Headline;
        public string Subtext;
        public string Advice;

        public long DeclaredBytes;
        public long EstimatedRealBytes;
        public bool BoundaryRefined;
        public long RefinedBoundaryBytes;

        public int PassFastCount;
        public int PassNormalCount;
        public int PassSlowCount;
        public int FailWrappedCount;
        public int FailZeroCount;
        public int FailCorruptCount;
        public int FailIoCount;

        public double SeqReadMBs;
        public double SeqWriteMBs;
        public double AvgReadMs;
        public double AvgWriteMs;
        public double ElapsedSeconds;
        public bool RestoredCleanly;

        public ProbePointResult[] Points;

        public Quick576Summary()
        {
            Verdict = OverallVerdict.Idle;
            Headline = "";
            Subtext = "";
            Advice = "";
            Points = new ProbePointResult[0];
        }
    }

    public sealed class DeepScanOptions
    {
        public int ChunkSizeMB;        // 16, 32, 64, 128
        public long MaxTestBytes;      // 0 = full free space
        public bool StopOnFirstError;
        public bool AutoCleanTemp;

        public DeepScanOptions()
        {
            ChunkSizeMB = 64;
            MaxTestBytes = 0;
            StopOnFirstError = true;
            AutoCleanTemp = true;
        }
    }

    public sealed class DeepScanProgress
    {
        public string Phase;
        public double Percent;
        public long ProcessedBytes;
        public long TargetBytes;
        public double CurrentWriteMBs;
        public double CurrentReadMBs;
        public long VerifiedGoodBytes;
        public long FirstBadOffsetBytes; // -1 if none
        public string LogLine;
        public int SegmentIndex;         // 0..239
        public CellState SegmentState;
    }

    public sealed class DeepScanSummary
    {
        public UsbDiskInfo Disk;
        public OverallVerdict Verdict;
        public string Headline;
        public string Subtext;
        public string Advice;
        public long TargetBytes;
        public long VerifiedGoodBytes;
        public long FirstBadBytes;
        public long CorruptBlocks;
        public double AvgWriteMBs;
        public double AvgReadMBs;
        public double ElapsedSeconds;
        public string FailureMode;
    }

    public sealed class SpeedHealthSummary
    {
        public UsbDiskInfo Disk;
        public double SeqWriteMBs;
        public double SeqReadMBs;
        public double Rand4KWriteMBs;
        public double Rand4KReadMBs;
        public double Rand4KWriteIops;
        public double Rand4KReadIops;
        public string SpeedGrade;

        public int FilesScanned;
        public int FilesHealthy;
        public int FilesSuspectZero;
        public List<string> SuspectFileList;
        public List<string> FoundDirectories;
        public bool SpeedSkippedRaw;
        public string ErrorMessage;

        public SpeedHealthSummary()
        {
            SuspectFileList = new List<string>();
            FoundDirectories = new List<string>();
            SpeedGrade = "";
            ErrorMessage = "";
        }
    }

    internal static class BlockCodec
    {
        private const ulong MAGIC = 0x55534256414C4944UL; // "USBVALID"

        public static void FillBlock(byte[] buf, int length, ulong sessionId, int primaryIdx, int subIdx, long byteOffset)
        {
            WriteUInt64(buf, 0, MAGIC);
            WriteUInt64(buf, 8, sessionId);
            WriteInt32(buf, 16, primaryIdx);
            WriteInt32(buf, 20, subIdx);
            WriteInt64(buf, 24, byteOffset);

            // Fast SplitMix64 high-entropy payload so firmware compression/dedup cannot cheat
            ulong state = sessionId ^ ((ulong)(uint)primaryIdx << 32) ^ (ulong)(uint)subIdx ^ ((ulong)byteOffset * 0x9E3779B97F4A7C15UL);
            int payloadEnd = length - 4;
            int pos = 32;
            while (pos + 8 <= payloadEnd)
            {
                state += 0x9E3779B97F4A7C15UL;
                ulong z = state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                z = z ^ (z >> 31);
                WriteUInt64(buf, pos, z);
                pos += 8;
            }
            while (pos < payloadEnd)
            {
                buf[pos] = (byte)(state >> ((pos & 7) * 8));
                pos++;
            }

            uint hash = ComputeFastHash(buf, payloadEnd);
            WriteUInt32(buf, payloadEnd, hash);
        }

        public static CellState VerifyBlock(
            byte[] actual, byte[] expected, int length,
            ulong sessionId, int expectedPrimary, int expectedSub, long expectedOffset,
            out int aliasedPrimary, out int aliasedSub, out long aliasedOffset, out string detail)
        {
            aliasedPrimary = -1;
            aliasedSub = -1;
            aliasedOffset = -1;

            bool exact = true;
            for (int i = 0; i < length; i++)
            {
                if (actual[i] != expected[i])
                {
                    exact = false;
                    break;
                }
            }
            if (exact)
            {
                detail = "校验通过（逐字节 100% 匹配）";
                return CellState.PassNormal;
            }

            // Check if all 0x00 or all 0xFF
            bool allZero = true;
            bool allFF = true;
            for (int i = 0; i < length; i++)
            {
                byte b = actual[i];
                if (b != 0x00) allZero = false;
                if (b != 0xFF) allFF = false;
                if (!allZero && !allFF) break;
            }
            if (allZero)
            {
                detail = "写入丢失（回读全 0x00 黑洞，典型扩容假容量）";
                return CellState.FailAllZero;
            }
            if (allFF)
            {
                detail = "写入丢失（回读全 0xFF 空白，典型扩容假容量或坏块）";
                return CellState.FailAllZero;
            }

            // Check if it contains our session signature from ANOTHER point (Address Wrapping / Aliasing!)
            ulong readMagic = ReadUInt64(actual, 0);
            ulong readSess = ReadUInt64(actual, 8);
            if (readMagic == MAGIC && readSess == sessionId)
            {
                int payloadEnd = length - 4;
                uint storedHash = ReadUInt32(actual, payloadEnd);
                uint calcHash = ComputeFastHash(actual, payloadEnd);
                if (storedHash == calcHash)
                {
                    aliasedPrimary = ReadInt32(actual, 16);
                    aliasedSub = ReadInt32(actual, 20);
                    aliasedOffset = ReadInt64(actual, 24);
                    detail = string.Format("回绕覆盖！此处读出了点 #{0} ({1}) 的数据（假容量映射重叠）",
                        aliasedPrimary + 1, NativeWin32.FormatBytes(aliasedOffset));
                    return CellState.FailWrapped;
                }
            }

            detail = "数据损坏（回读与写入数据不匹配，坏块或主控返回错误数据）";
            return CellState.FailCorrupt;
        }

        private static uint ComputeFastHash(byte[] data, int len)
        {
            uint h = 2166136261U;
            // Sample every 4 bytes for ultra-fast integrity check over 16KB/1MB blocks while keeping full exact compare above
            for (int i = 0; i < len; i += 4)
            {
                uint v = (uint)data[i]
                    | ((uint)data[i + 1] << 8)
                    | ((uint)data[i + 2] << 16)
                    | ((uint)data[i + 3] << 24);
                h ^= v;
                h *= 16777619U;
            }
            return h;
        }

        private static void WriteUInt64(byte[] b, int o, ulong v)
        {
            b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24);
            b[o + 4] = (byte)(v >> 32); b[o + 5] = (byte)(v >> 40); b[o + 6] = (byte)(v >> 48); b[o + 7] = (byte)(v >> 56);
        }

        private static ulong ReadUInt64(byte[] b, int o)
        {
            return (ulong)b[o]
                | ((ulong)b[o + 1] << 8) | ((ulong)b[o + 2] << 16) | ((ulong)b[o + 3] << 24)
                | ((ulong)b[o + 4] << 32) | ((ulong)b[o + 5] << 40) | ((ulong)b[o + 6] << 48) | ((ulong)b[o + 7] << 56);
        }

        private static void WriteInt64(byte[] b, int o, long v) { WriteUInt64(b, o, (ulong)v); }
        private static long ReadInt64(byte[] b, int o) { return (long)ReadUInt64(b, o); }

        private static void WriteUInt32(byte[] b, int o, uint v)
        {
            b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24);
        }

        private static uint ReadUInt32(byte[] b, int o)
        {
            return (uint)b[o] | ((uint)b[o + 1] << 8) | ((uint)b[o + 2] << 16) | ((uint)b[o + 3] << 24);
        }

        private static void WriteInt32(byte[] b, int o, int v) { WriteUInt32(b, o, (uint)v); }
        private static int ReadInt32(byte[] b, int o) { return (int)ReadUInt32(b, o); }
    }

    internal sealed class VolumeLockGuard : IDisposable
    {
        private readonly List<SafeFileHandle> _handles = new List<SafeFileHandle>();

        public bool LockAndDismount(List<string> driveLetters, out string errorMsg)
        {
            errorMsg = "";
            if (driveLetters == null || driveLetters.Count == 0) return true;

            foreach (string dl in driveLetters)
            {
                if (string.IsNullOrEmpty(dl)) continue;
                string volPath = @"\\.\" + dl;
                SafeFileHandle h = NativeWin32.CreateFileW(
                    volPath,
                    NativeWin32.GENERIC_READ | NativeWin32.GENERIC_WRITE,
                    NativeWin32.FILE_SHARE_READ | NativeWin32.FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    NativeWin32.OPEN_EXISTING,
                    0,
                    IntPtr.Zero);

                if (h.IsInvalid)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == NativeWin32.ERROR_WRITE_PROTECT)
                    {
                        errorMsg = string.Format("卷 {0} 已开启写保护（只读模式）。", dl);
                        Dispose();
                        return false;
                    }
                    // On some RAW volumes, opening the volume letter fails even though physical drive works.
                    // Only fail hard on AccessDenied / SharingViolation.
                    if (err == NativeWin32.ERROR_ACCESS_DENIED || err == NativeWin32.ERROR_SHARING_VIOLATION)
                    {
                        errorMsg = string.Format("无法打开卷 {0}：{1}", dl, NativeWin32.GetWin32ErrorChinese(err));
                        Dispose();
                        return false;
                    }
                    continue;
                }

                _handles.Add(h);

                uint dummy;
                NativeWin32.DeviceIoControl(h, NativeWin32.FSCTL_ALLOW_EXTENDED_DASD_IO,
                    IntPtr.Zero, 0, IntPtr.Zero, 0, out dummy, IntPtr.Zero);

                bool locked = false;
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    if (NativeWin32.DeviceIoControl(h, NativeWin32.FSCTL_LOCK_VOLUME,
                        IntPtr.Zero, 0, IntPtr.Zero, 0, out dummy, IntPtr.Zero))
                    {
                        locked = true;
                        break;
                    }
                    Thread.Sleep(150);
                }

                if (!locked)
                {
                    errorMsg = string.Format(
                        "卷 {0} 当前正被资源管理器或其他程序占用，无法安全锁定物理扇区。\r\n" +
                        "请先关闭打开 {0} 盘的文件夹窗口或软件后再重试（或切换到「模式二：深度满盘校验」）。", dl);
                    Dispose();
                    return false;
                }

                // Dismount so Windows filesystem cache is completely flushed and drops stale metadata
                NativeWin32.DeviceIoControl(h, NativeWin32.FSCTL_DISMOUNT_VOLUME,
                    IntPtr.Zero, 0, IntPtr.Zero, 0, out dummy, IntPtr.Zero);
            }
            return true;
        }

        public void Dispose()
        {
            foreach (SafeFileHandle h in _handles)
            {
                try
                {
                    if (!h.IsInvalid && !h.IsClosed)
                    {
                        uint dummy;
                        NativeWin32.DeviceIoControl(h, NativeWin32.FSCTL_UNLOCK_VOLUME,
                            IntPtr.Zero, 0, IntPtr.Zero, 0, out dummy, IntPtr.Zero);
                        h.Close();
                    }
                }
                catch { }
            }
            _handles.Clear();
        }
    }

    public sealed class Quick576Progress
    {
        public string Phase;
        public double Percent;
        public int ActiveIndex;
        public ProbePointResult Point;
        public double ElapsedSec;
        public double EtaSec;
        public double AvgWriteMs;
        public double AvgReadMs;
        public int PassCount;
        public int SlowCount;
        public int WrapCount;
        public int BadCount;
        public int PendingCount;
    }

    public static class UnbufferedTester
    {
        public const int GRID_COUNT_STANDARD = 576; // 24 x 24
        public const int GRID_COUNT_TURBO = 144;    // 12 x 12 (4x faster)
        public const int GRID_COUNT_SLOW = 36;      // 6 x 6   (16x faster)
        public const int GRID_COUNT_FLASH = 16;     // 4 x 4   (36x faster, ~1-2 min even on 5.8s/write TLC USB 2.0!)
        private const int PROBE_BLOCK_SIZE = 4096;  // 4 KB = 1 NAND page (ValiDrive equivalent, 4x less write amp!)

        private static bool SeekReadExact(SafeFileHandle h, long offset, AlignedBuffer alignedBuf, int length, out int win32Err)
        {
            win32Err = 0;
            long newPos;
            if (!NativeWin32.SetFilePointerEx(h, offset, out newPos, NativeWin32.FILE_BEGIN))
            {
                win32Err = Marshal.GetLastWin32Error();
                return false;
            }
            uint read;
            if (!NativeWin32.ReadFile(h, alignedBuf.Pointer, (uint)length, out read, IntPtr.Zero))
            {
                win32Err = Marshal.GetLastWin32Error();
                return false;
            }
            if ((int)read != length)
            {
                win32Err = 38; // EOF / short read
                return false;
            }
            return true;
        }

        private static bool SeekWriteExact(SafeFileHandle h, long offset, AlignedBuffer alignedBuf, int length, out int win32Err)
        {
            win32Err = 0;
            long newPos;
            if (!NativeWin32.SetFilePointerEx(h, offset, out newPos, NativeWin32.FILE_BEGIN))
            {
                win32Err = Marshal.GetLastWin32Error();
                return false;
            }
            uint written;
            if (!NativeWin32.WriteFile(h, alignedBuf.Pointer, (uint)length, out written, IntPtr.Zero))
            {
                win32Err = Marshal.GetLastWin32Error();
                return false;
            }
            if ((int)written != length)
            {
                win32Err = 29; // write fault
                return false;
            }
            return true;
        }

        /// <summary>
        /// Generate N (576 or 144) dyadic power-of-2 aligned offsets across [safeStart, safeEnd] so that
        /// ANY power-of-2 modulo wrapping fake drive causes 100% deterministic collisions!
        /// </summary>
        public static long[] BuildDyadicOffsets(long diskSizeBytes, int sectorSize, int pointCount)
        {
            if (pointCount <= 0) pointCount = GRID_COUNT_STANDARD;
            long align = Math.Max(4096L, (long)sectorSize);
            long safeHead = diskSizeBytes > 33554432L ? 2097152L : Math.Max(align * 16L, 65536L); // Skip MBR/GPT first 2 MiB
            long safeTail = diskSizeBytes > 33554432L ? 2097152L : Math.Max(align * 16L, 65536L); // Skip backup GPT last 2 MiB
            long usableSpan = diskSizeBytes - safeHead - safeTail - PROBE_BLOCK_SIZE;
            if (usableSpan <= (long)pointCount * PROBE_BLOCK_SIZE)
            {
                safeHead = Math.Max(align * 4L, 16384L);
                usableSpan = Math.Max(PROBE_BLOCK_SIZE, diskSizeBytes - safeHead - PROBE_BLOCK_SIZE * 2);
            }

            // Pick largest power-of-2 stride S such that usableSpan / S is in (pointCount/2, pointCount]
            long stride = 65536L;
            while (stride * (long)pointCount < usableSpan && stride < (1L << 40))
            {
                stride <<= 1;
            }
            List<long> offsets = new List<long>(pointCount);
            HashSet<long> used = new HashSet<long>();

            long maxOffset = diskSizeBytes - safeTail - PROBE_BLOCK_SIZE;
            for (long pos = safeHead; pos <= maxOffset && offsets.Count < pointCount; pos += stride)
            {
                long alignedPos = (pos / align) * align;
                if (alignedPos >= safeHead && alignedPos <= maxOffset && used.Add(alignedPos))
                {
                    offsets.Add(alignedPos);
                }
            }

            // Fill remaining points up to pointCount using exact power-of-2 sub-lattice midpoints!
            int needed = pointCount - offsets.Count;
            if (needed > 0 && stride >= align * 2L)
            {
                long half = stride / 2L;
                int primaryCount = offsets.Count;
                int stepMult = 1;
                while ((stepMult * 2) * needed <= primaryCount)
                {
                    stepMult *= 2;
                }
                for (int m = 0; m < needed; m++)
                {
                    long slot = (long)m * stepMult;
                    long cand = safeHead + slot * stride + half;
                    long alignedPos = (cand / align) * align;
                    if (alignedPos <= maxOffset && used.Add(alignedPos))
                    {
                        offsets.Add(alignedPos);
                    }
                }
            }

            int guard = 0;
            while (offsets.Count < pointCount && guard < 2000)
            {
                guard++;
                long cand = safeHead + (long)((double)guard / 2000.0 * usableSpan);
                long alignedPos = (cand / align) * align;
                if (alignedPos >= safeHead && alignedPos <= maxOffset && used.Add(alignedPos))
                {
                    offsets.Add(alignedPos);
                }
            }

            offsets.Sort();
            while (offsets.Count > pointCount) offsets.RemoveAt(offsets.Count - 1);
            return offsets.ToArray();
        }

        public static long[] Build576DyadicOffsets(long diskSizeBytes, int sectorSize)
        {
            return BuildDyadicOffsets(diskSizeBytes, sectorSize, GRID_COUNT_STANDARD);
        }

        public static Quick576Summary RunQuick576(
            UsbDiskInfo disk,
            int pointCount,
            Action<Quick576Progress> onProgress,
            Func<bool> isCancelled)
        {
            Quick576Summary summary = new Quick576Summary();
            summary.Disk = disk;
            summary.DeclaredBytes = disk.SizeBytes;
            Stopwatch totalSw = Stopwatch.StartNew();

            string safetyReason;
            if (!UsbDeviceEnumerator.VerifyDiskIsStillSafeUsb(disk, out safetyReason))
            {
                summary.Verdict = OverallVerdict.Error;
                summary.Headline = "安全校验未通过";
                summary.Subtext = safetyReason;
                return summary;
            }

            if (!NativeWin32.IsAdministrator())
            {
                summary.Verdict = OverallVerdict.Error;
                summary.Headline = "需要管理员权限";
                summary.Subtext = "物理层绕过缓存直检需要管理员权限以锁定 U 盘扇区。请点击顶部「以管理员重启」按钮。";
                return summary;
            }

            long[] offsets = BuildDyadicOffsets(disk.SizeBytes, disk.BytesPerSector, pointCount);
            int count = offsets.Length;
            ProbePointResult[] points = new ProbePointResult[count];
            for (int i = 0; i < count; i++)
            {
                points[i] = new ProbePointResult();
                points[i].Index = i;
                points[i].OffsetBytes = offsets[i];
                points[i].Lba = offsets[i] / Math.Max(512, disk.BytesPerSector);
                points[i].State = CellState.Pending;
            }
            summary.Points = points;

            byte[][] backups = new byte[count][];
            bool[] hasBackup = new bool[count];
            bool[] wasWritten = new bool[count];
            ulong sessionId = ((ulong)DateTime.UtcNow.Ticks << 16) ^ (ulong)Guid.NewGuid().GetHashCode();

            byte[] workBuf = new byte[PROBE_BLOCK_SIZE];
            byte[] expectBuf = new byte[PROBE_BLOCK_SIZE];

            using (VolumeLockGuard volGuard = new VolumeLockGuard())
            {
                string lockErr;
                if (!volGuard.LockAndDismount(disk.DriveLetters, out lockErr))
                {
                    summary.Verdict = OverallVerdict.Error;
                    summary.Headline = "无法锁定 U 盘卷";
                    summary.Subtext = lockErr;
                    return summary;
                }

                // KEY OPTIMIZATION (v2.1):
                // Use FILE_FLAG_NO_BUFFERING (100% bypasses Windows OS RAM cache!) WITHOUT per-write FILE_FLAG_WRITE_THROUGH
                // so cheap TLC/QLC USB 2.0 controllers do NOT trigger 1,152 forced FUA mapping-table flushes!
                // Instead, we issue explicit FlushFileBuffers(hDisk) at the end of Stage 2 (before verify) and Stage 4 (after restore).
                using (SafeFileHandle hDisk = NativeWin32.CreateFileW(
                    disk.PhysicalPath,
                    NativeWin32.GENERIC_READ | NativeWin32.GENERIC_WRITE,
                    NativeWin32.FILE_SHARE_READ | NativeWin32.FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    NativeWin32.OPEN_EXISTING,
                    NativeWin32.FILE_FLAG_NO_BUFFERING,
                    IntPtr.Zero))
                {
                    if (hDisk.IsInvalid)
                    {
                        int err = Marshal.GetLastWin32Error();
                        summary.Verdict = (err == NativeWin32.ERROR_WRITE_PROTECT) ? OverallVerdict.FailWriteProtected : OverallVerdict.Error;
                        summary.Headline = (err == NativeWin32.ERROR_WRITE_PROTECT) ? "U 盘处于只读写保护状态" : "无法打开物理磁盘";
                        summary.Subtext = NativeWin32.GetWin32ErrorChinese(err);
                        return summary;
                    }

                    using (AlignedBuffer ioBuf = new AlignedBuffer(PROBE_BLOCK_SIZE))
                    {
                        bool aborted = false;
                        bool writeProtected = false;
                        double sumReadMs = 0;
                        int cntReadMs = 0;
                        double sumWriteMs = 0;
                        int cntWriteMs = 0;
                        int livePass = 0, liveSlow = 0, liveWrap = 0, liveBad = 0;
                        Stopwatch opSw = new Stopwatch();
                        Stopwatch phaseSw = new Stopwatch();

                        Action<string, double, int, ProbePointResult, double> emit = delegate(string phase, double pct, int idx, ProbePointResult pt, double etaSec)
                        {
                            if (onProgress == null) return;
                            Quick576Progress q = new Quick576Progress();
                            q.Phase = phase;
                            q.Percent = pct;
                            q.ActiveIndex = idx;
                            q.Point = pt;
                            q.ElapsedSec = totalSw.Elapsed.TotalSeconds;
                            q.EtaSec = etaSec;
                            q.AvgWriteMs = cntWriteMs > 0 ? (sumWriteMs / cntWriteMs) : 0;
                            q.AvgReadMs = cntReadMs > 0 ? (sumReadMs / cntReadMs) : 0;
                            q.PassCount = livePass;
                            q.SlowCount = liveSlow;
                            q.WrapCount = liveWrap;
                            q.BadCount = liveBad;
                            q.PendingCount = Math.Max(0, count - livePass - liveSlow - liveWrap - liveBad);
                            onProgress(q);
                        };

                        try
                        {
                            // ============================================================
                            // STAGE 1: Read-only backup of all original 4KB blocks (0 -> N-1)
                            // ============================================================
                            phaseSw.Restart();
                            for (int i = 0; i < count; i++)
                            {
                                if (isCancelled()) { aborted = true; break; }

                                int err;
                                opSw.Restart();
                                bool ok = SeekReadExact(hDisk, offsets[i], ioBuf, PROBE_BLOCK_SIZE, out err);
                                opSw.Stop();

                                if (ok)
                                {
                                    byte[] bak = new byte[PROBE_BLOCK_SIZE];
                                    ioBuf.CopyTo(bak, 0, PROBE_BLOCK_SIZE);
                                    backups[i] = bak;
                                    hasBackup[i] = true;
                                    points[i].ReadMs = opSw.Elapsed.TotalMilliseconds;
                                    sumReadMs += points[i].ReadMs;
                                    cntReadMs++;
                                    points[i].Detail = string.Format("已备份原扇区（读 {0:F1} ms）", points[i].ReadMs);
                                }
                                else
                                {
                                    points[i].State = CellState.FailIoError;
                                    points[i].Detail = "读取原扇区失败：" + NativeWin32.GetWin32ErrorChinese(err);
                                    liveBad++;
                                }

                                if ((i & 3) == 0 || i == count - 1)
                                {
                                    double pct = (double)(i + 1) / count * 15.0;
                                    emit(string.Format("第 1/4 阶段：无损备份原扇区 ({0}/{1})", i + 1, count), pct, i, points[i], -1);
                                }
                            }

                            // ============================================================
                            // STAGE 2: Reverse-Order Unbuffered Write (N-1 -> 0)
                            // ============================================================
                            phaseSw.Restart();
                            if (!aborted)
                            {
                                for (int i = count - 1; i >= 0; i--)
                                {
                                    if (isCancelled()) { aborted = true; break; }
                                    if (!hasBackup[i]) continue;

                                    BlockCodec.FillBlock(workBuf, PROBE_BLOCK_SIZE, sessionId, i, 0, offsets[i]);
                                    ioBuf.CopyFrom(workBuf, 0, PROBE_BLOCK_SIZE);

                                    int err;
                                    opSw.Restart();
                                    bool ok = SeekWriteExact(hDisk, offsets[i], ioBuf, PROBE_BLOCK_SIZE, out err);
                                    opSw.Stop();

                                    if (ok)
                                    {
                                        wasWritten[i] = true;
                                        points[i].WriteMs = opSw.Elapsed.TotalMilliseconds;
                                        points[i].State = CellState.WrittenWaiting;
                                        points[i].Detail = string.Format("已写入唯一签名（写 {0:F1} ms），等待绕过缓存回读校验", points[i].WriteMs);
                                        sumWriteMs += points[i].WriteMs;
                                        cntWriteMs++;
                                    }
                                    else
                                    {
                                        if (err == NativeWin32.ERROR_WRITE_PROTECT)
                                        {
                                            writeProtected = true;
                                            aborted = true;
                                            break;
                                        }
                                        points[i].State = CellState.FailIoError;
                                        points[i].Detail = "写入失败：" + NativeWin32.GetWin32ErrorChinese(err);
                                        liveBad++;
                                    }

                                    int done = count - i;
                                    double pct = 15.0 + (double)done / count * 42.0;
                                    // Estimate remaining time: remaining Stage 2 writes + fast Stage 3 reads + Stage 4 restores
                                    double secPerWrite = done >= 4 ? (phaseSw.Elapsed.TotalSeconds / done) : 0;
                                    double eta = done >= 4 ? ((count - done) * secPerWrite + count * secPerWrite * 0.75 + 2.0) : -1;
                                    emit(string.Format("第 2/4 阶段：倒序绕过缓存写入 ({0}/{1}) · 均写 {2:F1}ms",
                                        done, count, cntWriteMs > 0 ? sumWriteMs / cntWriteMs : 0), pct, i, points[i], eta);
                                }
                            }

                            if (!aborted)
                            {
                                emit("正在同步落盘缓存 (FlushFileBuffers)...", 58.0, -1, null, 5.0);
                                NativeWin32.FlushFileBuffers(hDisk);
                            }

                            // ============================================================
                            // STAGE 3: Unbuffered Read-Back & Signature Verify (0 -> N-1)
                            // ============================================================
                            Dictionary<int, int> aliasHitCounts = new Dictionary<int, int>();
                            sumReadMs = 0; cntReadMs = 0;
                            phaseSw.Restart();
                            if (!aborted)
                            {
                                for (int i = 0; i < count; i++)
                                {
                                    if (isCancelled()) { aborted = true; break; }
                                    if (!wasWritten[i]) continue;

                                    int err;
                                    opSw.Restart();
                                    bool ok = SeekReadExact(hDisk, offsets[i], ioBuf, PROBE_BLOCK_SIZE, out err);
                                    opSw.Stop();

                                    if (!ok)
                                    {
                                        points[i].State = CellState.FailIoError;
                                        points[i].Detail = "回读失败：" + NativeWin32.GetWin32ErrorChinese(err);
                                        liveBad++;
                                    }
                                    else
                                    {
                                        double rMs = opSw.Elapsed.TotalMilliseconds;
                                        points[i].ReadMs = rMs;
                                        sumReadMs += rMs;
                                        cntReadMs++;

                                        ioBuf.CopyTo(workBuf, 0, PROBE_BLOCK_SIZE);
                                        BlockCodec.FillBlock(expectBuf, PROBE_BLOCK_SIZE, sessionId, i, 0, offsets[i]);

                                        int aliasIdx, aliasSub;
                                        long aliasOff;
                                        string detail;
                                        CellState st = BlockCodec.VerifyBlock(
                                            workBuf, expectBuf, PROBE_BLOCK_SIZE,
                                            sessionId, i, 0, offsets[i],
                                            out aliasIdx, out aliasSub, out aliasOff, out detail);

                                        if (st == CellState.PassNormal)
                                        {
                                            double worstMs = Math.Max(points[i].ReadMs, points[i].WriteMs);
                                            if (worstMs < 20.0) { st = CellState.PassFast; livePass++; }
                                            else if (worstMs > 120.0) { st = CellState.PassSlow; liveSlow++; }
                                            else { st = CellState.PassNormal; livePass++; }
                                            detail = string.Format("校验通过 · 真实存储（写 {0:F1} ms / 读 {1:F1} ms）",
                                                points[i].WriteMs, points[i].ReadMs);
                                        }
                                        else if (st == CellState.FailWrapped)
                                        {
                                            points[i].AliasedToIndex = aliasIdx;
                                            points[i].AliasedToOffset = aliasOff;
                                            liveWrap++;
                                            int c;
                                            aliasHitCounts.TryGetValue(aliasIdx, out c);
                                            aliasHitCounts[aliasIdx] = c + 1;
                                        }
                                        else
                                        {
                                            liveBad++;
                                        }

                                        points[i].State = st;
                                        points[i].Detail = detail;
                                    }

                                    double pct = 58.0 + (double)(i + 1) / count * 22.0;
                                    double writeEst = cntWriteMs > 0 ? (sumWriteMs / cntWriteMs / 1000.0) : 0.02;
                                    double readEst = (i + 1) >= 4 ? (phaseSw.Elapsed.TotalSeconds / (i + 1)) : 0.005;
                                    double eta = (count - i - 1) * readEst + (livePass + liveSlow) * writeEst * 0.7;
                                    emit(string.Format("第 3/4 阶段：绕过缓存回读逐字节核验 ({0}/{1})", i + 1, count), pct, i, points[i], eta);
                                }

                                // Detect shared scratch-block alias
                                int scratchThresh = Math.Max(8, count / 28);
                                foreach (KeyValuePair<int, int> kv in aliasHitCounts)
                                {
                                    int targetIdx = kv.Key;
                                    int hitCount = kv.Value;
                                    if (targetIdx >= 0 && targetIdx < count && hitCount >= scratchThresh)
                                    {
                                        if (targetIdx + 1 < count && points[targetIdx + 1].AliasedToIndex == targetIdx)
                                        {
                                            points[targetIdx].State = CellState.FailWrapped;
                                            points[targetIdx].Detail = string.Format("主控共用暂存假块（共有 {0} 个假容量点映射到此位置）", hitCount);
                                        }
                                    }
                                }
                            }

                            // ============================================================
                            // STAGE 3.5: Automatic Binary-Search Exact Boundary Refiner + Sequential Speed
                            // ============================================================
                            int firstFailIdx = -1;
                            int lastContiguousGoodIdx = -1;
                            if (!aborted)
                            {
                                for (int i = 0; i < count; i++)
                                {
                                    bool isPass = points[i].State == CellState.PassFast ||
                                                  points[i].State == CellState.PassNormal ||
                                                  points[i].State == CellState.PassSlow;
                                    if (!isPass)
                                    {
                                        firstFailIdx = i;
                                        break;
                                    }
                                    lastContiguousGoodIdx = i;
                                }

                                if (firstFailIdx > 0 && lastContiguousGoodIdx >= 0)
                                {
                                    emit("正在二分精测真实物理容量边界...", 82.0, firstFailIdx, points[firstFailIdx], 2.0);
                                    long refined = RefineBoundaryBinarySearch(
                                        hDisk, ioBuf,
                                        offsets[lastContiguousGoodIdx],
                                        offsets[firstFailIdx],
                                        Math.Max(4096L, (long)disk.BytesPerSector),
                                        sessionId ^ 0x5A5A5A5A5A5A5A5AUL,
                                        isCancelled);
                                    if (refined > 0)
                                    {
                                        summary.BoundaryRefined = true;
                                        summary.RefinedBoundaryBytes = refined;
                                    }
                                }

                                if (!isCancelled())
                                {
                                    emit("正在测算真实绕过缓存顺序读写速度...", 85.0, -1, null, 2.0);
                                    MeasureQuickSequentialSpeed(hDisk, disk.SizeBytes, lastContiguousGoodIdx >= 0 ? offsets[0] : 2097152L,
                                        lastContiguousGoodIdx >= 2, out summary.SeqReadMBs, out summary.SeqWriteMBs);
                                }
                            }
                        }
                        finally
                        {
                            // ============================================================
                            // STAGE 4: Guaranteed Reverse-Order Non-Destructive Restore!
                            // ============================================================
                            int restoredOk = 0;
                            int needRestore = 0;
                            for (int i = count - 1; i >= 0; i--)
                            {
                                if (!wasWritten[i] || !hasBackup[i]) continue;
                                if (points[i].State == CellState.FailWrapped ||
                                    points[i].State == CellState.FailAllZero ||
                                    points[i].State == CellState.FailIoError)
                                    continue;
                                needRestore++;
                            }

                            int doneRestore = 0;
                            Stopwatch restSw = Stopwatch.StartNew();
                            for (int i = count - 1; i >= 0; i--)
                            {
                                if (!wasWritten[i] || !hasBackup[i]) continue;
                                if (points[i].State == CellState.FailWrapped ||
                                    points[i].State == CellState.FailAllZero ||
                                    points[i].State == CellState.FailIoError)
                                    continue;

                                ioBuf.CopyFrom(backups[i], 0, PROBE_BLOCK_SIZE);
                                int err;
                                if (SeekWriteExact(hDisk, offsets[i], ioBuf, PROBE_BLOCK_SIZE, out err))
                                {
                                    restoredOk++;
                                }
                                doneRestore++;
                                if ((doneRestore & 1) == 0 || doneRestore == needRestore)
                                {
                                    double pct = 86.0 + (double)doneRestore / Math.Max(1, needRestore) * 14.0;
                                    double eta = doneRestore >= 3 ? ((needRestore - doneRestore) * (restSw.Elapsed.TotalSeconds / doneRestore)) : -1;
                                    emit(string.Format("第 4/4 阶段：无损还原原始扇区 ({0}/{1})", doneRestore, needRestore), pct, -1, null, eta);
                                }
                            }
                            NativeWin32.FlushFileBuffers(hDisk);
                            summary.RestoredCleanly = (restoredOk == needRestore);
                        }

                        summary.AvgReadMs = cntReadMs > 0 ? (sumReadMs / cntReadMs) : 0;
                        summary.AvgWriteMs = cntWriteMs > 0 ? (sumWriteMs / cntWriteMs) : 0;

                        if (writeProtected)
                        {
                            summary.Verdict = OverallVerdict.FailWriteProtected;
                            summary.Headline = "U 盘已处于只读写保护状态";
                            summary.Subtext = "写入测试扇区被硬件拒绝（ERROR_WRITE_PROTECT）。";
                            summary.Advice = "若 U 盘没有物理写保护开关，说明闪存颗粒已触发寿命耗尽只读锁死，请尽快备份数据并更换新盘。";
                            summary.ElapsedSeconds = totalSw.Elapsed.TotalSeconds;
                            return summary;
                        }

                        if (aborted)
                        {
                            summary.Verdict = OverallVerdict.Cancelled;
                            summary.Headline = "检测已手动停止（原扇区已安全还原）";
                            summary.Subtext = "未完成全部 576 点校验。";
                            summary.ElapsedSeconds = totalSw.Elapsed.TotalSeconds;
                            return summary;
                        }
                    }
                }
            }

            // Compute final tally & authoritative verdict
            summary.ElapsedSeconds = totalSw.Elapsed.TotalSeconds;
            FinalizeQuick576Verdict(summary);
            return summary;
        }

        private static long RefineBoundaryBinarySearch(
            SafeFileHandle hDisk, AlignedBuffer ioBuf,
            long lowGood, long highBad, long align, ulong probeSession, Func<bool> isCancelled)
        {
            long lo = lowGood;
            long hi = highBad;
            byte[] bakA = new byte[PROBE_BLOCK_SIZE];
            byte[] bakB = new byte[PROBE_BLOCK_SIZE];
            byte[] patA = new byte[PROBE_BLOCK_SIZE];
            byte[] patB = new byte[PROBE_BLOCK_SIZE];
            byte[] readA = new byte[PROBE_BLOCK_SIZE];
            byte[] readB = new byte[PROBE_BLOCK_SIZE];

            for (int step = 0; step < 11; step++)
            {
                if (isCancelled()) break;
                if (hi - lo <= 1048576L) break; // Within 1 MiB precision!

                long mid = lo + (hi - lo) / 2L;
                mid = (mid / align) * align;
                long mid2 = mid + 65536L; // Companion probe 64KB away to catch scratch-block aliasing too!
                if (mid2 + PROBE_BLOCK_SIZE >= hi) mid2 = mid;

                int err;
                if (!SeekReadExact(hDisk, mid, ioBuf, PROBE_BLOCK_SIZE, out err)) { hi = mid; continue; }
                ioBuf.CopyTo(bakA, 0, PROBE_BLOCK_SIZE);

                bool hasB = (mid2 != mid) && SeekReadExact(hDisk, mid2, ioBuf, PROBE_BLOCK_SIZE, out err);
                if (hasB) ioBuf.CopyTo(bakB, 0, PROBE_BLOCK_SIZE);

                bool midOk = false;
                try
                {
                    BlockCodec.FillBlock(patA, PROBE_BLOCK_SIZE, probeSession, 1000 + step * 2, 0, mid);
                    BlockCodec.FillBlock(patB, PROBE_BLOCK_SIZE, probeSession, 1001 + step * 2, 0, mid2);

                    bool wOk = true;
                    if (hasB)
                    {
                        ioBuf.CopyFrom(patB, 0, PROBE_BLOCK_SIZE);
                        wOk = SeekWriteExact(hDisk, mid2, ioBuf, PROBE_BLOCK_SIZE, out err);
                    }
                    if (wOk)
                    {
                        ioBuf.CopyFrom(patA, 0, PROBE_BLOCK_SIZE);
                        wOk = SeekWriteExact(hDisk, mid, ioBuf, PROBE_BLOCK_SIZE, out err);
                    }

                    if (wOk)
                    {
                        NativeWin32.FlushFileBuffers(hDisk);
                        bool rA = SeekReadExact(hDisk, mid, ioBuf, PROBE_BLOCK_SIZE, out err);
                        if (rA) ioBuf.CopyTo(readA, 0, PROBE_BLOCK_SIZE);
                        bool rB = !hasB || SeekReadExact(hDisk, mid2, ioBuf, PROBE_BLOCK_SIZE, out err);
                        if (hasB && rB) ioBuf.CopyTo(readB, 0, PROBE_BLOCK_SIZE);

                        if (rA && rB)
                        {
                            int a1, a2; long a3; string d1;
                            CellState stA = BlockCodec.VerifyBlock(readA, patA, PROBE_BLOCK_SIZE, probeSession, 1000 + step * 2, 0, mid, out a1, out a2, out a3, out d1);
                            CellState stB = CellState.PassNormal;
                            if (hasB)
                                stB = BlockCodec.VerifyBlock(readB, patB, PROBE_BLOCK_SIZE, probeSession, 1001 + step * 2, 0, mid2, out a1, out a2, out a3, out d1);
                            midOk = (stA == CellState.PassNormal && stB == CellState.PassNormal);
                        }
                    }
                }
                finally
                {
                    if (midOk)
                    {
                        if (hasB)
                        {
                            ioBuf.CopyFrom(bakB, 0, PROBE_BLOCK_SIZE);
                            SeekWriteExact(hDisk, mid2, ioBuf, PROBE_BLOCK_SIZE, out err);
                        }
                        ioBuf.CopyFrom(bakA, 0, PROBE_BLOCK_SIZE);
                        SeekWriteExact(hDisk, mid, ioBuf, PROBE_BLOCK_SIZE, out err);
                    }
                }

                if (midOk) lo = mid;
                else hi = mid;
            }
            return lo;
        }

        private static void MeasureQuickSequentialSpeed(
            SafeFileHandle hDisk, long diskSize, long testOffset, bool canNonDestructiveWrite,
            out double seqReadMBs, out double seqWriteMBs)
        {
            seqReadMBs = 0;
            seqWriteMBs = 0;
            const int chunk = 1048576; // 1 MiB per transfer
            try
            {
                using (AlignedBuffer buf = new AlignedBuffer(chunk))
                {
                    // 1. Pure read-only sequential read burst: 8 MiB (safe & fast)
                    int readChunks = (diskSize > testOffset + 16777216L) ? 8 : 2;
                    Stopwatch sw = Stopwatch.StartNew();
                    int okChunks = 0;
                    for (int i = 0; i < readChunks; i++)
                    {
                        int err;
                        if (SeekReadExact(hDisk, testOffset + (long)i * chunk, buf, chunk, out err))
                            okChunks++;
                        else
                            break;
                    }
                    sw.Stop();
                    if (okChunks > 0 && sw.Elapsed.TotalSeconds > 0.001)
                    {
                        seqReadMBs = ((double)okChunks * chunk / 1048576.0) / sw.Elapsed.TotalSeconds;
                    }

                    // 2. Tiny 2 MiB non-destructive sequential write burst on verified healthy head!
                    if (canNonDestructiveWrite && diskSize > testOffset + 4194304L)
                    {
                        byte[] bak0 = new byte[chunk];
                        byte[] bak1 = new byte[chunk];
                        int err;
                        bool b0 = SeekReadExact(hDisk, testOffset, buf, chunk, out err);
                        if (b0) buf.CopyTo(bak0, 0, chunk);
                        bool b1 = b0 && SeekReadExact(hDisk, testOffset + chunk, buf, chunk, out err);
                        if (b1) buf.CopyTo(bak1, 0, chunk);

                        if (b0 && b1)
                        {
                            try
                            {
                                // Write 2 MiB of original-XOR'd data sequentially, then restore original!
                                byte[] tmp = new byte[chunk];
                                for (int k = 0; k < chunk; k++) tmp[k] = (byte)(bak0[k] ^ 0xA5);

                                sw.Restart();
                                buf.CopyFrom(tmp, 0, chunk);
                                bool w0 = SeekWriteExact(hDisk, testOffset, buf, chunk, out err);
                                for (int k = 0; k < chunk; k++) tmp[k] = (byte)(bak1[k] ^ 0x5A);
                                buf.CopyFrom(tmp, 0, chunk);
                                bool w1 = w0 && SeekWriteExact(hDisk, testOffset + chunk, buf, chunk, out err);
                                NativeWin32.FlushFileBuffers(hDisk);
                                sw.Stop();
                                if (w0 && w1 && sw.Elapsed.TotalSeconds > 0.001)
                                {
                                    seqWriteMBs = 2.0 / sw.Elapsed.TotalSeconds;
                                }
                            }
                            finally
                            {
                                buf.CopyFrom(bak1, 0, chunk);
                                SeekWriteExact(hDisk, testOffset + chunk, buf, chunk, out err);
                                buf.CopyFrom(bak0, 0, chunk);
                                SeekWriteExact(hDisk, testOffset, buf, chunk, out err);
                                NativeWin32.FlushFileBuffers(hDisk);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private static void FinalizeQuick576Verdict(Quick576Summary s)
        {
            int count = s.Points.Length;
            int passTotal = 0;
            int failTotal = 0;
            int firstFailIdx = -1;

            for (int i = 0; i < count; i++)
            {
                CellState st = s.Points[i].State;
                switch (st)
                {
                    case CellState.PassFast: s.PassFastCount++; passTotal++; break;
                    case CellState.PassNormal: s.PassNormalCount++; passTotal++; break;
                    case CellState.PassSlow: s.PassSlowCount++; passTotal++; break;
                    case CellState.FailWrapped: s.FailWrappedCount++; failTotal++; if (firstFailIdx < 0) firstFailIdx = i; break;
                    case CellState.FailAllZero: s.FailZeroCount++; failTotal++; if (firstFailIdx < 0) firstFailIdx = i; break;
                    case CellState.FailCorrupt: s.FailCorruptCount++; failTotal++; if (firstFailIdx < 0) firstFailIdx = i; break;
                    default: s.FailIoCount++; failTotal++; if (firstFailIdx < 0) firstFailIdx = i; break;
                }
            }

            if (failTotal == 0)
            {
                s.EstimatedRealBytes = s.DeclaredBytes;
                if (s.PassSlowCount > count / 3)
                {
                    s.Verdict = OverallVerdict.PassSlowWarning;
                    s.Headline = "真实足容（部分区域偏慢）";
                    s.Subtext = string.Format("{0} 个抽检点 100% 校验通过！真实容量 {1}，但有 {2} 处延迟偏高。",
                        count, NativeWin32.FormatBytes(s.DeclaredBytes), s.PassSlowCount);
                    s.Advice = "容量真实无虚标，但闪存偏慢或轻度老化，建议避免高频写入零散小文件。";
                }
                else
                {
                    s.Verdict = OverallVerdict.PassGenuine;
                    s.Headline = "验证通过 · 真实足容好盘！";
                    s.Subtext = string.Format("全盘 {0} 点绕过缓存抽检 100% 通过！真实可用 {1}（标称 {2}）。",
                        count, NativeWin32.FormatBytes(s.DeclaredBytes), NativeWin32.FormatDecimalGB(s.DeclaredBytes));
                    s.Advice = "该 U 盘未发现扩容虚标或明显坏块，可放心使用；如需 100% 逐字节压测可再跑一次「深度满盘校验」。";
                }
            }
            else
            {
                double failRatio = (double)failTotal / Math.Max(1, count);
                if (s.BoundaryRefined && s.RefinedBoundaryBytes > 0)
                {
                    s.EstimatedRealBytes = s.RefinedBoundaryBytes;
                }
                else if (firstFailIdx > 0)
                {
                    s.EstimatedRealBytes = s.Points[firstFailIdx - 1].OffsetBytes;
                }
                else
                {
                    s.EstimatedRealBytes = (long)((double)passTotal / Math.Max(1, count) * s.DeclaredBytes);
                }

                long fakeBytes = Math.Max(0, s.DeclaredBytes - s.EstimatedRealBytes);
                double shrinkPct = s.DeclaredBytes > 0 ? ((double)fakeBytes / s.DeclaredBytes * 100.0) : 0;

                if (failRatio >= 0.05 || s.FailWrappedCount > 0 || s.FailZeroCount >= 5)
                {
                    s.Verdict = OverallVerdict.FailExpandedFake;
                    s.Headline = "确认扩容假盘！存在严重虚标容量";
                    s.Subtext = string.Format("标称 {0}，实测真实物理容量仅约 {1}（{2:F0} MB），虚标假容量高达 {3}（缩水 {4:F1}%）！",
                        NativeWin32.FormatBytes(s.DeclaredBytes),
                        NativeWin32.FormatBytes(s.EstimatedRealBytes),
                        s.EstimatedRealBytes / 1048576.0,
                        NativeWin32.FormatBytes(fakeBytes),
                        shrinkPct);
                    s.Advice = "请立刻停止往此盘存重要资料！点击下方「保存截图证据 / 导出中文报告」直接找商家退货维权。";
                }
                else
                {
                    s.Verdict = OverallVerdict.FailBadSectors;
                    s.Headline = string.Format("检测到 {0} 处坏块/校验失败！", failTotal);
                    s.Subtext = string.Format("576 点中有 {0} 处通过、{1} 处读写异常或数据损坏，不建议继续存储重要数据。",
                        passTotal, failTotal);
                    s.Advice = "闪存可能存在物理坏块或主控不稳定，建议备份数据后申请售后换新。";
                }
            }
        }

        // =========================================================================
        // MODE 2: Deep Full-Disk Verification (H2testw-style Unbuffered File Test)
        // =========================================================================
        public static DeepScanSummary RunDeepFullScan(
            UsbDiskInfo disk,
            DeepScanOptions options,
            Action<DeepScanProgress> onProgress,
            Func<bool> isCancelled)
        {
            DeepScanSummary summary = new DeepScanSummary();
            summary.Disk = disk;
            summary.FirstBadBytes = -1;
            Stopwatch totalSw = Stopwatch.StartNew();

            string safetyReason;
            if (!UsbDeviceEnumerator.VerifyDiskIsStillSafeUsb(disk, out safetyReason))
            {
                summary.Verdict = OverallVerdict.Error;
                summary.Headline = "安全拦截";
                summary.Subtext = safetyReason;
                return summary;
            }

            if (string.IsNullOrEmpty(disk.PrimaryDriveLetter) || disk.VolumeFreeBytes < 33554432L)
            {
                summary.Verdict = OverallVerdict.Error;
                summary.Headline = "当前盘未格式化或剩余空间不足";
                summary.Subtext = "深度满盘校验需要已分配盘符且至少有 32 MB 剩余空间（当前状态：" + disk.FileSystem + "）。\r\n" +
                                  "如果是 RAW 未格式化 U 盘，请先使用「模式一：576 点物理抽检」直接验真，或先快速格式化后再运行深度校验。";
                return summary;
            }

            string root = disk.PrimaryDriveLetter + @"\";
            string testDir = Path.Combine(root, "_USBVALID_TEST_TMP_");
            const int MB = 1048576;
            const int MAX_FILE_MB = 1024; // 1 GB per file -> 100% compatible with FAT32!
            int chunkMB = Math.Max(4, Math.Min(256, options.ChunkSizeMB));

            long freeSpace = disk.VolumeFreeBytes;
            long targetBytes = freeSpace - (16L * MB); // Keep 16 MB safety margin for filesystem metadata
            if (options.MaxTestBytes > 0 && options.MaxTestBytes < targetBytes)
                targetBytes = options.MaxTestBytes;
            long totalTargetMB = targetBytes / MB;
            if (totalTargetMB < 4)
            {
                summary.Verdict = OverallVerdict.Error;
                summary.Headline = "剩余空间不足 4 MB";
                summary.Subtext = "请先腾出空间后再进行深度校验。";
                return summary;
            }
            summary.TargetBytes = totalTargetMB * MB;

            ulong sessionId = ((ulong)DateTime.UtcNow.Ticks << 12) ^ (ulong)Guid.NewGuid().GetHashCode();
            List<string> createdFiles = new List<string>();
            List<int> fileSizesMB = new List<int>();
            byte[] blockBuf = new byte[MB];
            byte[] expectedBuf = new byte[MB];

            double totalWriteSec = 0;
            long totalWriteMB = 0;
            double totalReadSec = 0;
            long totalReadMB = 0;
            long verifiedGoodMB = 0;
            long firstBadMB = -1;
            long badBlocks = 0;
            string failMode = "";
            bool aborted = false;

            try
            {
                Directory.CreateDirectory(testDir);
                using (AlignedBuffer alignedMB = new AlignedBuffer(MB))
                {
                    int currentFileIdx = 0;
                    int mbInCurrentFile = 0;
                    string currentFilePath = "";
                    SafeFileHandle hWrite = null;

                    try
                    {
                        long writtenMB = 0;
                        int nextSentinelCheckMB = chunkMB * 2;

                        while (writtenMB < totalTargetMB)
                        {
                            if (isCancelled()) { aborted = true; break; }

                            int thisChunkMB = (int)Math.Min((long)chunkMB, totalTargetMB - writtenMB);
                            long chunkStartMB = writtenMB;
                            int chunkStartFileIdx = currentFileIdx;
                            int chunkStartMbInFile = mbInCurrentFile;

                            Stopwatch chunkSw = Stopwatch.StartNew();
                            int chunkWritten = 0;
                            string writeErrStr = "";

                            for (int m = 0; m < thisChunkMB; m++)
                            {
                                if (isCancelled()) { aborted = true; break; }

                                if (hWrite == null || mbInCurrentFile >= MAX_FILE_MB)
                                {
                                    if (hWrite != null)
                                    {
                                        NativeWin32.FlushFileBuffers(hWrite);
                                        hWrite.Close();
                                        hWrite = null;
                                        fileSizesMB.Add(mbInCurrentFile);
                                        currentFileIdx++;
                                        mbInCurrentFile = 0;
                                    }
                                    currentFilePath = Path.Combine(testDir, string.Format("USBVAL_{0:D4}.h2w", currentFileIdx + 1));
                                    createdFiles.Add(currentFilePath);
                                    hWrite = NativeWin32.CreateFileW(
                                        currentFilePath,
                                        NativeWin32.GENERIC_READ | NativeWin32.GENERIC_WRITE,
                                        NativeWin32.FILE_SHARE_READ,
                                        IntPtr.Zero,
                                        NativeWin32.CREATE_ALWAYS,
                                        NativeWin32.FILE_FLAG_NO_BUFFERING,
                                        IntPtr.Zero);
                                    if (hWrite.IsInvalid)
                                    {
                                        int err = Marshal.GetLastWin32Error();
                                        writeErrStr = NativeWin32.GetWin32ErrorChinese(err);
                                        hWrite = null;
                                        break;
                                    }
                                }

                                BlockCodec.FillBlock(blockBuf, MB, sessionId, currentFileIdx, mbInCurrentFile, writtenMB * MB);
                                alignedMB.CopyFrom(blockBuf, 0, MB);
                                uint bw;
                                if (!NativeWin32.WriteFile(hWrite, alignedMB.Pointer, (uint)MB, out bw, IntPtr.Zero) || bw != MB)
                                {
                                    int err = Marshal.GetLastWin32Error();
                                    writeErrStr = NativeWin32.GetWin32ErrorChinese(err);
                                    break;
                                }

                                mbInCurrentFile++;
                                writtenMB++;
                                chunkWritten++;
                            }

                            if (hWrite != null) NativeWin32.FlushFileBuffers(hWrite);
                            chunkSw.Stop();

                            if (chunkWritten > 0 && chunkSw.Elapsed.TotalSeconds > 0.001)
                            {
                                totalWriteMB += chunkWritten;
                                totalWriteSec += chunkSw.Elapsed.TotalSeconds;
                            }
                            double curWriteMBs = (chunkWritten > 0 && chunkSw.Elapsed.TotalSeconds > 0.001)
                                ? (chunkWritten / chunkSw.Elapsed.TotalSeconds) : 0;

                            if (!string.IsNullOrEmpty(writeErrStr))
                            {
                                failMode = "写入失败：" + writeErrStr;
                                firstBadMB = writtenMB;
                                badBlocks++;
                                EmitDeepProgress(onProgress, "写入中断", writtenMB, totalTargetMB, curWriteMBs, 0,
                                    verifiedGoodMB, firstBadMB, "[错误] " + failMode, CellState.FailIoError, options.StopOnFirstError);
                                break;
                            }

                            if (aborted) break;

                            // In Smart Fast-Boundary mode, immediately verify this chunk unbuffered + periodic sentinel check on file #0!
                            if (options.StopOnFirstError)
                            {
                                // Close write handle briefly so NTFS/exFAT/FAT32 flushes file metadata completely
                                if (hWrite != null)
                                {
                                    hWrite.Close();
                                    hWrite = null;
                                }

                                Stopwatch readSw = Stopwatch.StartNew();
                                long chunkBadAt = -1;
                                string chunkBadDetail = "";
                                CellState chunkState = CellState.PassNormal;

                                int vFileIdx = chunkStartFileIdx;
                                int vMbInFile = chunkStartMbInFile;
                                SafeFileHandle hRead = null;
                                try
                                {
                                    for (int m = 0; m < chunkWritten; m++)
                                    {
                                        if (isCancelled()) { aborted = true; break; }
                                        if (vMbInFile >= MAX_FILE_MB)
                                        {
                                            if (hRead != null) { hRead.Close(); hRead = null; }
                                            vFileIdx++;
                                            vMbInFile = 0;
                                        }
                                        if (hRead == null)
                                        {
                                            hRead = NativeWin32.CreateFileW(
                                                createdFiles[vFileIdx],
                                                NativeWin32.GENERIC_READ,
                                                NativeWin32.FILE_SHARE_READ | NativeWin32.FILE_SHARE_WRITE,
                                                IntPtr.Zero,
                                                NativeWin32.OPEN_EXISTING,
                                                NativeWin32.FILE_FLAG_NO_BUFFERING,
                                                IntPtr.Zero);
                                            if (hRead.IsInvalid)
                                            {
                                                chunkBadAt = chunkStartMB + m;
                                                chunkBadDetail = "无法打开回读校验";
                                                chunkState = CellState.FailIoError;
                                                break;
                                            }
                                        }

                                        int err;
                                        if (!SeekReadExact(hRead, (long)vMbInFile * MB, alignedMB, MB, out err))
                                        {
                                            chunkBadAt = chunkStartMB + m;
                                            chunkBadDetail = "回读失败：" + NativeWin32.GetWin32ErrorChinese(err);
                                            chunkState = CellState.FailIoError;
                                            break;
                                        }
                                        alignedMB.CopyTo(blockBuf, 0, MB);
                                        long globalMb = chunkStartMB + m;
                                        BlockCodec.FillBlock(expectedBuf, MB, sessionId, vFileIdx, vMbInFile, globalMb * MB);

                                        int a1, a2; long a3; string det;
                                        CellState st = BlockCodec.VerifyBlock(blockBuf, expectedBuf, MB, sessionId, vFileIdx, vMbInFile, globalMb * MB, out a1, out a2, out a3, out det);
                                        if (st != CellState.PassNormal)
                                        {
                                            chunkBadAt = globalMb;
                                            chunkBadDetail = det;
                                            chunkState = st;
                                            break;
                                        }
                                        vMbInFile++;
                                    }

                                    // Periodic sentinel check on MB 0 of file #0 to catch wrap-around overwriting the head!
                                    if (!aborted && chunkBadAt < 0 && writtenMB >= nextSentinelCheckMB && createdFiles.Count > 0)
                                    {
                                        nextSentinelCheckMB = (int)writtenMB + Math.Max(chunkMB * 2, 128);
                                        using (SafeFileHandle hSent = NativeWin32.CreateFileW(
                                            createdFiles[0], NativeWin32.GENERIC_READ,
                                            NativeWin32.FILE_SHARE_READ | NativeWin32.FILE_SHARE_WRITE,
                                            IntPtr.Zero, NativeWin32.OPEN_EXISTING, NativeWin32.FILE_FLAG_NO_BUFFERING, IntPtr.Zero))
                                        {
                                            if (!hSent.IsInvalid)
                                            {
                                                int err;
                                                if (SeekReadExact(hSent, 0, alignedMB, MB, out err))
                                                {
                                                    alignedMB.CopyTo(blockBuf, 0, MB);
                                                    BlockCodec.FillBlock(expectedBuf, MB, sessionId, 0, 0, 0);
                                                    int a1, a2; long a3; string det;
                                                    CellState st = BlockCodec.VerifyBlock(blockBuf, expectedBuf, MB, sessionId, 0, 0, 0, out a1, out a2, out a3, out det);
                                                    if (st != CellState.PassNormal)
                                                    {
                                                        chunkBadAt = chunkStartMB;
                                                        chunkBadDetail = "检测到回绕覆盖盘头数据！" + det;
                                                        chunkState = CellState.FailWrapped;
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                                finally
                                {
                                    if (hRead != null) hRead.Close();
                                }

                                readSw.Stop();
                                double curReadMBs = (chunkWritten > 0 && readSw.Elapsed.TotalSeconds > 0.001)
                                    ? (chunkWritten / readSw.Elapsed.TotalSeconds) : 0;
                                if (chunkWritten > 0 && readSw.Elapsed.TotalSeconds > 0.001)
                                {
                                    totalReadMB += chunkWritten;
                                    totalReadSec += readSw.Elapsed.TotalSeconds;
                                }

                                if (chunkBadAt >= 0)
                                {
                                    firstBadMB = chunkBadAt;
                                    verifiedGoodMB = chunkBadAt;
                                    badBlocks++;
                                    failMode = chunkBadDetail;
                                    EmitDeepProgress(onProgress, "命中假容量/坏块边界，自动停止", writtenMB, totalTargetMB,
                                        curWriteMBs, curReadMBs, verifiedGoodMB, firstBadMB,
                                        string.Format("[警报] 第 {0} MB ({1}) 校验失败：{2}", chunkBadAt, NativeWin32.FormatBytes(chunkBadAt * MB), chunkBadDetail),
                                        chunkState, true);
                                    break;
                                }
                                else
                                {
                                    verifiedGoodMB = writtenMB;
                                    EmitDeepProgress(onProgress,
                                        string.Format("边写边验：{0} / {1} (写 {2:F1} MB/s · 读 {3:F1} MB/s)",
                                            NativeWin32.FormatBytes(writtenMB * MB), NativeWin32.FormatBytes(totalTargetMB * MB), curWriteMBs, curReadMBs),
                                        writtenMB, totalTargetMB, curWriteMBs, curReadMBs, verifiedGoodMB, -1,
                                        string.Format("[通过] {0,6} MB ({1}) 绕过缓存回读完好 | 写 {2:F1} MB/s · 读 {3:F1} MB/s",
                                            writtenMB, NativeWin32.FormatBytes(writtenMB * MB), curWriteMBs, curReadMBs),
                                        CellState.PassNormal, true);
                                }

                                // Reopen current file for appending if not full yet
                                if (writtenMB < totalTargetMB && mbInCurrentFile < MAX_FILE_MB)
                                {
                                    hWrite = NativeWin32.CreateFileW(
                                        currentFilePath,
                                        NativeWin32.GENERIC_READ | NativeWin32.GENERIC_WRITE,
                                        NativeWin32.FILE_SHARE_READ,
                                        IntPtr.Zero,
                                        NativeWin32.OPEN_EXISTING,
                                        NativeWin32.FILE_FLAG_NO_BUFFERING,
                                        IntPtr.Zero);
                                    if (!hWrite.IsInvalid)
                                    {
                                        long np;
                                        NativeWin32.SetFilePointerEx(hWrite, (long)mbInCurrentFile * MB, out np, NativeWin32.FILE_BEGIN);
                                    }
                                    else
                                    {
                                        hWrite = null;
                                    }
                                }
                            }
                            else
                            {
                                // Full H2testw write-all phase
                                EmitDeepProgress(onProgress,
                                    string.Format("第 1/2 阶段 顺序写入：{0} / {1} ({2:F1} MB/s)",
                                        NativeWin32.FormatBytes(writtenMB * MB), NativeWin32.FormatBytes(totalTargetMB * MB), curWriteMBs),
                                    writtenMB, totalTargetMB, curWriteMBs, 0, 0, -1,
                                    string.Format("[写入] {0,6} MB / {1} MB | 速度 {2:F1} MB/s", writtenMB, totalTargetMB, curWriteMBs),
                                    CellState.WrittenWaiting, false);
                            }
                        }

                        if (hWrite != null)
                        {
                            NativeWin32.FlushFileBuffers(hWrite);
                            hWrite.Close();
                            hWrite = null;
                            fileSizesMB.Add(mbInCurrentFile);
                        }
                        else if (mbInCurrentFile > 0 && fileSizesMB.Count < createdFiles.Count)
                        {
                            fileSizesMB.Add(mbInCurrentFile);
                        }

                        // If Full H2testw Mode (StopOnFirstError == false), now read back EVERY MB from start to finish!
                        if (!options.StopOnFirstError && !aborted && badBlocks == 0)
                        {
                            long globalReadMB = 0;
                            for (int fi = 0; fi < createdFiles.Count && !aborted; fi++)
                            {
                                int fmb = fi < fileSizesMB.Count ? fileSizesMB[fi] : 0;
                                if (fmb <= 0) continue;

                                using (SafeFileHandle hRead = NativeWin32.CreateFileW(
                                    createdFiles[fi], NativeWin32.GENERIC_READ,
                                    NativeWin32.FILE_SHARE_READ | NativeWin32.FILE_SHARE_WRITE,
                                    IntPtr.Zero, NativeWin32.OPEN_EXISTING, NativeWin32.FILE_FLAG_NO_BUFFERING, IntPtr.Zero))
                                {
                                    if (hRead.IsInvalid)
                                    {
                                        badBlocks += fmb;
                                        if (firstBadMB < 0) firstBadMB = globalReadMB;
                                        failMode = "无法打开校验文件回读";
                                        continue;
                                    }

                                    Stopwatch rSw = Stopwatch.StartNew();
                                    int batchOk = 0;
                                    int batchBad = 0;

                                    for (int m = 0; m < fmb; m++)
                                    {
                                        if (isCancelled()) { aborted = true; break; }

                                        int err;
                                        bool ok = SeekReadExact(hRead, (long)m * MB, alignedMB, MB, out err);
                                        if (!ok)
                                        {
                                            badBlocks++;
                                            batchBad++;
                                            if (firstBadMB < 0) { firstBadMB = globalReadMB; failMode = "回读错误：" + NativeWin32.GetWin32ErrorChinese(err); }
                                        }
                                        else
                                        {
                                            alignedMB.CopyTo(blockBuf, 0, MB);
                                            BlockCodec.FillBlock(expectedBuf, MB, sessionId, fi, m, globalReadMB * MB);
                                            int a1, a2; long a3; string det;
                                            CellState st = BlockCodec.VerifyBlock(blockBuf, expectedBuf, MB, sessionId, fi, m, globalReadMB * MB, out a1, out a2, out a3, out det);
                                            if (st == CellState.PassNormal)
                                            {
                                                verifiedGoodMB++;
                                                batchOk++;
                                            }
                                            else
                                            {
                                                badBlocks++;
                                                batchBad++;
                                                if (firstBadMB < 0) { firstBadMB = globalReadMB; failMode = det; }
                                            }
                                        }

                                        globalReadMB++;
                                        if ((m + 1) % chunkMB == 0 || m == fmb - 1)
                                        {
                                            double sec = rSw.Elapsed.TotalSeconds;
                                            int batchCnt = batchOk + batchBad;
                                            double rMBs = (batchCnt > 0 && sec > 0.001) ? (batchCnt / sec) : 0;
                                            totalReadMB += batchCnt;
                                            totalReadSec += sec;
                                            rSw.Restart();

                                            EmitDeepProgress(onProgress,
                                                string.Format("第 2/2 阶段 全盘回读校验：{0} / {1} ({2:F1} MB/s)",
                                                    NativeWin32.FormatBytes(globalReadMB * MB), NativeWin32.FormatBytes(totalTargetMB * MB), rMBs),
                                                globalReadMB, totalTargetMB, 0, rMBs, verifiedGoodMB, firstBadMB,
                                                batchBad == 0
                                                    ? string.Format("[校验通过] 已核验 {0} MB | 读速 {1:F1} MB/s", globalReadMB, rMBs)
                                                    : string.Format("[发现损坏] 第 {0} MB 附近出现 {1} MB 数据损坏！", globalReadMB, batchBad),
                                                batchBad == 0 ? CellState.PassNormal : CellState.FailAllZero, false);

                                            batchOk = 0;
                                            batchBad = 0;
                                        }
                                    }
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (hWrite != null) { try { hWrite.Close(); } catch { } }
                    }
                }
            }
            catch (Exception ex)
            {
                summary.Verdict = OverallVerdict.Error;
                summary.Headline = "深度校验发生异常";
                summary.Subtext = ex.Message;
                return summary;
            }
            finally
            {
                if (options.AutoCleanTemp)
                {
                    try
                    {
                        if (Directory.Exists(testDir))
                            Directory.Delete(testDir, true);
                    }
                    catch { }
                }
            }

            summary.ElapsedSeconds = totalSw.Elapsed.TotalSeconds;
            summary.VerifiedGoodBytes = verifiedGoodMB * MB;
            summary.FirstBadBytes = firstBadMB >= 0 ? (firstBadMB * MB) : -1;
            summary.CorruptBlocks = badBlocks;
            summary.AvgWriteMBs = totalWriteSec > 0.001 ? (totalWriteMB / totalWriteSec) : 0;
            summary.AvgReadMBs = totalReadSec > 0.001 ? (totalReadMB / totalReadSec) : 0;
            summary.FailureMode = failMode;

            if (aborted)
            {
                summary.Verdict = OverallVerdict.Cancelled;
                summary.Headline = "深度校验已停止（临时文件已清理）";
                summary.Subtext = string.Format("停止前已无缓存核验通过 {0}。", NativeWin32.FormatBytes(summary.VerifiedGoodBytes));
            }
            else if (badBlocks == 0 && firstBadMB < 0)
            {
                summary.Verdict = OverallVerdict.PassGenuine;
                summary.Headline = "深度校验完全通过 · 0 损坏！";
                summary.Subtext = string.Format("共逐字节核验 {0} 全部完好（平均写 {1:F1} MB/s · 读 {2:F1} MB/s），相当于 H2testw 无错误通过！",
                    NativeWin32.FormatBytes(summary.VerifiedGoodBytes), summary.AvgWriteMBs, summary.AvgReadMBs);
                summary.Advice = "所测空间 100% 真实可靠，可放心存放重要资料。";
            }
            else
            {
                summary.Verdict = OverallVerdict.FailExpandedFake;
                summary.Headline = "深度校验失败！确认存在假容量或严重坏块";
                summary.Subtext = string.Format("有效健康容量约 {0}（{1} MB），从第 {2} MB 起校验失败：{3}",
                    NativeWin32.FormatBytes(summary.VerifiedGoodBytes),
                    verifiedGoodMB,
                    firstBadMB,
                    failMode);
                summary.Advice = "强烈建议导出本页截图与中文报告直接联系电商/商家退货维权！";
            }

            return summary;
        }

        private static void EmitDeepProgress(
            Action<DeepScanProgress> cb, string phase, long doneMB, long totalMB,
            double wMBs, double rMBs, long goodMB, long firstBadMB, string log, CellState st, bool singlePass)
        {
            if (cb == null) return;
            DeepScanProgress p = new DeepScanProgress();
            p.Phase = phase;
            double ratio = totalMB > 0 ? Math.Min(1.0, (double)doneMB / totalMB) : 0;
            p.Percent = singlePass ? (ratio * 100.0) : (st == CellState.WrittenWaiting ? ratio * 50.0 : 50.0 + ratio * 50.0);
            p.ProcessedBytes = doneMB * 1048576L;
            p.TargetBytes = totalMB * 1048576L;
            p.CurrentWriteMBs = wMBs;
            p.CurrentReadMBs = rMBs;
            p.VerifiedGoodBytes = goodMB * 1048576L;
            p.FirstBadOffsetBytes = firstBadMB >= 0 ? firstBadMB * 1048576L : -1;
            p.LogLine = log;
            p.SegmentIndex = Math.Min(239, Math.Max(0, (int)(ratio * 239)));
            p.SegmentState = st;
            cb(p);
        }

        // =========================================================================
        // MODE 3: Unbuffered Benchmark + Read-Only Existing File Corruption Scan
        // =========================================================================
        public static SpeedHealthSummary RunSpeedAndFileHealth(
            UsbDiskInfo disk,
            Action<string, double> onProgress,
            Func<bool> isCancelled)
        {
            SpeedHealthSummary res = new SpeedHealthSummary();
            res.Disk = disk;

            string safetyReason;
            if (!UsbDeviceEnumerator.VerifyDiskIsStillSafeUsb(disk, out safetyReason))
            {
                res.ErrorMessage = safetyReason;
                return res;
            }

            if (string.IsNullOrEmpty(disk.PrimaryDriveLetter) || disk.VolumeTotalBytes <= 0)
            {
                res.SpeedSkippedRaw = true;
                res.ErrorMessage = "该 U 盘目前为 RAW 未格式化状态，无法执行文件级测速与文件体检。请先使用「模式一：576 点物理抽检」。";
                return res;
            }

            string root = disk.PrimaryDriveLetter + @"\";
            const int MB = 1048576;

            // Part A: Check FOUND.000 fragments
            try
            {
                string[] dirs = Directory.GetDirectories(root, "FOUND.*", SearchOption.TopDirectoryOnly);
                foreach (string d in dirs) res.FoundDirectories.Add(Path.GetFileName(d));
            }
            catch { }

            // Part B: Unbuffered Speed Benchmark (Sequential + 4K Random)
            if (disk.VolumeFreeBytes >= 24L * MB && !isCancelled())
            {
                string benchFile = Path.Combine(root, "_USBVALID_BENCH_.tmp");
                try
                {
                    if (onProgress != null) onProgress("正在预热并测算绕过缓存顺序写入速度...", 10);

                    using (AlignedBuffer buf1M = new AlignedBuffer(MB))
                    {
                        byte[] rand1M = new byte[MB];
                        BlockCodec.FillBlock(rand1M, MB, (ulong)DateTime.UtcNow.Ticks, 777, 0, 0);
                        buf1M.CopyFrom(rand1M, 0, MB);

                        // Adaptive size: measure 4 MB first; if slow (< 8 MB/s) test 16 MB total, else 64 MB!
                        int seqMB = 16;
                        using (SafeFileHandle h = NativeWin32.CreateFileW(
                            benchFile, NativeWin32.GENERIC_READ | NativeWin32.GENERIC_WRITE,
                            0, IntPtr.Zero, NativeWin32.CREATE_ALWAYS,
                            NativeWin32.FILE_FLAG_NO_BUFFERING, IntPtr.Zero))
                        {
                            if (!h.IsInvalid)
                            {
                                Stopwatch sw = Stopwatch.StartNew();
                                int written = 0;
                                for (int i = 0; i < 4; i++)
                                {
                                    uint bw;
                                    if (!NativeWin32.WriteFile(h, buf1M.Pointer, (uint)MB, out bw, IntPtr.Zero)) break;
                                    written++;
                                }
                                NativeWin32.FlushFileBuffers(h);
                                double probeSpeed = sw.Elapsed.TotalSeconds > 0.001 ? (written / sw.Elapsed.TotalSeconds) : 0;
                                seqMB = (probeSpeed >= 12.0 && disk.VolumeFreeBytes >= 80L * MB) ? 64 : 16;

                                for (int i = written; i < seqMB && !isCancelled(); i++)
                                {
                                    uint bw;
                                    if (!NativeWin32.WriteFile(h, buf1M.Pointer, (uint)MB, out bw, IntPtr.Zero)) break;
                                    written++;
                                    if (onProgress != null)
                                        onProgress(string.Format("正在测算顺序写入 ({0}/{1} MB)...", written, seqMB), 10 + (double)written / seqMB * 25.0);
                                }
                                NativeWin32.FlushFileBuffers(h);
                                sw.Stop();
                                if (written > 0 && sw.Elapsed.TotalSeconds > 0.001)
                                    res.SeqWriteMBs = written / sw.Elapsed.TotalSeconds;
                            }
                        }

                        // Sequential Read (reopen with NO_BUFFERING so OS cache is 100% bypassed!)
                        if (!isCancelled() && File.Exists(benchFile))
                        {
                            if (onProgress != null) onProgress("正在测算绕过缓存顺序读取速度...", 38);
                            using (SafeFileHandle h = NativeWin32.CreateFileW(
                                benchFile, NativeWin32.GENERIC_READ,
                                NativeWin32.FILE_SHARE_READ, IntPtr.Zero, NativeWin32.OPEN_EXISTING,
                                NativeWin32.FILE_FLAG_NO_BUFFERING, IntPtr.Zero))
                            {
                                if (!h.IsInvalid)
                                {
                                    Stopwatch sw = Stopwatch.StartNew();
                                    int readMB = 0;
                                    for (int i = 0; i < seqMB && !isCancelled(); i++)
                                    {
                                        uint br;
                                        if (!NativeWin32.ReadFile(h, buf1M.Pointer, (uint)MB, out br, IntPtr.Zero) || br == 0) break;
                                        readMB++;
                                        if (onProgress != null)
                                            onProgress(string.Format("正在测算顺序读取 ({0}/{1} MB)...", readMB, seqMB), 38 + (double)readMB / seqMB * 18.0);
                                    }
                                    sw.Stop();
                                    if (readMB > 0 && sw.Elapsed.TotalSeconds > 0.001)
                                        res.SeqReadMBs = readMB / sw.Elapsed.TotalSeconds;
                                }
                            }
                        }

                        // 4K Random Write & Read (128 ops inside the already allocated seqMB bench file)
                        if (!isCancelled() && File.Exists(benchFile))
                        {
                            const int K4 = 4096;
                            const int ops = 128;
                            Random rng = new Random(2026);
                            long maxSlots = ((long)seqMB * MB) / K4;
                            using (AlignedBuffer buf4k = new AlignedBuffer(K4))
                            {
                                buf4k.CopyFrom(rand1M, 0, K4);

                                if (onProgress != null) onProgress("正在测算 4K 随机写入 IOPS...", 58);
                                using (SafeFileHandle h = NativeWin32.CreateFileW(
                                    benchFile, NativeWin32.GENERIC_READ | NativeWin32.GENERIC_WRITE,
                                    0, IntPtr.Zero, NativeWin32.OPEN_EXISTING,
                                    NativeWin32.FILE_FLAG_NO_BUFFERING, IntPtr.Zero))
                                {
                                    if (!h.IsInvalid)
                                    {
                                        Stopwatch sw = Stopwatch.StartNew();
                                        int done = 0;
                                        for (int i = 0; i < ops && !isCancelled(); i++)
                                        {
                                            long off = (long)rng.Next(0, (int)Math.Max(1, maxSlots - 1)) * K4;
                                            int err;
                                            if (SeekWriteExact(h, off, buf4k, K4, out err)) done++;
                                            else break;
                                        }
                                        NativeWin32.FlushFileBuffers(h);
                                        sw.Stop();
                                        if (done > 0 && sw.Elapsed.TotalSeconds > 0.001)
                                        {
                                            res.Rand4KWriteIops = done / sw.Elapsed.TotalSeconds;
                                            res.Rand4KWriteMBs = (done * 4096.0 / MB) / sw.Elapsed.TotalSeconds;
                                        }
                                    }
                                }

                                if (onProgress != null && !isCancelled()) onProgress("正在测算 4K 随机读取 IOPS...", 68);
                                using (SafeFileHandle h = NativeWin32.CreateFileW(
                                    benchFile, NativeWin32.GENERIC_READ,
                                    NativeWin32.FILE_SHARE_READ, IntPtr.Zero, NativeWin32.OPEN_EXISTING,
                                    NativeWin32.FILE_FLAG_NO_BUFFERING, IntPtr.Zero))
                                {
                                    if (!h.IsInvalid)
                                    {
                                        Stopwatch sw = Stopwatch.StartNew();
                                        int done = 0;
                                        for (int i = 0; i < ops && !isCancelled(); i++)
                                        {
                                            long off = (long)rng.Next(0, (int)Math.Max(1, maxSlots - 1)) * K4;
                                            int err;
                                            if (SeekReadExact(h, off, buf4k, K4, out err)) done++;
                                            else break;
                                        }
                                        sw.Stop();
                                        if (done > 0 && sw.Elapsed.TotalSeconds > 0.001)
                                        {
                                            res.Rand4KReadIops = done / sw.Elapsed.TotalSeconds;
                                            res.Rand4KReadMBs = (done * 4096.0 / MB) / sw.Elapsed.TotalSeconds;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    res.ErrorMessage = "测速遇到错误：" + ex.Message;
                }
                finally
                {
                    try { if (File.Exists(benchFile)) File.Delete(benchFile); } catch { }
                }
            }

            // Speed grade classification
            if (res.SeqWriteMBs >= 120 && res.SeqReadMBs >= 200) res.SpeedGrade = "🚀 固态 U 盘 / 高速 USB 3.2 级";
            else if (res.SeqWriteMBs >= 35 && res.SeqReadMBs >= 80) res.SpeedGrade = "⚡ 主流 USB 3.0 良好水平";
            else if (res.SeqWriteMBs >= 12 && res.SeqReadMBs >= 30) res.SpeedGrade = "✅ 入门 USB 3.0 / 较快 USB 2.0";
            else if (res.SeqWriteMBs > 0) res.SpeedGrade = "🐢 慢速 USB 2.0 盘（不建议拷贝大量零散小文件）";
            else res.SpeedGrade = "未测出速度";

            // Part C: Read-Only Existing File Silent Zero-Corruption Spot Check
            if (!isCancelled())
            {
                if (onProgress != null) onProgress("正在只读抽检 U 盘内现有文件是否出现全零损坏...", 76);
                List<FileInfo> files = new List<FileInfo>();
                CollectSampleFiles(root, files, 200, isCancelled);

                byte[] sampleBuf = new byte[16384];
                for (int i = 0; i < files.Count && !isCancelled(); i++)
                {
                    FileInfo fi = files[i];
                    res.FilesScanned++;
                    try
                    {
                        bool suspect = CheckFileAllZeroOrFF(fi.FullName, fi.Length, sampleBuf);
                        if (suspect)
                        {
                            res.FilesSuspectZero++;
                            res.SuspectFileList.Add(string.Format("{0} ({1})",
                                fi.FullName.Substring(root.Length), NativeWin32.FormatBytes(fi.Length)));
                        }
                        else
                        {
                            res.FilesHealthy++;
                        }
                    }
                    catch { }

                    if (onProgress != null && ((i & 7) == 0 || i == files.Count - 1))
                    {
                        onProgress(string.Format("正在体检现有文件 ({0}/{1})...", i + 1, files.Count),
                            76.0 + (double)(i + 1) / Math.Max(1, files.Count) * 24.0);
                    }
                }
            }

            return res;
        }

        private static void CollectSampleFiles(string dir, List<FileInfo> output, int limit, Func<bool> isCancelled)
        {
            if (output.Count >= limit || isCancelled()) return;
            try
            {
                DirectoryInfo di = new DirectoryInfo(dir);
                FileInfo[] fis = di.GetFiles();
                foreach (FileInfo fi in fis)
                {
                    if (output.Count >= limit || isCancelled()) return;
                    if (fi.Length >= 4096 && !fi.Name.StartsWith("_USBVALID_"))
                        output.Add(fi);
                }
                DirectoryInfo[] subs = di.GetDirectories();
                foreach (DirectoryInfo sub in subs)
                {
                    if (output.Count >= limit || isCancelled()) return;
                    string n = sub.Name.ToUpperInvariant();
                    if (n == "SYSTEM VOLUME INFORMATION" || n == "$RECYCLE.BIN" || n.StartsWith("_USBVALID_"))
                        continue;
                    CollectSampleFiles(sub.FullName, output, limit, isCancelled);
                }
            }
            catch { }
        }

        private static bool CheckFileAllZeroOrFF(string path, long len, byte[] buf)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long[] checkOffsets = new long[] { 0, len / 2, Math.Max(0, len - buf.Length) };
                int samplesChecked = 0;
                int blankSamples = 0;

                foreach (long off in checkOffsets)
                {
                    fs.Seek(off, SeekOrigin.Begin);
                    int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, len - off));
                    if (n <= 0) continue;
                    samplesChecked++;

                    bool all0 = true, allFF = true;
                    for (int i = 0; i < n; i++)
                    {
                        if (buf[i] != 0x00) all0 = false;
                        if (buf[i] != 0xFF) allFF = false;
                        if (!all0 && !allFF) break;
                    }
                    if (all0 || allFF) blankSamples++;
                }
                return samplesChecked > 0 && blankSamples == samplesChecked;
            }
        }
    }
}
