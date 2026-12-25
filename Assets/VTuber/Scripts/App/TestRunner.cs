using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using UniVRM10;

namespace VTuber.App
{
    // Headless verification mode, enabled with -vtTest. Drives the app from files and records what the avatar does.
    public sealed class TestRunner : MonoBehaviour
    {
        AppMain _app;
        string _out;
        StreamWriter _log, _perf;
        readonly StringBuilder _line = new StringBuilder(512);
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        void Awake() => _app = GetComponent<AppMain>();

        static string Arg(string name, string fallback = null)
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }

        static float ArgF(string name, float fallback) => float.TryParse(Arg(name), NumberStyles.Float, Inv, out var v) ? v : fallback;

        IEnumerator Start()
        {
            _out = Arg("-vtOut", Path.Combine(Application.temporaryCachePath, "vt-test"));
            Directory.CreateDirectory(Path.Combine(_out, "frames"));
            var s = _app.Settings;
            s.syphonEnabled = Arg("-vtSender", Arg("-vtSyphon", "0")) == "1";
            s.mirror = Arg("-vtMirror", "1") == "1";
            s.targetFps = 60;
            if (Arg("-vtBackground") == "green") s.background = BackgroundMode.Green;
            s.outputWidth = (int)ArgF("-vtWidth", 1280);
            s.outputHeight = (int)ArgF("-vtHeight", 720);
            _app.ApplySettings();

            string camera = Arg("-vtCamera");
            bool realtime = camera != null || Arg("-vtRealtime", "0") == "1";
            if (!realtime) Time.captureFramerate = 30;
            _app.Tracker.VideoFollowsGameTime = !realtime;
            _app.Tracker.Synchronous = !realtime;

            VTuber.Tracking.MeshBackend.DumpPath = Arg("-vtMeshDump");
            VTuber.Tracking.MeshBackend.PoseModelName = Arg("-vtPoseModel", VTuber.Tracking.MeshBackend.PoseModelName);
            if (Arg("-vtTracker") != null) _app.UseTrackingBackend(Arg("-vtTracker") == "mesh" ? VTuber.Tracking.TrackingBackendKind.Mesh : VTuber.Tracking.TrackingBackendKind.Vision);
            VTuber.Avatar.AvatarHost.FitSleeveColliders = Arg("-vtFitColliders", "1") == "1";
            // Robustness measures can be switched off one by one (or all with -vtTrackLegacy 1) to compare with before.
            bool legacy = Arg("-vtTrackLegacy", "0") == "1";
            VTuber.Tracking.TrackingTuning.Enhance = Arg("-vtEnhance", legacy ? "0" : "1") == "1";
            VTuber.Tracking.TrackingTuning.BorderAware = Arg("-vtBorder", legacy ? "0" : "1") == "1";
            VTuber.Tracking.TrackingTuning.QualityWeighting = Arg("-vtQuality", legacy ? "0" : "1") == "1";
            VTuber.Tracking.TrackingTuning.EyePitchModel = Arg("-vtEyeModel", legacy ? "0" : "1") == "1";
            VTuber.Tracking.TrackingTuning.AdaptiveResolution = Arg("-vtAdaptiveWidth", legacy ? "0" : "1") == "1";
            if (Arg("-vtEyeCloseEase") != null) s.eyeCloseEase = ArgF("-vtEyeCloseEase", s.eyeCloseEase);
            // Upper body tracking can be switched off part by part to compare with the face-only behaviour.
            if (Arg("-vtUpperBody") != null) s.upperBodyEnabled = Arg("-vtUpperBody") == "1";
            if (Arg("-vtArms") != null) s.armsEnabled = Arg("-vtArms") == "1";
            if (Arg("-vtFingers") != null) s.fingersEnabled = Arg("-vtFingers") == "1";
            if (Arg("-vtArmGain") != null) s.armGain = ArgF("-vtArmGain", s.armGain);
            VTuber.Tracking.TrackingTuning.BodyDepth3D = Arg("-vtBody3D", "1") == "1";
            VTuber.Tracking.TrackingTuning.BodyCollision = Arg("-vtBodyCollision", "1") == "1";
            Log($"test start realtime={realtime} tracker={_app.Tracker.BackendKind} graphics={SystemInfo.graphicsDeviceType} gpu={SystemInfo.graphicsDeviceName} out={_out}");
            Log($"settings version={s.version} camera={s.cameraWidth}x{s.cameraHeight} eyeCloseEase={s.eyeCloseEase:0.00} " +
                $"body={s.upperBodyEnabled}/{s.armsEnabled}/{s.fingersEnabled} depth3D={VTuber.Tracking.TrackingTuning.BodyDepth3D} collision={VTuber.Tracking.TrackingTuning.BodyCollision} bodyCalibrated={s.calibration.bodyValid}");
            if (Arg("-vtUiShots") == "1") StartCoroutine(Heartbeat());
            string vrm = Arg("-vtVrm");
            if (vrm != null && Arg("-vtUiShots") == "wait")
            {
                _ = _app.LoadAvatar(vrm);
                yield return new WaitForSecondsRealtime(8f);
                yield return new WaitForEndOfFrame();
                var shot = ScreenCapture.CaptureScreenshotAsTexture();
                File.WriteAllBytes(Path.Combine(_out, "ui_waiting.png"), shot.EncodeToPNG());
                Destroy(shot);
                Log($"load waiting={_app.Avatar.WaitingForFileAccess} loading={_app.Avatar.Loading} loaded={_app.Avatar.HasAvatar} notice={_app.Notice} frame={Time.frameCount}");
                Finish();
                yield break;
            }
            if (vrm != null)
            {
                var load = _app.LoadAvatar(vrm);
                while (!load.IsCompleted) yield return null;
                Log($"vrm loaded={load.Result} title={_app.Avatar.Title} error={_app.Avatar.Error}");
                Log($"spring joints={_app.Avatar.SpringJointCount} fitted colliders={_app.Avatar.AddedColliders}");
                var rig = _app.Avatar.Rig;
                Log($"body rig ready={rig.Ready} shoulder width={rig.ShoulderWidth:0.000} arm length L={rig.Left.ArmLength:0.000} R={rig.Right.ArmLength:0.000} head radius={_app.Avatar.HeadRadius:0.000} upper fraction L={rig.Left.UpperFraction:0.000} R={rig.Right.UpperFraction:0.000}");
            }

            float soakMinutes = ArgF("-vtSoakMinutes", 0f);
            int swapCount = (int)ArgF("-vtSwapCount", 0f);
            string video = Arg("-vtVideo");
            string audio = Arg("-vtAudio");
            string frames = Arg("-vtFrames");
            if (camera != null) _app.Tracker.StartCamera(camera, s.cameraWidth, s.cameraHeight, s.cameraFps);
            else if (frames != null) _app.Tracker.StartImageSequence(frames);
            else if (video != null) _app.Tracker.StartVideo(video, loop: soakMinutes > 0f);
            if (audio != null) _app.LipSync.StartFile(audio, loop: soakMinutes > 0f);

            if (Arg("-vtUiShots") == "1")
            {
                yield return UiShots();
                Finish();
                yield break;
            }

            if (swapCount > 0)
            {
                yield return SwapTest(vrm, Arg("-vtVrm2", vrm), swapCount);
                Finish();
                yield break;
            }

            if (soakMinutes > 0f)
            {
                yield return Soak(soakMinutes);
                Finish();
                yield break;
            }

            float maxSeconds = ArgF("-vtSeconds", 60f);
            int captureEvery = (int)ArgF("-vtCaptureEvery", 30f);
            int calibrateAt = (int)ArgF("-vtCalibrateFrame", -1f);
            if (realtime && s.syphonEnabled) StartCoroutine(SenderCheck(5f));
            OpenLog();
            int frame = 0;
            float start = Time.time;
            while (Time.time - start < maxSeconds)
            {
                yield return new WaitForEndOfFrame();
                if (frame == calibrateAt) _app.Calibrate();
                WriteRow(frame);
                if (captureEvery > 0 && frame % captureEvery == 0) Capture(frame);
                frame++;
                bool videoDone = camera == null && ((video == null && frames == null) || _app.Tracker.VideoFinished);
                bool audioDone = audio == null || _app.LipSync.FileFinished;
                if (videoDone && audioDone && frame > 30) break;
            }
            Log($"frames={frame} duration={Time.time - start:0.00}s render={frame / Mathf.Max(0.01f, Time.time - start):0.0}fps");
            if (camera != null) Log($"camera size={_app.Tracker.CameraWidth}x{_app.Tracker.CameraHeight} {_app.Tracker.CameraFps:0}fps status={_app.Tracker.Status}");
            Log(_app.Tracker.DescribeStats());
            Log($"body pass {_app.Tracker.Body.Fps:0.0}fps {_app.Tracker.Body.ProcessMs:0.0}ms, 3D {_app.Tracker.Body.Fps3D:0.0}fps {_app.Tracker.Body.ProcessMs3D:0}ms, " +
                $"learned upper arm {_app.BodySolver.UpperArmLength:0.00} forearm {_app.BodySolver.ForearmLength:0.00} shoulder widths");
            Finish();
        }

