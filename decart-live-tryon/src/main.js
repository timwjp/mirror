import { createDecartClient, models } from "@decartai/sdk";
import "./style.css";

const $ = (id) => document.getElementById(id);
const localVideo = $("localVideo");
const remoteVideo = $("remoteVideo");
const connectButton = $("connectButton");
const applyButton = $("applyButton");
const disconnectButton = $("disconnectButton");
const fileInput = $("garmentInput");
const promptInput = $("promptInput");
const statusMessage = $("statusMessage");
const connectionBadge = $("connectionBadge");
const model = models.realtime("lucy-vton-3.6");
const captureWidth = Number.isFinite(model.width) ? model.width : 1280;
const captureHeight = Number.isFinite(model.height) ? model.height : 720;
const captureFps = Number.isFinite(model.fps?.ideal) ? model.fps.ideal : 30;
const captureFpsMax = Number.isFinite(model.fps?.max) ? model.fps.max : captureFps;

let cameraStream = null;
let realtimeClient = null;
let garmentFile = null;
let previewUrl = null;
let remoteStreamReceived = false;
let connectStartedAt = 0;
let firstFrameTimer = null;

function setStatus(message, kind = "info") {
  statusMessage.textContent = message;
  statusMessage.dataset.kind = kind;
}

function setBadge(label, state) {
  connectionBadge.className = `badge ${state}`;
  connectionBadge.querySelector("span").textContent = label;
}

function setBusy(busy) {
  connectButton.disabled = busy || Boolean(realtimeClient);
  applyButton.disabled = busy || !realtimeClient || !garmentFile;
  disconnectButton.disabled = busy || !realtimeClient;
  fileInput.disabled = busy;
}

async function stopSession() {
  if (firstFrameTimer) clearTimeout(firstFrameTimer);
  firstFrameTimer = null;
  if (realtimeClient) {
    try { await realtimeClient.disconnect(); } catch (error) { console.warn("Disconnect warning:", error); }
    realtimeClient = null;
  }
  if (cameraStream) {
    cameraStream.getTracks().forEach((track) => track.stop());
    cameraStream = null;
  }
  localVideo.srcObject = null;
  remoteVideo.srcObject = null;
  $("localPlaceholder").hidden = false;
  $("remotePlaceholder").hidden = false;
  $("cameraState").textContent = "等待启动";
  $("outputState").textContent = "等待模型流";
  $("qualityLabel").textContent = "网络质量：—";
  setBadge("未连接", "idle");
  setBusy(false);
}

fileInput.addEventListener("change", () => {
  garmentFile = fileInput.files?.[0] ?? null;
  if (previewUrl) URL.revokeObjectURL(previewUrl);
  previewUrl = garmentFile ? URL.createObjectURL(garmentFile) : null;
  $("garmentPreview").src = previewUrl ?? "";
  $("garmentPreview").hidden = !previewUrl;
  $("uploadPrompt").hidden = Boolean(previewUrl);
  applyButton.disabled = !realtimeClient || !garmentFile;
});

