using System;
using System.Collections.Generic;

namespace UsbValidatorCN
{
    public sealed class ControllerMatch
    {
        public string VendorName;
        public string ControllerModel;
        public bool IsHighRiskFake;
        public bool IsKnownGenuineBrand;
        public string RiskNote;

        public ControllerMatch()
        {
            VendorName = "未知厂商";
            ControllerModel = "未识别主控";
            IsHighRiskFake = false;
            IsKnownGenuineBrand = false;
            RiskNote = "";
        }
    }

    public static class ControllerDatabase
    {
        private static readonly Dictionary<string, string> VidVendors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // 常见 U 盘主控芯片厂商
            { "048D", "芯邦/联阳公版 (Chipsbank / ITE)" },
            { "1E3D", "芯邦微电子 (Chipsbank)" },
            { "346D", "一芯微电子 (FirstChip)" },
            { "058F", "安国科技 (Alcor Micro)" },
            { "090C", "慧荣科技 (Silicon Motion / SMI)" },
            { "13FE", "群联电子 (Phison)" },
            { "1F75", "银灿科技 (Innostor)" },
            { "1516", "擎泰科技 (Skymedi)" },
            { "1221", "迈科微/中科微 (Micov / Ameco)" },
            { "14CD", "超顶/迈科微 (Super Top / Micov)" },
            { "1E91", "得一微电子 (Yeestor / SiliconGo)" },
            { "2001", "得一微/友讯 (Yeestor / D-Link)" },
            { "0C76", "鑫创科技 (Solid State System / 3S)" },
            { "090A", "联盛/群联兼容" },
            { "1B1C", "海盗船 (Corsair)" },
            { "154B", "必恩威 (PNY)" },
            { "0DD8", "朗科科技 (Netac)" },
            { "ABCD", "公版山寨测试 ID (高危扩容常见)" },
            { "AAAA", "公版白牌 ID (高危扩容常见)" },
            { "1234", "公版山寨 ID (高危扩容常见)" },
            { "0000", "异常空 VID (山寨或固件异常)" },
            { "FFFF", "异常测试 VID (山寨或固件异常)" },

            // 一线品牌原厂与存储大厂
            { "0781", "闪迪 (SanDisk / 西部数据)" },
            { "0951", "金士顿 (Kingston)" },
            { "0930", "铠侠 / 东芝 (Kioxia / Toshiba)" },
            { "04E8", "三星电子 (Samsung)" },
            { "05DC", "雷克沙 (Lexar)" },
            { "21C4", "雷克沙 / 江波龙 (Lexar / Longsys)" },
            { "8564", "创见资讯 (Transcend)" },
            { "125F", "威刚科技 (ADATA)" },
            { "03F0", "惠普 (HP)" },
            { "17EF", "联想 (Lenovo)" },
            { "054C", "索尼 (Sony)" },
            { "0471", "飞利浦 (Philips)" },
            { "0B05", "华硕 (ASUS)" },
            { "1058", "西部数据 (Western Digital)" },
            { "0BC2", "希捷 (Seagate)" },
            { "0480", "东芝存储 (Toshiba)" },
            { "2109", "威锋电子 (VIA Labs USB 桥接)" },
            { "0BDA", "瑞昱半导体 (Realtek SSD 桥接/读卡器)" },
            { "174C", "祥硕科技 (ASMedia SSD 桥接)" },
            { "152D", "智微科技 (JMicron SSD 桥接)" },
            { "0E8D", "联发科 (MediaTek)" },
            { "1F3A", "全志科技" },
            { "2717", "小米 (Xiaomi)" },
            { "12D1", "华为 (Huawei)" },
            { "30DE", "铠侠原厂 (Kioxia)" },
            { "23A9", "致态 / 长江存储 (ZHITAI / YMTC)" },
            { "32AC", "爱国者 (aigo)" },
            { "1D6B", "Linux Foundation" }
        };

