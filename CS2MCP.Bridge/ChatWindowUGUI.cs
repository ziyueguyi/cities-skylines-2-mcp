using System;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CS2MCP
{
    /// <summary>
    /// uGUI chat panel mirroring the WorkBuddy conversation. Replaces the IMGUI
    /// window: uGUI InputField supports IME, so the mayor can type Chinese.
    /// Progress arrives through the agent bridge event stream (chat replies and
    /// /announce progress feeds use the same session).
    /// </summary>
    public sealed class ChatWindowUGUI : MonoBehaviour
    {
        internal BridgeSystem Bridge;
        private Font m_CnFont;
        private GameObject m_Root;
        private Text m_Status, m_Log, m_Selection;
        private InputField m_Draft, m_Vertices, m_Entities;
        private Button m_Send, m_Stop, m_Provider;
        private Text m_ProviderLabel;
        private ScrollRect m_Scroll;
        private object m_LastMessage;
        private bool m_Visible;
        private bool m_InputFocused;
        private static readonly System.Text.RegularExpressions.Regex s_StayInside =
            new System.Text.RegularExpressions.Regex(@"^Stay inside: (\d+) vertices?, (\d+) picked$");

        // CS2 runs with the engine IME disabled, so the Chinese IME never activates.
        // Re-enable it while a text field is focused: prefer the Input System API and
        // fall back to associating an IMM32 context with the game window.
        [DllImport("imm32.dll")] private static extern IntPtr ImmGetContext(IntPtr hWnd);
        [DllImport("imm32.dll")] private static extern IntPtr ImmCreateContext();
        [DllImport("imm32.dll")] private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);
        [DllImport("imm32.dll")] private static extern bool ImmSetOpenStatus(IntPtr hIMC, bool open);
        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        private IntPtr m_Imc;
        private IntPtr m_OldImc;
        private static bool s_ImeApiLogged;

        private void EnableIme()
        {
            try
            {
                var t = typeof(UnityEngine.InputSystem.InputSystem);
                var prop = t.GetProperty("imeCompositionMode");
                if (prop != null)
                {
                    var enumType = prop.PropertyType;
                    prop.SetValue(null, System.Enum.Parse(enumType, "On"), null);
                    if (!s_ImeApiLogged) { Mod.Log.Info("chat ui: InputSystem imeCompositionMode=On"); s_ImeApiLogged = true; }
                }
            }
            catch (System.Exception e)
            {
                if (!s_ImeApiLogged) Mod.Log.Warn("chat ui: InputSystem ime API unavailable: " + e.Message);
            }
            try
            {
                var hwnd = GetActiveWindow() != IntPtr.Zero ? GetActiveWindow() : GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return;
                var imc = ImmGetContext(hwnd);
                if (imc == IntPtr.Zero)
                {
                    if (m_Imc == IntPtr.Zero) m_Imc = ImmCreateContext();
                    if (m_OldImc == IntPtr.Zero) m_OldImc = ImmAssociateContext(hwnd, m_Imc);
                    imc = m_Imc;
                }
                if (imc != IntPtr.Zero) ImmSetOpenStatus(imc, true);
                if (!s_ImeApiLogged) { Mod.Log.Info("chat ui: IMM32 context associated"); s_ImeApiLogged = true; }
            }
            catch (System.Exception e)
            {
                Mod.Log.Warn("chat ui: IMM32 associate failed: " + e.Message);
            }
        }

        private void DisableIme()
        {
            try
            {
                var t = typeof(UnityEngine.InputSystem.InputSystem);
                var prop = t.GetProperty("imeCompositionMode");
                if (prop != null)
                    prop.SetValue(null, System.Enum.Parse(prop.PropertyType, "Auto"), null);
            }
            catch { }
            try
            {
                var hwnd = GetActiveWindow() != IntPtr.Zero ? GetActiveWindow() : GetForegroundWindow();
                if (hwnd != IntPtr.Zero && m_OldImc != IntPtr.Zero)
                    ImmAssociateContext(hwnd, m_OldImc);
            }
            catch { }
        }

        private void Awake()
        {
            try
            {
                m_CnFont = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimSun" }, 13);
            }
            catch { m_CnFont = null; }
            BuildToggle();
            BuildPanel();
            SetVisible(false);
        }

        private void Update()
        {
            var panel = Bridge?.Chat;
            if (panel == null || !m_Visible) return;
            if (panel.History.Count > 0 && m_LastMessage != panel.History[panel.History.Count - 1])
            {
                m_LastMessage = panel.History[panel.History.Count - 1];
                RefreshLog(panel);
            }
            if (m_Status.text != Cn(panel.Status))
            {
                m_Status.text = Cn(panel.Status);
                var cs = panel.Status;
                m_Status.color = cs == "connected" ? new Color(0.55f, 0.85f, 0.6f)
                    : cs == "running" || cs == "sending" ? new Color(0.95f, 0.8f, 0.45f)
                    : cs.Contains("error") || cs == "disconnected" ? new Color(0.95f, 0.5f, 0.45f)
                    : Color.white;
            }
            if (m_Selection.text != CnSelection(panel.SelectionStatus))
                m_Selection.text = CnSelection(panel.SelectionStatus);
            if (m_Provider != null && m_ProviderLabel != null && m_ProviderLabel.text != panel.Provider)
                m_ProviderLabel.text = panel.Provider;
            if (m_Send != null) m_Send.interactable = panel.Connected && !panel.Busy && !panel.SelectionPending;
            if (m_Stop != null) m_Stop.interactable = panel.Busy;
            if (m_Draft != null && panel.Draft != m_Draft.text) m_Draft.text = panel.Draft ?? "";
            bool focused = m_Draft != null && m_Draft.isFocused;
            if (focused != m_InputFocused)
            {
                m_InputFocused = focused;
                if (focused) EnableIme(); else DisableIme();
            }
        }

        private void RefreshLog(ChatPanel panel)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var item in panel.History)
            {
                var text = item["message"] ?? item["text"] ?? item["error"] ?? item["tool"];
                if (text != null) sb.AppendLine(Cn(item["type"]?.ToString()) + "  " + Cn(text.ToString()));
            }
            m_Log.text = sb.ToString();
            Canvas.ForceUpdateCanvases();
            m_Scroll.verticalNormalizedPosition = 0f;
        }

        // ------------------------------------------------------------------
        // UI construction (pure runtime, no assets)
        // ------------------------------------------------------------------

        private void BuildToggle()
        {
            // uGUI clicks need a GraphicRaycaster on the canvas and an EventSystem
            // to route the pointer; CS2 is a UI Toolkit game, so provide our own.
            var canvas = new GameObject("CS2MCP.UI", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.GetComponent<Canvas>().sortingOrder = 30000;
            DontDestroyOnLoad(canvas);
            if (EventSystem.current == null)
            {
                var esGo = new GameObject("CS2MCP.EventSystem", typeof(EventSystem));
                try { esGo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>(); }
                catch { esGo.AddComponent<StandaloneInputModule>(); }
                DontDestroyOnLoad(esGo);
            }

            var go = new GameObject("OpenChat", typeof(RectTransform), typeof(Image), typeof(Button));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(canvas.transform, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(20f, -70f);
            rt.sizeDelta = new Vector2(110f, 30f);
            go.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.85f);
            var label = MakeText(go.transform, "Label", 14, TextAnchor.MiddleCenter);
            Stretch(label.rectTransform, 2, 1);
            label.text = "CS2 MCP";
            go.GetComponent<Button>().onClick.AddListener(() =>
            {
                if (Bridge == null) return;
                Bridge.OpenChat();
                SetVisible(!m_Visible);
            });
        }

        private void BuildPanel()
        {
            var canvas = GameObject.Find("CS2MCP.UI").transform;
            var go = new GameObject("Panel", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(canvas, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(40f, -110f);
            rt.sizeDelta = new Vector2(470f, 490f);
            go.GetComponent<Image>().color = new Color(0.08f, 0.10f, 0.16f, 0.97f);
            var layout = go.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(10, 10, 0, 10);
            layout.spacing = 5f;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            m_Root = go;

            // Title bar
            var title = new GameObject("TitleBar", typeof(RectTransform), typeof(Image));
            var trt = title.GetComponent<RectTransform>();
            trt.SetParent(go.transform, false);
            title.GetComponent<Image>().color = new Color(0.14f, 0.18f, 0.28f, 1f);
            Le(title, null, 34, 1f, null);
            var titleText = MakeText(title.transform, "Title", 15, TextAnchor.MiddleLeft);
            Stretch(titleText.rectTransform, 10, 4);
            titleText.text = "◆ CS2 MCP 助手";
            titleText.color = new Color(0.62f, 0.83f, 1f);
            titleText.fontStyle = FontStyle.Bold;

            // Row 1: status + provider + hide
            var row1 = NewRow(go.transform);
            m_Status = MakeText(row1.transform, "Status", 13, TextAnchor.MiddleLeft);
            Le(m_Status.gameObject, null, 24, 1f, null);
            m_Provider = MakeButton(row1.transform, "WORKBUDDY", 105);
            m_Provider.GetComponent<Image>().color = new Color(0.19f, 0.27f, 0.40f, 1f);
            m_ProviderLabel = m_Provider.GetComponentInChildren<Text>();
            m_Provider.onClick.AddListener(() =>
            {
                var panel = Bridge?.Chat;
                if (panel == null || panel.Busy) return;
                panel.Provider = panel.Provider == "CODEX" ? "WORKBUDDY" : "CODEX";
            });
            var hide = MakeButton(row1.transform, "收起", 50);
            hide.GetComponent<Image>().color = new Color(0.24f, 0.27f, 0.34f, 1f);
            hide.onClick.AddListener(() => SetVisible(false));

            // Message log
            var scrollGo = new GameObject("Log", typeof(RectTransform), typeof(Image), typeof(ScrollRect));
            var srt = scrollGo.GetComponent<RectTransform>();
            srt.SetParent(go.transform, false);
            Le(scrollGo, null, null, 1f, 1f).minHeight = 140f;
            scrollGo.GetComponent<Image>().color = new Color(0.07f, 0.09f, 0.15f, 0.95f);
            m_Scroll = scrollGo.GetComponent<ScrollRect>();
            m_Scroll.horizontal = false;
            m_Scroll.vertical = true;
            m_Scroll.movementType = ScrollRect.MovementType.Clamped;
            m_Scroll.scrollSensitivity = 24f;

            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(Mask));
            var vp = viewport.GetComponent<RectTransform>();
            vp.SetParent(scrollGo.transform, false);
            Stretch(vp, 0, 0);
            viewport.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            viewport.GetComponent<Mask>().showMaskGraphic = false;
            m_Scroll.viewport = vp;

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            var ct = content.GetComponent<RectTransform>();
            ct.SetParent(vp.transform, false);
            ct.anchorMin = new Vector2(0f, 1f);
            ct.anchorMax = new Vector2(1f, 1f);
            ct.pivot = new Vector2(0f, 1f);
            var clg = content.GetComponent<VerticalLayoutGroup>();
            clg.childForceExpandWidth = true;
            clg.childControlWidth = true;
            clg.childControlHeight = true;
            clg.spacing = 2f;
            content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            m_Scroll.content = ct;

            m_Log = MakeText(content.transform, "Lines", 12, TextAnchor.UpperLeft);
            m_Log.color = new Color(0.88f, 0.90f, 0.95f);
            m_Log.lineSpacing = 1.1f;

            // Draft input (IME-capable)
            m_Draft = MakeInput(go.transform, 60f);
            m_Draft.onValueChanged.AddListener(v => { if (Bridge.Chat != null) Bridge.Chat.Draft = v; });

            // Row: send / stop
            var rowSend = NewRow(go.transform);
            m_Send = MakeButton(rowSend.transform, "发送", 0);
            m_Send.GetComponent<Image>().color = new Color(0.27f, 0.47f, 0.78f, 1f);
            Le(m_Send.gameObject, null, 30, 1f, null);
            m_Send.onClick.AddListener(() =>
            {
                var panel = Bridge?.Chat;
                if (panel == null) return;
                _ = panel.SendDraft(Bridge.CurrentCityName);
            });
            m_Stop = MakeButton(rowSend.transform, "停止", 0);
            m_Stop.GetComponent<Image>().color = new Color(0.52f, 0.24f, 0.24f, 1f);
            Le(m_Stop.gameObject, null, 30, 1f, null);
            m_Stop.onClick.AddListener(() => Bridge?.Chat?.Stop());

            // Selection status
            m_Selection = MakeText(go.transform, "SelStatus", 12, TextAnchor.MiddleLeft);
            Le(m_Selection.gameObject, null, 20, 1f, null);
            m_Selection.color = new Color(0.85f, 0.85f, 0.7f);

            // Row: vertices
            var rowV = NewRow(go.transform);
            var lv = MakeText(rowV.transform, "Lv", 13, TextAnchor.MiddleLeft);
            lv.text = "顶点 x,z";
            Le(lv.gameObject, 70, 26, null, null);
            m_Vertices = MakeInput(rowV.transform, 26f);

            // Row: entities
            var rowE = NewRow(go.transform);
            var le = MakeText(rowE.transform, "Le", 13, TextAnchor.MiddleLeft);
            le.text = "实体 id:v";
            Le(le.gameObject, 70, 26, null, null);
            m_Entities = MakeInput(rowE.transform, 26f);

            // Row: stay inside / clear
            var rowS = NewRow(go.transform);
            var inside = MakeButton(rowS.transform, "限选区内", 0);
            inside.GetComponent<Image>().color = new Color(0.18f, 0.42f, 0.38f, 1f);
            Le(inside.gameObject, null, 30, 1f, null);
            inside.onClick.AddListener(() =>
            {
                var panel = Bridge?.Chat;
                if (panel == null) return;
                _ = panel.SetSelection(m_Vertices.text, m_Entities.text, true);
            });
            var clear = MakeButton(rowS.transform, "清除", 0);
            clear.GetComponent<Image>().color = new Color(0.28f, 0.30f, 0.38f, 1f);
            Le(clear.gameObject, null, 30, 1f, null);
            clear.onClick.AddListener(() =>
            {
                var panel = Bridge?.Chat;
                if (panel == null) return;
                _ = panel.SetSelection("", "", false);
                m_Vertices.text = "";
                m_Entities.text = "";
            });
        }

        private void SetVisible(bool visible)
        {
            m_Visible = visible;
            if (m_Root != null) m_Root.SetActive(visible);
        }

        // ------------------------------------------------------------------
        // Translation helpers
        // ------------------------------------------------------------------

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
                case "agent_text": return "进度";
                case "tool_result": return "工具结果";
                case "tool_call": return "工具调用";
                case "provider_log": return "日志";
                case "completed": return "已完成";
                case "error": return "错误";
                case "selection_changed": return "选区变更";
                case "selection_error": return "选区错误";
                case "session_state": return "会话状态";
                case "stop_requested": return "已请求停止";
                case "user_message": return "指令";
            }
            var m = s_StayInside.Match(s);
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

        // ------------------------------------------------------------------
        // Small uGUI helpers
        // ------------------------------------------------------------------

        private static LayoutElement Le(GameObject go, float? width, float? height, float? flexW, float? flexH)
        {
            var le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            if (width.HasValue) le.minWidth = width.Value;
            if (height.HasValue) le.preferredHeight = height.Value;
            if (flexW.HasValue) le.flexibleWidth = flexW.Value;
            if (flexH.HasValue) le.flexibleHeight = flexH.Value;
            return le;
        }

        private GameObject NewRow(Transform parent)
        {
            var go = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            var hg = go.GetComponent<HorizontalLayoutGroup>();
            hg.spacing = 4f;
            hg.childForceExpandWidth = false;
            hg.childForceExpandHeight = false;
            hg.childControlWidth = true;
            hg.childControlHeight = false;
            Le(go, null, 30, 1f, null);
            return go;
        }

        private Text MakeText(Transform parent, string name, int size, TextAnchor anchor)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = FontForPanel();
            t.fontSize = size;
            t.color = Color.white;
            t.alignment = anchor;
            t.supportRichText = false;
            return t;
        }

        private Button MakeButton(Transform parent, string label, float width)
        {
            var go = new GameObject("Btn_" + label, typeof(RectTransform), typeof(Image), typeof(Button));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            go.GetComponent<Image>().color = new Color(0.23f, 0.35f, 0.52f, 1f);
            var button = go.GetComponent<Button>();
            var labelObj = MakeText(go.transform, "Label", 13, TextAnchor.MiddleCenter);
            Stretch(labelObj.rectTransform, 2, 1);
            labelObj.text = label;
            button.targetGraphic = go.GetComponent<Image>();
            if (width > 0) Le(go, width, 30, null, null);
            return button;
        }

        private InputField MakeInput(Transform parent, float height)
        {
            var go = new GameObject("Input", typeof(RectTransform), typeof(Image), typeof(InputField));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            go.GetComponent<Image>().color = new Color(0.10f, 0.13f, 0.20f, 1f);
            Le(go, null, height, 1f, null);
            var field = go.GetComponent<InputField>();

            var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
            var trt = textGo.GetComponent<RectTransform>();
            trt.SetParent(go.transform, false);
            Stretch(trt, 6, 3);
            var t = textGo.GetComponent<Text>();
            t.font = FontForPanel();
            t.fontSize = 13;
            t.color = Color.white;
            t.alignment = TextAnchor.UpperLeft;
            t.supportRichText = false;

            var phGo = new GameObject("Placeholder", typeof(RectTransform), typeof(Text));
            var prt = phGo.GetComponent<RectTransform>();
            prt.SetParent(go.transform, false);
            Stretch(prt, 6, 3);
            var ph = phGo.GetComponent<Text>();
            ph.font = FontForPanel();
            ph.fontSize = 13;
            ph.color = new Color(1f, 1f, 1f, 0.4f);
            ph.alignment = TextAnchor.UpperLeft;
            ph.text = "输入中文或英文指令，Enter 发送";

            field.textComponent = t;
            field.placeholder = ph;
            field.lineType = InputField.LineType.MultiLineNewline;
            return field;
        }

        private static void Stretch(RectTransform rt, float dx, float dy)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(dx, dy);
            rt.offsetMax = new Vector2(-dx, -dy);
        }

        private Font FontForPanel()
        {
            if (m_CnFont != null) return m_CnFont;
            try { return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); }
            catch { return Resources.GetBuiltinResource<Font>("Arial.ttf"); }
        }
    }
}
