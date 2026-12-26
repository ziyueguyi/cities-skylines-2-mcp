using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using Colossal.Serialization.Entities;
using Game;
using Game.Simulation;
using UnityEngine.Scripting;

namespace CS2MCP
{
    /// <summary>
    /// ECS system that owns the localhost bridge server. Requests arrive on
    /// listener threads, get queued here, and are executed in OnUpdate on the
    /// simulation main thread (the only place ECS access is safe).
    /// Registered at SystemUpdatePhase.UIUpdate so it keeps running while paused.
    /// </summary>
    public sealed partial class BridgeSystem : GameSystemBase
    {
        public const int DefaultPort = 8642;

        public static BridgeSystem Instance { get; private set; }

        /// <summary>Last capture handed to the chat panel (texture + file path).</summary>
        public static UnityEngine.Texture2D LastScreenshotTexture;
        public static string LastScreenshotPath;

        private HttpBridgeServer m_Server;
        private RequestHandlers m_Handlers;
        private SimulationSystem m_SimulationSystem;
        private uint m_FrameIndexAtLoad;
        private readonly ConcurrentQueue<BridgeRequest> m_Pending = new ConcurrentQueue<BridgeRequest>();

        /// <summary>
        /// False until the simulation has advanced at least one frame after the
        /// current save finished loading. While false, unlock replay (Locked
        /// component removal, tax parameter unlocks...) may not have run yet,
        /// so lock states read from ECS can be stale.
        /// </summary>
        public bool SimulationHasTickedSinceLoad { get; private set; } = true;

        /// <summary>Frame at which the simulation auto-pauses (0 = disabled).</summary>
        public uint AutoPauseTargetFrame { get; private set; }

        public void SetAutoPause(uint targetFrame, bool dismissPopups = false)
        {
            AutoPauseTargetFrame = targetFrame;
            RunDismissesPopups = targetFrame != 0 && dismissPopups;
        }

        /// <summary>
        /// When true, blocking popups (milestone / signature unlock dialogs) are closed
        /// automatically whenever they appear, so they never hold the simulation paused.
        /// </summary>
        public bool AutoDismissPopups { get; set; }

        /// <summary>Dismiss blocking popups only while the current timed run is active.</summary>
        public bool RunDismissesPopups { get; private set; }

        private int m_PopupCheckCountdown;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;
            m_Handlers = new RequestHandlers(this);
            m_SimulationSystem = base.World.GetOrCreateSystemManaged<SimulationSystem>();

            int port = DefaultPort;
            string envPort = Environment.GetEnvironmentVariable("CS2MCP_PORT");
            if (!string.IsNullOrEmpty(envPort) && int.TryParse(envPort, out int parsed) && parsed > 0 && parsed < 65536)
            {
                port = parsed;
            }

            m_Server = new HttpBridgeServer(port, m_Pending.Enqueue);
            try
            {
                m_Server.Start();
                Mod.Log.Info($"bridge listening on http://127.0.0.1:{port}");
                StartPanelStack();
            }
            catch (Exception e)
            {
                Mod.Log.Error(e, $"failed to start bridge server on port {port}");
                m_Server = null;
            }
        }

