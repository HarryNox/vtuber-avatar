using System;
using UnityEngine;
using VTuber.Avatar;
using VTuber.Output;
using VTuber.Tracking;

namespace VTuber.App
{
    public sealed class SettingsUI : MonoBehaviour
    {
        static readonly string[] Tabs = { "アバター", "トラッキング", "体・手", "口・マイク", "出力・見た目", "その他" };
        static readonly (int w, int h, string label)[] OutputSizes =
        {
            (1920, 1080, "1920×1080"), (1280, 720, "1280×720"), (1080, 1080, "1080×1080"), (1080, 1920, "1080×1920 縦"),
        };
        static readonly (int w, int h, string label)[] CameraSizes = { (640, 480, "640×480"), (1280, 720, "1280×720"), (1920, 1080, "1920×1080") };
        static readonly string[] EmotionLabels = { "通常", "喜", "怒", "哀", "楽", "驚" };

        AppMain _app;
        bool _panelOpen = true;
        int _tab;

        public int Tab
        {
            get => _tab;
            set => _tab = Mathf.Clamp(value, 0, Tabs.Length - 1);
        }

        public static int TabCount => Tabs.Length;
        public float ScrollY { set => _scroll.y = value; }
        Vector2 _scroll;
        Font _font;
        GUIStyle _box, _header, _small, _hint, _hintRight, _notice, _value;
        Texture2D _white;
        Material _preview;
        float[] _landmarks;
        string[] _cameraNames = Array.Empty<string>();
        string[] _micNames = Array.Empty<string>();
        float _deviceRefresh;

        float _screenW, _screenH;
        Rect _status;

        const float Gap = 10f, PanelWidth = 420f, MinPanelWidth = 320f, MinPanelHeight = 240f;

        // Follows the display's scaling, but never so large that the panel does not fit into a small window.
        float Scale
        {
            get
            {
                float wanted = Mathf.Clamp(_app.Settings.uiScale, 0.75f, 2f) * Mathf.Max(1f, Screen.dpi / Platform.NormalDpi);
                float tiny = Mathf.Clamp(Mathf.Min(Screen.width / 560f, Screen.height / 420f), 0.6f, 1f);
                return Mathf.Min(wanted, Mathf.Max(tiny, Mathf.Min(Screen.width / 640f, Screen.height / 560f)));
            }
        }

        // Where the avatar and the open panel go: side by side, or in a narrow window one above the other when that leaves more
        // room for the avatar.
        public static void Arrange(float width, float height, float aspect, out Rect view, out Rect panel)
        {
            float side = Mathf.Clamp(width * 0.6f - 2f * Gap, MinPanelWidth, PanelWidth);
            view = new Rect(0f, 0f, width - side - 2f * Gap, height);
            panel = new Rect(width - side - Gap, Gap, side, height - 2f * Gap);
            if (side >= PanelWidth && view.width > width * 0.4f) return;
            float below = Mathf.Max(MinPanelHeight, Mathf.Min(height * 0.6f, height - width / aspect - 2f * Gap));
            var above = new Rect(0f, 0f, width, height - below - 2f * Gap);
            if (Fit(above, aspect).width <= Fit(view, aspect).width) return;
            view = above;
            panel = new Rect(Gap, height - below - Gap, width - 2f * Gap, below);
        }

        // The largest picture of the given shape in the middle of the area.
        static Rect Fit(Rect area, float aspect)
        {
            float w = Mathf.Max(1f, Mathf.Min(area.width, area.height * aspect)), h = w / aspect;
            return new Rect(area.center.x - w * 0.5f, area.center.y - h * 0.5f, w, h);
        }

        float OutputAspect => _app.Output.Output != null ? (float)_app.Output.Output.width / _app.Output.Output.height : 16f / 9f;

        // In pixels, for the test of the layout.
        public string DescribeLayout()
        {
            float scale = Scale, sw = Screen.width / scale, sh = Screen.height / scale;
            Arrange(sw, sh, OutputAspect, out var view, out var panel);
            var picture = Fit(view, OutputAspect);
            bool inside = panel.xMin >= 0f && panel.yMin >= 0f && panel.xMax <= sw && panel.yMax <= sh && view.width > 0f && view.height > 0f;
            return $"scale {scale:0.00} avatar {picture.width * scale:0}x{picture.height * scale:0} panel {panel.width * scale:0}x{panel.height * scale:0} " +
                $"overlap={picture.Overlaps(panel) || _status.Overlaps(panel)} inside={inside}";
        }

        void Awake()
        {
            _app = GetComponent<AppMain>();
            _landmarks = new float[FaceLayout.HeaderSize + FaceLayout.RegionCount * FaceLayout.RegionStride];
            _white = Texture2D.whiteTexture;
        }

