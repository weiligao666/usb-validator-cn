using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace UsbValidatorCN
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            int autoDisk = -1;
            int initialTab = 0;
            string snapshotPath = null;
            bool cliList = false;
            bool cliSelfTest = false;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (string.Equals(a, "--cli-list", StringComparison.OrdinalIgnoreCase))
                        cliList = true;
                    else if (string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase))
                        cliSelfTest = true;
                    else if (string.Equals(a, "--auto-disk", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        int parsed;
                        if (int.TryParse(args[i + 1], out parsed)) autoDisk = parsed;
                        i++;
                    }
                    else if (string.Equals(a, "--tab", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        int parsed;
                        if (int.TryParse(args[i + 1], out parsed)) initialTab = parsed;
                        i++;
                    }
                    else if (string.Equals(a, "--snapshot", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        snapshotPath = args[i + 1];
                        i++;
                    }
                }
            }

            if (cliList)
            {
                return RunCliList();
            }

            if (cliSelfTest)
            {
                return RunSelfTest();
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                MessageBox.Show("程序发生未处理异常：\r\n" + e.Exception.Message, "运行提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };

            Application.Run(new MainForm(autoDisk, snapshotPath, initialTab));
            return 0;
        }

        private static int RunCliList()
        {
            List<UsbDiskInfo> disks = UsbDeviceEnumerator.EnumerateUsbDisks();
            Console.WriteLine("IsAdmin=" + NativeWin32.IsAdministrator());
            Console.WriteLine("UsbDiskCount=" + disks.Count);
            foreach (UsbDiskInfo d in disks)
            {
                Console.WriteLine(string.Format("Disk#{0} | Letter={1} | FS={2} | Size={3} ({4}) | VID={5} PID={6} | Speed={7} | Model={8} | Controller={9} | HighRisk={10}",
                    d.DiskNumber, d.PrimaryDriveLetter, d.FileSystem,
                    NativeWin32.FormatDecimalGB(d.SizeBytes), NativeWin32.FormatBytes(d.SizeBytes),
                    d.Vid, d.Pid, d.UsbSpeedText, d.FriendlyName, d.Controller.ControllerModel, d.Controller.IsHighRiskFake));
            }
            return 0;
        }

        private static int RunSelfTest()
        {
            // Verify dyadic 576 offset generator & wrap-collision property across standard sizes!
            long[] testSizes = new long[]
            {
                8000000000L,      // 8 GB
                32000000000L,     // 32 GB
                125829120000L,    // 128 GB (user's actual E: disk size!)
                512000000000L,    // 512 GB
                1000000000000L    // 1 TB
            };

            foreach (long sz in testSizes)
            {
                long[] offs = UnbufferedTester.Build576DyadicOffsets(sz, 512);
                if (offs.Length != 576)
                {
                    Console.WriteLine("FAIL: expected 576 offsets for size " + sz + ", got " + offs.Length);
                    return 2;
                }
                for (int i = 0; i < offs.Length; i++)
                {
                    if ((offs[i] % 4096L) != 0)
                    {
                        Console.WriteLine("FAIL: unaligned offset at " + i);
                        return 3;
                    }
                    if (i > 0 && offs[i] <= offs[i - 1])
                    {
                        Console.WriteLine("FAIL: non-monotonic offset at " + i);
                        return 4;
                    }
                }
            }

            // Verify 100% power-of-2 modulo wrap detection across 576 / 144 / 36 / 16 points!
            foreach (int ptCount in new int[] { 576, 144, 36, 16 })
            {
                long[] offs128 = UnbufferedTester.BuildDyadicOffsets(125829120000L, 512, ptCount);
                if (offs128.Length != ptCount) return 2;
                long[] realCaps = ptCount <= 16
                    ? new long[] { 8L << 30, 16L << 30, 32L << 30, 64L << 30 }
                    : new long[] { 4L << 30, 8L << 30, 16L << 30, 32L << 30, 64L << 30 };
                foreach (long realCap in realCaps)
                {
                    Dictionary<long, int> physMem = new Dictionary<long, int>();
                    for (int i = ptCount - 1; i >= 0; i--)
                    {
                        physMem[offs128[i] % realCap] = i;
                    }
                    int passed = 0, wrapped = 0, falsePassAboveReal = 0;
                    for (int i = 0; i < ptCount; i++)
                    {
                        if (physMem[offs128[i] % realCap] == i)
                        {
                            passed++;
                            if (offs128[i] >= realCap + 2097152L) falsePassAboveReal++;
                        }
                        else wrapped++;
                    }
                    Console.WriteLine(string.Format("SelfTest {0}pts 128GB->{1}GiB: Passed={2}, CaughtWrapped={3}, FalsePassAboveReal={4}",
                        ptCount, realCap >> 30, passed, wrapped, falsePassAboveReal));
                    if (falsePassAboveReal != 0)
                    {
                        Console.WriteLine("FAIL: fake point above real capacity survived!");
                        return 5;
                    }
                }
            }

            long[] offsCheck = UnbufferedTester.Build576DyadicOffsets(125829120000L, 512);
            // Verify BlockCodec exact match, all-zero, and wrap detection (4KB block)
            byte[] b1 = new byte[4096];
            byte[] b2 = new byte[4096];
            byte[] zeros = new byte[4096];
            ulong sid = 0x123456789ABCDEF0UL;
            BlockCodec.FillBlock(b1, 4096, sid, 5, 0, offsCheck[5]);
            BlockCodec.FillBlock(b2, 4096, sid, 37, 0, offsCheck[37]);

            int a1, a2; long a3; string det;
            CellState sOk = BlockCodec.VerifyBlock(b1, b1, 4096, sid, 5, 0, offsCheck[5], out a1, out a2, out a3, out det);
            CellState sZero = BlockCodec.VerifyBlock(zeros, b1, 4096, sid, 5, 0, offsCheck[5], out a1, out a2, out a3, out det);
            CellState sWrap = BlockCodec.VerifyBlock(b1, b2, 4096, sid, 37, 0, offsCheck[37], out a1, out a2, out a3, out det);
            if (sOk != CellState.PassNormal || sZero != CellState.FailAllZero || sWrap != CellState.FailWrapped || a1 != 5)
            {
                Console.WriteLine("FAIL: BlockCodec verification mismatch!");
                return 6;
            }

            // Verify AlignedBuffer allocation & copy
            using (AlignedBuffer ab = new AlignedBuffer(4096))
            {
                if (((long)ab.Pointer % 4096L) != 0)
                {
                    Console.WriteLine("FAIL: AlignedBuffer not 4KB page aligned!");
                    return 7;
                }
                ab.CopyFrom(b1, 0, 4096);
                byte[] rt = new byte[4096];
                ab.CopyTo(rt, 0, 4096);
                for (int i = 0; i < 4096; i++)
                {
                    if (rt[i] != b1[i]) return 8;
                }
            }

            Console.WriteLine("SELFTEST_ALL_PASSED=TRUE");
            return 0;
        }
    }
}
