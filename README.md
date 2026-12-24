# ThinkBook21LD HyperFluent Plugin

适用于联想 ThinkBook 14 G6+ IMH（机型代码 **21LD**）的 [HyperFluent](https://github.com/xiaobaiwud12/HyperFluent) 硬件插件。它把联想 ITS、EnergyDrv、BIOS Assistant、GameZone 以及 Windows 显示和音频接口里的可调项，统一成 HyperFluent 的硬件控制项。

功能取舍参考了 [LenovoLegionToolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit) 的实现思路，并在本机逐项验证；本机不支持的能力已主动移除，不做“能点但无效”的假开关。

## 兼容性

- 机型：ThinkBook 14 G6+ IMH，`SystemProductName = 21LD`
- 测试环境：BIOS `NJCN24WW`，HyperFluent `0.6.3`，Windows 11
- 只在上述机型实测，其他机型不保证可用，插件也会在机型不匹配时直接返回空状态

## 功能

| 控制项 | 后端 | 选项 |
| --- | --- | --- |
| 性能档位 | Lenovo ITS | 智能 / 节能 / 性能 / 极客 |
| 风扇控制 | Lenovo WMI + NVML | BIOS 自动 + 固定转速 |
| 电池充电模式 | EnergyDrv `0x831020F8` | 普通 / 养护 / 快充 |
| 键盘背光 | EnergyDrv `0x83102144` | 关闭 / 低 / 高 / 自动 |
| 屏幕刷新率 | Windows 显示 | 60 / 120 Hz |
| 屏幕分辨率 | Windows 显示 | 3072×1920、2560×1600、1920×1200、1680×1050、1440×900、1280×800 |
| Fn 功能锁定 | EnergyDrv `0x831020E8` | 关闭 / 开启 |
| Fn/Ctrl 互换 | BIOS Assistant | 关闭 / 开启 |
| 隔夜充电 | EnergyDrv `0x83102150` | 关闭 / 开启 |
| 保持 USB 供电 | EnergyDrv `0x831020E8` | 关闭 / 睡眠时供电 / 始终供电 |
| 显卡工作模式 | Lenovo GameZone | 混合模式 / 混合自动模式 |
| HDR 显示 | Windows DisplayConfig | 关闭 / 开启 |
| 触摸板 | Lenovo 热键 + 注册表 | 关闭 / 开启 |
| 麦克风静音 | CoreAudio | 未静音 / 已静音 |
| 扬声器静音 | CoreAudio | 未静音 / 已静音 |

补充说明：

- 显卡工作模式只提供 0 和 2。本机 BIOS 接受“仅核显”（1）的写入请求但读回仍为 2，因此没有暴露该选项。
- 分辨率列表按当前屏幕比例、色深和刷新率过滤；切换分辨率时会显式保持当前刷新率。
- 音频静音作用于当前所有活动端点（本机为 1 个扬声器端点、2 个麦克风端点）。
- Win 键锁定、GameZone 触摸板开关、快速启动、开盖即开机、超频 / GSync / 独显直连在本机不受支持，未实现。

## 安装

1. 退出 HyperFluent。
2. 在 `%LOCALAPPDATA%\HyperFluent\Plugins\` 下新建目录，例如 `ThinkBook21LD`。
3. 把发布包中的 `HyperFluent.ThinkBook21LD.dll`、`HyperFluent.ThinkBook21LD.deps.json`、`plugin.json` 复制进去。
4. 启动 HyperFluent，硬件控制页会出现上述项目。

插件清单 `id` 固定为 `thinkbook-21ld`，升级时覆盖同一目录即可。

## 构建

需要 .NET 10 SDK 和已安装的 HyperFluent。默认从 `C:\Program Files\HyperFluent\App` 引用 `HyperFluent.Hardware.dll` 与 `System.Management.dll`；安装位置不同时通过 `HyperFluentDir` 指定：

```powershell
dotnet build src\ThinkBook21LD\HyperFluent.ThinkBook21LD.csproj -c Release
# 或
dotnet build src\ThinkBook21LD\HyperFluent.ThinkBook21LD.csproj -c Release -p:HyperFluentDir="D:\Apps\HyperFluent\App"
```

打包时取 `bin\Release\net10.0-windows\` 下的 `HyperFluent.ThinkBook21LD.dll` 和 `.deps.json`，与 `plugin.json` 放在同一目录。

## 验证

`tests/FeatureTest` 会对 12 项可写控制执行“读取原值 → 设置目标 → 读回 → 恢复原值”，并统计失败项。硬件写入需要管理员权限：

```powershell
dotnet run --project tests\FeatureTest\FeatureTest.csproj
```

本机 0.6.0 的实测结果为 12/12 通过，失败项 0；GPU 模式、HDR、分辨率、触摸板和音频静音均完成双向切换并恢复。

## 免责声明

本项目是独立的个人项目，与联想、HyperFluent 官方均无隶属或背书关系。

插件会直接读写硬件和固件设置。不正确的设置可能影响散热、性能、稳定性、硬件寿命、保修或数据安全，全部后果由使用者自行承担。如果你不理解或不能接受这些风险，请不要安装或使用。

刷写或修改 BIOS、EC 相关设置前，请确认机型与 BIOS 版本匹配，并自行做好数据备份。

## 许可证

[Mozilla Public License 2.0](LICENSE)
