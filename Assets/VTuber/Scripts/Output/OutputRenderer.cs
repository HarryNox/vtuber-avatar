using Klak.Syphon;
using UnityEngine;
using UnityEngine.Rendering;
using VTuber.App;
using VTuber.Avatar;

namespace VTuber.Output
{
    public sealed class OutputRenderer : MonoBehaviour
    {
        public RenderTexture Output => _output;
        public Camera AvatarCamera => _camera;
        public string SyphonName => _syphon != null ? _syphon.ServerName : "";
        public bool SyphonActive => _syphon != null && _syphon.enabled;

        Camera _camera;
        Light _key, _rim;
        RenderTexture _render, _output;
        Material _composite;
        SyphonServer _syphon;
        SyphonResources _syphonResources;
        AvatarHost _avatar;
        int _width, _height, _msaa;
        BackgroundMode _background;
        bool _syphonWanted;

        static readonly int BackgroundId = Shader.PropertyToID("_Background");

        public void Initialize(AvatarHost avatar, Shader composite, SyphonResources syphonResources)
        {
            _avatar = avatar;
            _composite = new Material(composite) { hideFlags = HideFlags.DontSave };
            _syphonResources = syphonResources;

            var camGo = new GameObject("Avatar Camera");
            camGo.transform.SetParent(transform, false);
            _camera = camGo.AddComponent<Camera>();
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0f, 0f, 0f, 0f);
            _camera.nearClipPlane = 0.05f;
            _camera.farClipPlane = 50f;
            _camera.allowHDR = false;
            _camera.allowMSAA = true;
            _camera.enabled = false;

            _key = CreateLight("Key Light", LightShadows.Soft);
            _rim = CreateLight("Rim Light", LightShadows.None);

            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.skybox = null;
            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.shadowResolution = ShadowResolution.VeryHigh;
            QualitySettings.shadowDistance = 6f;
            QualitySettings.shadowCascades = 1;
            QualitySettings.shadowProjection = ShadowProjection.StableFit;
            QualitySettings.antiAliasing = 0;
        }

        Light CreateLight(string name, LightShadows shadows)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.shadows = shadows;
            l.shadowStrength = 0.45f;
            l.shadowBias = 0.02f;
            l.shadowNormalBias = 0.25f;
            l.shadowResolution = LightShadowResolution.VeryHigh;
            return l;
        }

        public void Apply(AppSettings s)
        {
            int w = Mathf.Clamp(s.outputWidth, 256, 4096);
            int h = Mathf.Clamp(s.outputHeight, 256, 4096);
            int msaa = s.msaa >= 8 ? 8 : s.msaa >= 4 ? 4 : s.msaa >= 2 ? 2 : 1;
            if (_render == null || w != _width || h != _height || msaa != _msaa)
            {
                _width = w;
                _height = h;
                _msaa = msaa;
                ReleaseTargets();
                _render = new RenderTexture(new RenderTextureDescriptor(w, h, RenderTextureFormat.ARGB32, 24)
                {
                    msaaSamples = msaa,
                    sRGB = QualitySettings.activeColorSpace == ColorSpace.Linear,
                }) { name = "Avatar Render" };
                _output = new RenderTexture(new RenderTextureDescriptor(w, h, RenderTextureFormat.ARGB32, 0)
                {
                    sRGB = QualitySettings.activeColorSpace == ColorSpace.Linear,
                }) { name = "Avatar Output" };
                _render.Create();
                _output.Create();
                _camera.targetTexture = _render;
                if (_syphon != null) _syphon.SourceTexture = _output;
            }

            _background = s.background;
            Color bg = s.background switch
            {
                BackgroundMode.Green => new Color(0f, 1f, 0f, 1f),
                BackgroundMode.Blue => new Color(0f, 0f, 1f, 1f),
                BackgroundMode.Magenta => new Color(1f, 0f, 1f, 1f),
                _ => new Color(0f, 0f, 0f, 0f),
            };
            _composite.SetColor(BackgroundId, QualitySettings.activeColorSpace == ColorSpace.Linear ? bg.linear : bg);

            _camera.fieldOfView = s.viewFov;
            _key.intensity = s.lightIntensity;
            _key.transform.rotation = Quaternion.Euler(s.lightPitch, 180f + s.lightYaw, 0f);
            _rim.intensity = s.rimLight;
            _rim.color = new Color(1f, 0.97f, 0.94f);
            _rim.transform.rotation = Quaternion.Euler(20f, -s.lightYaw * 0.5f + 10f, 0f);
            RenderSettings.ambientLight = new Color(s.ambient, s.ambient, s.ambient * 1.02f);

            _syphonWanted = s.syphonEnabled;
            UpdateSyphon(s.background == BackgroundMode.Transparent);
        }

        void UpdateSyphon(bool keepAlpha)
        {
            if (!_syphonWanted)
            {
                if (_syphon != null) _syphon.enabled = false;
                return;
            }
            if (_syphon == null)
            {
                _syphon = gameObject.AddComponent<SyphonServer>();
                _syphon.Resources = _syphonResources;
                _syphon.ServerName = "VTuber Avatar";
                _syphon.CaptureMethod = CaptureMethod.Texture;
                _syphon.SourceTexture = _output;
            }
            _syphon.KeepAlpha = keepAlpha;
            _syphon.enabled = true;
        }

        public void UpdateFraming(AppSettings s)
        {
            float headHeight = _avatar != null && _avatar.HasAvatar ? _avatar.HeadHeight : 1.4f;
            float scale = headHeight / 1.4f;
            var target = new Vector3(s.viewOffsetX * scale, headHeight + s.viewHeight * scale, 0f);
            _camera.transform.position = target + new Vector3(0f, 0f, s.viewDistance * scale);
            _camera.transform.rotation = Quaternion.LookRotation(Vector3.back, Vector3.up);
            if (_avatar != null) _avatar.transform.rotation = Quaternion.Euler(0f, s.avatarYaw, 0f);
        }

        public void Render()
        {
            if (_render == null) return;
            _camera.Render();
            Graphics.Blit(_render, _output, _composite);
        }

        void ReleaseTargets()
        {
            if (_camera != null) _camera.targetTexture = null;
            if (_render != null) { _render.Release(); Destroy(_render); }
            if (_output != null) { _output.Release(); Destroy(_output); }
            _render = _output = null;
        }

        void OnDestroy()
        {
            ReleaseTargets();
            if (_composite != null) Destroy(_composite);
        }

        public bool Transparent => _background == BackgroundMode.Transparent;
    }
}