$("connectButton").addEventListener("click", async () => {
  setBusy(true);
  remoteStreamReceived = false;
  connectStartedAt = performance.now();
  setBadge("连接中", "connecting");
  setStatus("正在请求本机服务端临时凭证…");
  try {
    const health = await fetch("/api/health");
    if (!health.ok) throw new Error("本机令牌服务不可用。请确认服务端已启动并配置 DECART_API_KEY。");
    const healthData = await health.json();
    if (!healthData.ready) throw new Error("尚未配置 Decart API Key。请将 .env.example 复制为 .env，填写密钥后重启服务。");

    cameraStream = await navigator.mediaDevices.getUserMedia({
      audio: false,
      video: {
        width: { ideal: captureWidth },
        height: { ideal: captureHeight },
        frameRate: { ideal: captureFps, max: captureFpsMax },
      },
    });
    localVideo.srcObject = cameraStream;
    $("localPlaceholder").hidden = true;
    $("cameraState").textContent = `${captureWidth}×${captureHeight} · ${captureFps} FPS 输入`;
    setStatus("摄像头已启动，正在建立 Decart WebRTC 会话…");

    const client = createDecartClient({
      apiKeyProvider: async () => {
        const response = await fetch("/api/realtime-token", { method: "POST" });
        const payload = await response.json().catch(() => ({}));
        if (!response.ok || !payload.apiKey) throw new Error(payload.error || "临时凭证获取失败");
        return payload.apiKey;
      },
    });

    realtimeClient = await client.realtime.connect(cameraStream, {
      model,
      mirror: "auto",
      onConnectionChange: (state) => {
        const labels = { connecting: "正在连接模型…", connected: "模型会话已连通，等待生成", generating: "模型正在生成视频", reconnecting: "连接中断，正在重连…", disconnected: "会话已断开" };
        if (!remoteStreamReceived) $("outputState").textContent = labels[state] || `会话状态：${state}`;
        if (state === "generating") setStatus("模型已进入生成状态，正在等待回传视频首帧…");
      },
      onQueuePosition: ({ position, queueSize }) => {
        const message = `模型排队中：第 ${position} 位 / 共 ${queueSize} 个会话`;
        $("outputState").textContent = message;
        setStatus(message);
      },
      onCapacityWait: ({ retryAfterMs }) => {
        const message = `模型繁忙，约 ${Math.ceil(retryAfterMs / 1000)} 秒后重试…`;
        $("outputState").textContent = message;
        setStatus(message);
      },
      onRemoteStream: (stream) => {
        remoteStreamReceived = true;
        if (firstFrameTimer) clearTimeout(firstFrameTimer);
        remoteVideo.srcObject = stream;
        $("remotePlaceholder").hidden = true;
        if (!stream.getVideoTracks().length) {
          $("outputState").textContent = "回传流没有视频轨道";
          setBadge("回传无视频轨", "error");
          setStatus("Decart 回传了媒体流，但其中没有视频轨道。请断开，不要继续空等。", "error");
          return;
        }
        $("outputState").textContent = "已收到回传轨道，等待首帧解码";
        setBadge("回传流已到", "live");
        remoteVideo.onloadeddata = () => {
          $("outputState").textContent = "首帧已解码，启动播放…";
          remoteVideo.play().catch((error) => {
            console.warn("Remote video autoplay was blocked:", error);
            setStatus("已收到视频，但浏览器阻止自动播放。请点击回传画面后再试。", "error");
          });
        };
        remoteVideo.onplaying = () => {
          const seconds = ((performance.now() - connectStartedAt) / 1000).toFixed(1);
          $("outputState").textContent = "AI 换装视频正在播放";
          setStatus(`换装视频已开始播放（连接后 ${seconds} 秒）。可开始轻缓动作测试。`, "success");
        };
        remoteVideo.onerror = () => setStatus(`收到回传轨道，但浏览器无法解码（媒体错误 ${remoteVideo.error?.code ?? "未知"}）。`, "error");
        remoteVideo.play().catch((error) => console.warn("Remote video play pending:", error));
      },
      onConnectionQuality: ({ quality, limitingFactor }) => {
        $("qualityLabel").textContent = `网络质量：${quality}${limitingFactor && limitingFactor !== "none" ? ` · 瓶颈：${limitingFactor}` : ""}`;
      },
    });
    setBadge("会话已建立", "live");
    if (!remoteStreamReceived) {
      $("outputState").textContent = "会话已建立，等待模型视频轨道";
      setStatus("会话已建立，但尚未收到模型视频轨道。提交服装条件后若仍无视频，请看诊断提示并断开。", "info");
      firstFrameTimer = setTimeout(() => {
        if (!remoteStreamReceived && realtimeClient) {
          $("outputState").textContent = "超时：没有收到模型视频轨道";
          setStatus("会话建立后仍未收到回传视频轨道；这不是单纯首帧慢。请断开以停止计费，再检查账号模型权限和网络。", "error");
        }
      }, 20000);
    }
    realtimeClient.on("connectionChange", (state) => {
      if (state === "generating" && !remoteStreamReceived) $("outputState").textContent = "生成已开始，等待视频轨道";
    });
    realtimeClient.on("generationTick", ({ seconds }) => {
      if (!remoteStreamReceived) $("outputState").textContent = `生成中 ${seconds}s · 等待视频轨道`;
    });
    realtimeClient.on("error", (error) => {
      const message = error?.message || String(error);
      console.error("Decart session error:", message, error?.code || "");
      setStatus(`Decart 会话错误：${message}${error?.code ? ` (${error.code})` : ""}`, "error");
    });
    realtimeClient.on("sessionEnded", ({ reason }) => {
      if (firstFrameTimer) clearTimeout(firstFrameTimer);
      firstFrameTimer = null;
      $("outputState").textContent = `服务端结束会话：${reason}`;
      setBadge("会话已结束", "error");
      setStatus(`Decart 服务端结束会话：${reason}。请不要反复重连；先确认账号权限、额度或内容策略。`, "error");
    });
    realtimeClient.on("stats", (stats) => {
      const video = stats.video;
      const outbound = stats.outboundVideo;
      const upFps = Number.isFinite(outbound?.framesPerSecond) ? outbound.framesPerSecond.toFixed(1) : "—";
      const upKbps = Number.isFinite(outbound?.bitrate) ? Math.round(outbound.bitrate / 1000) : 0;
      const loss = Number.isFinite(stats.remoteInbound?.fractionLost) ? ` · 上行丢包 ${(stats.remoteInbound.fractionLost * 100).toFixed(1)}%` : "";
      $("qualityLabel").textContent = `网络：${realtimeClient.getConnectionQuality()?.quality || "已连接"} · 摄像头上行 ${upFps} FPS / ${upKbps} kbps${loss}`;
      if (!video) {
        if (!remoteStreamReceived) $("outputState").textContent = `未收到回传视频轨道 · 摄像头上行 ${upFps} FPS`;
        return;
      }
      const fps = Number.isFinite(video.framesPerSecond) ? video.framesPerSecond.toFixed(1) : "—";
      const frames = Number.isFinite(video.framesReceived) ? video.framesReceived : 0;
      const delay = stats.glassToGlass?.medianMs;
      const delayLabel = Number.isFinite(delay) ? ` · 延迟 ${Math.round(delay)}ms` : "";
      $("outputState").textContent = remoteStreamReceived
        ? `回传 ${fps} FPS · 已收 ${frames} 帧${delayLabel}`
        : `已收 ${frames} 个回传帧${delayLabel}`;
    });
  } catch (error) {
    console.error(error);
    const message = error?.message || "启动失败";
    await stopSession();
    setBadge("连接失败", "error");
    setStatus(message, "error");
  } finally {
    setBusy(false);
  }
});

