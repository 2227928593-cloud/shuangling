using System;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal partial class DesktopActions
{
    private const ushort VK_VOLUME_MUTE = 0xAD;
    private const ushort VK_VOLUME_DOWN = 0xAE;
    private const ushort VK_VOLUME_UP = 0xAF;
    private const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
    private const ushort VK_MEDIA_PREV_TRACK = 0xB1;
    private const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;

    protected virtual DesktopActionOutcome ExecuteMediaControl(string command, int steps)
    {
        string cmd = (command ?? "").Trim().ToLowerInvariant();
        int count = Math.Max(1, Math.Min(10, steps <= 0 ? 1 : steps));

        switch (cmd)
        {
            case "play_pause":
            case "pause":
            case "play":
                SendVirtualKeyTap(VK_MEDIA_PLAY_PAUSE);
                return new DesktopActionOutcome(true, "已发送媒体播放/暂停键。");
            case "next":
                SendVirtualKeyTap(VK_MEDIA_NEXT_TRACK);
                return new DesktopActionOutcome(true, "已切换下一首。");
            case "prev":
            case "previous":
                SendVirtualKeyTap(VK_MEDIA_PREV_TRACK);
                return new DesktopActionOutcome(true, "已切换上一首。");
            case "mute":
                SendVirtualKeyTap(VK_VOLUME_MUTE);
                return new DesktopActionOutcome(true, "已切换系统静音状态。");
            case "volume_up":
                for (int i = 0; i < count; i++)
                {
                    SendVirtualKeyTap(VK_VOLUME_UP);
                    if (i + 1 < count) Thread.Sleep(30);
                }
                return new DesktopActionOutcome(true, "已调高系统音量 " + count + " 格。");
            case "volume_down":
                for (int i = 0; i < count; i++)
                {
                    SendVirtualKeyTap(VK_VOLUME_DOWN);
                    if (i + 1 < count) Thread.Sleep(30);
                }
                return new DesktopActionOutcome(true, "已调低系统音量 " + count + " 格。");
            default:
                return new DesktopActionOutcome(false, "不支持的媒体指令：" + command + "（支持 play_pause/next/prev/mute/volume_up/volume_down）。");
        }
    }

    protected virtual DesktopActionOutcome ExecuteSystemStatus()
    {
        var sb = new StringBuilder();
        sb.Append("本地时间：").AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ddd", CultureInfo.InvariantCulture));

        string[] facts = null;
        var power = SystemInformation.PowerStatus;
        if (power != null)
        {
            string battery = power.BatteryChargeStatus == BatteryChargeStatus.NoSystemBattery
                ? "台式机/无电池"
                : Math.Round(power.BatteryLifePercent * 100) + "% (" + (power.PowerLineStatus == PowerLineStatus.Online ? "充电中" : "使用电池") + ")";
            if (battery.Contains("%")) facts = new[] { battery.Split(' ')[0] };
            sb.Append("电源状态：").AppendLine(battery);
        }

        var screens = Screen.AllScreens;
        sb.Append("显示器：").Append(screens.Length).Append(" 台");
        if (Screen.PrimaryScreen != null)
        {
            var b = Screen.PrimaryScreen.Bounds;
            sb.Append("（主屏 ").Append(b.Width).Append("x").Append(b.Height).Append("）");
        }
        sb.AppendLine();

        bool net = NetworkInterface.GetIsNetworkAvailable();
        sb.Append("网络接口：").Append(net ? "已连接" : "未连接");
        return new DesktopActionOutcome(true, sb.ToString(), facts: facts);
    }

    private static void SendVirtualKeyTap(ushort vk)
    {
        var inputs = new INPUT[2];
        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].u.ki.wVk = vk;
        inputs[0].u.ki.dwFlags = 0;
        inputs[1].type = INPUT_KEYBOARD;
        inputs[1].u.ki.wVk = vk;
        inputs[1].u.ki.dwFlags = KEYEVENTF_KEYUP;
        SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
    }
}