        private static readonly Dictionary<string, string> VidPidControllers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // 高频扩容/公版主控方案
            { "048D:04D2", "芯邦/公版方案 (CBM2099/2199 或 ITE 兼容 · 扩容盘极高频)" },
            { "048D:1234", "芯邦/联阳公版扩容方案 (极高危扩容特征)" },
            { "048D:1167", "联阳 IT1167 系列主控" },
            { "048D:1168", "联阳 IT1168 系列主控" },
            { "048D:1176", "联阳 IT1176 系列主控" },
            { "1E3D:198A", "芯邦 CBM2099E / CBM2099S 主控" },
            { "1E3D:2092", "芯邦 CBM2092 主控" },
            { "1E3D:2093", "芯邦 CBM2093 主控" },
            { "1E3D:2095", "芯邦 CBM2095 主控" },
            { "1E3D:2096", "芯邦 CBM2096 主控" },
            { "1E3D:2098", "芯邦 CBM2098 / CBM2099 主控" },
            { "1E3D:2099", "芯邦 CBM2099 / CBM2199 主控" },
            { "1E3D:2199", "芯邦 CBM2199E / CBM2199S 主控" },

            // 一芯微 FirstChip
            { "346D:5678", "一芯微 FirstChip FC1178 / FC1179 (常见于入门 USB 2.0 盘)" },
            { "346D:5679", "一芯微 FirstChip FC1179 / FC1308" },
            { "346D:6688", "一芯微 FirstChip FC1308 / USB 3.0 方案" },

            // 安国 Alcor
            { "058F:6387", "安国 AU6989 / AU6998 系列主控" },
            { "058F:6366", "安国 AU6438 读卡器主控" },
            { "058F:1234", "安国量产/空板模式 (AU698x · 扩容高频)" },
            { "058F:9380", "安国 AU6980 系列主控" },

            // 慧荣 SMI
            { "090C:1000", "慧荣 SM3257 / SM3267 / SM3268 / SM3281 系列" },
            { "090C:2000", "慧荣 SM3280 / SM3281 / SM3282 USB 3.2 主控" },
            { "090C:3000", "慧荣量产/工程恢复模式 (SMI ROM)" },
            { "090C:3267", "慧荣 SM3267 系列主控" },
            { "090C:3281", "慧荣 SM3281 USB 3.2 主控" },

            // 群联 Phison
            { "13FE:4100", "群联 PS2251-67 / PS2251-68 主控" },
            { "13FE:5100", "群联 PS2251-03 / PS2251-07 主控" },
            { "13FE:5500", "群联 PS2251-07 (UP307) USB 3.0 主控" },
            { "13FE:6300", "群联 PS2251-09 USB 3.1 主控" },
            { "13FE:6500", "群联 PS2251-17 / PS2251-19 USB 3.2 主控" },
            { "13FE:1D00", "群联 PS2251 系列主控" },

            // 银灿 Innostor
            { "1F75:0903", "银灿 IS903 双通道高速主控" },
            { "1F75:0917", "银灿 IS917 USB 3.0 主控" },
            { "1F75:0918", "银灿 IS918 / IS918EN 主控" },
            { "1F75:0919", "银灿 IS919 高速 USB 3.2 主控" },

            // 迈科微 / 扩容高发
            { "1221:3234", "迈科微 MXT6208 / 公版方案 (扩容盘高频)" },
            { "ABCD:1234", "未知白牌公版主控 (扩容盘极高频)" },
            { "AAAA:8816", "白牌公版主控 (扩容盘高频)" },

