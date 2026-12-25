using System.Text.RegularExpressions;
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
        private Font m_CnFont;

        private void Awake()
        {
            // IMGUI's built-in font has no CJK glyphs; load one from the OS.
            try
            {
                m_CnFont = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimSun" }, 13);
            }
            catch
            {
                m_CnFont = null;
            }
        }

        private void OnGUI()
        {
            if (!firstGuiLogged)
            {
                firstGuiLogged = true;
                CS2MCP.Mod.Log.Info("chat ui: OnGUI first frame, visible=" + visible);
            }
            if (m_CnFont != null) GUI.skin.font = m_CnFont;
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
                bounds = GUI.Window(8650, bounds, Draw, "CS2 MCP 助手");
        }

        private void Draw(int id)
        {
            var panel = Bridge.Chat;
            GUILayout.BeginHorizontal();
            GUILayout.Label(Cn(panel.Status));
            if (GUILayout.Button(panel.Provider, GUILayout.Width(110)) && !panel.Busy)
                panel.Provider = panel.Provider == "CODEX" ? "WORKBUDDY" : "CODEX";
            if (GUILayout.Button("收起", GUILayout.Width(60))) visible = false;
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
                if (text != null) GUILayout.Label(Cn(item["type"]?.ToString()) + "  " + Cn(text.ToString()));
            }
            GUILayout.EndScrollView();
            panel.Draft = GUILayout.TextArea(panel.Draft, 4096, GUILayout.Height(55));
            GUILayout.BeginHorizontal();
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && panel.Connected && !panel.Busy && !panel.SelectionPending;
            if (GUILayout.Button("发送")) _ = panel.SendDraft(Bridge.CurrentCityName);
            GUI.enabled = enabled && panel.Busy;
            if (GUILayout.Button("停止")) _ = panel.Stop();
            GUI.enabled = enabled;
            GUILayout.EndHorizontal();
            GUILayout.Label(CnSelection(panel.SelectionStatus));
            GUI.enabled = enabled && panel.Connected && !panel.Busy && !panel.SelectionPending;
            GUILayout.BeginHorizontal();
            GUILayout.Label("顶点 x,z", GUILayout.Width(70));
            vertices = GUILayout.TextField(vertices);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("实体 id:版本", GUILayout.Width(70));
            entities = GUILayout.TextField(entities);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("限选区内")) _ = panel.SetSelection(vertices, entities, true);
            if (GUILayout.Button("清除")) _ = panel.SetSelection("", "", false);
            GUILayout.EndHorizontal();
            GUI.enabled = enabled;
            GUI.DragWindow(new Rect(0, 0, 460, 20));
        }

        private static string Cn(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            switch (s)
            {
                case "connected": return "已连接";
                case "connecting": return "连接中";
                case "reconnecting": return "重连中";
                case "disconnected": return "未连接";
                case "sending": return "发送中";
                case "running": return "执行中";
                case "agent_text": return "回复";
                case "tool_result": return "工具结果";
                case "tool_call": return "工具调用";
                case "provider_log": return "日志";
                case "completed": return "已完成";
                case "error": return "错误";
                case "selection_changed": return "选区变更";
                case "selection_error": return "选区错误";
                case "session_state": return "会话状态";
                case "stop_requested": return "已请求停止";
            }
            var m = Regex.Match(s, @"^Stay inside: (\d+) vertices?, (\d+) picked$");
            if (m.Success)
                return $"选区护栏：{m.Groups[1].Value} 个顶点，{m.Groups[2].Value} 个实体";
            return s;
        }

        private static string CnSelection(string s)
        {
            switch (s)
            {
                case "No selection": return "未设置选区";
                case "Use x,z pairs separated by spaces": return "顶点格式：x,z 用空格分隔（如 0,0 100,0 100,100）";
                case "Selection rejected": return "选区被拒绝";
            }
            return Cn(s);
        }
    }
}
