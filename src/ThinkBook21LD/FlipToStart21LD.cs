using System.Management;
using HyperFluent.Hardware;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 通过联想 BIOS WMI 读写 FlipToStart（开盖开机）。
/// 读取 Lenovo_BiosSetting 的 CurrentSetting；写入 SetBiosSetting + SaveBiosSettings，
/// 保存失败时 DiscardBiosSettings，并在写入后读回校验。BIOS 设有管理员密码时拒绝写入。
/// </summary>
public sealed class FlipToStart21LD : IHardwarePlugin
{
    public string Name => "开盖开机";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Lenovo BIOS";
    public bool ShowInOverview => false;

    private const string Item = "FlipToStart";
    private static readonly HardwareOption[] Options = [new(0, "关闭"), new(1, "开启")];
    private static readonly object Gate = new();

    private static ManagementBaseObject? Call(string wmiClass, string method,
        params (string Name, object Value)[] inputs)
    {
        using var searcher = new ManagementObjectSearcher(@"root\wmi", $"SELECT * FROM {wmiClass}");
        using var instances = searcher.Get();
        foreach (ManagementObject instance in instances)
        {
            using (instance)
            {
                using var input = instance.GetMethodParameters(method);
                foreach (var (name, value) in inputs)
                    input[name] = value;
                return instance.InvokeMethod(method, input, null);
            }
        }
        throw new InvalidOperationException($"未找到联想 BIOS WMI 类 {wmiClass}。");
    }

    private static string? ReadValue()
    {
        var prefix = Item + ",";
        using var searcher = new ManagementObjectSearcher(@"root\wmi",
            "SELECT CurrentSetting FROM Lenovo_BiosSetting");
        using var instances = searcher.Get();
        foreach (ManagementObject instance in instances)
        {
            using (instance)
            {
                if (instance["CurrentSetting"] is not string line ||
                    !line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                var value = line[prefix.Length..];
                var semicolon = value.IndexOf(';');
                if (semicolon >= 0) value = value[..semicolon];
                return value.Trim();
            }
        }
        return null;
    }

    private static string[] Selections()
    {
        using var output = Call("Lenovo_GetBiosSelections", "GetBiosSelections", ("Item", Item));
        var text = output?["Selections"] as string ?? "";
        return text.Split(',').Select(part => part.Trim()).Where(part => part.Length > 0).ToArray();
    }

    private static bool SupervisorPasswordSet()
    {
        using var searcher = new ManagementObjectSearcher(@"root\wmi",
            "SELECT PasswordState FROM Lenovo_BiosPasswordSettings");
        using var instances = searcher.Get();
        foreach (ManagementObject instance in instances)
        {
            using (instance)
                return (Convert.ToUInt32(instance["PasswordState"]) & 2) != 0;
        }
        return false;
    }

    private static string? Result(ManagementBaseObject? output) =>
        output?["return"] as string ?? output?["Return"] as string;

    private static void Write(string target)
    {
        if (SupervisorPasswordSet())
            throw new InvalidOperationException("BIOS 设有管理员密码，无法从系统内修改开盖开机，请进入 BIOS 设置修改。");

        var selections = Selections();
        if (selections.Length > 0 &&
            !selections.Any(choice => string.Equals(choice, target, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                $"本机 BIOS 不支持开盖开机取值「{target}」（可选：{string.Join(" / ", selections)}）。");

        using var set = Call("Lenovo_SetBiosSetting", "SetBiosSetting", ("parameter", $"{Item},{target};"));
        var setResult = Result(set);
        if (!string.Equals(setResult, "Success", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"联想 BIOS 拒绝写入 {Item}（返回：{setResult ?? "空"}）。");

        using var save = Call("Lenovo_SaveBiosSettings", "SaveBiosSettings", ("parameter", ";"));
        var saveResult = Result(save);
        if (!string.Equals(saveResult, "Success", StringComparison.OrdinalIgnoreCase))
        {
            string undo;
            try
            {
                using var discard = Call("Lenovo_DiscardBiosSettings", "DiscardBiosSettings", ("parameter", ";"));
                undo = string.Equals(Result(discard), "Success", StringComparison.OrdinalIgnoreCase)
                    ? "已撤销本次修改"
                    : $"撤销失败：{Result(discard) ?? "空"}";
            }
            catch (Exception error)
            {
                undo = $"撤销失败：{error.Message}";
            }
            throw new InvalidOperationException(
                $"联想 BIOS 保存设置失败（返回：{saveResult ?? "空"}，{undo}）。");
        }

        var now = ReadValue();
        if (!string.Equals(now, target, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"写入后读回的是「{now ?? "空"}」，不是「{target}」。");
    }

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        lock (Gate)
        {
            try
            {
                var value = ReadValue();
                if (value is null) return null;
                return value.ToUpperInvariant() switch
                {
                    "ENABLE" => new HardwareState(1, Options),
                    "DISABLE" => new HardwareState(0, Options),
                    _ => throw new InvalidDataException($"联想 BIOS 返回了未知的开盖开机取值「{value}」。")
                };
            }
            catch (ManagementException error)
            {
                throw Translate(error);
            }
        }
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch() || value is not (0 or 1))
            throw new InvalidOperationException("当前机型不支持开盖开机。");

        lock (Gate)
        {
            try
            {
                if (ReadValue() is null)
                    throw new InvalidOperationException("本机 BIOS 未提供开盖开机设置。");
                var target = value == 1 ? "Enable" : "Disable";
                if (string.Equals(ReadValue(), target, StringComparison.OrdinalIgnoreCase)) return;
                Write(target);
            }
            catch (ManagementException error)
            {
                throw Translate(error);
            }
        }
    });

    private static Exception Translate(ManagementException error)
    {
        if (error.ErrorCode == ManagementStatus.AccessDenied ||
            error.HResult == unchecked((int)0x80041003))
            return new InvalidOperationException("联想 BIOS WMI 拒绝访问，请以管理员身份运行 HyperFluent 后重试。", error);
        if (error.ErrorCode is ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace or ManagementStatus.NotFound)
            return new InvalidOperationException("本机未提供联想 BIOS 设置接口（Lenovo_BiosSetting）。", error);
        return new InvalidOperationException($"联想 BIOS WMI 调用失败（{error.ErrorCode}）：{error.Message}", error);
    }
}
