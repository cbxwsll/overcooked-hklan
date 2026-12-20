'use strict';

/*
 * Minimal input relay for the Overcooked HKLAN mod.
 *
 * Two game clients join the same room (player 1 and player 2). Each client sends
 * tiny text frames such as "I <seq> <mask>"; this server simply forwards them to
 * the other client. It also sends "PEER 0" / "PEER 1" status lines to both sides.
 *
 * The server is deliberately stateless beyond the current room sockets: it does
 * not inspect game state or inputs. Put it behind a TLS reverse proxy if the
 * clients are not on a trusted network.
 */

const http = require('http');
const { WebSocketServer, WebSocket } = require('ws');

const HOST = process.env.HOST || '0.0.0.0';
const PORT = parseInt(process.env.PORT || '39878', 10);
const rooms = new Map(); // room code -> { 1: WebSocket|null, 2: WebSocket|null }

function normalizeRoom(value) {
  return String(value || '')
    .trim()
    .toUpperCase()
    .replace(/[^A-Z0-9_-]/g, '')
    .slice(0, 32);
}

function send(client, text) {
  if (!client || client.readyState !== WebSocket.OPEN) return;
  try {
    client.send(text);
  } catch (err) {
    // A failed send means the socket is going away; close events will clean up.
  }
}

function notifyPeerState(room, player) {
  const otherPlayer = player === 1 ? 2 : 1;
  const self = room[player];
  const other = room[otherPlayer];
  const online = other && other.readyState === WebSocket.OPEN;
  send(self, online ? 'PEER 1' : 'PEER 0');
  if (online) send(other, 'PEER 1');
}

const server = http.createServer((req, res) => {
  if (req.url === '/health') {
    const body = Buffer.from(JSON.stringify({ ok: true, rooms: rooms.size }));
    res.writeHead(200, { 'Content-Type': 'application/json', 'Content-Length': body.length });
    res.end(body);
    return;
  }
  res.writeHead(404, { 'Content-Type': 'text/plain; charset=utf-8' });
  res.end('Not found');
});

const wss = new WebSocketServer({ noServer: true, maxPayload: 8192 });

server.on('upgrade', (req, socket, head) => {
  let url;
  try {
    url = new URL(req.url || '/', 'http://localhost');
  } catch (err) {
    socket.destroy();
    return;
  }
  if (url.pathname !== '/ws/input') {
    socket.destroy();
    return;
  }
  const code = normalizeRoom(url.searchParams.get('room'));
  const player = parseInt(url.searchParams.get('player'), 10);
  if (!code || (player !== 1 && player !== 2)) {
    socket.write('HTTP/1.1 400 Bad Request\r\nConnection: close\r\nContent-Length: 0\r\n\r\n');
    socket.destroy();
    return;
  }
  wss.handleUpgrade(req, socket, head, (ws) => {
    wss.emit('connection', ws, req, { code, player });
  });
});

wss.on('connection', (ws, req, ctx) => {
  const { code, player } = ctx;
  const otherPlayer = player === 1 ? 2 : 1;
  let room = rooms.get(code);
  if (!room) {
    room = { 1: null, 2: null };
    rooms.set(code, room);
  }

  const previous = room[player];
  room[player] = ws;
  ws.isAlive = true;
  ws.on('pong', () => {
    ws.isAlive = true;
  });

  if (previous && previous !== ws && previous.readyState === WebSocket.OPEN) {
    try {
      previous.close(1000, 'replaced');
    } catch (err) {
      // ignore
    }
  }
  notifyPeerState(room, player);

  ws.on('message', (data) => {
    const other = room[otherPlayer];
    if (!other || other.readyState !== WebSocket.OPEN) return;
    try {
      const text = Buffer.isBuffer(data) ? data.toString('utf8') : String(data);
      other.send(text);
    } catch (err) {
      console.error('relay forward failed:', err && err.message);
    }
  });

  const cleanup = () => {
    if (room[player] !== ws) return;
    room[player] = null;
    const other = room[otherPlayer];
    if (other && other.readyState === WebSocket.OPEN) send(other, 'PEER 0');
    if (!room[1] && !room[2]) rooms.delete(code);
  };
  ws.on('close', cleanup);
  ws.on('error', cleanup);
});

const heartbeat = setInterval(() => {
  for (const ws of wss.clients) {
    if (ws.isAlive === false) {
      try {
        ws.terminate();
      } catch (err) {
        // ignore
      }
      continue;
    }
    ws.isAlive = false;
    try {
      ws.ping();
    } catch (err) {
      // ignore
    }
  }
}, 30000);
heartbeat.unref();

setInterval(() => {
  // Defensive cleanup for rooms whose sockets died without a close event.
  for (const [code, room] of rooms) {
    const a = room[1];
    const b = room[2];
    const aOpen = a && a.readyState === WebSocket.OPEN;
    const bOpen = b && b.readyState === WebSocket.OPEN;
    if (!aOpen && !bOpen) rooms.delete(code);
  }
}, 60000).unref();

server.listen(PORT, HOST, () => {
  console.log('HKLAN input relay listening on ws://' + HOST + ':' + PORT + '/ws/input');
});

const shutdown = () => {
  for (const ws of wss.clients) {
    try {
      ws.close(1001, 'server shutting down');
    } catch (err) {
      // ignore
    }
  }
  server.close(() => process.exit(0));
  setTimeout(() => process.exit(0), 1500).unref();
};
process.on('SIGINT', shutdown);
process.on('SIGTERM', shutdown);
