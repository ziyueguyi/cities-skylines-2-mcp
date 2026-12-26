using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CS2MCP
{
    /// <summary>
    /// uGUI chat panel mirroring the WorkBuddy conversation. Runtime-built Canvas
    /// (no assets) with a hand-anchored layout (no nested layout groups), rounded
    /// sprites drawn into textures, an IME-capable InputField and Enter-to-send.
    /// </summary>
    public sealed class ChatWindowUGUI : MonoBehaviour
    {
        internal BridgeSystem Bridge;
        private Font m_CnFont;
        private Sprite m_Rounded;
        private Sprite m_Circle;
        private GameObject m_Root;
        private Text m_Status, m_Log, m_ShotCaption;
        private RawImage m_Shot;
        private RectTransform m_LogRt, m_ShotRt, m_ChipsRt, m_DraftRt, m_SendRt, m_StopRt;
        private Text m_ProviderLabel;
        private InputField m_Draft;
        private Button m_Send, m_Stop;
        private Text m_ProviderLabel2;
        private ScrollRect m_Scroll;
        private object m_LastMessage;
        private Texture2D m_LastShot;
        private bool m_Visible;
        private bool m_InputFocused;

        private void Awake()
        {
            try
            {
                m_CnFont = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimSun" }, 13);
            }
            catch { m_CnFont = null; }
            m_Rounded = MakeRoundedSprite(96, 12);
            m_Circle = MakeRoundedSprite(96, 46); // near-full radius -> circle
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
            var shot = BridgeSystem.LastScreenshotTexture;
            if (shot != null && shot != m_LastShot)
            {
                m_LastShot = shot;
                m_Shot.texture = shot;
                m_Shot.color = Color.white;
                m_ShotCaption.text = "📷 " + (BridgeSystem.LastScreenshotPath ?? "");
                Relayout();
            }
            if (m_ProviderLabel.text != panel.Provider)
                m_ProviderLabel.text = panel.Provider;
            if (m_Send != null) m_Send.interactable = panel.Connected && !panel.Busy;
            if (m_Stop != null) m_Stop.interactable = panel.Busy;
            if (m_Draft != null && panel.Draft != m_Draft.text) m_Draft.text = panel.Draft ?? "";
            bool focused = m_Draft != null && m_Draft.isFocused;
            if (focused != m_InputFocused)
            {
                m_InputFocused = focused;
                SetGameInputFocus(focused);
            }
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (focused && kb != null && kb.enterKey.wasPressedThisFrame && !kb.shiftKey.isPressed)
                SendFromPanel();
        }

        /// <summary>Reflow the hand-anchored regions: the log takes what the text
        /// needs (clamped), the shot area collapses when empty, and the panel
        /// height follows so no dead space is left below the content.</summary>
        private void Relayout()
        {
            if (m_Log == null || m_Root == null) return;
            Canvas.ForceUpdateCanvases();
            float logH = Mathf.Clamp(m_Log.preferredHeight + 8f, 46f, 300f);
            bool hasShot = m_LastShot != null;
            float y = 38f;
            SetRegion(m_LogRt, y, logH); y += logH + 6f;
            m_ShotRt.gameObject.SetActive(hasShot);
            if (hasShot)
            {
                SetRegion(m_ShotRt, y, 94f); y += 94f + 6f;
            }
            SetRegion(m_ChipsRt, y, 24f); y += 30f;
            SetRegion(m_DraftRt, y, 48f);
            m_SendRt.anchoredPosition = new Vector2(-10f, -y);
            m_StopRt.anchoredPosition = new Vector2(-10f, -(y + 24f));
            y += 58f;
            ((RectTransform)m_Root.transform).sizeDelta = new Vector2(430f, y);
        }

        private static void SetRegion(RectTransform rt, float top, float height)
        {
            rt.offsetMin = new Vector2(rt.offsetMin.x, -(top + height));
            rt.offsetMax = new Vector2(rt.offsetMax.x, -top);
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
            float h = Mathf.Max(30f, m_Log.preferredHeight + 10f);
            var ct = m_Scroll.content;
            ct.sizeDelta = new Vector2(0f, h);
            var trt = m_Log.rectTransform;
            trt.offsetMin = new Vector2(0f, -h);
            trt.offsetMax = new Vector2(0f, 0f);
            Canvas.ForceUpdateCanvases();
            m_Scroll.verticalNormalizedPosition = 0f;
            Relayout();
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
        // UI construction: hand-anchored regions (no layout groups)
        // ------------------------------------------------------------------

        /// <summary>Create a child rect spanning the panel width, between the given
        /// distances from the panel top (panel is 430x430, anchored top-left).</summary>
        private static RectTransform Region(Transform parent, string name, float top, float bottom, float left, float right)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.offsetMin = new Vector2(left, -bottom);
            rt.offsetMax = new Vector2(-right, -top);
            return rt;
        }

        private static RectTransform AnchorTopRight(Transform parent, string name, float top, float height, float right, float width)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(-right, -top);
            rt.sizeDelta = new Vector2(width, height);
            return rt;
        }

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
            // Circular button in the right-edge icon column (above the game's own
            // round buttons, clear of the bottom bar).
            rt.anchorMin = rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(1f, 0f);
            rt.anchoredPosition = new Vector2(-16f, 370f);
            rt.sizeDelta = new Vector2(44f, 44f);
            var img = go.GetComponent<Image>();
            img.sprite = m_Circle;
            img.color = new Color(0.10f, 0.13f, 0.21f, 0.88f);
            var label = MakeText(go.transform, "Label", 11, TextAnchor.MiddleCenter);
            Stretch(label.rectTransform, 4, 1);
            label.text = "CS2\nMCP";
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
            var go = new GameObject("Panel", typeof(RectTransform), typeof(Image));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(canvas.transform, false);
            rt.anchorMin = rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(1f, 0f);
            rt.anchoredPosition = new Vector2(-120f, 160f);
            rt.sizeDelta = new Vector2(430f, 440f);
            var pimg = go.GetComponent<Image>();
            pimg.sprite = m_Rounded;
            pimg.type = Image.Type.Sliced;
            pimg.color = new Color(0.07f, 0.09f, 0.15f, 0.62f);
            m_Root = go;

            // Title bar: title + connection status + provider (from the agent) + hide
            var title = Region(go.transform, "TitleBar", 2f, 32f, 8f, 8f);
            var timg = title.gameObject.AddComponent<Image>();
            timg.sprite = m_Rounded;
            timg.type = Image.Type.Sliced;
            timg.color = new Color(0.13f, 0.17f, 0.27f, 0.75f);
            var titleText = MakeText(title, "Title", 14, TextAnchor.MiddleLeft);
            var ttrt = titleText.rectTransform;
            ttrt.anchorMin = new Vector2(0f, 0f);
            ttrt.anchorMax = new Vector2(0.52f, 1f);
            ttrt.offsetMin = new Vector2(10f, 0f);
            ttrt.offsetMax = new Vector2(0f, 0f);
            titleText.text = "◆ CS2 MCP 助手";
            titleText.color = new Color(0.62f, 0.83f, 1f);
            titleText.fontStyle = FontStyle.Bold;
            m_Status = MakeText(title, "Status", 11, TextAnchor.MiddleRight);
            var srt = m_Status.rectTransform;
            srt.anchorMin = new Vector2(0.52f, 0f);
            srt.anchorMax = new Vector2(0.78f, 1f);
            srt.offsetMin = new Vector2(0f, 2f);
            srt.offsetMax = new Vector2(0f, -2f);
            m_ProviderLabel = MakeText(title, "Provider", 11, TextAnchor.MiddleRight);
            var prt = m_ProviderLabel.rectTransform;
            prt.anchorMin = new Vector2(0.78f, 0f);
            prt.anchorMax = new Vector2(0.88f, 1f);
            prt.offsetMin = new Vector2(0f, 2f);
            prt.offsetMax = new Vector2(0f, -2f);
            m_ProviderLabel.color = new Color(0.7f, 0.78f, 0.92f);
            var hide = MakeButton(title, "收起");
            var hrt = hide.GetComponent<RectTransform>();
            hrt.anchorMin = new Vector2(0.88f, 0f);
            hrt.anchorMax = new Vector2(1f, 1f);
            hrt.offsetMin = new Vector2(0f, 3f);
            hrt.offsetMax = new Vector2(-2f, -3f);
            hide.onClick.AddListener(() => SetVisible(false));
            title.gameObject.AddComponent<DragMove>().target = rt;

            // Message log
            var log = Region(go.transform, "Log", 38f, 230f, 10f, 10f);
            m_LogRt = log;
            var logImg = log.gameObject.AddComponent<Image>();
            logImg.sprite = m_Rounded;
            logImg.type = Image.Type.Sliced;
            logImg.color = new Color(0.05f, 0.07f, 0.12f, 0.4f);
            m_Scroll = log.gameObject.AddComponent<ScrollRect>();
            m_Scroll.horizontal = false;
            m_Scroll.vertical = true;
            m_Scroll.movementType = ScrollRect.MovementType.Clamped;
            m_Scroll.scrollSensitivity = 24f;

            // RectMask2D instead of Mask: the stencil-based Mask drops every child
            // when the game's render pipeline has no stencil buffer, which blanked
            // the whole log area.
            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
            var vp = viewport.GetComponent<RectTransform>();
            vp.SetParent(log, false);
            Stretch(vp, 2, 2);
            m_Scroll.viewport = vp;

            var content = new GameObject("Content", typeof(RectTransform));
            var ct = content.GetComponent<RectTransform>();
            ct.SetParent(vp.transform, false);
            ct.anchorMin = new Vector2(0f, 1f);
            ct.anchorMax = new Vector2(1f, 1f);
            ct.pivot = new Vector2(0f, 1f);
            m_Scroll.content = ct;

            m_Log = MakeText(content.transform, "Lines", 12, TextAnchor.UpperLeft);
            m_Log.color = new Color(0.88f, 0.90f, 0.95f);
            m_Log.lineSpacing = 1.1f;
            var lrt = m_Log.rectTransform;
            lrt.anchorMin = new Vector2(0f, 1f);
            lrt.anchorMax = new Vector2(1f, 1f);
            lrt.pivot = new Vector2(0f, 1f);
            lrt.offsetMin = new Vector2(0f, -30f);
            lrt.offsetMax = new Vector2(0f, 0f);

            // Screenshot mirror: the latest capture shows here with its file path.
            var shot = Region(go.transform, "Shot", 236f, 330f, 10f, 10f);
            m_ShotRt = shot;
            m_Shot = shot.gameObject.AddComponent<RawImage>();
            m_Shot.color = new Color(1f, 1f, 1f, 0f);
            m_ShotCaption = MakeText(shot, "ShotPath", 10, TextAnchor.LowerLeft);
            var scpt = m_ShotCaption.rectTransform;
            scpt.anchorMin = new Vector2(0f, 0f);
            scpt.anchorMax = new Vector2(1f, 0.12f);
            scpt.offsetMin = new Vector2(4f, 0f);
            scpt.offsetMax = new Vector2(-4f, 0f);
            m_ShotCaption.color = new Color(0.72f, 0.78f, 0.88f);

            // Quick command chips (one tap sends a common instruction to the agent)
            var chips = Region(go.transform, "Chips", 336f, 360f, 10f, 10f);
            m_ChipsRt = chips;
            string[][] chipDefs =
            {
                new[] { "📊 概况", "查询城市概况、资金和当前告警" },
                new[] { "🚧 修告警", "检查并修复城市告警" },
                new[] { "⏸ 暂停", "暂停模拟" },
                new[] { "▶ 继续", "恢复模拟运行" },
                new[] { "📷 截图", "截一张当前城市画面给我" },
                new[] { "🗺 规划", "给出全图529格的布局规划建议" },
            };
            for (int i = 0; i < chipDefs.Length; i++)
            {
                var chip = MakeButton(chips, chipDefs[i][0]);
                var crt = chip.GetComponent<RectTransform>();
                float x0 = i * (1f / chipDefs.Length), x1 = (i + 1) * (1f / chipDefs.Length);
                crt.anchorMin = new Vector2(x0, 0f);
                crt.anchorMax = new Vector2(x1, 1f);
                crt.offsetMin = new Vector2(i == 0 ? 1f : -1f, 0f);
                crt.offsetMax = new Vector2(i == chipDefs.Length - 1 ? -1f : 1f, 0f);
                var captured = chipDefs[i][1];
                chip.onClick.AddListener(() =>
                {
                    var pnl = Bridge?.Chat;
                    if (pnl == null) return;
                    pnl.Draft = captured;
                    SendFromPanel();
                });
            }

            // Draft input with vertical send/stop buttons on its right
            var draft = Region(go.transform, "Draft", 366f, 414f, 10f, 72f);
            m_DraftRt = draft;
            var dimg = draft.gameObject.AddComponent<Image>();
            dimg.sprite = m_Rounded;
            dimg.type = Image.Type.Sliced;
            dimg.color = new Color(0.10f, 0.13f, 0.20f, 0.68f);
            m_Draft = draft.gameObject.AddComponent<InputField>();
            m_Draft.lineType = InputField.LineType.MultiLineNewline;

            var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
            var trt = textGo.GetComponent<RectTransform>();
            trt.SetParent(draft, false);
            Stretch(trt, 8, 3);
            var t = textGo.GetComponent<Text>();
            t.font = FontForPanel();
            t.fontSize = 12;
            t.color = Color.white;
            t.alignment = TextAnchor.UpperLeft;
            t.supportRichText = false;
            m_Draft.textComponent = t;

            var phGo = new GameObject("Placeholder", typeof(RectTransform), typeof(Text));
            var prt2 = phGo.GetComponent<RectTransform>();
            prt2.SetParent(draft, false);
            Stretch(prt2, 8, 3);
            var ph = phGo.GetComponent<Text>();
            ph.font = FontForPanel();
            ph.fontSize = 12;
            ph.color = new Color(1f, 1f, 1f, 0.4f);
            ph.alignment = TextAnchor.UpperLeft;
            ph.text = "输入中文或英文，Enter 发送";
            m_Draft.placeholder = ph;
            m_Draft.onValueChanged.AddListener(v => { if (Bridge.Chat != null) Bridge.Chat.Draft = v; });
            m_Draft.onSubmit.AddListener(_ => SendFromPanel());

            m_Send = MakeButton(go.transform, "发送");
            var sendRt = AnchorTopRight(go.transform, "SendRect", 366f, 22f, 10f, 56f);
            m_SendRt = sendRt;
            m_Send.transform.SetParent(sendRt, false);
            Stretch(m_Send.GetComponent<RectTransform>(), 0, 0);
            m_Send.GetComponent<Image>().color = new Color(0.24f, 0.42f, 0.70f, 0.85f);
            m_Send.onClick.AddListener(SendFromPanel);

            m_Stop = MakeButton(go.transform, "停止");
            var stopRt = AnchorTopRight(go.transform, "StopRect", 390f, 22f, 10f, 56f);
            m_StopRt = stopRt;
            m_Stop.transform.SetParent(stopRt, false);
            Stretch(m_Stop.GetComponent<RectTransform>(), 0, 0);
            m_Stop.GetComponent<Image>().color = new Color(0.45f, 0.22f, 0.22f, 0.85f);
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
        private static bool s_ImeApiLogged;

        private void SetGameInputFocus(bool focused)
        {
            // Official CS2 flag: the game masks its own shortcuts and activates its
            // IME handling while a text field has focus.
            try
            {
                Game.Input.InputManager.instance.hasInputFieldFocus = focused;
                if (!s_ImeApiLogged) { Mod.Log.Info("chat ui: InputManager.hasInputFieldFocus=" + focused); s_ImeApiLogged = true; }
            }
            catch (Exception e)
            {
                Mod.Log.Warn("chat ui: hasInputFieldFocus failed: " + e.Message);
            }
            try
            {
                var hwnd = GetActiveWindow() != IntPtr.Zero ? GetActiveWindow() : GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return;
                if (focused)
                {
                    var imc = ImmGetContext(hwnd);
                    if (imc == IntPtr.Zero)
                    {
                        if (m_Imc == IntPtr.Zero) m_Imc = ImmCreateContext();
                        if (m_OldImc == IntPtr.Zero) m_OldImc = ImmAssociateContext(hwnd, m_Imc);
                        imc = m_Imc;
                    }
                    if (imc != IntPtr.Zero) ImmSetOpenStatus(imc, true);
                }
                else if (m_OldImc != IntPtr.Zero)
                {
                    ImmAssociateContext(hwnd, m_OldImc);
                    m_OldImc = IntPtr.Zero;
                }
            }
            catch { }
        }

        /// <summary>Drag the panel by its title bar.</summary>
        private sealed class DragMove : MonoBehaviour, UnityEngine.EventSystems.IDragHandler
        {
            public RectTransform target;
            public void OnDrag(UnityEngine.EventSystems.PointerEventData eventData)
            {
                if (target == null) return;
                var pos = target.anchoredPosition + eventData.delta;
                // Keep the panel clear of the bottom bar, the right icon column
                // and the screen edges.
                // Bottom-right anchored: x is the negative right offset,
                // y the height above the bottom bar.
                pos.x = Mathf.Clamp(pos.x, -(Screen.width - target.rect.width - 40f), -130f);
                pos.y = Mathf.Clamp(pos.y, 150f, Screen.height - target.rect.height - 40f);
                target.anchoredPosition = pos;
            }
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

        // ------------------------------------------------------------------
        // Small uGUI helpers
        // ------------------------------------------------------------------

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

        private Button MakeButton(Transform parent, string label)
        {
            var go = new GameObject("Btn_" + label, typeof(RectTransform), typeof(Image), typeof(Button));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.sprite = m_Rounded;
            img.type = Image.Type.Sliced;
            img.color = new Color(0.20f, 0.28f, 0.42f, 0.85f);
            var button = go.GetComponent<Button>();
            button.targetGraphic = img;
            var labelObj = MakeText(go.transform, "Label", 12, TextAnchor.MiddleCenter);
            Stretch(labelObj.rectTransform, 2, 1);
            labelObj.text = label;
            return button;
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