        [Preserve]
        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            CloseChat();
            base.OnGameLoadingComplete(purpose, mode);
            string chatEnv = Environment.GetEnvironmentVariable("CS2_CHAT_UI");
            bool flagFile = ChatUiFlagFileExists();
            m_ChatUiAllowed = mode == GameMode.Game;
            Mod.Log.Info($"chat ui: mode={mode} purpose={purpose} CS2_CHAT_UI={chatEnv} flagFile={flagFile}");
            m_FrameIndexAtLoad = m_SimulationSystem.frameIndex;
            SimulationHasTickedSinceLoad = false;
        }

        /// <summary>
        /// Starts the one-process panel stack (agent-bridge + mirrors) so the
        /// chat panel works right after launching the game, without WorkBuddy
        /// or a manual launcher. The stack keeps a single-instance lock, so
        /// spawning it when one is already running is harmless.
        /// Override the script or node locations with CS2_PANEL_STACK / CS2_NODE.
        /// </summary>
        private static void StartPanelStack()
        {
            try
            {
                string stack = Environment.GetEnvironmentVariable("CS2_PANEL_STACK")
                    ?? @"E:\腾讯\WorkBuddy\天际线2\_panel_stack.mjs";
                if (!File.Exists(stack))
                {
                    Mod.Log.Info("panel stack script not found, skipping: " + stack);
                    return;
                }
                string node = Environment.GetEnvironmentVariable("CS2_NODE");
                if (string.IsNullOrEmpty(node) || !File.Exists(node))
                {
                    string versions = @"C:\Users\123\.workbuddy\binaries\node\versions";
                    if (Directory.Exists(versions))
                    {
                        string latest = null;
                        foreach (var dir in Directory.GetDirectories(versions))
                            if (latest == null || string.CompareOrdinal(dir, latest) > 0) latest = dir;
                        if (latest != null && File.Exists(Path.Combine(latest, "node.exe")))
                            node = Path.Combine(latest, "node.exe");
                    }
                }
                if (string.IsNullOrEmpty(node)) node = "node";

                var psi = new ProcessStartInfo
                {
                    FileName = node,
                    Arguments = "\"" + stack + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                Process.Start(psi);
                Mod.Log.Info("panel stack launched: " + node + " " + stack);
            }
            catch (Exception e)
            {
                Mod.Log.Warn("panel stack launch failed (panel stays optional): " + e.Message);
            }
        }

        /// <summary>
        /// The chat window also activates when a chatui.flag file sits in the mod's
        /// standard deployment folder, so a normal launch (without the CS2_CHAT_UI
        /// variable) can enable it. Delete the file to turn the window off. The
        /// assembly location is unreliable here: CS2 loads mod assemblies without
        /// a file location.
        /// </summary>
        private static bool ChatUiFlagFileExists()
        {
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(localAppData))
                    localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "";
                // LocalLow sits NEXT to Local ("...\AppData\LocalLow"), not inside it,
                // so join "Low" directly onto the path without a separator.
                string modDir = System.IO.Path.Combine(
                    localAppData.TrimEnd('\\', '/') + "Low",
                    "Colossal Order", "Cities Skylines II", "Mods", "CS2MCP");
                string flagPath = System.IO.Path.Combine(modDir, "chatui.flag");
                bool exists = System.IO.File.Exists(flagPath);
                if (exists != s_LastFlagState)
                {
                    Mod.Log.Info($"chat ui: flag path='{flagPath}' exists={exists}");
                    s_LastFlagState = exists;
                }
                return exists;
            }
            catch (Exception e)
            {
                Mod.Log.Warn("chat ui: flag file check failed: " + e.Message);
                return false;
            }
        }

        private static bool s_LastFlagState;

        [Preserve]
        protected override void OnUpdate()
        {
            Chat?.Update();
            UpdateChatUi();
            if (!SimulationHasTickedSinceLoad && m_SimulationSystem.frameIndex != m_FrameIndexAtLoad)
            {
                SimulationHasTickedSinceLoad = true;
            }
            if (AutoPauseTargetFrame != 0 && m_SimulationSystem.frameIndex >= AutoPauseTargetFrame)
            {
                m_SimulationSystem.selectedSpeed = 0f;
                AutoPauseTargetFrame = 0;
                RunDismissesPopups = false;
                Mod.Log.Info("timed run finished, simulation auto-paused");
            }
            if ((AutoDismissPopups || RunDismissesPopups) && --m_PopupCheckCountdown <= 0)
            {
                m_PopupCheckCountdown = 15;
                try
                {
                    int closed = m_Handlers.DismissBlockingPopups();
                    if (closed > 0)
                    {
                        Mod.Log.Info($"auto-dismissed {closed} blocking popup(s)");
                    }
                }
                catch (Exception e)
                {
                    Mod.Log.Warn($"auto-dismiss failed: {e.Message}");
                    AutoDismissPopups = false;
                    RunDismissesPopups = false;
                }
            }
            while (m_Pending.TryDequeue(out BridgeRequest request))
            {
                BridgeResponse response;
                try
                {
                    // A null response means the handler completes the request
                    // asynchronously itself (e.g. screenshots at end-of-frame).
                    response = m_Handlers.Handle(request);
                }
                catch (Exception e)
                {
                    Mod.Log.Warn($"error handling {request.Method} {request.Path}: {e}");
                    response = BridgeResponse.Error(500, $"{e.GetType().Name}: {e.Message}");
                }
                if (response != null)
                {
                    request.Complete(response);
                }
            }
        }

        public ChatPanel Chat { get; private set; }
        private ChatWindowUGUI chatWindow;
        private float m_ChatUiCheckTimer;
        private bool m_ChatUiAllowed;
        private bool m_ChatUiActive;

        /// <summary>
        /// Create or destroy the chat window as the flag file / environment changes,
        /// so toggling it never needs a game restart.
        /// </summary>
        private void UpdateChatUi()
        {
            m_ChatUiCheckTimer -= UnityEngine.Time.unscaledDeltaTime;
            if (m_ChatUiCheckTimer > 0f) return;
            m_ChatUiCheckTimer = 2f;
            bool wanted = m_ChatUiAllowed &&
                (Environment.GetEnvironmentVariable("CS2_CHAT_UI") == "true" || ChatUiFlagFileExists());
            if (wanted && chatWindow == null)
            {
                var host = new UnityEngine.GameObject("CS2MCP.ChatWindow");
                chatWindow = host.AddComponent<ChatWindowUGUI>();
                chatWindow.Bridge = this;
                m_ChatUiActive = true;
                Mod.Log.Info("chat ui: ChatWindow created (dynamic)");
            }
            else if (!wanted && chatWindow != null)
            {
                UnityEngine.Object.Destroy(chatWindow.gameObject);
                chatWindow = null;
                m_ChatUiActive = false;
                Mod.Log.Info("chat ui: ChatWindow removed (dynamic)");
            }
        }

        internal string CurrentCityName => m_Handlers.CurrentCityName;

        public ChatPanel OpenChat()
        {
            if (Chat == null) Chat = new ChatPanel(CurrentCityName);
            return Chat;
        }

        public void CloseChat()
        {
            if (chatWindow != null) UnityEngine.Object.Destroy(chatWindow.gameObject);
            chatWindow = null;
            Chat?.Dispose();
            Chat = null;
        }

        public void StopServer()
        {
            CloseChat();
            m_Server?.Stop();
            m_Server = null;
        }

        [Preserve]
        protected override void OnDestroy()
        {
            StopServer();
            if (Instance == this)
            {
                Instance = null;
            }
            base.OnDestroy();
        }
    }
}
