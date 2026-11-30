// 用 Node 内置 WebSocket 测 setvol：连 8090，设 33%，看广播与 /api/stats 是否跟上
const url = 'ws://127.0.0.1:8090/ws?t=dev1';
const ws = new WebSocket(url);
const seen = [];

ws.onopen = () => {
  console.log('OPEN');
  setTimeout(() => ws.send(JSON.stringify({ type: 'setvol', value: 33 })), 500);
  setTimeout(() => ws.send(JSON.stringify({ type: 'setvol', value: 71 })), 1800);
  setTimeout(() => ws.close(), 3200);
};
ws.onmessage = (ev) => {
  const m = JSON.parse(ev.data);
  if (m.type === 'volume') { console.log('VOLUME', JSON.stringify(m)); seen.push(m.value); }
  else if (m.type === 'hello') console.log('HELLO pages=' + (m.pages || []).length);
};
ws.onerror = (e) => console.log('ERROR', e.message || 'error');
ws.onclose = () => {
  console.log('CLOSE seen=' + JSON.stringify(seen));
  process.exit(0);
};
