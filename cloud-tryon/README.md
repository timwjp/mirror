# MirrorX 双模式试衣（第一阶段）

Unity 的即时 3D 模式继续使用原有 `PoloSkeletonDriver3D`。新增 `MirrorXTryOnModeController`，运行时自动挂载，按 F9 或屏幕按钮切换；云端模式会关闭 3D 衣服渲染并打开本地浏览器页面。浏览器使用 Xmax 官方 Web SDK 接入 X2.0。两模式目前是两个显示窗口，不是同一 Unity 画面内无缝切换。

## 运行

1. 在本目录运行 `npm install`，然后 `npm run dev`。需要 Node.js 18+。
2. Unity 播放 `MirrorXMain`，按 F9 打开 `http://localhost:4173`。
3. 在云端页面输入**短期临时密钥**和一张可公开访问的 HTTPS 服装参考图，点击开始。请勿输入长期 API 密钥。
4. 点击停止以调用 SDK `close()`，结束远端会话并释放浏览器摄像头。回 Unity 按 F9 恢复即时 3D 衣服。

## 当前边界与上线前工作

- 云端页面使用浏览器摄像头；它尚未共用 Unity/Orbbec 采集帧。若同一个设备无法被两个程序同时打开，请在切换前停止另一侧采集或使用独立摄像头。
- 服装参考图必须是 Xmax 服务可访问的 HTTPS 图片；本阶段未做本地 FBX 自动转参考图或图片上传。
- 正式产品须由服务端签发临时密钥，不能把长期密钥写入网页、Unity 或仓库。当前页面仅接受手工输入临时密钥，以便安全验证；尚未实现密钥服务。
- 该方案会产生云端会话费用。请核实 Xmax 服务条款、地区可用性、隐私告知与商业授权。
- 未经真实账户、相机和网络联调，不能承诺延迟、画质或稳定性。

Xmax 官方参考：https://github.com/XingMai/XmaxSDK-Web