$("applyButton").addEventListener("click", async () => {
  if (!realtimeClient || !garmentFile) return;
  setBusy(true);
  setStatus("正在提交服装参考图和描述…");
  try {
    const prompt = promptInput.value.trim();
    await realtimeClient.set({ prompt, image: garmentFile });
    setStatus("服装条件已被服务端确认。正在等待生成状态与回传视频轨道；若 20 秒仍无轨道，页面会提示停止空等。", "success");
    if (firstFrameTimer) clearTimeout(firstFrameTimer);
    firstFrameTimer = setTimeout(() => {
      if (!remoteStreamReceived && realtimeClient) {
        $("outputState").textContent = "服装已提交，但回传轨道未到";
        setStatus("服装条件已确认，但 20 秒内没有收到回传视频轨道。请断开停止计费；这不是单纯页面加载问题。", "error");
      }
    }, 20000);
  } catch (error) {
    console.error(error);
    setStatus(error?.message || "服装提交失败", "error");
  } finally {
    setBusy(false);
  }
});

$("disconnectButton").addEventListener("click", async () => {
  setBusy(true);
  setStatus("正在断开会话并停止摄像头…");
  await stopSession();
  setStatus("已断开。摄像头已停止。", "info");
});

window.addEventListener("beforeunload", () => {
  realtimeClient?.disconnect();
  cameraStream?.getTracks().forEach((track) => track.stop());
  if (previewUrl) URL.revokeObjectURL(previewUrl);
});
