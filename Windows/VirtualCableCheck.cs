using NAudio.CoreAudioApi;

namespace AudioRouter.Windows;

internal sealed record VirtualCableCheck(bool Ready, bool HasEndpoints, string Summary)
{
    internal static bool IsStandard(AudioDeviceInfo device, bool input) => device.IsInput == input &&
        device.Name.Contains(input ? "CABLE Output" : "CABLE Input", StringComparison.OrdinalIgnoreCase) &&
        device.Name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase) && !device.IsMultichannelCable;

    internal static VirtualCableCheck Analyze(IEnumerable<AudioDeviceInfo> devices)
    {
        var all = devices.ToList();
        var render = all.FirstOrDefault(d => IsStandard(d, false) && d.State == DeviceState.Active);
        var capture = all.FirstOrDefault(d => IsStandard(d, true) && d.State == DeviceState.Active);
        if (render != null && capture != null)
            return new(true, true, "VB-CABLE 已就绪，无需重复下载或安装。\n播放端：" + render.Name + "\n录音端：" + capture.Name + "\n游戏麦克风选 CABLE Output，游戏扬声器选自己的耳机。");
        var found = all.Where(d => IsStandard(d, false) || IsStandard(d, true)).ToList();
        if (found.Count > 0)
            return new(false, true, "已发现 VB-CABLE，但播放与录音端口尚未全部可用，无需先重复下载。\n" +
                string.Join("\n", found.Select(d => d.Name + "：" + StateLabel(d.State))) +
                "\n请在系统声音设置中启用相关端口；刚安装驱动时可重启后再检查。");
        return new(false, false, "未发现标准 VB-CABLE 的播放和录音端口。若你已经安装，请先检查设备是否被禁用或安装后尚未重启。其他虚拟声卡不等同于快捷连接所需的标准 VB-CABLE。");
    }
    private static string StateLabel(DeviceState state) => state switch
    {
        DeviceState.Active => "可用", DeviceState.Disabled => "已禁用", DeviceState.Unplugged => "未连接",
        DeviceState.NotPresent => "当前不存在", _ => state.ToString()
    };
}
