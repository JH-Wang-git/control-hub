const ws = new WebSocket('ws://127.0.0.1:8090/ws?t=dev1');
ws.onopen = () => { ws.send(JSON.stringify({ type: 'setvol', value: 40 })); setTimeout(() => { ws.close(); process.exit(0); }, 600); };