        void Update()
        {
            if (_app.TestMode) return;
            if (Input.GetKeyDown(KeyCode.Tab) || (Input.GetKeyDown(KeyCode.Escape) && _panelOpen))
                _panelOpen = !_panelOpen;
            if (Input.GetKeyDown(KeyCode.O) && Platform.ShortcutKeyHeld)
                _app.PickAvatar();
            if ((_deviceRefresh -= Time.unscaledDeltaTime) <= 0f)
            {
                _deviceRefresh = 3f;
                var cams = WebCamTexture.devices;
                _cameraNames = new string[cams.Length];
                for (int i = 0; i < cams.Length; i++) _cameraNames[i] = cams[i].name;
                _micNames = Microphone.devices;
            }
        }

        void EnsureStyles()
        {
            if (_box != null) return;
            _font = LoadJapaneseFont();
            var skin = GUI.skin;
            skin.font = _font;
            foreach (var st in new[] { skin.label, skin.button, skin.toggle, skin.box, skin.window, skin.textField })
                st.fontSize = 13;
            skin.button.padding = new RectOffset(8, 8, 5, 5);
            _box = new GUIStyle(skin.box) { normal = { background = MakeTex(new Color(0.09f, 0.10f, 0.13f, 0.97f)) }, padding = new RectOffset(12, 12, 10, 12) };
            _header = new GUIStyle(skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, normal = { textColor = new Color(0.62f, 0.85f, 1f) } };
            _small = new GUIStyle(skin.label) { fontSize = 11, wordWrap = true, normal = { textColor = new Color(0.78f, 0.80f, 0.85f) } };
            _hint = new GUIStyle(_small) { wordWrap = false };
            _hintRight = new GUIStyle(_hint) { alignment = TextAnchor.UpperRight };
            _value = new GUIStyle(skin.label) { alignment = TextAnchor.MiddleRight, normal = { textColor = new Color(0.85f, 0.9f, 1f) } };
            _notice = new GUIStyle(skin.box) { fontSize = 15, wordWrap = true, alignment = TextAnchor.MiddleCenter, normal = { background = MakeTex(new Color(0.08f, 0.32f, 0.55f, 0.92f)), textColor = Color.white }, padding = new RectOffset(14, 14, 8, 8) };
            if (_app.PreviewShader != null) _preview = new Material(_app.PreviewShader) { hideFlags = HideFlags.DontSave };
        }

        public static string FontSource { get; private set; } = "";

        // The player has no default IMGUI font, so a Japanese font ships with the app (Noto Sans JP, SIL OFL).
        static Font LoadJapaneseFont()
        {
            var font = Resources.Load<Font>("Fonts/NotoSansJP-Regular");
            if (CanDraw(font))
            {
                FontSource = "Noto Sans JP (bundled)";
                return font;
            }
            font = Font.CreateDynamicFontFromOSFont(Platform.JapaneseFonts, 14);
            FontSource = CanDraw(font) ? "OS font" : "no usable font";
            return font;
        }

        static bool CanDraw(Font font)
        {
            if (font == null) return false;
            const string sample = "設定あア";
            font.RequestCharactersInTexture(sample, 14);
            foreach (char c in sample)
                if (!font.GetCharacterInfo(c, out _, 14)) return false;
            return true;
        }

