// 用 WebSocket 验证「按住不放」：press down → 等 400ms → press up
const url = process.argv[2] || 'ws://127.0.0.1:8080/ws?t=p5n594';
const pageId = process.argv[3] || 'keytest';
const buttonId = process.argv[4] || 'k1';
const holdMs = Number(process.argv[5] || 400);

const ws = new WebSocket(url);
ws.addEventListener('open', () => {
  console.log('open');
  ws.send(JSON.stringify({ type: 'goto', pageId }));
  setTimeout(() => { ws.send(JSON.stringify({ type: 'press', pageId, buttonId, phase: 'down' })); console.log('down'); }, 200);
  setTimeout(() => { ws.send(JSON.stringify({ type: 'press', pageId, buttonId, phase: 'up' })); console.log('up'); }, 200 + holdMs);
  setTimeout(() => ws.close(), 200 + holdMs + 300);
});
ws.addEventListener('message', (ev) => {
  const s = String(ev.data);
  if (s.length < 300) console.log('recv', s);
});
ws.addEventListener('error', (e) => console.log('error', e.message || e));
ws.addEventListener('close', () => console.log('close'));
