using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace UsbValidatorCN
{
    public static class ReportExporter
    {
        public static string GetDefaultExportDir()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!string.IsNullOrEmpty(exeDir) && Directory.Exists(exeDir))
                return exeDir;
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }

        public static string SaveScreenshotEvidence(Form form)
        {
            string dir = GetDefaultExportDir();
            string path = Path.Combine(dir, string.Format("U盘验真截图_{0:yyyyMMdd_HHmmss}.png", DateTime.Now));
            using (Bitmap bmp = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                bmp.Save(path, ImageFormat.Png);
            }
            return path;
        }

        public static string SaveTextReport(UsbDiskInfo disk, Quick576Summary q576, DeepScanSummary deep, SpeedHealthSummary speed)
        {
            string dir = GetDefaultExportDir();
            string path = Path.Combine(dir, string.Format("U盘验真报告_{0:yyyyMMdd_HHmmss}.txt", DateTime.Now));
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("========================================================================");
            sb.AppendLine("                  中文 U 盘真伪检测器 v2.0 - 权威检测报告");
            sb.AppendLine("========================================================================");
            sb.AppendLine(string.Format("生成时间：{0:yyyy-MM-dd HH:mm:ss}", DateTime.Now));
            sb.AppendLine();

            if (disk != null)
            {
                sb.AppendLine("【一、U 盘硬件与主控识别信息】");
                sb.AppendLine(string.Format("  物理磁盘编号  ：PhysicalDrive{0}", disk.DiskNumber));
                sb.AppendLine(string.Format("  盘符与卷标    ：{0} {1}", string.IsNullOrEmpty(disk.PrimaryDriveLetter) ? "(无盘符)" : disk.PrimaryDriveLetter, disk.VolumeLabel));
                sb.AppendLine(string.Format("  文件系统/分区 ：{0} / {1}", disk.FileSystem, disk.PartitionStyle));
                sb.AppendLine(string.Format("  设备型号      ：{0} (SCSI: {1} / {2} / REV {3})", disk.FriendlyName, disk.ScsiVendor, disk.ScsiProduct, disk.ScsiRevision));
                sb.AppendLine(string.Format("  硬件序列号    ：{0}", string.IsNullOrEmpty(disk.SerialNumber) ? "无" : disk.SerialNumber));
                sb.AppendLine(string.Format("  USB VID / PID ：VID_{0} & PID_{1}", string.IsNullOrEmpty(disk.Vid) ? "????" : disk.Vid, string.IsNullOrEmpty(disk.Pid) ? "????" : disk.Pid));
                sb.AppendLine(string.Format("  主控厂商推断  ：{0}", disk.Controller.VendorName));
                sb.AppendLine(string.Format("  主控型号推断  ：{0}", disk.Controller.ControllerModel));
                sb.AppendLine(string.Format("  USB 协商接口  ：{0}", disk.UsbSpeedText));
                sb.AppendLine(string.Format("  标称容量(自称)：{0} ({1} / {2:N0} 字节)",
                    NativeWin32.FormatDecimalGB(disk.SizeBytes), NativeWin32.FormatBytes(disk.SizeBytes), disk.SizeBytes));
                sb.AppendLine(string.Format("  主控风险提示  ：{0}", disk.Controller.RiskNote));
                sb.AppendLine();
            }

            if (q576 != null && q576.Verdict != OverallVerdict.Idle)
            {
                sb.AppendLine("【二、模式一：576 点绕过缓存物理抽检结果（ValiDrive 同款原理）】");
                sb.AppendLine(string.Format("  最终结论      ：{0}", q576.Headline));
                sb.AppendLine(string.Format("  详细说明      ：{0}", q576.Subtext));
                sb.AppendLine(string.Format("  标称容量      ：{0} ({1})", NativeWin32.FormatDecimalGB(q576.DeclaredBytes), NativeWin32.FormatBytes(q576.DeclaredBytes)));
                sb.AppendLine(string.Format("  实测真实容量  ：{0} ({1:F0} MB){2}",
                    NativeWin32.FormatBytes(q576.EstimatedRealBytes),
                    q576.EstimatedRealBytes / 1048576.0,
                    q576.BoundaryRefined ? " [已二分精测边界]" : ""));
                sb.AppendLine(string.Format("  576 点统计    ：极速通过 {0} | 正常通过 {1} | 慢速通过 {2} | 回绕假容量 {3} | 全零黑洞 {4} | 损坏/报错 {5}",
                    q576.PassFastCount, q576.PassNormalCount, q576.PassSlowCount,
                    q576.FailWrappedCount, q576.FailZeroCount, q576.FailCorruptCount + q576.FailIoCount));
                sb.AppendLine(string.Format("  读写测速参考  ：顺序读 {0:F1} MB/s | 顺序写 {1:F1} MB/s | 平均延迟 写 {2:F1} ms / 读 {3:F1} ms",
                    q576.SeqReadMBs, q576.SeqWriteMBs, q576.AvgWriteMs, q576.AvgReadMs));
                sb.AppendLine(string.Format("  检测耗时      ：{0:F1} 秒（原扇区无损还原：{1}）", q576.ElapsedSeconds, q576.RestoredCleanly ? "成功" : "部分跳过"));
                sb.AppendLine(string.Format("  处置建议      ：{0}", q576.Advice));

                // List first 20 failed sample offsets for merchant dispute evidence!
                int listed = 0;
                for (int i = 0; i < q576.Points.Length && listed < 20; i++)
                {
                    ProbePointResult pt = q576.Points[i];
                    if (pt.State == CellState.FailWrapped || pt.State == CellState.FailAllZero ||
                        pt.State == CellState.FailCorrupt || pt.State == CellState.FailIoError)
                    {
                        if (listed == 0) sb.AppendLine("  异常抽检点示例（前 20 处）：");
                        sb.AppendLine(string.Format("    #{0:D3} | 偏移 {1,10} (LBA {2,11}) | {3}",
                            pt.Index + 1, NativeWin32.FormatBytes(pt.OffsetBytes), pt.Lba, pt.Detail));
                        listed++;
                    }
                }
                sb.AppendLine();
            }

            if (deep != null && deep.Verdict != OverallVerdict.Idle)
            {
                sb.AppendLine("【三、模式二：深度满盘逐字节校验结果（H2testw 同款原理）】");
                sb.AppendLine(string.Format("  最终结论      ：{0}", deep.Headline));
                sb.AppendLine(string.Format("  详细说明      ：{0}", deep.Subtext));
                sb.AppendLine(string.Format("  目标测试空间  ：{0}", NativeWin32.FormatBytes(deep.TargetBytes)));
                sb.AppendLine(string.Format("  核验健康容量  ：{0} ({1:F0} MB)", NativeWin32.FormatBytes(deep.VerifiedGoodBytes), deep.VerifiedGoodBytes / 1048576.0));
                if (deep.FirstBadBytes >= 0)
                    sb.AppendLine(string.Format("  首个损坏位置  ：{0} ({1:F0} MB) - {2}", NativeWin32.FormatBytes(deep.FirstBadBytes), deep.FirstBadBytes / 1048576.0, deep.FailureMode));
                sb.AppendLine(string.Format("  平均无缓存速度：写入 {0:F1} MB/s | 读取 {1:F1} MB/s", deep.AvgWriteMBs, deep.AvgReadMBs));
                sb.AppendLine(string.Format("  总耗时        ：{0:F1} 秒", deep.ElapsedSeconds));
                sb.AppendLine();
            }

            if (speed != null && (speed.SeqReadMBs > 0 || speed.FilesScanned > 0))
            {
                sb.AppendLine("【四、模式三：绕过缓存读写测速与现有文件体检】");
                sb.AppendLine(string.Format("  顺序写入/读取 ：{0:F1} MB/s  /  {1:F1} MB/s", speed.SeqWriteMBs, speed.SeqReadMBs));
                sb.AppendLine(string.Format("  4K 随机写/读  ：{0:F2} MB/s ({1:F0} IOPS)  /  {2:F2} MB/s ({3:F0} IOPS)",
                    speed.Rand4KWriteMBs, speed.Rand4KWriteIops, speed.Rand4KReadMBs, speed.Rand4KReadIops));
                sb.AppendLine(string.Format("  速度综合评级  ：{0}", speed.SpeedGrade));
                sb.AppendLine(string.Format("  现有文件抽检  ：共检 {0} 个 | 正常 {1} 个 | 疑似全零损坏 {2} 个",
                    speed.FilesScanned, speed.FilesHealthy, speed.FilesSuspectZero));
                if (speed.FoundDirectories.Count > 0)
                    sb.AppendLine("  发现坏表目录  ：" + string.Join(", ", speed.FoundDirectories.ToArray()));
                foreach (string f in speed.SuspectFileList)
                    sb.AppendLine("    [疑似损坏] " + f);
                sb.AppendLine();
            }

            sb.AppendLine("========================================================================");
            sb.AppendLine("说明：本报告采用 Win32 FILE_FLAG_NO_BUFFERING | FILE_FLAG_WRITE_THROUGH");
            sb.AppendLine("直接绕过 Windows 系统内存缓存读写实测，可作为网购扩容假盘退货维权参考依据。");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            return path;
        }
    }
}
