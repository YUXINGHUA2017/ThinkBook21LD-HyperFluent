using System.Management;
using HyperFluent.Hardware;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 通过联想 BIOS Assistant WMI 的 Index 1 读写 Fn/Ctrl 互换。
/// 能力位：GetCapabilityValue 的 bit3；GetValue/SetValue 返回值的 bit31 为成功位，bit0 为状态。
/// </summary>
public sealed class FnCtrlSwap21LD : IHardwarePlugin
{
    public string Name => "Fn/Ctrl 互换";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Lenovo BIOS Assistant";
    public bool ShowInOverview => false;

    private const uint Success = 0x80000000;
    private const uint CapabilityFnCtrl = 1u << 3;
    private const uint Index = 1;
    private static readonly object Gate = new();
    private static readonly HardwareOption[] Options = [new(0, "关闭"), new(1, "开启")];

    private static ManagementObject Open()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM LENOVO_BIOS_ASSISTANT");
            using var results = searcher.Get();
            foreach (ManagementObject instance in results)
                return instance;
            throw new InvalidOperationException("未找到联想 BIOS Assistant WMI 实例（LENOVO_BIOS_ASSISTANT）。");
        }
        catch (ManagementException error)
        {
            throw Translate(error);
        }
    }

    private static bool Supported(ManagementObject device)
    {
        using var output = device.InvokeMethod("GetCapabilityValue", null, null);
        var capability = Convert.ToUInt32(output?["Data"]);
        return (capability & Success) != 0 && (capability & CapabilityFnCtrl) != 0;
    }

    private static bool Read(ManagementObject device)
    {
        using var input = device.GetMethodParameters("GetValue");
        input["IndexData"] = Index;
        using var output = device.InvokeMethod("GetValue", input, null);
        var data = Convert.ToUInt32(output?["Data"]);
        if ((data & Success) == 0)
            throw new InvalidDataException("联想 BIOS 未返回有效的 Fn/Ctrl 互换状态。");
        return (data & 1) != 0;
    }

    private static HardwareState? ReadState()
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        lock (Gate)
        {
            using var device = Open();
            if (!Supported(device))
                throw new InvalidOperationException("本机 BIOS 未提供 Fn/Ctrl 互换能力。");
            return new HardwareState(Read(device) ? 1 : 0, Options);
        }
    }

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(ReadState);

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch() || value is not (0 or 1))
            throw new InvalidOperationException("当前机型不支持 Fn/Ctrl 互换。");

        lock (Gate)
        {
            using var device = Open();
            if (!Supported(device))
                throw new InvalidOperationException("本机 BIOS 未提供 Fn/Ctrl 互换能力。");
            if (Read(device) == (value == 1)) return;

            using var input = device.GetMethodParameters("SetValue");
            input["IndexData"] = Index;
            input["ValueData"] = value == 1 ? 1u : 0u;
            using var output = device.InvokeMethod("SetValue", input, null);
            var result = Convert.ToUInt32(output?["ReturnData"]);
            if ((result & Success) == 0)
                throw new InvalidOperationException("联想 BIOS 拒绝了 Fn/Ctrl 互换指令。");

            for (var attempt = 0; attempt < 10; attempt++)
            {
                Thread.Sleep(50);
                if (Read(device) == (value == 1)) return;
            }
            throw new InvalidOperationException("指令已发送，但联想 BIOS 回报的 Fn/Ctrl 互换状态未变化。");
        }
    });

    private static Exception Translate(ManagementException error)
    {
        if (error.ErrorCode == ManagementStatus.AccessDenied ||
            error.HResult == unchecked((int)0x80041003))
            return new InvalidOperationException("联想 BIOS WMI 拒绝访问，请以管理员身份运行 HyperFluent 后重试。", error);
        if (error.ErrorCode is ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace or ManagementStatus.NotFound)
            return new InvalidOperationException("本机未提供联想 BIOS Assistant WMI 接口（LENOVO_BIOS_ASSISTANT）。", error);
        return new InvalidOperationException($"联想 BIOS WMI 调用失败（{error.ErrorCode}）：{error.Message}", error);
    }
}
