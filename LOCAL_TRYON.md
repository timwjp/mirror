# MirrorX 本地试衣

主场景用 Orbbec/K4A 采集彩色画面和骨骼，在 Unity 中叠加现有的 3D Polo。白色、藏蓝和深红共用这件 Polo 的模型和版型。可关闭虚拟服装，对照原始画面。

## 启动

1. 给兼容的深度相机接电并接到电脑的 USB 3 接口。关闭相机查看器和其他正在采集的程序。
2. 从 `E:\mirrorX` 执行以下命令。脚本在打开 Unity 前初始化相机和人体追踪器，并输出采集日志路径。

   ```powershell
   .\start-mirrorx-local.ps1 -OpenUnity
   ```

   Unity 已经打开本项目时，运行 `.\start-mirrorx-local.ps1` 启动采集。
3. 在 Unity 2022.3.62f2 打开 `Assets/Scenes/MirrorXMain.unity`，点击 Play。正面站在镜头前，等面板显示已检测到人体。
4. 点击“短袖 Polo”或“圆领长袖”的缩略图切换款式，再选颜色。长袖默认松绿色。用“显示虚拟服装”对照原始画面。
5. 完成后结束 Unity 的 Play Mode，再按启动脚本打印的 PID 停止本次采集服务。

## 常见问题

- 脚本报告无法打开 K4A 设备时，检查相机电源、USB 接口和设备是否被其他程序占用。普通内置摄像头不提供当前流程需要的深度骨骼输入。
- 脚本提示旧版或缺少采集程序时，用 Visual Studio 打开 `mirrorx_skeleton_service/mirrorx_skeleton_service/mirrorx_skeleton_service.vcxproj`，构建 Debug x64。工程使用 v145 工具集和本机的 Orbbec K4A Wrapper、Azure Kinect Body Tracking SDK。
- 如果 Unity 报许可证不可用，在 Unity Hub 登录并激活本机编辑器许可证。
- 当前原生服务未发送对齐深度帧，本地遮挡使用骨骼前景遮挡。真人验收时重点看抬手遮挡、肩线和袖口。

## 真人验收

依次确认正面出现 Polo、点击卡片时只显示所选服装、切回后颜色选择保留、关闭虚拟服装可查看原画、离开画面后服装消失、重新入镜后恢复。两件衣服分别检查正面、侧身与抬手，留意长袖的肩部、袖口和遮挡。
