using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using InControl;
using UnityEngine;

namespace Hklan
{
    [BepInPlugin("com.hklan.overcooked.virtualpads", "HKLAN Virtual Pads", "0.2.0")]
    public class VirtualPadPlugin : BaseUnityPlugin
    {
        private void Awake()
        {
            try
            {
                Application.runInBackground = true;
                PadHost.Init(Logger);
                var harmony = new Harmony("com.hklan.overcooked.virtualpads");
                harmony.PatchAll(Assembly.GetExecutingAssembly());
                PadHost.Log("plugin awake, harmony patches applied");
            }
            catch (Exception ex)
            {
                Logger.LogError("HKLAN init failed: " + ex);
            }
        }

        private void Update()
        {
            PadHost.Tick();
        }

        private void OnGUI()
        {
            try
            {
                PadHost.DrawOverlay();
            }
            catch (Exception)
            {
            }
        }
    }

    public static class PadHost
    {
        private static ManualLogSource _log;
        private static VirtualPad _pad1;
        private static VirtualPad _pad2;
        private static bool _attached;
        private static bool _keyboardRemoved;
        private static FieldInfo _allDevicesField;
        private static float _lastLog;
        private static float _nextStateLog;
        private static string _stateLogPath;

        private static bool _networkMode;
        private static int _localPlayer = 1;
        private static string _room = "";
        private static int _bridgePort = 39880;
        private static int _pluginPort = 39881;
        private static NetInput _net;
        private static int _maskFrame = -1;
        private static int _localMask;
        private static int _sendSeq;
        private static bool _overlay = true;
        private static GUIStyle _overlayStyle;

        public static bool NetworkMode
        {
            get { return _networkMode; }
        }

        public static bool HelperConnected
        {
            get { return _net != null && _net.HelperConnected; }
        }

        public static bool PeerOnline
        {
            get { return _net != null && _net.PeerOnline; }
        }

        public static int LocalPlayer
        {
            get { return _localPlayer; }
        }

        public static void Init(ManualLogSource log)
        {
            _log = log;
            _stateLogPath = Path.Combine(Path.GetTempPath(), "hklan-state-" + System.Diagnostics.Process.GetCurrentProcess().Id + ".log");
            string overlay = Environment.GetEnvironmentVariable("HKLAN_OVERLAY");
            if (overlay == "0") _overlay = false;

            string room = GetSetting("HKLAN_ROOM", "Room");
            string playerText = GetSetting("HKLAN_PLAYER", "Player");
            int player;
            if (!string.IsNullOrEmpty(room) && int.TryParse(playerText, out player) && (player == 1 || player == 2))
            {
                _networkMode = true;
                _localPlayer = player;
                _room = room;
                int port;
                if (int.TryParse(GetSetting("HKLAN_BRIDGE_PORT", "BridgePort") ?? "", out port) && port > 0 && port < 65536)
                {
                    _bridgePort = port;
                }
                if (int.TryParse(GetSetting("HKLAN_PLUGIN_PORT", "PluginPort") ?? "", out port) && port > 0 && port < 65536)
                {
                    _pluginPort = port;
                }
                try
                {
                    _net = new NetInput(_bridgePort, _pluginPort);
                }
                catch (Exception ex)
                {
                    Log("NetInput init failed: " + ex.Message);
                }
                Log("network mode: player=" + _localPlayer + " room=" + _room + " bridge=" + _bridgePort + " plugin=" + _pluginPort);
            }
            else
            {
                Log("local test mode (both pads mirror local keyboard)");
            }
        }