        static Texture2D MakeTex(Color c)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.DontSave };
            t.SetPixel(0, 0, QualitySettings.activeColorSpace == ColorSpace.Linear ? c.linear : c);
            t.Apply();
            return t;
        }

        void OnGUI()
        {
            EnsureStyles();
            _screenW = Screen.width;
            _screenH = Screen.height;
            float scale = Scale;
            var saved = GUI.matrix;
            float sw = _screenW / scale, sh = _screenH / scale;
            Rect view = new Rect(0f, 0f, sw, sh), area = default;
            if (_panelOpen) Arrange(sw, sh, OutputAspect, out view, out area);

            DrawPreview(new Rect(view.x * scale, view.y * scale, view.width * scale, view.height * scale));
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            // The button that opens the panel sits in the upper right corner.
            DrawStatus(_panelOpen ? view.width - 16f : Mathf.Min(sw * 0.6f, sw - 152f));
            if (_app.Settings.showCameraPreview) DrawCameraPreview(view);

            if (!_panelOpen)
            {
                if (GUI.Button(new Rect(sw - 128, 10, 118, 30), "設定を開く (Tab)")) _panelOpen = true;
            }
            else
            {
                GUI.Box(area, GUIContent.none, _box);
                GUILayout.BeginArea(new Rect(area.x + 12, area.y + 10, area.width - 24, area.height - 20));
                GUILayout.BeginHorizontal();
                GUILayout.Label("VTuber アバター設定", _header);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("閉じる (Tab)", GUILayout.Width(100))) _panelOpen = false;
                GUILayout.EndHorizontal();
                _tab = GUILayout.SelectionGrid(_tab, Tabs, 3);
                GUILayout.Space(6);
                _scroll = GUILayout.BeginScrollView(_scroll);
                EditorChanged(() =>
                {
                    switch (_tab)
                    {
                        case 0: AvatarTab(); break;
                        case 1: TrackingTab(); break;
                        case 2: BodyTab(); break;
                        case 3: MouthTab(); break;
                        case 4: OutputTab(); break;
                        default: OtherTab(); break;
                    }
                });
                GUILayout.EndScrollView();
                GUILayout.EndArea();
            }

            if (!string.IsNullOrEmpty(_app.Notice))
            {
                var content = new GUIContent(_app.Notice);
                float left = 0f, right = view.width;
                bool bottom = view.height < sh;
                // At the bottom of a narrow window the camera preview sits in the left corner; keep it visible.
                var tex = _app.Tracker.SourceTexture;
                if (bottom && _app.Settings.showCameraPreview && tex != null && tex.width >= 16)
                    left = Mathf.Min(260f, view.width * 0.25f) + 10f;
                float areaW = right - left;
                float w = Mathf.Min(_notice.CalcSize(content).x + 20f, areaW - 20f);
                float h = Mathf.Max(44f, _notice.CalcHeight(content, w));
                // Above the panel of a narrow window, the upper part is the avatar's face.
                float y = bottom ? view.height - h - 8f : 64f;
                GUI.Label(new Rect(left + (areaW - w) * 0.5f, y, w, h), content, _notice);
            }
            GUI.matrix = saved;
        }

        void EditorChanged(Action draw)
        {
            GUI.changed = false;
            draw();
            if (GUI.changed) _app.ApplySettings();
        }

        void DrawPreview(Rect area)
        {
            var rt = _app.Output.Output;
            if (rt == null || Event.current.type != EventType.Repaint) return;
            var r = Fit(area, (float)rt.width / rt.height);
            GUI.DrawTexture(new Rect(0, 0, _screenW, _screenH), _white, ScaleMode.StretchToFill, false, 0, new Color(0.05f, 0.05f, 0.06f), 0, 0);
            if (_app.Output.Transparent && _preview != null)
            {
                _preview.SetFloat("_CheckerSize", 16f * rt.width / Mathf.Max(1f, r.width));
                Graphics.DrawTexture(r, rt, _preview);
            }
            else
            {
                GUI.DrawTexture(r, rt, ScaleMode.StretchToFill, false);
            }
        }

        void DrawStatus(float maxWidth)
        {
            var t = _app.Tracker;
            string face = t.SourceKind == FaceSourceKind.None ? "カメラ停止中"
                : _app.Solver.Calibrating ? "キャリブレーション中"
                : _app.Solver.Tracking ? "顔を追跡中" : "顔が見つかりません";
            string text = $"描画 {_app.RenderFps:0} fps ／ 追跡 {t.TrackingFps:0} fps ({t.ProcessMs:0.0} ms) ／ {face}";
            var s = _app.Settings;
            if (s.upperBodyEnabled || s.armsEnabled || s.fingersEnabled)
                text += $" ／ 体 {t.Body.Fps:0} fps：" + (_app.BodySolver.BodyFound ? "検出中" : "見つかりません");
            if (!string.IsNullOrEmpty(t.Body.Status)) text += "\n⚠ " + t.Body.Status;
            if (_app.Output.Sending) text += $" ／ {TextureSender.SystemName}: {_app.Output.Sender.PublishedName}";
            if (!string.IsNullOrEmpty(t.Status)) text += "\n⚠ " + t.Status;
            if (!string.IsNullOrEmpty(_app.LipSync.Status)) text += "\n⚠ " + _app.LipSync.Status;
            if (!_app.Avatar.HasAvatar && !_app.Avatar.Loading) text += "\nVRMが読み込まれていません。「アバター」タブの「VRMを開く」から選んでください";
            var content = new GUIContent(text);
            float w = Mathf.Min(_hint.CalcSize(content).x + 4f, maxWidth - 20f), h = _small.CalcHeight(content, w);
            _status = new Rect(8f, 8f, w + 20f, h + 12f);
            GUI.Box(_status, GUIContent.none, _box);
            GUI.Label(new Rect(18f, 14f, w, h + 4f), content, _small);
        }

        void DrawCameraPreview(Rect view)
        {
            var tex = _app.Tracker.SourceTexture;
            if (tex == null || tex.width < 16) return;
            float w = Mathf.Min(260f, view.width * 0.25f), h = w * tex.height / tex.width;
            var r = new Rect(10, view.yMax - h - 10, w, h);
            bool mirror = _app.Settings.mirror;
            GUI.DrawTextureWithTexCoords(r, tex, mirror ? new Rect(1, 0, -1, 1) : new Rect(0, 0, 1, 1));
            if (Event.current.type != EventType.Repaint) return;
            _app.Tracker.CopyLandmarks(_landmarks, out int lw, out int lh);
            if (lw <= 0 || _landmarks[0] < 0.5f) return;
            var color = _app.Solver.Tracking ? new Color(0.3f, 1f, 0.6f, 0.9f) : new Color(1f, 0.5f, 0.3f, 0.9f);
            for (int region = 0; region < FaceLayout.RegionCount; region++)
            {
                int b = FaceLayout.HeaderSize + region * FaceLayout.RegionStride;
                int n = (int)_landmarks[b];
                for (int i = 0; i < n; i++)
                {
                    float x = _landmarks[b + 1 + i * 2] / lw, y = _landmarks[b + 2 + i * 2] / lh;
                    if (mirror) x = 1f - x;
                    GUI.DrawTexture(new Rect(r.x + x * r.width - 1.5f, r.y + (1f - y) * r.height - 1.5f, 3, 3), _white, ScaleMode.StretchToFill, false, 0, color, 0, 0);
                }
            }
            if (_app.Settings.showBodyPoints) DrawBodyPoints(r, mirror);
        }

        static readonly int[] ArmJoints = { (int)BodyJoint.LeftShoulder, (int)BodyJoint.RightShoulder, (int)BodyJoint.LeftElbow, (int)BodyJoint.RightElbow, (int)BodyJoint.LeftWrist, (int)BodyJoint.RightWrist };

        // Shoulders, elbows and wrists (blue) and the hand points (yellow) that the body pass found.
        void DrawBodyPoints(Rect r, bool mirror)
        {
            var o = _app.BodySolver.Last;
            if (o.Width <= 0) return;
            void Dot(Vector3 p, float size, Color c)
            {
                if (p.z < 0.3f) return;
                float x = p.x / o.Width, y = p.y / o.Height;
                if (mirror) x = 1f - x;
                GUI.DrawTexture(new Rect(r.x + x * r.width - size * 0.5f, r.y + (1f - y) * r.height - size * 0.5f, size, size), _white, ScaleMode.StretchToFill, false, 0, c, 0, 0);
            }
            if (o.Found)
                foreach (int j in ArmJoints) Dot(o.Joints[j], 6f, new Color(0.3f, 0.7f, 1f, 0.95f));
            foreach (var hand in o.Hands)
                if (hand.Valid)
                    foreach (var p in hand.Points) Dot(p, 3f, new Color(1f, 0.85f, 0.2f, 0.95f));
        }

        void AvatarTab()
        {
            var s = _app.Settings;
            var a = _app.Avatar;
            Section("モデル");
            GUILayout.Label(a.WaitingForFileAccess ? "ファイルを読む許可を待っています…" : a.Loading ? "読み込み中…" : a.HasAvatar ? a.Title : "（未読み込み）");
            if (!a.Loading && !string.IsNullOrEmpty(a.Error)) GUILayout.Label(a.Error, _small);
            if (a.FileAccessDenied && GUILayout.Button("「ファイルとフォルダ」の設定を開く"))
                Platform.OpenPrivacySettings(PrivacyPage.Files);
            if (!string.IsNullOrEmpty(a.LoadedPath)) GUILayout.Label(Platform.ShortPath(a.LoadedPath), _small);
            if (GUILayout.Button("VRMを開く… (" + Platform.OpenShortcut + ")", GUILayout.Height(32))) _app.PickAvatar();
            Note("VRM 0.x / 1.0 のどちらも読み込めます。選んだモデルは次回起動時にも自動で読み込みます。");

            Section("表情（キー 1〜6）");
            int emotion = GUILayout.SelectionGrid((int)a.Emotion, EmotionLabels, 6);
            if (emotion != (int)a.Emotion) a.Emotion = (Emotion)emotion;

            Section("姿勢");
            s.avatarYaw = Slider("体の向き", s.avatarYaw, -45f, 45f, "0", "°");
            s.armAngle = Slider("腕の下げ具合", s.armAngle, 55f, 88f, "0", "°");
            s.elbowBend = Slider("肘の曲げ具合", s.elbowBend, 0f, 60f, "0", "°");
            s.breathing = Slider("呼吸の大きさ", s.breathing, 0f, 2f);
            s.idleMotion = Slider("自然な揺れ", s.idleMotion, 0f, 2f);
            s.bodyFollow = Slider("体が頭についてくる量", s.bodyFollow, 0f, 0.8f);
            s.bodyLean = Slider("体の傾き（顔の位置）", s.bodyLean, 0f, 2f);
        }

        void TrackingTab()
        {
            var s = _app.Settings;
            var t = _app.Tracker;
            Section("カメラ");
            GUILayout.Label($"使用中: {(string.IsNullOrEmpty(t.SourceName) ? "なし" : t.SourceName)}", _small);
            foreach (var name in _cameraNames)
            {
                bool active = name == t.SourceName;
                if (GUILayout.Toggle(active, name, GUI.skin.button) && !active)
                {
                    s.cameraDevice = name;
                    _app.RestartCamera();
                }
            }
            int sizeIndex = Array.FindIndex(CameraSizes, c => c.w == s.cameraWidth && c.h == s.cameraHeight);
            int newSize = GUILayout.SelectionGrid(Mathf.Max(0, sizeIndex), Array.ConvertAll(CameraSizes, c => c.label), 3);
            if (newSize != sizeIndex)
            {
                s.cameraWidth = CameraSizes[newSize].w;
                s.cameraHeight = CameraSizes[newSize].h;
                _app.RestartCamera();
            }
            if (GUILayout.Button("カメラを再接続")) _app.RestartCamera();
            if (TrackingBackends.VisionAvailable && TrackingBackends.MeshAvailable)
            {
                GUILayout.Label("認識の方式");
                int mesh = t.BackendKind == TrackingBackendKind.Mesh ? 1 : 0;
                int chosen = GUILayout.SelectionGrid(mesh, new[] { TrackingBackends.Label(TrackingBackendKind.Vision), TrackingBackends.Label(TrackingBackendKind.Mesh) }, 2);
                if (chosen != mesh) _app.UseTrackingBackend(chosen == 1 ? TrackingBackendKind.Mesh : TrackingBackendKind.Vision);
                Note("ふつうは Apple Vision のままで大丈夫です。MediaPipe は Windows 版と同じ認識です。正面の登録は方式ごとに覚えます。");
            }
            s.mirror = GUILayout.Toggle(s.mirror, " 鏡のように動かす（ミラー）");
            s.showCameraPreview = GUILayout.Toggle(s.showCameraPreview, " カメラ映像と顔の点を左下に表示");

            Section("キャリブレーション");
            Note("カメラの正面で、自然な表情のまま「正面を登録」を押してください（キー C）。");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("正面を登録 (C)", GUILayout.Height(30))) _app.Calibrate();
            if (GUILayout.Button("登録を消す", GUILayout.Height(30), GUILayout.Width(110)))
            {
                s.calibration = new Calibration();
                _app.Solver.ResetAdaptation(s.calibration);
                _app.BodySolver.ResetReference(s.calibration);
                _app.ShowNotice("キャリブレーションを初期値に戻しました");
            }
            GUILayout.EndHorizontal();
            GUILayout.Label(s.calibration.valid ? "登録済み" : "未登録（初期値で動作中）", _small);

            Section("頭の動き");
            s.headYawGain = Slider("左右の回転（感度）", s.headYawGain, 0f, 2f);
            s.headPitchGain = Slider("上下の回転（感度）", s.headPitchGain, 0f, 2f);
            s.headRollGain = Slider("首のかしげ（感度）", s.headRollGain, 0f, 2f);
            s.headSmoothing = Slider("頭のなめらかさ", s.headSmoothing, 0f, 1f);
            Note("なめらかさを上げると揺れが減り、下げると反応が速くなります。");

            Section("目と眉");
            s.eyeCloseEase = Slider("目の閉じやすさ", s.eyeCloseEase, 0f, 1f);
            RangeHint("閉じにくい", "閉じやすい");
            s.linkEyes = GUILayout.Toggle(s.linkEyes, " 両目のまばたきを揃える（ウインクは残す）");
            s.autoBlinkWhenLost = GUILayout.Toggle(s.autoBlinkWhenLost, " 顔が見えないときは自動でまばたき");
            s.gazeEnabled = GUILayout.Toggle(s.gazeEnabled, " 視線を追跡する");
            s.gazeGain = Slider("視線の感度", s.gazeGain, 0f, 2f);
            s.browGain = Slider("眉の感度", s.browGain, 0f, 2f);
            s.faceSmoothing = Slider("表情のなめらかさ", s.faceSmoothing, 0f, 1f);

            Section("状態");
            var o = _app.Solver.LastObservation;
            GUILayout.Label($"追跡 {t.TrackingFps:0} fps ・ 処理 {t.ProcessMs:0.0} ms ・ 信頼度 {o.Confidence:0.00}", _small);
            GUILayout.Label($"向き yaw {o.Yaw:0} / pitch {o.Pitch:0} / roll {o.Roll:0}", _small);
            Meter("左まばたき", _app.Pose.BlinkLeft);
            Meter("右まばたき", _app.Pose.BlinkRight);
            Meter("眉", _app.Pose.BrowUp * 0.5f + 0.5f);

            Section("認識の状態（直近 30 秒）");
            var st = t.Stats;
            if (st.Frames == 0)
            {
                Note("まだ映像がありません。");
                return;
            }
            GUILayout.Label($"顔を見失った割合: {st.LostRatio * 100f:0.0}%（{st.Frames} フレーム中）", _small);
            GUILayout.Label(float.IsNaN(st.Jitter) ? "顔の点の揺れ: —" : $"顔の点の揺れ: {st.Jitter:0.00}（目の間隔に対する %。明るい部屋で 10 前後、15 を超えると不安定）", _small);
            string light = st.Brightness < 0f ? "—" : st.Gain > 1.05f ? $"{st.Brightness:0} / 255（暗いので {st.Gain:0.0} 倍に明るく補正中）" : $"{st.Brightness:0} / 255";
            GUILayout.Label("顔の明るさ: " + light, _small);
            GUILayout.Label($"映像のノイズ: {st.Noise:0.0}" + (st.SmoothedRatio > 0.5f ? "（多いので平滑化して認識中）" : ""), _small);
            string camera = t.SourceKind == FaceSourceKind.Camera ? $" ・ カメラ {t.CameraWidth}×{t.CameraHeight} {t.CameraFps:0} fps" : "";
            GUILayout.Label($"認識の質: {st.Quality:0.00}（1 が最良）" + camera, _small);
            if (st.LostRatio > 0.2f) Note("顔を見失うことが多いようです。顔全体が画面に入っているか、明るさが足りているか確認してください。");
            else if (st.Brightness >= 0f && st.Brightness < 45f) Note("顔が暗く映っています。顔の正面から照らすと安定します。");
            else if (!float.IsNaN(st.Jitter) && st.Jitter > 15f) Note("顔の点が揺れています。部屋を明るくするか、カメラに少し近づくと安定します。");
        }

        void BodyTab()
        {
            var s = _app.Settings;
            var t = _app.Tracker.Body;
            var b = _app.BodySolver;
            var pose = b.Pose;
            Section("追跡する部分");
            s.upperBodyEnabled = GUILayout.Toggle(s.upperBodyEnabled, " 上半身（体の傾き・前かがみ・ひねり・肩をすくめる）");
            s.armsEnabled = GUILayout.Toggle(s.armsEnabled, " 腕（肩・肘・手首）");
            s.fingersEnabled = GUILayout.Toggle(s.fingersEnabled, " 手指（手の向き・指の曲げと開き）");
            Note("胸から上がカメラに映っていれば上半身が動きます。腕と手は映っているときだけ動き、画面から外れると待機ポーズ（「アバター」タブの腕の下げ具合・肘の曲げ具合）になめらかに戻ります。");

            Section("感度となめらかさ");
            s.upperBodyGain = Slider("上半身の感度", s.upperBodyGain, 0f, 2f);
            s.armGain = Slider("腕の動きの大きさ", s.armGain, 0.5f, 1.5f);
            s.fingerGain = Slider("指の曲げの感度", s.fingerGain, 0f, 1.5f);
            s.bodySmoothing = Slider("体と腕のなめらかさ", s.bodySmoothing, 0f, 1f);
            s.handSmoothing = Slider("手指のなめらかさ", s.handSmoothing, 0f, 1f);
            Note("なめらかさを上げると細かい揺れが減り、下げると反応が速くなります。体の正面（肩の高さと傾き）は「トラッキング」タブの「正面を登録」で顔と一緒に登録されます。");
            s.showBodyPoints = GUILayout.Toggle(s.showBodyPoints, " カメラ映像に肩・肘・手首（青）と手の点（黄）を表示");

            Section("状態");
            bool any = s.upperBodyEnabled || s.armsEnabled || s.fingersEnabled;
            if (!any)
            {
                Note("上半身・腕・手指の追跡はすべてオフです（顔だけで動いています）。");
                return;
            }
            string depth = t.Fps3D > 0.1f ? $" ・ 奥行きの推定 {t.Fps3D:0.0} 回/秒" : "";
            GUILayout.Label($"体の認識 {t.Fps:0} fps ・ 処理 {t.ProcessMs:0.0} ms" + depth, _small);
            GUILayout.Label("体（両肩）: " + (b.BodyFound ? "検出中" : "見つかりません"), _small);
            if (s.armsEnabled)
            {
                GUILayout.Label("左腕: " + ArmState(pose.Left) + "　右腕: " + ArmState(pose.Right), _small);
                Meter("左腕", pose.Left.Weight);
                Meter("右腕", pose.Right.Weight);
            }
            if (s.fingersEnabled)
            {
                GUILayout.Label("左手: " + (pose.Left.FingerWeight > 0.5f ? "検出中" : "なし") + "　右手: " + (pose.Right.FingerWeight > 0.5f ? "検出中" : "なし"), _small);
                Meter("左手", pose.Left.FingerWeight);
                Meter("右手", pose.Right.FingerWeight);
            }
            if (s.upperBodyEnabled)
                GUILayout.Label($"体の傾き {pose.Roll:0}° ・ 前かがみ {pose.Pitch:0}° ・ ひねり {pose.Yaw:0}° ・ 肩 {pose.ShrugLeft * 100f:0}", _small);
            Note("左右はアバターから見た向きです（ミラーの設定に従います）。");
            if (!b.BodyFound) Note("両肩が映るようにカメラの向きか距離を調整してください（胸から上が入る構図がおすすめです）。");
        }

        static string ArmState(VTuber.Avatar.ArmPose p) =>
            p.Weight > 0.5f ? (p.ElbowWeight > 0.5f ? "追跡中" : "追跡中（肘は推定）") : p.Weight > 0.01f ? "切り替え中" : "待機ポーズ";

        void MouthTab()
        {
            var s = _app.Settings;
            var l = _app.LipSync;
            Section("口の動かし方");
            int mode = GUILayout.SelectionGrid((int)s.lipSyncMode, new[] { "カメラ＋マイク", "カメラのみ", "マイクのみ" }, 3);
            if (mode != (int)s.lipSyncMode)
            {
                s.lipSyncMode = (LipSyncMode)mode;
                _app.RestartMicrophone();
            }
            s.mouthGain = Slider("カメラの口の感度", s.mouthGain, 0.2f, 2.5f);
            s.vowelStrength = Slider("口の形の強さ", s.vowelStrength, 0.2f, 1.5f);

            Section("マイク");
            GUILayout.Label($"使用中: {(string.IsNullOrEmpty(l.MicDevice) ? "なし" : l.MicDevice)}", _small);
            foreach (var name in _micNames)
            {
                bool active = name == l.MicDevice;
                if (GUILayout.Toggle(active, name, GUI.skin.button) && !active)
                {
                    s.micDevice = name;
                    _app.RestartMicrophone();
                }
            }
            s.micGain = Slider("マイク音量の補正", s.micGain, 0.2f, 5f);
            s.noiseGate = Slider("ノイズを無視する強さ", s.noiseGate, 0f, 1f);
            s.formantScale = Slider("声の高さ（低い ← → 高い）", s.formantScale, 0.95f, 1.3f);
            Note("低めの声なら左、高めの声なら右に寄せると「あいうえお」の判定が合いやすくなります。");

            Section("入力の様子");
            var an = l.Analyzer;
            Meter("音量", an.Level);
            string[] names = { "あ", "い", "う", "え", "お" };
            for (int i = 0; i < 5; i++) Meter(names[i], an.Probabilities[i] * an.Level);
            GUILayout.Label($"{an.Db:0} dB（背景ノイズ {an.NoiseFloorDb:0} dB）", _small);
            Meter("aa", l.Aa); Meter("ih", l.Ih); Meter("ou", l.Ou); Meter("ee", l.Ee); Meter("oh", l.Oh);
        }

        void OutputTab()
        {
            var s = _app.Settings;
            Section("背景");
            int bg = GUILayout.SelectionGrid((int)s.background, new[] { "透過", "グリーン", "ブルー", "マゼンタ" }, 4);
            if (bg != (int)s.background) s.background = (BackgroundMode)bg;
            Note(Platform.ObsSourceName.Length > 0 ? $"OBS の「{Platform.ObsSourceName}」なら透過のまま取り込めます。ウィンドウキャプチャで取り込むときはグリーンにして、OBS でクロマキーをかけます" : "ウィンドウキャプチャで取り込むときはグリーンにして、OBS でクロマキーをかけます");
            if (TextureSender.Available)
                s.syphonEnabled = GUILayout.Toggle(s.syphonEnabled, $" {TextureSender.SystemName} で OBS に送る（名前: VTuber Avatar）");

            Section("出力サイズと画質");
            int sizeIndex = Array.FindIndex(OutputSizes, o => o.w == s.outputWidth && o.h == s.outputHeight);
            int newSize = GUILayout.SelectionGrid(Mathf.Max(0, sizeIndex), Array.ConvertAll(OutputSizes, o => o.label), 2);
            if (newSize != sizeIndex)
            {
                s.outputWidth = OutputSizes[newSize].w;
                s.outputHeight = OutputSizes[newSize].h;
            }
            int[] msaa = { 1, 2, 4, 8 };
            int msaaIndex = GUILayout.SelectionGrid(Mathf.Max(0, Array.IndexOf(msaa, s.msaa)), new[] { "AA なし", "AA ×2", "AA ×4", "AA ×8" }, 4);
            s.msaa = msaa[msaaIndex];
            int fpsIndex = GUILayout.SelectionGrid(s.targetFps >= 60 ? 1 : 0, new[] { "30 fps", "60 fps" }, 2);
            s.targetFps = fpsIndex == 1 ? 60 : 30;

            Section("カメラ（映り方）");
            s.viewFov = Slider("画角", s.viewFov, 10f, 50f, "0", "°");
            s.viewDistance = Slider("ズーム（距離）", s.viewDistance, 0.6f, 4f, "0.00", " m");
            s.viewHeight = Slider("上下の位置", s.viewHeight, -0.8f, 0.4f, "0.00", " m");
            s.viewOffsetX = Slider("左右の位置", s.viewOffsetX, -1f, 1f, "0.00", " m");
            if (GUILayout.Button("映り方を初期値（胸から上）に戻す"))
            {
                var d = new AppSettings();
                s.viewFov = d.viewFov;
                s.viewDistance = d.viewDistance;
                s.viewHeight = d.viewHeight;
                s.viewOffsetX = d.viewOffsetX;
            }

            Section("ライト");
            s.lightIntensity = Slider("明るさ", s.lightIntensity, 0.2f, 2f);
            s.lightYaw = Slider("光の向き（左右）", s.lightYaw, -90f, 90f, "0", "°");
            s.lightPitch = Slider("光の向き（上下）", s.lightPitch, -10f, 80f, "0", "°");
            s.ambient = Slider("環境光", s.ambient, 0f, 1.2f);
            s.rimLight = Slider("逆光（輪郭の光）", s.rimLight, 0f, 1.5f);
        }

        void OtherTab()
        {
            var s = _app.Settings;
            Section("表示");
            s.uiScale = Slider("設定画面の大きさ", s.uiScale, 0.75f, 1.6f);
            Section("キー操作");
            Note("Tab: 設定の表示／非表示　C: 正面を登録　1〜6: 表情　" + Platform.OpenShortcut + ": VRMを開く");
            Section("設定ファイル");
            GUILayout.Label(Platform.ShortPath(AppSettings.FilePath), _small);
            Note("設定は変更から約1秒後と終了時に自動で保存されます。");
            if (GUILayout.Button("すべての設定を初期値に戻す"))
            {
                string vrm = s.vrmPath;
                var fresh = new AppSettings { vrmPath = vrm };
                JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(fresh), s);
                _app.UseTrackingBackend(s.trackingBackend);
                _app.RestartCamera();
                _app.RestartMicrophone();
                _app.ShowNotice("設定を初期値に戻しました");
            }
            Section("カメラとマイクの許可");
            Note(Platform.PrivacyHelp);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("カメラの設定を開く")) Platform.OpenPrivacySettings(PrivacyPage.Camera);
            if (GUILayout.Button("マイクの設定を開く")) Platform.OpenPrivacySettings(PrivacyPage.Microphone);
            GUILayout.EndHorizontal();
        }

        void Section(string title)
        {
            GUILayout.Space(8);
            GUILayout.Label(title, _header);
        }

        void Note(string text) => GUILayout.Label(text, _small);

        float Slider(string label, float value, float min, float max, string format = "0.00", string unit = "")
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(170));
            float v = GUILayout.HorizontalSlider(value, min, max, GUILayout.MinWidth(100));
            GUILayout.Label(v.ToString(format) + unit, _value, GUILayout.Width(62));
            GUILayout.EndHorizontal();
            return v;
        }

        void RangeHint(string low, string high)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("", _hint, GUILayout.Width(170));
            var r = GUILayoutUtility.GetRect(GUIContent.none, _hint, GUILayout.MinWidth(100), GUILayout.ExpandWidth(true));
            GUILayout.Label("", _hint, GUILayout.Width(62));
            GUILayout.EndHorizontal();
            GUI.Label(r, low, _hint);
            GUI.Label(r, high, _hintRight);
        }

        void Meter(string label, float value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _small, GUILayout.Width(80));
            var r = GUILayoutUtility.GetRect(100, 10, GUILayout.ExpandWidth(true), GUILayout.Height(10));
            r.y += 4;
            GUI.DrawTexture(r, _white, ScaleMode.StretchToFill, false, 0, new Color(1, 1, 1, 0.12f), 0, 0);
            r.width *= Mathf.Clamp01(value);
            GUI.DrawTexture(r, _white, ScaleMode.StretchToFill, false, 0, new Color(0.35f, 0.8f, 1f, 0.9f), 0, 0);
            GUILayout.EndHorizontal();
        }
    }
}
