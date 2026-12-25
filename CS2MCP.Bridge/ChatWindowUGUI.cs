using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CS2MCP
{
    /// <summary>
    /// uGUI chat panel mirroring the WorkBuddy conversation. Runtime-built Canvas
    /// (no assets): rounded sprites drawn into textures, IME-capable InputField,
    /// Enter-to-send, and progress from the agent bridge event stream.
    /// </summary>
    public sealed class ChatWindowUGUI : MonoBehaviour
    {
        internal BridgeSystem Bridge;
        private Font m_CnFont;
        private Sprite m_Rounded;
        private GameObject m_Root;
        private Text m_Status, m_Log;
        private InputField m_Draft;
        private Button m_Send, m_Stop;
        private Text m_ProviderLabel;
        private ScrollRect m_Scroll;
        private object m_LastMessage;
        private bool m_Visible;
        private bool m_InputFocused;
        private static bool s_ImeApiLogged;

        private void Awake()
        {
            try
            {
                m_CnFont = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimSun" }, 13);
            }
            catch { m_CnFont = null; }
            m_Rounded = MakeRoundedSprite(96, 12);
            BuildToggle();
            BuildPanel();
            SetVisible(false);
        }

        /// <summary>A rounded-rectangle sprite with a 9-slice border, so any size stays round.</summary>
        private static Sprite MakeRoundedSprite(int size, int radius)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            float r = radius, steps = 2f;
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float fx = x + 0.5f, fy = y + 0.5f;
                    float cx = Mathf.Clamp(fx, r, size - r);
                    float cz = Mathf.Clamp(fy, r, size - r);
                    float dist = Vector2.Distance(new Vector2(fx, fy), new Vector2(cx, cz));
                    float a = dist <= r - steps ? 1f : dist >= r + steps ? 0f : 1f - (dist - (r - steps)) / (2f * steps);
                    pixels[y * size + x] = Color.Lerp(Color.clear, Color.white, a);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            var sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f),
                100f, 0u, SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius));
            sprite.name = "CS2MCP_Rounded";
            return sprite;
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
            var statusText = Cn(panel.Status) + (panel.Connected
                ? (panel.GameBridgeOk ? " · 桥接正常" : " · 桥接断开") : "");
            if (m_Status.text != statusText)
            {
                m_Status.text = statusText;
                var cs = panel.Status;
                m_Status.color = cs == "connected" ? new Color(0.55f, 0.85f, 0.6f)
                    : cs == "running" || cs == "sending" ? new Color(0.95f, 0.8f, 0.45f)
                    : cs.Contains("error") || cs == "disconnected" ? new Color(0.95f, 0.5f, 0.45f)
                    : Color.white;
            }
            if (m_ProviderLabel != null && m_ProviderLabel.text != panel.Provider)
                m_ProviderLabel.text = panel.Provider;
            if (m_Send != null) m_Send.interactable = panel.Connected && !panel.Busy;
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

        private void SendFromPanel()
        {
            var panel = Bridge?.Chat;
            if (panel == null) return;
            if (string.IsNullOrWhiteSpace(panel.Draft)) return;
            _ = panel.SendDraft(Bridge.CurrentCityName);
            if (m_Draft != null) m_Draft.text = panel.Draft ?? "";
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
            rt.sizeDelta = new Vector2(96f, 26f);
            var img = go.GetComponent<Image>();
            img.sprite = m_Rounded;
            img.type = Image.Type.Sliced;
            img.color = new Color(0.10f, 0.13f, 0.21f, 0.85f);
            var label = MakeText(go.transform, "Label", 12, TextAnchor.MiddleCenter);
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
            rt.sizeDelta = new Vector2(400f, 400f);
            var pimg = go.GetComponent<Image>();
            pimg.sprite = m_Rounded;
            pimg.type = Image.Type.Sliced;
            pimg.color = new Color(0.07f, 0.09f, 0.15f, 0.78f);
            var layout = go.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(10, 10, 0, 10);
            layout.spacing = 6f;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            m_Root = go;

            // Title bar: title + connection status + provider (from the connected agent) + hide
            var title = new GameObject("TitleBar", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup));
            var trt = title.GetComponent<RectTransform>();
            trt.SetParent(go.transform, false);
            var timg = title.GetComponent<Image>();
            timg.sprite = m_Rounded;
            timg.type = Image.Type.Sliced;
            timg.color = new Color(0.13f, 0.17f, 0.27f, 0.92f);
            Le(title, null, 30, 1f, null);
            var tlg = title.GetComponent<HorizontalLayoutGroup>();
            tlg.padding = new RectOffset(12, 8, 0, 0);
            tlg.spacing = 8f;
            tlg.childForceExpandWidth = false;
            tlg.childForceExpandHeight = true;
            tlg.childControlWidth = true;
            tlg.childControlHeight = true;
            tlg.childAlignment = TextAnchor.MiddleCenter;
            var titleText = MakeText(title.transform, "Title", 14, TextAnchor.MiddleLeft);
            Le(titleText.gameObject, null, null, 1f, null);
            titleText.text = "◆ CS2 MCP 助手";
            titleText.color = new Color(0.62f, 0.83f, 1f);
            titleText.fontStyle = FontStyle.Bold;
            m_Status = MakeText(title.transform, "Status", 11, TextAnchor.MiddleRight);
            m_ProviderLabel = MakeText(title.transform, "Provider", 11, TextAnchor.MiddleRight);
            Le(m_ProviderLabel.gameObject, 74, null, null, null);
            m_ProviderLabel.color = new Color(0.7f, 0.78f, 0.92f);
            var hide = MakeButton(title.transform, "收起", 42);
            hide.onClick.AddListener(() => SetVisible(false));

            // Message log
            var scrollGo = new GameObject("Log", typeof(RectTransform), typeof(Image), typeof(ScrollRect));
            var srt = scrollGo.GetComponent<RectTransform>();
            srt.SetParent(go.transform, false);
            Le(scrollGo, null, null, 1f, 1f).minHeight = 120f;
            var simg = scrollGo.GetComponent<Image>();
            simg.sprite = m_Rounded;
            simg.type = Image.Type.Sliced;
            simg.color = new Color(0.05f, 0.07f, 0.12f, 0.55f);
            m_Scroll = scrollGo.GetComponent<ScrollRect>();
            m_Scroll.horizontal = false;
            m_Scroll.vertical = true;
            m_Scroll.movementType = ScrollRect.MovementType.Clamped;
            m_Scroll.scrollSensitivity = 24f;

            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(Mask));
            var vp = viewport.GetComponent<RectTransform>();
            vp.SetParent(scrollGo.transform, false);
            Stretch(vp, 4, 4);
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

            // Draft input + vertical send/stop column on the right
            var rowBottom = new GameObject("RowBottom", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            var rbrt = rowBottom.GetComponent<RectTransform>();
            rbrt.SetParent(go.transform, false);
            var rbhg = rowBottom.GetComponent<HorizontalLayoutGroup>();
            rbhg.spacing = 5f;
            rbhg.childForceExpandWidth = false;
            rbhg.childForceExpandHeight = false;
            rbhg.childControlWidth = true;
            rbhg.childControlHeight = true;
            Le(rowBottom, null, 48, 1f, null);

            m_Draft = MakeInput(rowBottom.transform, 44f, "输入中文或英文，Enter 发送");
            Le(m_Draft.gameObject, null, null, 1f, 1f);
            m_Draft.onValueChanged.AddListener(v => { if (Bridge.Chat != null) Bridge.Chat.Draft = v; });
            m_Draft.onSubmit.AddListener(_ => SendFromPanel());

            var col = new GameObject("BtnCol", typeof(RectTransform), typeof(VerticalLayoutGroup));
            var colrt = col.GetComponent<RectTransform>();
            colrt.SetParent(rowBottom.transform, false);
            var cvlg = col.GetComponent<VerticalLayoutGroup>();
            cvlg.spacing = 2f;
            cvlg.childForceExpandWidth = true;
            cvlg.childForceExpandHeight = true;
            cvlg.childControlWidth = true;
            cvlg.childControlHeight = true;
            Le(col, 54, null, null, 1f);

            m_Send = MakeButton(col.transform, "发送", 0);
            m_Send.GetComponent<Image>().color = new Color(0.24f, 0.42f, 0.70f, 0.92f);
            m_Send.onClick.AddListener(SendFromPanel);
            m_Stop = MakeButton(col.transform, "停止", 0);
            m_Stop.GetComponent<Image>().color = new Color(0.45f, 0.22f, 0.22f, 0.92f);
            m_Stop.onClick.AddListener(() => Bridge?.Chat?.Stop());
        }

        private void SetVisible(bool visible)
        {
            m_Visible = visible;
            if (m_Root != null) m_Root.SetActive(visible);
        }

        // ------------------------------------------------------------------
        // IME re-enable (CS2 ships with the engine IME disabled)
        // ------------------------------------------------------------------

        [DllImport("imm32.dll")] private static extern IntPtr ImmGetContext(IntPtr hWnd);
        [DllImport("imm32.dll")] private static extern IntPtr ImmCreateContext();
        [DllImport("imm32.dll")] private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);
        [DllImport("imm32.dll")] private static extern bool ImmSetOpenStatus(IntPtr hIMC, bool open);
        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        private IntPtr m_Imc;
        private IntPtr m_OldImc;

        private void EnableIme()
        {
            try
            {
                var prop = typeof(UnityEngine.InputSystem.InputSystem).GetProperty("imeCompositionMode");
                if (prop != null)
                {
                    prop.SetValue(null, Enum.Parse(prop.PropertyType, "On"), null);
                    if (!s_ImeApiLogged) { Mod.Log.Info("chat ui: InputSystem imeCompositionMode=On"); s_ImeApiLogged = true; }
                }
            }
            catch (Exception e)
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
            catch (Exception e)
            {
                Mod.Log.Warn("chat ui: IMM32 associate failed: " + e.Message);
            }
        }

        private void DisableIme()
        {
            try
            {
                var prop = typeof(UnityEngine.InputSystem.InputSystem).GetProperty("imeCompositionMode");
                if (prop != null)
                    prop.SetValue(null, Enum.Parse(prop.PropertyType, "Auto"), null);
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
            return s;
        }

        private static string CnSelection(string s)
        {
            switch (s)
            {
                case "No selection": return "未设置选区（施工不受限）";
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
            hg.spacing = 5f;
            hg.childForceExpandWidth = false;
            hg.childForceExpandHeight = false;
            hg.childControlWidth = true;
            hg.childControlHeight = false;
            hg.childAlignment = TextAnchor.MiddleLeft;
            Le(go, null, 24, 1f, null);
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
            var go = new GameObject("Btn", typeof(RectTransform), typeof(Image), typeof(Button));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.sprite = m_Rounded;
            img.type = Image.Type.Sliced;
            img.color = new Color(0.20f, 0.28f, 0.42f, 0.92f);
            var button = go.GetComponent<Button>();
            button.targetGraphic = img;
            var labelObj = MakeText(go.transform, "Label", 12, TextAnchor.MiddleCenter);
            Stretch(labelObj.rectTransform, 2, 1);
            labelObj.text = label;
            if (width > 0) Le(go, width, 24, null, null);
            return button;
        }

        private InputField MakeInput(Transform parent, float height, string placeholderText)
        {
            var go = new GameObject("Input", typeof(RectTransform), typeof(Image), typeof(InputField));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.sprite = m_Rounded;
            img.type = Image.Type.Sliced;
            img.color = new Color(0.10f, 0.13f, 0.20f, 0.85f);
            Le(go, null, height, 1f, null);
            var field = go.GetComponent<InputField>();

            var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
            var trt = textGo.GetComponent<RectTransform>();
            trt.SetParent(go.transform, false);
            Stretch(trt, 8, 3);
            var t = textGo.GetComponent<Text>();
            t.font = FontForPanel();
            t.fontSize = 12;
            t.color = Color.white;
            t.alignment = TextAnchor.UpperLeft;
            t.supportRichText = false;

            var phGo = new GameObject("Placeholder", typeof(RectTransform), typeof(Text));
            var prt = phGo.GetComponent<RectTransform>();
            prt.SetParent(go.transform, false);
            Stretch(prt, 8, 3);
            var ph = phGo.GetComponent<Text>();
            ph.font = FontForPanel();
            ph.fontSize = 12;
            ph.color = new Color(1f, 1f, 1f, 0.4f);
            ph.alignment = TextAnchor.UpperLeft;
            ph.text = placeholderText;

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