        public static void Log(string msg)
        {
            if (_log != null) _log.LogInfo(msg);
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

        public static int GetLocalMask()
        {
            if (Time.frameCount == _maskFrame) return _localMask;
            _maskFrame = Time.frameCount;
            _localMask = LocalInput.ReadMask();
            return _localMask;
        }

        public static int GetPadMask(int padIndex)
        {
            if (_networkMode)
            {
                if (padIndex == _localPlayer) return GetLocalMask();
                return _net != null ? _net.RemoteMask : 0;
            }
            return GetLocalMask();
        }

        public static void Tick()
        {
            Application.runInBackground = true;
            if (!InControl.InputManager.IsSetup) return;
            if (!_attached) AttachPads();
            DetachPhysicalDevices();
            if (!_keyboardRemoved)
            {
                try
                {
                    if (GameUtils.GetDebugConfig() != null) RemoveKeyboard();
                }
                catch (Exception)
                {
                }
            }
            if (_networkMode && _net != null)
            {
                _net.Send(++_sendSeq, GetLocalMask());
            }
            if (Time.unscaledTime - _lastLog > 5f)
            {
                _lastLog = Time.unscaledTime;
                string netInfo = _networkMode ? (" net=" + (_net == null ? "none" : ((_net.HelperConnected ? "bridge" : "nobridge") + "/" + (_net.PeerOnline ? "peer" : "nopeer")))) : "";
                Log("tick unity=" + Application.unityVersion + " scene=" + UnityEngine.SceneManagement.SceneManager.GetActiveScene().name + " devices=" + DescribeDevices() + netInfo);
            }
            if (Time.unscaledTime >= _nextStateLog)
            {
                _nextStateLog = Time.unscaledTime + 0.5f;
                LogState();
            }
        }

        public static void DrawOverlay()
        {
            if (!_networkMode || !_overlay) return;
            if (_overlayStyle == null)
            {
                _overlayStyle = new GUIStyle(GUI.skin.label);
                _overlayStyle.fontSize = 14;
                _overlayStyle.fontStyle = FontStyle.Bold;
                _overlayStyle.alignment = TextAnchor.MiddleLeft;
                _overlayStyle.normal.textColor = Color.white;
            }
            string role = _localPlayer == 1 ? "P1 HOST" : "P2 GUEST";
            string bridge = _net == null ? "NO BRIDGE" : (_net.HelperConnected ? "BRIDGE ON" : "BRIDGE WAIT");
            string peer = (_net != null && _net.PeerOnline) ? "PEER ONLINE" : "PEER OFFLINE";
            string text = "HKLAN  " + role + "  |  " + bridge + "  |  " + peer;
            GUI.Box(new Rect(8, 8, 430, 28), "");
            GUI.Label(new Rect(14, 12, 420, 24), text, _overlayStyle);
        }

        private static void LogState()
        {
            if (string.IsNullOrEmpty(_stateLogPath)) return;
            try
            {
                string line = string.Format(
                    CultureInfo.InvariantCulture,
                    "t={0:F3} real={1:F3} frame={2} scene={3}",
                    Time.time,
                    Time.realtimeSinceStartup,
                    Time.frameCount,
                    UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
                if (_networkMode)
                {
                    line += string.Format(
                        CultureInfo.InvariantCulture,
                        " net=P{0}:{1}:{2}",
                        _localPlayer,
                        (_net != null && _net.HelperConnected) ? 1 : 0,
                        (_net != null && _net.PeerOnline) ? 1 : 0);
                }
                var controls = UnityEngine.Object.FindObjectsOfType<PlayerControls>();
                var parts = new List<string>();
                for (int i = 0; i < controls.Length; i++)
                {
                    try
                    {
                        var idp = controls[i].GetComponent<PlayerIDProvider>();
                        string id = idp != null ? idp.GetID().ToString() : "?";
                        Vector3 p = controls[i].transform.position;
                        parts.Add(string.Format(CultureInfo.InvariantCulture, "P{0}({1:F3},{2:F3},{3:F3})", id, p.x, p.y, p.z));
                    }
                    catch (Exception)
                    {
                    }
                }
                parts.Sort(StringComparer.Ordinal);
                line += " players=[" + string.Join(";", parts.ToArray()) + "]";
                try
                {
                    var timer = UnityEngine.Object.FindObjectOfType<TimedFlowControllerBase>();
                    if (timer != null)
                    {
                        line += string.Format(CultureInfo.InvariantCulture, " timer={0:F3} remaining={1:F3}", timer.TimerSoFar, timer.TimeRemaining);
                    }
                }
                catch (Exception)
                {
                }
                File.AppendAllText(_stateLogPath, line + Environment.NewLine);
            }
            catch (Exception)
            {
            }
        }

        private static string DescribeDevices()
        {
            try
            {
                string s = InControl.InputManager.Devices.Count.ToString() + "[";
                for (int i = 0; i < InControl.InputManager.Devices.Count; i++)
                {
                    if (i > 0) s += ",";
                    s += InControl.InputManager.Devices[i].Name;
                }
                return s + "]";
            }
            catch (Exception ex)
            {
                return "err:" + ex.Message;
            }
        }

        public static void AttachPads()
        {
            if (!InControl.InputManager.IsSetup) return;
            if (_attached && _pad1 != null && InControl.InputManager.Devices.Contains(_pad1)) return;
            try
            {
                _pad1 = new VirtualPad("HKLAN Pad 1", 0, 1);
                _pad2 = new VirtualPad("HKLAN Pad 2", 1, 2);
                InControl.InputManager.AttachDevice(_pad1);
                InControl.InputManager.AttachDevice(_pad2);
                _attached = true;
                Log("attached virtual pads; devices=" + DescribeDevices());
            }
            catch (Exception ex)
            {
                Log("attach pads failed: " + ex);
            }
        }

        private static void DetachPhysicalDevices()
        {
            try
            {
                if (_pad1 == null || _pad2 == null) return;
                var devices = InControl.InputManager.Devices;
                for (int i = devices.Count - 1; i >= 0; i--)
                {
                    var device = devices[i];
                    if (device != _pad1 && device != _pad2)
                    {
                        Log("detaching physical input device: " + device.Name);
                        InControl.InputManager.DetachDevice(device);
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        public static void RemoveKeyboard()
        {
            if (_keyboardRemoved) return;
            try
            {
                if (_allDevicesField == null)
                {
                    _allDevicesField = typeof(PCPadInputProvider).GetField("m_allDevices", BindingFlags.Static | BindingFlags.NonPublic);
                }
                if (_allDevicesField == null) return;
                var list = _allDevicesField.GetValue(null) as IList;
                if (list == null) return;
                bool changed = false;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var set = list[i] as StandardActionSet;
                    if (set != null && set.Device == null)
                    {
                        list.RemoveAt(i);
                        changed = true;
                    }
                }
                if (changed)
                {
                    _keyboardRemoved = true;
                    Log("removed physical keyboard pad; remaining=" + list.Count);
                }
            }
            catch (Exception ex)
            {
                Log("remove keyboard failed: " + ex.Message);
            }
        }
    }

    public static class InputBits
    {
        public const int Up = 1;
        public const int Down = 2;
        public const int Left = 4;
        public const int Right = 8;
        public const int A = 16;
        public const int B = 32;
        public const int X = 64;
        public const int Y = 128;
        public const int LB = 256;
        public const int RB = 512;
        public const int Start = 1024;
        public const int Back = 2048;
        public const int L3 = 4096;
        public const int R3 = 8192;
        public const int LT = 16384;
        public const int RT = 32768;
    }

    public static class LocalInput
    {
        private const int VK_BACK = 0x08;
        private const int VK_TAB = 0x09;
        private const int VK_RETURN = 0x0D;
        private const int VK_ESCAPE = 0x1B;
        private const int VK_SPACE = 0x20;
        private const int VK_LEFT = 0x25;
        private const int VK_UP = 0x26;
        private const int VK_RIGHT = 0x27;
        private const int VK_DOWN = 0x28;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;
        private const int VK_LALT = 0xA4;
        private const int VK_RALT = 0xA5;
        private const int VK_T = 0x54;
        private const int VK_W = 0x57;
        private const int VK_A = 0x41;
        private const int VK_S = 0x53;
        private const int VK_D = 0x44;
        private const int VK_V = 0x56;
        private const int VK_G = 0x47;
        private const int VK_H = 0x48;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        public static int ReadMask()
        {
            int mask = 0;
            bool kb = TestInput.UseKeyboard;

            bool up = kb ? (Key(VK_W) || Key(VK_UP)) : TestInput.IsDown("up");
            bool down = kb ? (Key(VK_S) || Key(VK_DOWN)) : TestInput.IsDown("down");
            bool left = kb ? (Key(VK_A) || Key(VK_LEFT)) : TestInput.IsDown("left");
            bool right = kb ? (Key(VK_D) || Key(VK_RIGHT)) : TestInput.IsDown("right");
            bool a = kb ? Key(VK_SPACE) : TestInput.IsDown("a");
            bool b = kb ? (Key(VK_LALT) || Key(VK_RALT) || Key(VK_ESCAPE)) : TestInput.IsDown("b");
            bool x = kb ? (Key(VK_LCONTROL) || Key(VK_RCONTROL)) : TestInput.IsDown("x");
            bool y = kb ? Key(VK_T) : TestInput.IsDown("y");
            bool lb = kb ? Key(VK_LSHIFT) : TestInput.IsDown("lb");
            bool rb = kb ? Key(VK_RSHIFT) : TestInput.IsDown("rb");
            bool start = kb ? Key(VK_RETURN) : TestInput.IsDown("start");
            bool back = kb ? (Key(VK_TAB) || Key(VK_BACK)) : TestInput.IsDown("back");
            bool l3 = kb ? Key(VK_V) : TestInput.IsDown("l3");
            bool r3 = kb ? (Key(VK_G) || Key(VK_H)) : TestInput.IsDown("r3");
            bool lt = kb ? Key(VK_LCONTROL) : TestInput.IsDown("lt");
            bool rt = kb ? Key(VK_RCONTROL) : TestInput.IsDown("rt");

            if (up) mask |= InputBits.Up;
            if (down) mask |= InputBits.Down;
            if (left) mask |= InputBits.Left;
            if (right) mask |= InputBits.Right;
            if (a) mask |= InputBits.A;
            if (b) mask |= InputBits.B;
            if (x) mask |= InputBits.X;
            if (y) mask |= InputBits.Y;
            if (lb) mask |= InputBits.LB;
            if (rb) mask |= InputBits.RB;
            if (start) mask |= InputBits.Start;
            if (back) mask |= InputBits.Back;
            if (l3) mask |= InputBits.L3;
            if (r3) mask |= InputBits.R3;
            if (lt) mask |= InputBits.LT;
            if (rt) mask |= InputBits.RT;
            return mask;
        }

        private static bool Key(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }
    }

    public class VirtualPad : InputDevice
    {
        public readonly int PadIndex;

        public VirtualPad(string name, int sortOrder, int padIndex) : base(name)
        {
            PadIndex = padIndex;
            AddControl(InputControlType.Action1, "A");
            AddControl(InputControlType.Action2, "B");
            AddControl(InputControlType.Action3, "X");
            AddControl(InputControlType.Action4, "Y");
            AddControl(InputControlType.LeftBumper, "LB");
            AddControl(InputControlType.RightBumper, "RB");
            AddControl(InputControlType.LeftTrigger, "LT");
            AddControl(InputControlType.RightTrigger, "RT");
            AddControl(InputControlType.DPadLeft, "DPadLeft");
            AddControl(InputControlType.DPadRight, "DPadRight");
            AddControl(InputControlType.DPadUp, "DPadUp");
            AddControl(InputControlType.DPadDown, "DPadDown");
            AddControl(InputControlType.Back, "Back");
            AddControl(InputControlType.Start, "Start");
            AddControl(InputControlType.LeftStickButton, "L3");
            AddControl(InputControlType.RightStickButton, "R3");
            AddControl(InputControlType.LeftStickLeft, "LStickLeft");
            AddControl(InputControlType.LeftStickRight, "LStickRight");
            AddControl(InputControlType.LeftStickUp, "LStickUp");
            AddControl(InputControlType.LeftStickDown, "LStickDown");
            AddControl(InputControlType.RightStickLeft, "RStickLeft");
            AddControl(InputControlType.RightStickRight, "RStickRight");
            AddControl(InputControlType.RightStickUp, "RStickUp");
            AddControl(InputControlType.RightStickDown, "RStickDown");

            // InputManager sorts devices by this internal field.
            try
            {
                var f = typeof(InputDevice).GetField("SortOrder", BindingFlags.Instance | BindingFlags.NonPublic);
                if (f != null) f.SetValue(this, sortOrder);
            }
            catch (Exception)
            {
            }
        }

        public override void Update(ulong updateTick, float deltaTime)
        {
            int mask = PadHost.GetPadMask(PadIndex);
            bool up = (mask & InputBits.Up) != 0;
            bool down = (mask & InputBits.Down) != 0;
            bool left = (mask & InputBits.Left) != 0;
            bool right = (mask & InputBits.Right) != 0;

            SetState(InputControlType.LeftStickUp, up, updateTick, deltaTime);
            SetState(InputControlType.LeftStickDown, down, updateTick, deltaTime);
            SetState(InputControlType.LeftStickLeft, left, updateTick, deltaTime);
            SetState(InputControlType.LeftStickRight, right, updateTick, deltaTime);
            SetState(InputControlType.DPadUp, up, updateTick, deltaTime);
            SetState(InputControlType.DPadDown, down, updateTick, deltaTime);
            SetState(InputControlType.DPadLeft, left, updateTick, deltaTime);
            SetState(InputControlType.DPadRight, right, updateTick, deltaTime);

            SetState(InputControlType.Action1, (mask & InputBits.A) != 0, updateTick, deltaTime);
            SetState(InputControlType.Action2, (mask & InputBits.B) != 0, updateTick, deltaTime);
            SetState(InputControlType.Action3, (mask & InputBits.X) != 0, updateTick, deltaTime);
            SetState(InputControlType.Action4, (mask & InputBits.Y) != 0, updateTick, deltaTime);
            SetState(InputControlType.LeftBumper, (mask & InputBits.LB) != 0, updateTick, deltaTime);
            SetState(InputControlType.RightBumper, (mask & InputBits.RB) != 0, updateTick, deltaTime);
            SetState(InputControlType.Start, (mask & InputBits.Start) != 0, updateTick, deltaTime);
            SetState(InputControlType.Back, (mask & InputBits.Back) != 0, updateTick, deltaTime);
            SetState(InputControlType.LeftStickButton, (mask & InputBits.L3) != 0, updateTick, deltaTime);
            SetState(InputControlType.RightStickButton, (mask & InputBits.R3) != 0, updateTick, deltaTime);
            SetValue(InputControlType.LeftTrigger, (mask & InputBits.LT) != 0 ? 1f : 0f, updateTick, deltaTime);
            SetValue(InputControlType.RightTrigger, (mask & InputBits.RT) != 0 ? 1f : 0f, updateTick, deltaTime);
        }

        private void SetState(InputControlType type, bool state, ulong tick, float dt)
        {
            InputControl control = GetControl(type);
            if (control != InputControl.Null)
            {
                control.UpdateWithState(state, tick, dt);
            }
        }

        private void SetValue(InputControlType type, float value, ulong tick, float dt)
        {
            InputControl control = GetControl(type);
            if (control != InputControl.Null)
            {
                control.UpdateWithValue(value, tick, dt);
            }
        }
    }

    public class NetInput
    {
        private readonly int _bridgePort;
        private readonly int _pluginPort;
        private readonly UdpClient _recv;
        private readonly UdpClient _send;
        private readonly IPEndPoint _helper;
        private volatile int _remoteMask;
        private volatile bool _peerOnline;
        private volatile bool _helperConnected;

        public NetInput(int bridgePort, int pluginPort)
        {
            _bridgePort = bridgePort;
            _pluginPort = pluginPort;
            _helper = new IPEndPoint(IPAddress.Loopback, _bridgePort);
            _recv = new UdpClient(new IPEndPoint(IPAddress.Loopback, _pluginPort));
            _send = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var thread = new Thread(ReceiveLoop);
            thread.IsBackground = true;
            thread.Start();
        }

        public int RemoteMask
        {
            get { return _remoteMask; }
        }

        public bool PeerOnline
        {
            get { return _peerOnline; }
        }

        public bool HelperConnected
        {
            get { return _helperConnected; }
        }

        public void Send(int seq, int mask)
        {
            try
            {
                string line = "I " + seq + " " + mask;
                byte[] bytes = Encoding.UTF8.GetBytes(line);
                _send.Send(bytes, bytes.Length, _helper);
            }
            catch (Exception)
            {
            }
        }

        private void ReceiveLoop()
        {
            while (true)
            {
                try
                {
                    IPEndPoint remote = null;
                    byte[] data = _recv.Receive(ref remote);
                    string line = Encoding.UTF8.GetString(data).Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("I ", StringComparison.Ordinal))
                    {
                        string[] parts = line.Split(' ');
                        int mask;
                        if (parts.Length >= 3 && int.TryParse(parts[2], out mask))
                        {
                            _remoteMask = mask;
                        }
                    }
                    else if (line.StartsWith("PEER ", StringComparison.Ordinal))
                    {
                        bool online = line == "PEER 1";
                        if (online != _peerOnline)
                        {
                            _peerOnline = online;
                            if (!online) _remoteMask = 0;
                            PadHost.Log(online ? "peer online" : "peer offline");
                        }
                    }
                    else if (line.StartsWith("S ", StringComparison.Ordinal))
                    {
                        bool connected = line == "S 1";
                        if (connected != _helperConnected)
                        {
                            _helperConnected = connected;
                            if (!connected)
                            {
                                _peerOnline = false;
                                _remoteMask = 0;
                            }
                            PadHost.Log(connected ? "bridge connected" : "bridge disconnected");
                        }
                    }
                }
                catch (SocketException)
                {
                    Thread.Sleep(50);
                }
                catch (Exception)
                {
                    Thread.Sleep(50);
                }
            }
        }
    }

    public static class TestInput
    {
        private static int _frame = -1;
        private static bool _fileMode;
        private static Dictionary<string, bool> _states;

        public static bool UseKeyboard
        {
            get
            {
                Refresh();
                return !_fileMode;
            }
        }

        public static bool IsDown(string name)
        {
            Refresh();
            if (_states == null) return false;
            bool value;
            return _states.TryGetValue(name, out value) && value;
        }

        private static void Refresh()
        {
            if (Time.frameCount == _frame) return;
            _frame = Time.frameCount;
            _fileMode = false;
            _states = null;
            string path = Environment.GetEnvironmentVariable("HKLAN_INPUT_FILE");
            if (string.IsNullOrEmpty(path)) return;
            _fileMode = true;
            var dict = new Dictionary<string, bool>();
            try
            {
                if (File.Exists(path))
                {
                    string[] lines = File.ReadAllLines(path);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i];
                        int idx = line.IndexOf('=');
                        if (idx <= 0) continue;
                        string key = line.Substring(0, idx).Trim().ToLowerInvariant();
                        string val = line.Substring(idx + 1).Trim();
                        if (key.Length == 0) continue;
                        bool b = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                        dict[key] = b;
                    }
                }
            }
            catch (Exception)
            {
            }
            _states = dict;
        }
    }

    [HarmonyPatch(typeof(InControl.InputManager), "SetupInternal")]
    internal static class SetupInternalPatch
    {
        private static void Postfix()
        {
            PadHost.AttachPads();
        }
    }

    [HarmonyPatch(typeof(DLCListEntryBehaviour), "IsVisible")]
    internal static class HideDlcMenuPatch
    {
        private static bool Prefix(ref bool __result)
        {
            if (!PadHost.NetworkMode) return true;
            __result = false;
            return false;
        }
    }
}
