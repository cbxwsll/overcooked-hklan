using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HklanInputBridge
{
    /// <summary>
    /// Local UDP <-> WebSocket input relay for the Overcooked HKLAN mod.
    /// The game plugin sends "I seq mask" datagrams to 127.0.0.1:bridgePort and
    /// receives the remote player's datagrams plus "S" (bridge state) and
    /// "PEER" (peer online) status messages on 127.0.0.1:pluginPort.
    /// </summary>
    internal static class Program
    {
        private static UdpClient _fromPlugin;
        private static UdpClient _toPlugin;
        private static int _bridgePort = 39880;
        private static int _pluginPort = 39881;
        private static string _wsUrl;
        private static string _room;
        private static int _player;
        private static readonly BlockingCollection<string> UpQueue = new BlockingCollection<string>(512);
        private static readonly object LogLock = new object();
        private static readonly object SendLock = new object();
        private static StreamWriter _log;
        private static volatile bool _wsConnected;
        private static volatile bool _peerOnline;
        private static volatile bool _shuttingDown;

        private static int Main(string[] args)
        {
            InitLog();
            try
            {
                WebRequest.DefaultWebProxy = null;
            }
            catch (Exception)
            {
            }
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch (Exception)
            {
            }

            _wsUrl = GetSetting("HKLAN_WS_URL", "WsUrl");
            if (string.IsNullOrEmpty(_wsUrl)) _wsUrl = "ws://127.0.0.1:39878/ws/input";
            _room = GetSetting("HKLAN_ROOM", "Room");
            int player;
            if (!int.TryParse(GetSetting("HKLAN_PLAYER", "Player") ?? "", out player) || (player != 1 && player != 2))
            {
                Fatal("HKLAN_PLAYER must be 1 or 2");
                return 2;
            }
            _player = player;
            if (string.IsNullOrEmpty(_room))
            {
                Fatal("HKLAN_ROOM is missing");
                return 2;
            }
            int port;
            if (int.TryParse(GetSetting("HKLAN_BRIDGE_PORT", "BridgePort") ?? "", out port) && port > 0 && port < 65536)
            {
                _bridgePort = port;
            }
            if (int.TryParse(GetSetting("HKLAN_PLUGIN_PORT", "PluginPort") ?? "", out port) && port > 0 && port < 65536)
            {
                _pluginPort = port;
            }
            if (_bridgePort == _pluginPort)
            {
                Fatal("HKLAN_BRIDGE_PORT and HKLAN_PLUGIN_PORT must differ");
                return 2;
            }

            try
            {
                _fromPlugin = new UdpClient(new IPEndPoint(IPAddress.Loopback, _bridgePort));
                _toPlugin = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            }
            catch (Exception ex)
            {
                Fatal("cannot bind local UDP port " + _bridgePort + ": " + ex.Message);
                return 3;
            }

            Log("bridge starting: player=" + _player + " room=" + _room + " bridge=" + _bridgePort +
                " plugin=" + _pluginPort + " url=" + BuildUrl());

            var udpThread = new Thread(UdpReceiveLoop);
            udpThread.IsBackground = true;
            udpThread.Start();

            var statusThread = new Thread(StatusLoop);
            statusThread.IsBackground = true;
            statusThread.Start();

            try
            {
                RunWebSocketLoop().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Fatal("bridge stopped: " + ex);
            }
            return 0;
        }

        private static string BuildUrl()
        {
            string separator = _wsUrl.Contains("?") ? "&" : "?";
            return _wsUrl + separator + "room=" + Uri.EscapeDataString(_room) + "&player=" + _player;
        }

        private static string GetSetting(string envName, string configKey)
        {
            string value = Environment.GetEnvironmentVariable(envName);
            if (!string.IsNullOrEmpty(value)) return value;
            return ReadConfigValue(configKey);
        }

        private static string ReadConfigValue(string key)
        {
            try
            {
                string path = Environment.GetEnvironmentVariable("HKLAN_CONFIG");
                if (string.IsNullOrEmpty(path))
                {
                    string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (string.IsNullOrEmpty(local)) return null;
                    path = Path.Combine(Path.Combine(local, "HKLAN"), "launch.ini");
                }
                if (!File.Exists(path)) return null;
                string[] lines = File.ReadAllLines(path);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;
                    if (line.Substring(0, idx).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    {
                        return line.Substring(idx + 1).Trim();
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static void InitLog()
        {
            try
            {
                string logPath = Environment.GetEnvironmentVariable("HKLAN_BRIDGE_LOG");
                if (string.IsNullOrEmpty(logPath))
                {
                    logPath = Path.Combine(Path.GetTempPath(), "hklan-input-bridge.log");
                }
                _log = new StreamWriter(logPath, false, Encoding.UTF8);
                _log.AutoFlush = true;
            }
            catch (Exception)
            {
                _log = null;
            }
        }

        private static void Log(string message)
        {
            lock (LogLock)
            {
                try
                {
                    if (_log != null) _log.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + message);
                }
                catch (Exception)
                {
                }
            }
        }

        private static void Fatal(string message)
        {
            Log("FATAL " + message);
            try
            {
                Console.Error.WriteLine(message);
            }
            catch (Exception)
            {
            }
        }

        private static void SendToPlugin(string text)
        {
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                lock (SendLock)
                {
                    _toPlugin.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Loopback, _pluginPort));
                }
            }
            catch (Exception)
            {
            }
        }

        private static void SendStatus()
        {
            SendToPlugin("S " + (_wsConnected ? "1" : "0"));
            SendToPlugin("PEER " + (_peerOnline ? "1" : "0"));
        }

        private static void StatusLoop()
        {
            while (!_shuttingDown)
            {
                SendStatus();
                Thread.Sleep(500);
            }
        }

        private static void UdpReceiveLoop()
        {
            while (!_shuttingDown)
            {
                try
                {
                    IPEndPoint remote = null;
                    byte[] data = _fromPlugin.Receive(ref remote);
                    if (data == null || data.Length == 0 || data.Length > 4096) continue;
                    string text = Encoding.UTF8.GetString(data);
                    if (!UpQueue.TryAdd(text))
                    {
                        string dropped;
                        UpQueue.TryTake(out dropped);
                        UpQueue.TryAdd(text);
                    }
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                    if (_shuttingDown) return;
                    Thread.Sleep(50);
                }
                catch (Exception)
                {
                    if (_shuttingDown) return;
                    Thread.Sleep(50);
                }
            }
        }

        private static async Task RunWebSocketLoop()
        {
            while (!_shuttingDown)
            {
                using (var ws = new ClientWebSocket())
                {
                    try
                    {
                        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
                        try
                        {
                            ws.Options.Proxy = null;
                        }
                        catch (Exception)
                        {
                        }
                        await ws.ConnectAsync(new Uri(BuildUrl()), CancellationToken.None).ConfigureAwait(false);
                        _wsConnected = true;
                        Log("relay connected");
                        SendStatus();
                        using (var cts = new CancellationTokenSource())
                        {
                            Task receiveTask = Task.Run(() => ReceiveLoop(ws, cts.Token));
                            try
                            {
                                while (ws.State == WebSocketState.Open && !_shuttingDown)
                                {
                                    string message;
                                    if (!UpQueue.TryTake(out message, 100)) continue;
                                    if (ws.State != WebSocketState.Open) break;
                                    byte[] bytes = Encoding.UTF8.GetBytes(message);
                                    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cts.Token).ConfigureAwait(false);
                                }
                            }
                            catch (Exception ex)
                            {
                                if (!_shuttingDown) Log("relay send failed: " + ex.Message);
                            }
                            try
                            {
                                cts.Cancel();
                            }
                            catch (Exception)
                            {
                            }
                            try
                            {
                                ws.Abort();
                            }
                            catch (Exception)
                            {
                            }
                            try
                            {
                                await Task.WhenAny(receiveTask, Task.Delay(1000)).ConfigureAwait(false);
                            }
                            catch (Exception)
                            {
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!_shuttingDown) Log("relay connect failed: " + ex.Message);
                    }
                }

                _wsConnected = false;
                _peerOnline = false;
                SendStatus();
                string stale;
                while (UpQueue.TryTake(out stale))
                {
                }
                if (!_shuttingDown)
                {
                    try
                    {
                        await Task.Delay(1500).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        private static async Task ReceiveLoop(ClientWebSocket ws, CancellationToken ct)
        {
            byte[] buffer = new byte[8192];
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                try
                {
                    using (var ms = new MemoryStream())
                    {
                        WebSocketReceiveResult result;
                        do
                        {
                            result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                            if (result.MessageType == WebSocketMessageType.Close)
                            {
                                try
                                {
                                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct).ConfigureAwait(false);
                                }
                                catch (Exception)
                                {
                                }
                                return;
                            }
                            ms.Write(buffer, 0, result.Count);
                        } while (!result.EndOfMessage);

                        if (ms.Length == 0) continue;
                        string text = Encoding.UTF8.GetString(ms.ToArray());
                        if (text.StartsWith("PEER ", StringComparison.Ordinal))
                        {
                            _peerOnline = text.Trim() == "PEER 1";
                            Log("peer online=" + _peerOnline);
                        }
                        SendToPlugin(text);
                    }
                }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested) Log("relay receive failed: " + ex.Message);
                    return;
                }
            }
        }
    }
}
