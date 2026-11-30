// 用法: node ws-seek.mjs <port> <token> <percent>
const port = process.argv[2] || "8091";
const token = process.argv[3] || "dev2";
const pct = Number(process.argv[4] ?? 50);

const ws = new WebSocket(`ws://127.0.0.1:${port}/ws?t=${token}`);
let done = false;
ws.onopen = () => {
  ws.send(JSON.stringify({ type: "setpos", value: pct }));
};
ws.onmessage = (e) => {
  const m = JSON.parse(e.data);
  if (m.type === "media") {
    console.log("echo media:", m.posMs, "/", m.durMs);
    done = true;
    ws.close();
  }
};
ws.onerror = (e) => { console.error("error", e.message || e); process.exit(1); };
setTimeout(() => { if (!done) { console.log("timeout (没收到 media 回声)"); process.exit(2); } }, 3000);
