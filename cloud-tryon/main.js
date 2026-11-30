import {
  CameraPosition, RealtimeConfiguration, RealtimeContext, RealtimeModel,
  RealtimeVideoFormat, VideoContentMode, XmaxClient, XmaxConfiguration,
  XmaxRealtimeVideoView,
} from '@xmaxai/web-sdk';

const keyInput = document.getElementById('key');
const referenceInput = document.getElementById('reference');
const startButton = document.getElementById('start');
const stopButton = document.getElementById('stop');
const status = document.getElementById('status');
const videoContainer = document.getElementById('video-container');
let realtime = null;
let starting = false;

function setStatus(value) { status.textContent = value; }

async function stop() {
  const active = realtime;
  realtime = null;
  if (active) {
    try { await active.close(); } catch (error) { console.warn('Xmax cleanup:', error); }
  }
  videoContainer.replaceChildren();
  stopButton.disabled = true;
  startButton.disabled = false;
  setStatus('云端会话已停止。');
}

startButton.addEventListener('click', async () => {
  if (starting || realtime) return;
  const temporaryKey = keyInput.value.trim();
  const reference = referenceInput.value.trim();
  if (!temporaryKey) { setStatus('请填写短期临时密钥。'); return; }
  try {
    const url = new URL(reference);
    if (url.protocol !== 'https:') throw new Error('服装图片必须使用 HTTPS。');
  } catch (error) { setStatus('请填写可公开访问的 HTTPS 服装图片地址。'); return; }
  starting = true;
  startButton.disabled = true;
  setStatus('正在连接摄像头与云端…');
  try {
    const client = new XmaxClient(new XmaxConfiguration({ apiKey: temporaryKey }));
    // A short-lived key is kept only in browser memory, never persisted or logged.
    keyInput.value = '';
    realtime = client.createRealtimeManager(
      new RealtimeConfiguration({ model: RealtimeModel.x2_0 })
    );
    await realtime.setStateListener(state => {
      if (state.reason?.kind === 'failure')
        setStatus(`云端连接失败：${state.reason.error?.message || '未知原因'}`);
    });
    const localStream = await realtime.createLocalCameraStream({
      videoFormat: new RealtimeVideoFormat({ width: 1280, height: 720, fps: 30 }),
      position: CameraPosition.front,
      useMicrophone: false,
      enableFrameValidation: true,
    });
    const videoView = new XmaxRealtimeVideoView({
      localTrack: localStream.videoTrack,
      videoContentMode: VideoContentMode.fit,
    });
    videoView.element.style.width = '100%';
    videoView.element.style.height = '100%';
    videoView.attach(videoContainer);
    stopButton.disabled = false;
    const remoteStream = await realtime.startGeneration({
      localStream,
      context: new RealtimeContext({
        prompt: '视频中人物衣服替换成参考图中衣服，保持人物面部、体型和背景不变',
        referencePath: reference,
      }),
    });
    videoView.remoteTrack = remoteStream.videoTrack;
    setStatus('正在生成试衣视频。停止时请点击“停止云端会话”。');
  } catch (error) {
    const message = error?.message || String(error);
    await stop();
    setStatus(`启动失败：${message}`);
  } finally { starting = false; }
});

stopButton.addEventListener('click', stop);
window.addEventListener('pagehide', () => { if (realtime) void realtime.close(); });
