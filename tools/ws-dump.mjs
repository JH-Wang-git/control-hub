// 看服务端到底推了什么消息
const ws = new WebSocket('ws://127.0.0.1:8090/ws?t=dev1');
const t0 = Date.now();
ws.onopen = () => console.log('OPEN');
ws.onmessage = (ev) => {
  const m = JSON.parse(ev.data);
  console.log(((Date.now() - t0) / 1000).toFixed(1) + 's', m.type, m.type === 'stats' ? JSON.stringify(m.stats).slice(0, 160) : '');
};
setTimeout(() => { ws.close(); process.exit(0); }, 3500);
