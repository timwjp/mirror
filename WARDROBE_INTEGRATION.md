# MirrorX AI 衣橱

已将 [tandpfun/wardrobe](https://github.com/tandpfun/wardrobe) 接入 MirrorX 的本地工作流，上游版本为 `f44006cce7e4779e595a35b25fbbc8dabc68d7e4`，MIT 许可保留在 `wardrobe/LICENSE`。

## 启动

首次分别在 `E:\mirrorX\wardrobe` 与 `E:\mirrorX\cloud-tryon` 执行 `npm install`。随后在 PowerShell 执行：

```powershell
& E:\mirrorX\start-mirrorx.ps1
```

衣橱地址为 http://localhost:4174，实时云端试衣为 http://localhost:4173。两个网页均有互相跳转入口。Unity 播放原场景，F9 保持原云端模式切换，F10 或“打开 AI 衣橱”按钮打开衣橱，不改变当前 3D 模式。启动脚本检测端口占用；日志位于各服务目录的 `mirrorx-server*.log`。停止服务时，先用 `Get-NetTCPConnection -LocalPort 4173,4174 -State Listen` 确认所属进程，再停止对应 Node 进程。

## 照片导入与预览

1. 将 `wardrobe/.env.example` 复制为 `wardrobe/.env`，在本机填写你自己的 API 配置；不要放到网页或 Unity 中。
2. 将人物 PNG 参考照片放到 `wardrobe/data/model-reference.png`。也可在 `.env` 中设置 `WARDROBE_MODEL_REFERENCE` 指向其他本地 PNG。
3. 重启衣橱服务，打开衣橱，拖入、粘贴或添加照片。
4. 按原应用流程审核裁剪、提取单品图和人物上身预览。模型请求会把选中的照片发送给配置的 AI 服务并可能产生费用。

服装、任务与生成图位于 `wardrobe/data/`，已被上游 Git 忽略。原应用的导入界面目前仍主要为英文。未配置密钥与人物参考图时，导入会提示缺少配置，不会伪造生成结果。

## 三种能力的衔接

- Unity：沿用已有骨骼与 3D 服装。衣橱生成的 PNG 不会自动转成 FBX，也不会自动绑定骨骼。
- AI 衣橱：照片识别、单品提取、分类管理与静态上身图。
- Xmax：实时视频试衣。衣橱本地图片不能直接给远端 Xmax 读取。需自行将选中的单品图上传到可信图片服务，再将公开 HTTPS 地址填到云端页面；本集成没有自动公开个人照片。

上游还提供 `.agents/skills/generate-outfits/SKILL.md`，用于在 Codex 中生成整套搭配与 lookbook；这不是网页里的自动搭配按钮。本次没有新增网页搭配生成接口，也没有执行该技能或调用付费图像生成。

## 部署范围

这是保留上游完整应用的双服务本地集成。衣橱监听回环地址，固定 4174 端口，避免与现有 4173 冲突。`npm run build` 仅构建前端；导入后端仍需要 Vite 服务插件，不能仅把 dist 上传到静态托管后使用导入功能。

上线前仍需实现用户认证、独立后端、存储与图片访问策略。当前未完成真实账号图像生成、摄像头联调或 Unity 编辑器编译验证。
