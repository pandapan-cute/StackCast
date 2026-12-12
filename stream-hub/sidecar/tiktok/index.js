// TikTok のライブチャットを取得し、ローカル WebSocket で C# 側へ JSON を送るサイドカー。
// 使い方: node index.js <ユーザー名> <ポート>
const { WebcastPushConnection } = require('tiktok-live-connector/legacy');
const { WebSocketServer } = require('ws');

const [, , uniqueId, portArg] = process.argv;
const port = Number(portArg);
if (!uniqueId || !Number.isInteger(port) || port <= 0) {
  console.error('usage: node index.js <uniqueId> <port>');
  process.exit(2);
}

const clients = new Set();
let connection = null;
let connectStarted = false;

function describeError(err) {
  // ライブラリのエラーは Error とは限らず、{ info, exception } 形式で届くこともある。
  if (typeof err?.message === 'string') return err.message;
  if (typeof err?.exception?.message === 'string') return err.exception.message;
  if (typeof err?.info === 'string') return err.info;
  try {
    return JSON.stringify(err) ?? String(err);
  } catch {
    return String(err);
  }
}

function send(message) {
  const text = JSON.stringify(message);
  for (const client of clients) {
    if (client.readyState === client.OPEN) {
      client.send(text);
    }
  }
}

function shutdown(exitCode) {
  connection?.disconnect();
  wss.close();
  setTimeout(() => process.exit(exitCode), 200);
}

async function connectToLive() {
  // 受け取り手（C#）が接続してから TikTok に接続する。接続前のイベントは送れないため。
  // 過去のメッセージ（processInitialData）は取り込まない。
  connection = new WebcastPushConnection(uniqueId, { processInitialData: false });

  connection.on('chat', (data) => {
    send({
      type: 'chat',
      msgId: data.msgId ?? null,
      userId: data.userId ?? null,
      uniqueId: data.uniqueId ?? null,
      nickname: data.nickname ?? null,
      comment: data.content ?? '',
      createTime: data.createTime ?? null,
    });
  });
  connection.on('member', (data) => {
    send({
      type: 'member',
      msgId: data.msgId ?? null,
      userId: data.userId ?? null,
      uniqueId: data.uniqueId ?? null,
      nickname: data.nickname ?? null,
      createTime: data.createTime ?? null,
    });
  });
  connection.on('gift', (data) => {
    // コンボギフト（giftType 1）は連打ごとに届くため、連打が終わった最後の 1 件だけ送る。
    if (data.giftDetails?.giftType === 1 && !data.repeatEnd) return;
    send({
      type: 'gift',
      msgId: data.msgId ?? null,
      userId: data.userId ?? null,
      uniqueId: data.uniqueId ?? null,
      nickname: data.nickname ?? null,
      createTime: data.createTime ?? null,
      giftName: data.giftDetails?.giftName ?? null,
      repeatCount: data.repeatCount ?? 1,
    });
  });
  connection.on('streamEnd', () => send({ type: 'status', state: 'streamEnd' }));
  connection.on('disconnected', () => send({ type: 'status', state: 'disconnected' }));
  connection.on('error', (err) => send({ type: 'error', message: describeError(err) }));

  try {
    const state = await connection.connect();
    send({ type: 'status', state: 'connected', roomId: state.roomId });
  } catch (err) {
    send({ type: 'error', message: `接続に失敗しました: ${describeError(err)}` });
    shutdown(1);
    return;
  }
}

const wss = new WebSocketServer({ host: '127.0.0.1', port });

wss.on('connection', (ws) => {
  clients.add(ws);
  if (!connectStarted) {
    connectStarted = true;
    connectToLive();
  }
  ws.on('close', () => {
    clients.delete(ws);
    if (clients.size === 0) {
      shutdown(0);
    }
  });
});

wss.on('error', (err) => {
  console.error(`WebSocket server error: ${err.message}`);
  process.exit(1);
});

process.on('SIGTERM', () => shutdown(0));

// ライブラリ内部のメッセージ解析で、一部のイベントが例外になることがある。
// 1 件の解析失敗で配信取得全体を止めないよう、エラーとして通知して継続する。
// legacy 版は roomUser（視聴者数）の解析で常に失敗する既知の問題があるため、その例外は通知せずログのみにする。
function reportParseError(err) {
  console.error(err);
  if (String(err?.stack ?? '').includes('getTopViewerAttributes')) return;
  send({ type: 'error', message: `解析エラー: ${describeError(err)}` });
}
process.on('uncaughtException', reportParseError);
process.on('unhandledRejection', reportParseError);