        IEnumerator Heartbeat()
        {
            while (true)
            {
                yield return new WaitForSecondsRealtime(5f);
                Log($"heartbeat frame={Time.frameCount} realtime={Time.realtimeSinceStartup:0.0}s tracker {_app.Tracker.DebugState} fps={_app.Tracker.TrackingFps:0.0}");
            }
        }

        // Captures the real window, settings UI included, for each settings tab. Needs a non-batchmode run.
        IEnumerator UiShots()
        {
            var ui = GetComponent<SettingsUI>();
            for (int f = 0; f < 150; f++) yield return null;
            Log("ui font: " + SettingsUI.FontSource);
            foreach (var size in Arg("-vtUiSizes", "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var wh = size.Split('x');
                Screen.SetResolution(int.Parse(wh[0]), int.Parse(wh[1]), FullScreenMode.Windowed);
                for (int f = 0; f < 30; f++) yield return null;
                Log($"ui layout {Screen.width}x{Screen.height}: {ui.DescribeLayout()}");
                yield return UiShot($"ui_{size}");
            }
            for (int tab = 0; tab < SettingsUI.TabCount; tab++)
            {
                ui.Tab = tab;
                ui.ScrollY = ArgF("-vtUiScroll", 0f);
                yield return UiShot($"ui_tab{tab}");
            }
        }

        IEnumerator UiShot(string name)
        {
            for (int f = 0; f < 12; f++) yield return null;
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            if (tex == null)
            {
                Log($"ui shot {name} failed");
                yield break;
            }
            File.WriteAllBytes(Path.Combine(_out, name + ".png"), tex.EncodeToPNG());
            Log($"ui shot {name} size={tex.width}x{tex.height}");
            Destroy(tex);
        }

        // Receives our own output the way OBS does (Syphon or Spout), compares it with what was sent and saves it.
        IEnumerator SenderCheck(float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            string system = VTuber.Output.TextureSender.SystemName.ToLowerInvariant();
            var sender = _app.Output.Sender;
            if (sender == null)
            {
                Log("sender check: nothing is being sent");
                yield break;
            }
            string found = null;
            foreach (var name in sender.FindSources())
            {
                Log($"{system} source: {name}");
                if (name.EndsWith(sender.PublishedName)) found = name;
            }
            if (found == null)
            {
                Log($"{system} check: source not found");
                yield break;
            }
            var receiver = sender.Receive(found);
            for (int i = 0; i < 300 && receiver.Picture == null; i++) yield return null;
            for (int i = 0; i < 10; i++) yield return null;
            var tex = receiver.Picture;
            if (tex == null)
            {
                Log($"{system} check: no texture received");
                yield break;
            }
            yield return new WaitForEndOfFrame();
            var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(tex, rt);
            var received = SavePng(rt, Path.Combine(_out, system + "_received.png"));
            RenderTexture.ReleaseTemporary(rt);
            var sent = SavePng(_app.Output.Output, Path.Combine(_out, system + "_sent.png"));
            Log($"{system} check: received {tex.width}x{tex.height} from '{found}', {CompareAlpha(sent, received)}");
            Destroy(receiver);
        }

        // Share of clear, half covered and solid pixels in both pictures, and how many differ (the avatar may have moved a little).
        static string CompareAlpha(Color32[] sent, Color32[] received)
        {
            string Shares(Color32[] p)
            {
                int clear = 0, solid = 0;
                foreach (var c in p)
                {
                    if (c.a == 0) clear++;
                    else if (c.a == 255) solid++;
                }
                return $"clear {100f * clear / p.Length:0.0}% partial {100f * (p.Length - clear - solid) / p.Length:0.00}% solid {100f * solid / p.Length:0.0}%";
            }
            string text = $"sent [{Shares(sent)}] received [{Shares(received)}]";
            if (sent.Length != received.Length) return text + " sizes differ";
            int alpha = 0;
            double colour = 0;
            int count = 0;
            for (int i = 0; i < sent.Length; i++)
            {
                if (Mathf.Abs(sent[i].a - received[i].a) > 16) alpha++;
                if (sent[i].a != 255 || received[i].a != 255) continue;
                colour += Mathf.Abs(sent[i].r - received[i].r) + Mathf.Abs(sent[i].g - received[i].g) + Mathf.Abs(sent[i].b - received[i].b);
                count += 3;
            }
            return text + $" alpha differs in {100f * alpha / sent.Length:0.00}% of the pixels, mean colour difference {(count > 0 ? colour / count : 0):0.00}/255";
        }

        IEnumerator SwapTest(string a, string b, int count)
        {
            OpenPerf();
            for (int i = 0; i < count; i++)
            {
                var load = _app.LoadAvatar(i % 2 == 0 ? b : a);
                while (!load.IsCompleted) yield return null;
                for (int f = 0; f < 10; f++) yield return null;
                GC.Collect();
                yield return Resources.UnloadUnusedAssets();
                WritePerf($"swap{i}");
                if (!load.Result) Log("swap failed: " + _app.Avatar.Error);
            }
            Capture(9999);
        }

        IEnumerator Soak(float minutes)
        {
            OpenPerf();
            if (_app.Settings.syphonEnabled) StartCoroutine(SenderCheck(20f));
            float start = Time.realtimeSinceStartup;
            float next = 0f;
            int captures = 0;
            while (Time.realtimeSinceStartup - start < minutes * 60f)
            {
                yield return null;
                float elapsed = Time.realtimeSinceStartup - start;
                if (elapsed >= next)
                {
                    WritePerf($"{elapsed:0}");
                    next += 10f;
                    if (captures < 4 && elapsed >= captures * minutes * 20f)
                    {
                        Capture(100000 + captures);
                        captures++;
                    }
                }
            }
        }

        void OpenLog()
        {
            _log = new StreamWriter(Path.Combine(_out, "log.csv"), false, new UTF8Encoding(false));
            _log.WriteLine("frame,time,found,confidence,obs_yaw,obs_pitch,obs_roll,obs_eyeL,obs_eyeR,obs_mouth,obs_mouthW,obs_brow,obs_gazeX," +
                           "tracking,head_yaw,head_pitch,head_roll,lean_roll,blinkL,blinkR,brow,look_yaw,look_pitch," +
                           "aa,ih,ou,ee,oh,audio_level,p_a,p_i,p_u,p_e,p_o," +
                           "bone_pitch,bone_yaw,bone_roll,w_blinkL,w_blinkR,w_aa,w_ih,w_ou,w_ee,w_oh,track_fps,process_ms,render_fps,spring_deg,spring_inside,spring_inside_arm," +
                           "quality,inside,precision,brightness,gain,noise,smoothed,lm_jitter,eye_px," +
                           "body_found,body_fps,body_ms,body3d_fps,body3d_ms,torso_w,torso_roll,torso_pitch,torso_yaw,shrug,upper_len,fore_len,clearance,ang_speed,shoulder_px,shoulder_x,shoulder_y,body_picture_w," +
                           BodyColumns("L") + "," + BodyColumns("R"));
        }

        static string BodyColumns(string side)
        {
            var c = new StringBuilder();
            foreach (var n in new[] { "arm_w", "elbow_w", "hand_w", "finger_w", "curl", "spread",
                         "o_sh_x", "o_sh_y", "o_el_x", "o_el_y", "o_el_seen", "o_wr_x", "o_wr_y", "o_wr_seen", "o_tip_x", "o_tip_y", "o_tip_seen",
                         "a_el_x", "a_el_y", "a_wr_x", "a_wr_y", "a_tip_x", "a_tip_y", "a_clear" })
                c.Append(side).Append('_').Append(n).Append(',');
            c.Length--;
            return c.ToString();
        }

        void WriteRow(int frame)
        {
            var o = _app.Solver.LastObservation;
            var p = _app.Pose;
            var an = _app.LipSync.Analyzer;
            var bone = _app.Avatar.HeadBoneAngles;
            var av = _app.Avatar;
            _line.Clear();
            Append(frame).Append(Time.time).Append(o.Found ? 1 : 0).Append(o.Confidence)
                .Append(o.Yaw).Append(o.Pitch).Append(o.Roll).Append(o.EyeLeft).Append(o.EyeRight).Append(o.MouthOpen).Append(o.MouthWidth)
                .Append((o.BrowLeft + o.BrowRight) * 0.5f).Append(o.GazeX)
                .Append(p.TrackingWeight).Append(p.HeadYaw).Append(p.HeadPitch).Append(p.HeadRoll).Append(p.LeanRoll)
                .Append(p.BlinkLeft).Append(p.BlinkRight).Append(p.BrowUp).Append(p.LookYaw).Append(p.LookPitch)
                .Append(p.Aa).Append(p.Ih).Append(p.Ou).Append(p.Ee).Append(p.Oh).Append(an.Level);
            for (int i = 0; i < 5; i++) Append(an.Probabilities[i]);
            Append(bone.x).Append(bone.y).Append(bone.z)
                .Append(av.ActualWeight(ExpressionKey.BlinkLeft)).Append(av.ActualWeight(ExpressionKey.BlinkRight))
                .Append(av.ActualWeight(ExpressionKey.Aa)).Append(av.ActualWeight(ExpressionKey.Ih)).Append(av.ActualWeight(ExpressionKey.Ou))
                .Append(av.ActualWeight(ExpressionKey.Ee)).Append(av.ActualWeight(ExpressionKey.Oh))
                .Append(_app.Tracker.TrackingFps).Append(_app.Tracker.ProcessMs).Append(_app.RenderFps)
                .Append(av.SpringDeviation).Append(av.SpringJointsInsideSleeves).Append(av.SpringJointsInsideArms)
                .Append(o.Quality).Append(o.Inside).Append(o.Precision).Append(o.Brightness).Append(o.Gain).Append(o.Noise)
                .Append(o.Smoothed ? 1 : 0).Append(o.LandmarkJitter).Append(o.EyeDistancePixels);
            var bs = _app.BodySolver;
            var bp = bs.Pose;
            var bt = _app.Tracker.Body;
            var rig = av.Rig;
            Append(bs.BodyFound ? 1 : 0).Append(bt.Fps).Append(bt.ProcessMs).Append(bt.Fps3D).Append(bt.ProcessMs3D)
                .Append(bp.TorsoWeight).Append(bp.Roll).Append(bp.Pitch).Append(bp.Yaw).Append(bp.ShrugLeft)
                .Append(bs.UpperArmLength).Append(bs.ForearmLength).Append(rig.MinClearance < 1e8f ? rig.MinClearance : 9f).Append(rig.MaxAngularSpeed);
            var shoulders = ((Vector2)bs.Last[VTuber.Tracking.BodyJoint.LeftShoulder] + (Vector2)bs.Last[VTuber.Tracking.BodyJoint.RightShoulder]) * 0.5f;
            Append(bs.ShoulderWidthPixels).Append(shoulders.x).Append(shoulders.y).Append(bs.Last.Width);
            AppendArm(bp.Left, bs.ObservedLeft, rig.Left);
            AppendArm(bp.Right, bs.ObservedRight, rig.Right);
            _line.Length--;
            _log.WriteLine(_line.ToString());
        }

        void AppendArm(VTuber.Avatar.ArmPose p, Vector3[] observed, VTuber.Avatar.BodyRig.Side side)
        {
            float curl = 0f, spread = 0f;
            for (int i = 3; i < 15; i++) curl += p.Curl[i];
            for (int i = 1; i < 5; i++) spread += Mathf.Abs(p.Spread[i]);
            Append(p.Weight).Append(p.ElbowWeight).Append(p.HandWeight).Append(p.FingerWeight).Append(curl / 12f).Append(spread / 4f);
            Append(observed[0].x).Append(observed[0].y);
            for (int i = 1; i < 4; i++) Append(observed[i].x).Append(observed[i].y).Append(observed[i].z);
            Append(side.Elbow.x).Append(side.Elbow.y).Append(side.Wrist.x).Append(side.Wrist.y).Append(side.Tip.x).Append(side.Tip.y).Append(side.Clearance);
        }

        TestRunner Append(float v)
        {
            _line.Append(v.ToString("0.####", Inv)).Append(',');
            return this;
        }

        void OpenPerf()
        {
            _perf = new StreamWriter(Path.Combine(_out, "perf.csv"), false, new UTF8Encoding(false));
            _perf.WriteLine("label,realtime,frame,render_fps,track_fps,process_ms,mono_used_mb,mono_heap_mb,unity_allocated_mb,unity_reserved_mb,gfx_mb,gc_count,tracking");
        }

        void WritePerf(string label)
        {
            const float mb = 1f / (1024f * 1024f);
            _perf.WriteLine(string.Join(",", label,
                Time.realtimeSinceStartup.ToString("0.0", Inv), Time.frameCount,
                _app.RenderFps.ToString("0.0", Inv), _app.Tracker.TrackingFps.ToString("0.0", Inv), _app.Tracker.ProcessMs.ToString("0.0", Inv),
                (Profiler.GetMonoUsedSizeLong() * mb).ToString("0.0", Inv), (Profiler.GetMonoHeapSizeLong() * mb).ToString("0.0", Inv),
                (Profiler.GetTotalAllocatedMemoryLong() * mb).ToString("0.0", Inv), (Profiler.GetTotalReservedMemoryLong() * mb).ToString("0.0", Inv),
                (Profiler.GetAllocatedMemoryForGraphicsDriver() * mb).ToString("0.0", Inv), GC.CollectionCount(0),
                _app.Solver.TrackingWeight.ToString("0.00", Inv)));
            _perf.Flush();
        }

        void Capture(int frame)
        {
            var rt = _app.Output.Output;
            if (rt == null) return;
            SavePng(rt, Path.Combine(_out, "frames", $"out_{frame:D6}.png"));
            var src = _app.Tracker.SourceTexture;
            if (src != null && src.width > 16)
            {
                var tmp = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(src, tmp);
                SavePng(tmp, Path.Combine(_out, "frames", $"src_{frame:D6}.png"));
                RenderTexture.ReleaseTemporary(tmp);
            }
        }

        static Color32[] SavePng(RenderTexture rt, string path)
        {
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            File.WriteAllBytes(path, tex.EncodeToPNG());
            var pixels = tex.GetPixels32();
            Destroy(tex);
            return pixels;
        }

        void Log(string message)
        {
            Debug.Log("[VTTest] " + message);
            File.AppendAllText(Path.Combine(_out, "test.log"), message + "\n");
        }

        void Finish()
        {
            _log?.Dispose();
            _perf?.Dispose();
            Log("test finished");
            Application.Quit(0);
        }
    }
}
