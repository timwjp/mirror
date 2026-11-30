# MirrorX 本地 AI 拍照换衣

Unity 取一帧原始彩色相机画面，用选中的服装参考图在本机生成单张试衣照。相机和 Unity 仍通过原有 Orbbec / Azure Kinect 采集程序连接。生成服务仅监听 127.0.0.1，照片和结果放在内存中。这个版本针对单人上半身、平铺参考图。

## 首次在 RTX 5080 主机安装

1. 安装 NVIDIA 驱动、64 位 Python 3.11（含 py 启动器）和 Microsoft Visual C++ x64 运行库。
2. 在 MirrorX 根目录打开 PowerShell，连接互联网执行以下命令。脚本会安装 PyTorch CUDA 12.8、准备固定版本的 FASHN 源码，并下载换装、姿态和人体分割权重。已有本地 AI 环境也需要重新执行一次安装脚本，更新 FASHN 适配和分割权重。日常使用无需 API Key。
3. 安装完成后，日常只运行启动脚本。模型加载完成后窗口显示 MirrorX local AI ready。关闭该窗口便可停止服务。

    .\setup-mirrorx-local-ai.ps1
    .\start-mirrorx-local-ai.ps1

已安装 Python 3.10 或 3.12 也可以运行 .\setup-mirrorx-local-ai.ps1 -PythonVersion 3.10 或 3.12。启动脚本默认 20 步，可运行 .\start-mirrorx-local-ai.ps1 -Steps 30 做质量对照。模型文件下载完成后，推理可断网运行。

## Unity 中操作

1. 通过现有 .\start-mirrorx-local.ps1 启动采集，打开 MirrorXMain 场景并进入 Play Mode。
2. 在 3D 面板点击“本地 AI 换衣”，选择灰白短袖 Polo 或松绿圆领长袖。正面站立，让头部、双肩和腰部进入画面，点击“拍照并换衣”。生成后用“对比拍摄原图”查看效果，也可以再次拍摄。
3. 默认为单人、均匀光线和略微侧身以内。先检查袖口、印花、手臂和背景再进一步测试。服务尚未启动或断开时，Unity 会给出提示。

## 换成商品参考图

默认使用 Unity 衣橱已有的正面渲染。要评估细节，可在 `local-ai/garments` 放置 `polo.png` 和 `crewneck.png`，也支持同名 JPG。第一期使用短袖 Polo 和长袖圆领两套覆盖范围，替换参考图时沿用相应款式。用浅色干净背景拍摄整件衣服和袖口。生成颜色取自参考图，Unity 实时 3D 模式的颜色选项用于 3D 预览。

## 模型范围和验收

本地照片模式先分割原上衣，再用人体姿态估算新上衣的覆盖范围。模型的编辑区同时包含这两块。换短袖或短下摆时，原衣超出新衣的部分由模型补全为皮肤或背景。如果复查发现预计露出的区域仍大面积被衣服覆盖，Unity 会提示重拍。第一期需要重点验证原衣与裤子在腰部连成一片的情况，分割模型会把两者归入同一类，此时以髋部附近限制编辑范围。

在 RTX 5080 上，用固定种子和相同相机位置验证三组照片：

| 场景 | 服装组合 | 验收 |
| --- | --- | --- |
| 同尺寸 | 短袖换短袖 | 原领口、印花和袖边消失，新衣完整。 |
| 新衣偏大 | 短袖换长袖 | 新袖完整覆盖原来露出的手臂，手和背景保留。 |
| 新衣偏小 | 长袖或长下摆换短袖 | 原袖口、旧下摆和图案无残留，露出的手臂与腰侧连接自然。 |

每组至少拍一张正面和一张轻侧身，另加一张手挡在胸前。先用 20 步测预热后的单张耗时与峰值显存，再用 30 步作质量对照。单张 15 秒是项目目标。位于原衣下方的身体像素由 FASHN 估算，重点检查手臂、腰侧与背景的交界。

运行 `python -B -m unittest discover -s local-ai/tests` 可验证遮罩和接口逻辑。此检查使用合成图和模拟引擎，视觉质量需用上面的真实照片验证。

- 主模型与使用说明：https://huggingface.co/fashn-ai/fashn-vton-1.5
- 姿态权重与许可：https://huggingface.co/fashn-ai/DWPose
- 人体分割权重与许可：https://huggingface.co/litert-community/MediaPipe-ImageSegmenter-Selfie-Multiclass
- 上游源码：https://github.com/fashn-AI/fashn-vton-1.5/tree/7c0f10af3f91ad4048fe9729c470a13ef905d25a
