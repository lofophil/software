// 在音频线程运行，页面不可见时也不会变慢。

const rms = f => { let s = 0; for (let i = 0; i < f.length; i++) s += f[i] * f[i]; return Math.sqrt(s / f.length); };

// 判断有没有人说话，并决定哪些声音可以送出。没有打开时，声音只在这里保留 1.5 秒，不离开本机。
// local 不为 0 时由本机识别：一句话说完后整段交给主程序，不放进等待上传的队列。
class Gate extends AudioWorkletProcessor {
  constructor() {
    super();
    this.perSecond = sampleRate / 128;
    this.before = [];      // 开口前的 1.5 秒
    this.queue = [];       // 等待送出的声音
    this.open = false;     // 是否收下新的声音
    this.linked = false;   // 连接已经建立
    this.need = 5;         // 连续多少块有声音才算说话，每块约 21 毫秒
    this.noise = 0.004;
    this.local = 0;        // 1：停顿就算说完一句；2：按住说话，关闭时才算说完
    this.take = [];        // 正在说的这一句
    this.mark = 0;         // 这一句已经先交出了多少
    this.early = false;    // 先交出以后一直安静
    this.done = false;     // 先交出的已经执行，后面又没有新的声音
    this.last = [];        // 刚识别过的一句，只在本机保留，见 replay
    this.kept = [];        // 没有连接成功时留下的声音，见 keep
    this.loud = 0; this.quiet = 0; this.speaking = false;
    this.sum = 0; this.count = 0; this.blocks = 0; this.peak = 0;
    this.port.onmessage = e => {
      const m = e.data;
      if (m.need) this.need = m.need;
      if (m.keep) this.kept = this.queue.slice();
      if (m.local !== undefined) {
        this.local = m.local; this.reset(); this.queue = [];
        const kept = this.kept;
        this.kept = [];
        // 至少 0.1 秒有声音才算说过话。还在说的，接着收
        if (m.local && kept.filter(f => rms(f) > this.limit).length > 0.1 * this.perSecond) {
          this.take = kept;
          if (!this.speaking && m.local === 1) this.finish();
        }
      }
      if (m.cut && this.mark) { this.take = this.take.slice(this.mark); this.mark = 0; this.done = this.early; this.early = false; }
      if (m.replay) { this.queue = [...this.last, ...this.queue]; this.last = []; }
      if (m.open !== undefined) {
        if (m.open && !this.open && !this.local) { this.queue.push(...this.before); this.before = []; }
        this.open = m.open;
        if (m.drop) { this.queue = []; this.reset(); this.before = []; } // 三个数组不能共用，否则关闭后的声音也会送出
        if (!m.open) this.finish();
      }
      if (m.linked !== undefined) { this.linked = m.linked; if (!m.linked) { this.queue = []; } }
    };
  }

  get limit() { return Math.max(0.01, this.noise * 3.5); }

  reset() { this.take = []; this.mark = 0; this.early = this.done = false; }

  give(type) {
    const pcm = new Float32Array(this.take.length * 128);
    this.take.forEach((f, i) => pcm.set(f, i * 128));
    this.last = this.take.slice();
    this.port.postMessage({ type, pcm }, [pcm.buffer]);
  }

  finish() {
    // 先交出以后只有安静：不用再识别一次
    if (this.early || this.done) this.port.postMessage({ type: 'take' });
    else if (this.take.length) this.give('take');
    this.reset();
  }

  listen(level) {
    this.sum += level * level;
    if (++this.count < 8) return;
    const v = Math.sqrt(this.sum / 8);
    this.sum = 0; this.count = 0;
    const loud = v > this.limit;
    // 一直有的噪声会慢慢算作背景
    this.noise += (v - this.noise) * (loud ? 0.002 : 0.05);
    this.peak = Math.max(this.peak, v);
    if (++this.blocks % 5 === 0) { this.port.postMessage({ type: 'level', level: Math.min(1, this.peak * 6) }); this.peak = 0; }
    this.loud = loud ? this.loud + 1 : 0;
    this.quiet = loud ? 0 : this.quiet + 1;
    if (this.speaking && this.local === 1) {
      if (loud) {
        if (this.early) this.port.postMessage({ type: 'resume' });
        this.early = this.done = false;
      }
      else if (this.quiet === 10 && this.take.length && !this.done) { this.early = true; this.mark = this.take.length; this.give('early'); }
      else if (this.quiet === 15 && this.early) this.port.postMessage({ type: 'pause' });
    }
    if (!this.speaking && this.loud >= this.need) { this.speaking = true; this.port.postMessage({ type: 'speech', on: true }); }
    else if (this.speaking && this.quiet >= 24) { this.speaking = false; if (this.local === 1) this.finish(); this.port.postMessage({ type: 'speech', on: false }); }
  }

  process(inputs, outputs) {
    const input = inputs[0][0], out = outputs[0][0];
    if (input) {
      const f = input.slice();
      this.listen(rms(f));
      if (this.local && this.open && (this.speaking || this.local === 2)) {
        // 开口后约 0.2 秒才能确定有人说话，所以带上之前的 0.6 秒
        if (!this.take.length) { this.take = this.before.slice(-Math.round(0.6 * this.perSecond)); this.before = []; }
        this.take.push(f);
        if (this.take.length > 15 * this.perSecond) this.finish();
      }
      else if (this.open && !this.local) { this.queue.push(f); if (this.queue.length > 20 * this.perSecond) this.queue.shift(); }
      else { this.before.push(f); if (this.before.length > 1.5 * this.perSecond) this.before.shift(); }
    }
    if (this.linked && this.queue.length) {
      // 连接时积下的声音：跳过其中的安静部分，逐步赶上
      for (let i = 0; i < 3 && this.queue.length > 12 && rms(this.queue[0]) < this.limit; i++) this.queue.shift();
      out.set(this.queue.shift());
    }
    return true;
  }
}

// 对方的声音是否正在播放
class Meter extends AudioWorkletProcessor {
  constructor() { super(); this.on = false; this.quiet = 0; }
  process(inputs) {
    const f = inputs[0][0];
    const loud = f && rms(f) > 0.003;
    this.quiet = loud ? 0 : this.quiet + 1;
    if (loud && !this.on) { this.on = true; this.port.postMessage(true); }
    else if (this.on && this.quiet > 0.4 * sampleRate / 128) { this.on = false; this.port.postMessage(false); }
    return true;
  }
}

registerProcessor('gate', Gate);
registerProcessor('meter', Meter);
