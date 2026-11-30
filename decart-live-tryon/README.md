# MirrorX · Decart 实时试衣验证

这是独立的浏览器原型，不修改 Unity 工程。数据链路：本机摄像头 → Decart Lucy VTON WebRTC → 浏览器播放生成视频。

## 需要

- Windows + Node.js 18+（当前用 Node 22 开发）
- Decart 账号、API Key、实时模型权限和可用额度
- 浏览器摄像头权限；本地 `localhost` 可使用摄像头
- 网络需能连接 Decart 的实时服务。官方示例说明实时模型视频经 WebRTC 传输；具体网络可用性以你的连接实测为准。

## 启动

在此目录执行：

```powershell
npm install
Copy-Item .env.example .env
notepad .env
```

把 `DECART_API_KEY=replace_me` 改成你自己的密钥并保存，然后启动：

```powershell
npm run dev
```

打开终端显示的 Vite 地址（通常是 `http://127.0.0.1:5173`），允许摄像头权限。选择服装正面图、输入描述，然后点“应用服装”。完成后点“断开”。

**不要把永久 API Key 发给我、放在前端代码、提交到 Git 或截图里。** Key 只应放在本机被 `.gitignore` 忽略的 `.env`。原型后端会用它换取短期客户端令牌。

## 先测什么

1. 首次连接耗时、首次换装耗时。
2. 正面、侧身、转身、抬臂、手遮衣服时的连续性与遮挡。
3. 连续运行 5 分钟的卡顿、断线和摄像头占用情况。
4. 记录操作时间与画面变化；不要仅凭模型标注的 30 FPS 推断动作到显示延迟。

原型目前使用浏览器直接摄像头采集。验证完成后，才需要设计 Unity 摄像头/画面桥接；避免 Unity 与浏览器同时独占同一台 Kinect/Orbbec。
