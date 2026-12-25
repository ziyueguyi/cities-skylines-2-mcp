using UnityEngine;

namespace CS2MCP
{
    public sealed class ChatWindow : MonoBehaviour
    {
        internal BridgeSystem Bridge;
        private Rect bounds = new Rect(40, 90, 460, 485);
        private string vertices = "";
        private string entities = "";
        private Vector2 scroll;
        private bool visible;
        private object lastMessage;
        private static bool firstGuiLogged;

        private void OnGUI()
        {
            if (!firstGuiLogged)
            {
                firstGuiLogged = true;
                CS2MCP.Mod.Log.Info("chat ui: OnGUI first frame, visible=" + visible);
            }
            if (Bridge == null) return;
            if (!visible)
            {
                if (GUI.Button(new Rect(20, 70, 110, 30), "CS2 MCP"))
                {
                    Bridge.OpenChat();
                    visible = true;
                }
                return;
            }
            if (Bridge.Chat != null)
                bounds = GUI.Window(8650, bounds, Draw, "CS2 MCP");
        }

        private void Draw(int id)
        {
            var panel = Bridge.Chat;
            GUILayout.BeginHorizontal();
            GUILayout.Label(panel.Status);
            if (GUILayout.Button(panel.Provider, GUILayout.Width(110)) && !panel.Busy)
                panel.Provider = panel.Provider == "CODEX" ? "WORKBUDDY" : "CODEX";
            if (GUILayout.Button("Hide", GUILayout.Width(60))) visible = false;
            GUILayout.EndHorizontal();
            if (panel.History.Count > 0 && lastMessage != panel.History[panel.History.Count - 1])
            {
                lastMessage = panel.History[panel.History.Count - 1];
                scroll.y = float.MaxValue;
            }
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(230));
            foreach (var item in panel.History)
            {
                var text = item["message"] ?? item["text"] ?? item["error"] ?? item["tool"];
                if (text != null) GUILayout.Label(item["type"] + "  " + text);
            }
            GUILayout.EndScrollView();
            panel.Draft = GUILayout.TextArea(panel.Draft, 4096, GUILayout.Height(55));
            GUILayout.BeginHorizontal();
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && panel.Connected && !panel.Busy && !panel.SelectionPending;
            if (GUILayout.Button("Send")) _ = panel.SendDraft(Bridge.CurrentCityName);
            GUI.enabled = enabled && panel.Busy;
            if (GUILayout.Button("Stop")) _ = panel.Stop();
            GUI.enabled = enabled;
            GUILayout.EndHorizontal();
            GUILayout.Label(panel.SelectionStatus);
            GUI.enabled = enabled && panel.Connected && !panel.Busy && !panel.SelectionPending;
            GUILayout.BeginHorizontal();
            GUILayout.Label("x,z", GUILayout.Width(70));
            vertices = GUILayout.TextField(vertices);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("id:version", GUILayout.Width(70));
            entities = GUILayout.TextField(entities);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Stay inside")) _ = panel.SetSelection(vertices, entities, true);
            if (GUILayout.Button("Clear")) _ = panel.SetSelection("", "", false);
            GUILayout.EndHorizontal();
            GUI.enabled = enabled;
            GUI.DragWindow(new Rect(0, 0, 460, 20));
        }
    }
}
