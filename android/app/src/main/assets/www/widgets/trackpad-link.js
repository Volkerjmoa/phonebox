import { bridge } from '../main.js';

// How mouse moves and clicks reach the computer (TrackpadHandler.cs): in the Android app through its own socket (the
// bridge), elsewhere a WebSocket to the agent, and a POST while that socket is down. The Trackpad widget and the Camera
// widget's control of the screen share it.
export function trackpadLink() {
  let ws = null, closed = false, retry = null;
  const url = () => {
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    if (location.host && !location.host.includes('androidplatform.net')) return `${proto}//${location.host}/api/trackpad`;
    return 'ws://127.0.0.1:8765/api/trackpad';
  };
  const connect = () => {
    if (closed || (bridge && typeof bridge.trackpad === 'function')) return;
    try {
      ws = new WebSocket(url());
      ws.onclose = () => { if (!closed) retry = setTimeout(connect, 2000); };
      ws.onerror = () => { try { ws.close(); } catch (_) {} };
    } catch (_) {
      if (!closed) retry = setTimeout(connect, 2000);
    }
  };
  connect();
  return {
    send(msg) {
      if (ws && ws.readyState === WebSocket.OPEN) {
        ws.send(JSON.stringify(msg));
      } else if (bridge && typeof bridge.trackpad === 'function') {
        bridge.trackpad(msg.type || '', msg.dx || 0, msg.dy || 0, msg.delta ?? msg.dy ?? 0);
      } else {
        fetch('/api/trackpad', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(msg),
          cache: 'no-store'
        }).catch(() => {});
      }
    },
    close() {
      closed = true;
      if (retry) clearTimeout(retry);
      if (ws) { try { ws.close(); } catch (_) {} ws = null; }
    },
  };
}
