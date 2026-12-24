using System.Management;
using HyperFluent.Hardware;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 通过 LENOVO_GAMEZONE_DATA 控制混合显卡调度模式。
/// 本机必须先调用 IsSupportIGPUMode 预热，否则同一进程内的后续调用会返回“无效的对象”。
/// 可用档位为 0 混合模式、2 混合自动模式；档位 1 在本机写入后不会生效，因此不提供。
/// </summary>
public sealed class GpuMode21LD : IHardwarePlugin
{
    public string Name => "显卡工作模式";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Lenovo GameZone";
    public bool ShowInOverview => false;

    private const string WmiClass = "LENOVO_GAMEZONE_DATA";

    private static readonly HardwareOption[] Modes =
    [
        new(0, "混合模式"),
        new(2, "混合自动模式")
    ];

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        using var device = Open();
        var current = ReadMode(device);
        return current < 0 ? null : new HardwareState(current, Modes);
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch() || value is not (0 or 2))
            throw new InvalidOperationException("当前机型不支持所选显卡工作模式。");

        using var device = Open();
        var current = ReadMode(device);
        if (current < 0)
            throw new InvalidOperationException("本机未报告显卡工作模式能力。");
        if (current == value) return;

        Invoke(device, "SetIGPUModeStatus", ("mode", value));
        for (var attempt = 0; attempt < 10; attempt++)
        {
            Thread.Sleep(200);
            if (ReadMode(device) == value) return;
        }
        throw new InvalidOperationException("联想 GameZone 未确认显卡工作模式变更。");
    });

    private static int ReadMode(ManagementObject device)
    {
        if (Call(device, "IsSupportIGPUMode") <= 0) return -1;
        return Call(device, "GetIGPUModeStatus");
    }

    private static ManagementObject Open()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", $"SELECT * FROM {WmiClass}");
            foreach (ManagementObject instance in searcher.Get())
            {
                if (instance.Properties["Active"] is null || Convert.ToBoolean(instance["Active"]))
                    return instance;
                instance.Dispose();
            }
            throw new InvalidOperationException("未找到联想 GameZone WMI 实例。");
        }
        catch (ManagementException error)
        {
            throw new InvalidOperationException("无法访问联想 GameZone WMI。", error);
        }
    }

    private static int Call(ManagementObject device, string method, params (string Name, object Value)[] inputs)
    {
        using var output = Invoke(device, method, inputs);
        var value = output?["Data"];
        if (value is null) throw new InvalidDataException($"联想 GameZone 的 {method} 未返回数据。");
        return Convert.ToInt32(value);
    }

    private static ManagementBaseObject? Invoke(ManagementObject device, string method,
        params (string Name, object Value)[] inputs)
    {
        try
        {
            using var input = inputs.Length == 0 ? null : device.GetMethodParameters(method);
            foreach (var (name, value) in inputs)
                input![name] = value;
            return device.InvokeMethod(method, input, null);
        }
        catch (ManagementException error)
        {
            throw new InvalidOperationException($"联想 GameZone 的 {method} 调用失败。", error);
        }
    }
}