            // 闪迪 / 金士顿 / 三星 / 固态桥接
            { "0781:5567", "闪迪原厂 Cruzer Blade / CZ50" },
            { "0781:5581", "闪迪原厂 Ultra / CZ48 USB 3.0" },
            { "0781:5583", "闪迪原厂 Ultra Fit / CZ430" },
            { "0781:5591", "闪迪原厂 Ultra Flair / CZ73" },
            { "0781:5595", "闪迪原厂 Ultra Luxe / CZ74" },
            { "0781:5588", "闪迪原厂 Extreme Pro / CZ880 固态级" },
            { "0951:1666", "金士顿 DataTraveler 100 G3 / Exodia" },
            { "0951:16A4", "金士顿 DataTraveler 50" },
            { "0951:172B", "金士顿 DataTraveler Exodia USB 3.2" },
            { "04E8:4001", "三星 BAR Plus / FIT Plus 原厂主控" },
            { "0BDA:9210", "瑞昱 RTL9210 NVMe/SATA 固态硬盘盒主控" },
            { "0BDA:9211", "瑞昱 RTL9210B 双协议固态硬盘盒主控" },
            { "152D:0583", "智微 JMS583 NVMe 固态硬盘盒主控" },
            { "152D:0562", "智微 JMS562 / JMS578 SATA 桥接主控" },
            { "174C:2362", "祥硕 ASM2362 NVMe 固态硬盘盒主控" },
            { "174C:2464", "祥硕 ASM2464PD USB4 固态硬盘盒主控" }
        };

        private static readonly HashSet<string> HighRiskVidPid = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "048D:04D2", "048D:1234", "1221:3234", "ABCD:1234", "AAAA:8816", "058F:1234", "1234:5678", "0000:0000", "FFFF:FFFF"
        };

        private static readonly HashSet<string> GenuineBrandVids = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "0781", "0951", "04E8", "0930", "30DE", "8564", "125F", "1058", "0BC2", "0480", "23A9", "05DC", "21C4"
        };

        public static ControllerMatch Analyze(string vid, string pid, string scsiVendor, string scsiProduct, string scsiRev, long declaredBytes, bool hasFoundDir)
        {
            ControllerMatch m = new ControllerMatch();
            string vidNorm = (vid ?? "").Trim().ToUpperInvariant();
            string pidNorm = (pid ?? "").Trim().ToUpperInvariant();
            string key = (vidNorm.Length > 0 && pidNorm.Length > 0) ? (vidNorm + ":" + pidNorm) : "";

            string vendor;
            if (vidNorm.Length > 0 && VidVendors.TryGetValue(vidNorm, out vendor))
                m.VendorName = vendor;
            else if (vidNorm.Length > 0)
                m.VendorName = string.Format("未收录厂商 (VID_{0})", vidNorm);

            string ctrl;
            if (key.Length > 0 && VidPidControllers.TryGetValue(key, out ctrl))
            {
                m.ControllerModel = ctrl;
            }
            else if (vidNorm.Length > 0)
            {
                m.ControllerModel = string.Format("{0} 通用方案 (PID_{1})", m.VendorName, pidNorm.Length > 0 ? pidNorm : "????");
            }
            else
            {
                m.ControllerModel = "未能读取 USB VID/PID（可能经桥接或虚拟控制器）";
            }

            if (vidNorm.Length > 0 && GenuineBrandVids.Contains(vidNorm))
            {
                m.IsKnownGenuineBrand = true;
            }

            List<string> risks = new List<string>();
            string combinedName = ((scsiVendor ?? "") + " " + (scsiProduct ?? "")).Trim();
            string upperName = combinedName.ToUpperInvariant();

            bool genericName =
                upperName.Contains("GENERAL UDISK") ||
                upperName.Contains("GENERIC FLASH") ||
                upperName.Contains("USB DISK 2.0") ||
                upperName.Contains("MASS STORAGE") ||
                upperName.Contains("UDISK") && upperName.Contains("GENERAL") ||
                upperName.Contains("VENDORCO") ||
                upperName.Contains("PRODUCTCODE") ||
                upperName.Contains("ALCOR") && upperName.Contains("FLASH");

            if (key.Length > 0 && HighRiskVidPid.Contains(key))
            {
                m.IsHighRiskFake = true;
                risks.Add(string.Format("VID/PID ({0}) 为市面扩容盘极高频公版主控", key));
            }

            if (genericName)
            {
                if (declaredBytes >= 60000000000L) // >= 60GB generic name
                {
                    m.IsHighRiskFake = true;
                    risks.Add(string.Format("无品牌通用设备名「{0}」却标称大容量 ({1})", combinedName, NativeWin32.FormatDecimalGB(declaredBytes)));
                }
                else
                {
                    risks.Add(string.Format("设备名为公版通用标识「{0}」（白牌/贴牌盘常见）", combinedName));
                }
            }

            if (declaredBytes >= 500000000000L && !m.IsKnownGenuineBrand && vidNorm != "0BDA" && vidNorm != "152D" && vidNorm != "174C")
            {
                m.IsHighRiskFake = true;
                risks.Add("非一线品牌/硬盘盒却标称 512GB+ 超大容量，强烈建议立即抽检");
            }

            if (hasFoundDir)
            {
                m.IsHighRiskFake = true;
                risks.Add("根目录发现 FOUND.000/001 文件系统损坏碎片（扩容盘越界写入或坏块常见症状）");
            }

            if (risks.Count > 0)
            {
                m.RiskNote = string.Join("；", risks.ToArray());
            }
            else if (m.IsKnownGenuineBrand)
            {
                m.RiskNote = "识别为常见品牌厂商 VID，仍建议执行 576 点抽检以排除高仿/换壳盘。";
            }
            else
            {
                m.RiskNote = "未见明显公版扩容指纹，请通过 576 点抽检确认真实物理容量。";
            }

            return m;
        }
    }
}
