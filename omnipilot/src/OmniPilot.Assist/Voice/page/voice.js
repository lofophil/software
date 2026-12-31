// 只处理麦克风、播放和 WebRTC。连接信息由主程序转交，这里没有任何密钥，也不访问网络地址。
const send = m => window.chrome.webview.postMessage(m);
const player = document.getElementById('player');
let ctx, stream, gate, out, pc, events, meter, wanted = false, playing = false, allowed = true, linked = false;

const tell = m => gate && gate.port.postMessage(m);

// 交给本机识别的一句话：16 位、48 kHz、单声道
function base64(pcm) {
  const b = new Uint8Array(pcm.length * 2), v = new DataView(b.buffer);
  pcm.forEach((x, i) => v.setInt16(i * 2, Math.max(-1, Math.min(1, x)) * 32767, true));
  let s = '';
  for (let i = 0; i < b.length; i += 32768) s += String.fromCharCode(...b.subarray(i, i + 32768));
  return btoa(s);
}

async function mic(on) {
  wanted = on;
  if (!on) {
    hang();
    stream?.getTracks().forEach(t => { t.onended = null; t.stop(); });
    const old = ctx;
    ctx = stream = gate = out = undefined;
    if (old) await old.close();
    send({ type: 'mic', on: false });
    return;
  }
  if (stream) { send({ type: 'mic', on: true }); return; }
  try {
    const s = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true, channelCount: 1 } });
    if (!wanted) { s.getTracks().forEach(t => t.stop()); return; }
    stream = s;
    ctx = new AudioContext({ sampleRate: 48000 });
    await ctx.audioWorklet.addModule('worklet.js');
    gate = new AudioWorkletNode(ctx, 'gate', { numberOfInputs: 1, numberOfOutputs: 1, outputChannelCount: [1], channelCount: 1, channelCountMode: 'explicit' });
    gate.port.onmessage = e => {
      const m = e.data;
      if (m.type === 'take' || m.type === 'early') { send({ type: m.type, data: m.pcm ? base64(m.pcm) : '', same: !m.pcm }); return; }
      // 插话时先在本机停止播放，不等网络
      if (m.type === 'speech' && m.on && playing) { player.muted = true; send({ type: 'barge' }); }
      send(m);
    };
    out = ctx.createMediaStreamDestination();
    ctx.createMediaStreamSource(s).connect(gate).connect(out);
    await ctx.resume();
    s.getAudioTracks()[0].onended = () => { mic(false); send({ type: 'mic', on: false, error: 'NotFoundError' }); };
    send({ type: 'mic', on: true });
  } catch (e) {
    stream?.getTracks().forEach(t => t.stop());
    stream = undefined;
    send({ type: 'mic', on: false, error: e.name || 'Error' });
  }
}

async function connect(id) {
  drop(); // 保留已经收下的声音，连上后送出
  if (!out) { send({ type: 'link', id, on: false, error: 'no microphone' }); return; }
  try {
    const p = pc = new RTCPeerConnection();
    p.addTrack(out.stream.getAudioTracks()[0], out.stream);
    events = p.createDataChannel('oai-events');
    events.onmessage = e => { if (p === pc) send({ type: 'event', id, data: String(e.data) }); };
    p.ontrack = e => {
      const remote = e.streams[0] || new MediaStream([e.track]);
      player.srcObject = remote;
      player.muted = !allowed;
      player.play().catch(() => { });
      meter = new AudioWorkletNode(ctx, 'meter', { numberOfOutputs: 0 });
      meter.port.onmessage = m => { playing = m.data; send({ type: 'playing', on: playing }); };
      ctx.createMediaStreamSource(remote).connect(meter);
    };
    p.onconnectionstatechange = () => {
      if (p !== pc) return;
      if (p.connectionState === 'connected' && !linked) { linked = true; tell({ linked: true }); send({ type: 'link', id, on: true }); }
      if (p.connectionState === 'failed') { hang(); send({ type: 'link', id, on: false, error: 'connection failed' }); }
    };
    await p.setLocalDescription(await p.createOffer());
    // 等本机地址收集完，最多 1.5 秒
    if (p.iceGatheringState !== 'complete') await new Promise(done => {
      p.addEventListener('icegatheringstatechange', () => { if (p.iceGatheringState === 'complete') done(); });
      setTimeout(done, 1500);
    });
    if (p === pc) send({ type: 'offer', id, data: p.localDescription.sdp });
  } catch (e) { send({ type: 'link', id, on: false, error: e.message }); }
}

// 关闭连接后立即安静
function hang() {
  tell({ open: false, linked: false, drop: true });
  drop();
}

function drop() {
  linked = false;
  meter?.disconnect();
  meter = undefined;
  if (pc) { const p = pc; pc = undefined; p.close(); }
  events = undefined;
  player.srcObject = null;
  if (playing) { playing = false; send({ type: 'playing', on: false }); }
}

window.chrome.webview.addEventListener('message', async e => {
  const m = e.data;
  switch (m.type) {
    case 'mic': await mic(m.on); break;
    case 'capture': tell({ open: m.on, drop: !!m.drop }); break;
    case 'local': tell({ local: m.value }); break;
    case 'need': tell({ need: m.value }); break;
    case 'cut': case 'keep': case 'replay': tell({ [m.type]: true }); break;
    case 'connect': await connect(m.id); break;
    case 'answer':
      try { await pc?.setRemoteDescription({ type: 'answer', sdp: m.data }); }
      catch (x) { hang(); send({ type: 'link', id: m.id, on: false, error: x.message }); }
      break;
    case 'hang': hang(); break;
    case 'play': allowed = m.on; player.muted = !m.on; break;
    case 'event': if (events?.readyState === 'open') events.send(m.data); break;
  }
});
send({ type: 'ready' });
