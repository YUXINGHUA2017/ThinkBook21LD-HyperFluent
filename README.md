# ThinkBook21LD HyperFluent Plugin

适用于联想 ThinkBook 14 G6+ IMH（机型代码 **21LD**）的 [HyperFluent](https://github.com/xiaobaiwud12/HyperFluent) 硬件插件。它把联想 ITS、EnergyDrv、BIOS Assistant、GameZone 以及 Windows 显示和音频接口里的可调项，统一成 HyperFluent 的硬件控制项。

功能取舍参考了 [LenovoLegionToolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit) 与 [TBmini](https://github.com/FrostFlops/TBmini) 的接口说明，并在本机逐项验证；本机不支持的能力已主动移除，不做“能点但无效”的假开关。

## 兼容性

- 机型：ThinkBook 14 G6+ IMH，`SystemProductName = 21LD`
- 测试环境：BIOS `NJCN24WW`，HyperFluent `0.6.3`，Windows 11 26H2（26300）
- 只在上述机型实测，其他机型不保证可用，插件也会在机型不匹配时直接返回空状态

## 功能

| 控制项 | 后端 | 选项 |
| --- | --- | --- |
| 性能档位 | Lenovo ITS | 智能 / 节能 / 性能 / 极客（原装大功率适配器） |
| 电池充电模式 | EnergyDrv `0x831020F8` | 普通 / 养护 / 快充 |
| 键盘背光 | EnergyDrv `0x83102144` | 关闭 / 低 / 高 / 自动 |
| 屏幕刷新率 | Windows 显示 | 60 / 120 Hz / 动态 |
| Fn 功能锁定 | EnergyDrv `0x831020E8` | 关闭 / 开启 |
| Fn/Ctrl 互换 | BIOS Assistant | 关闭 / 开启 |
| 开盖开机 | Lenovo BIOS WMI | 关闭 / 开启 |
| 隔夜充电 | EnergyDrv `0x83102150` | 关闭 / 开启 |
| 保持 USB 供电 | EnergyDrv `0x831020E8` | 关闭 / 睡眠时供电 / 始终供电 |
| 显卡工作模式 | Lenovo GameZone | 混合模式 / 混合自动模式 |
| HDR 显示 | Windows DisplayConfig | 关闭 / 开启 |
| 触摸板 | Lenovo 热键 + 注册表 | 关闭 / 开启 |
| 麦克风静音 | CoreAudio | 未静音 / 已静音 |
| 扬声器静音 | CoreAudio | 未静音 / 已静音 |

补充说明：

- 极客档位只在接原装大功率适配器时出现。EC 报告为 USB-C PD 或功率不足的充电器时，插件不会提供该档位；EnergyDrv 暂时读不到适配器类型时按“接电源即可用”处理。
- 动态刷新率是 Windows 11 的 `DISPLAYCONFIG_PATH_BOOST_REFRESH_RATE`：桌面按 60 Hz 基准运行，滚动和动画时由面板升到 120 Hz。设置会交给 Windows 保存；选择固定刷新率会先退出动态模式再切换。
- 开盖开机通过 `Lenovo_SetBiosSetting` + `Lenovo_SaveBiosSettings` 写入 BIOS，保存失败会尝试撤销并读回校验；BIOS 设有管理员密码时拒绝从系统内修改。
- 显卡工作模式只提供 0 和 2。本机 BIOS 接受“仅核显”（1）的写入请求但读回仍为 2，因此没有暴露该选项。
- 0.8.0 已移除屏幕分辨率切换，与风扇转速控制一样只保留源码，不再在插件中暴露。
- 音频静音作用于当前所有活动端点（本机为 1 个扬声器端点、2 个麦克风端点）。
- 键盘背光的“30 秒自动关”“记住背光”（EnergyDrv `0x83102158` / `0x83102154`）在本机驱动上返回错误 2，属于固件不支持，未实现。
- 风扇转速与 CPU 温度可以通过 `LENOVO_OTHER_METHOD` 读取，但 21LD 的 EC 把写入值 0 解释为停转，不会交回自动控制；实测写 0 后 CPU 温度升到 100°C。为避免过热风险，0.8.0 已移除风扇转速控制，风扇仍由 BIOS/EC 自动管理。
- Win 键锁定、GameZone 触摸板开关、快速启动、超频 / GSync / 独显直连在本机不受支持，未实现。
- Modern Standby 唤醒后本机曾出现 `\\.\EnergyDrv` 无法解析、但 NT 路径 `\??\EnergyDrv` 仍可用的状态，插件会依次尝试两个设备名。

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

`tests/FeatureTest` 会对 14 项可写控制执行“读取原值 → 设置目标 → 读回 → 恢复原值”，并统计失败项。硬件写入需要管理员权限：

```powershell
dotnet run --project tests\FeatureTest\FeatureTest.csproj
```

本机 0.8.0 的实测结果为 14/14 通过，失败项 0；性能档位、电池充电模式、开盖开机、动态刷新率、GPU 模式、HDR、触摸板和音频静音均完成双向切换并恢复。

## 免责声明

本项目是独立的个人项目，与联想、HyperFluent 官方均无隶属或背书关系。

插件会直接读写硬件和固件设置。不正确的设置可能影响散热、性能、稳定性、硬件寿命、保修或数据安全，全部后果由使用者自行承担。如果你不理解或不能接受这些风险，请不要安装或使用。

刷写或修改 BIOS、EC 相关设置前，请确认机型与 BIOS 版本匹配，并自行做好数据备份。

## 许可证

[Mozilla Public License 2.0](LICENSE)
