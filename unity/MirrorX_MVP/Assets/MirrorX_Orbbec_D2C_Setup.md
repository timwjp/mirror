# MirrorX Orbbec D2C 接入说明

项目现在包含 Orbbec 官方 Unity Wrapper，并在 `ColorBackground` 上增加了
`MirrorXOrbbecD2CSource`。该组件将软件对齐后的 16 位深度纹理发布为
`_MirrorXSensorDepth`，现有服装、发型、包和领带的遮挡 Shader 可直接使用。

## 默认生产模式（当前启用）

- `TcpColorReceiver` 接收原有 C++ 服务的彩色画面。
- `SkeletonUdpReceiver` 接收人体骨骼。
- `MirrorXOrbbecD2CSource.directCaptureEnabled = false`。
- 骨骼前景遮挡作为深度不可用时的回退。

## Orbbec 直连 D2C 验证模式

Orbbec 相机不能被两个进程同时打开。测试直连前必须停止
`mirrorx_skeleton_service.exe`，然后：

1. 选择场景中的 `MirrorCanvas/ColorBackground`。
2. 在 `Mirror X Orbbec D2C Source` 上勾选 `Direct Capture Enabled`。
3. 保持 `Refuse When Skeleton Service Running` 勾选。
4. 进入 Play Mode，确认状态变为 `Running: Orbbec software D2C`。
5. 检查 `Received Frame Sets` 持续增长，并确认手臂经过衣服前方时逐像素遮挡。

建议先使用 1280×720 彩色、640×576 深度、30 fps 和软件 D2C。若设备不支持
该组合，先降到设备支持的彩色/深度配置，不要直接切换到高分辨率硬件 D2C。

直连验证模式目前不提供 Azure Kinect Body Tracking 骨骼，因此用于验证深度
质量和遮挡；正式试衣仍使用默认 TCP/UDP 模式，直到完成“单一 Orbbec 采集源 →
骨骼服务”的帧转发桥接。
