using HyperFluent.Hardware;

namespace HyperFluent.ThinkBook;

/// <summary>Windows 音频端点静音控制的公共实现。状态为所有活动端点均静音。</summary>
public abstract class AudioMute21LD : IHardwarePlugin
{
    public abstract string Name { get; }
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Windows 音频";
    public bool ShowInOverview => false;

    protected abstract int Flow { get; }
    protected abstract string EndpointName { get; }

    private static readonly HardwareOption[] Modes = [new(0, "未静音"), new(1, "已静音")];

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        var muted = AudioEndpoints.ReadMute(Flow);
        return muted is null ? null : new HardwareState(muted.Value ? 1 : 0, Modes);
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch() || value is not (0 or 1))
            throw new InvalidOperationException("当前机型不支持所选静音状态。");

        var current = AudioEndpoints.ReadMute(Flow);
        if (current is null) throw new InvalidOperationException($"未找到活动的{EndpointName}端点。");
        if (current.Value == (value == 1)) return;

        if (!AudioEndpoints.SetMute(Flow, value == 1))
            throw new InvalidOperationException($"未找到可写入的{EndpointName}端点。");

        for (var attempt = 0; attempt < 10; attempt++)
        {
            Thread.Sleep(100);
            if (AudioEndpoints.ReadMute(Flow) == (value == 1)) return;
        }
        throw new InvalidOperationException($"{EndpointName}静音状态未被系统确认。");
    });
}

public sealed class MicrophoneMute21LD : AudioMute21LD
{
    public override string Name => "麦克风静音";
    protected override int Flow => AudioEndpoints.Capture;
    protected override string EndpointName => "麦克风";
}

public sealed class SpeakerMute21LD : AudioMute21LD
{
    public override string Name => "扬声器静音";
    protected override int Flow => AudioEndpoints.Render;
    protected override string EndpointName => "扬声器";
}
