using System.Collections.Generic;
using Klak.Spout;
using UnityEngine;

namespace VTuber.Output
{
    public sealed class SpoutTextureSender : TextureSender
    {
        SpoutSender _sender;
        SpoutResources _resources;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Register()
        {
            SystemName = "Spout";
            Factory = (owner, resources) =>
            {
                var sender = owner.AddComponent<SpoutTextureSender>();
                sender._resources = (SpoutResources)resources;
                return sender;
            };
        }

        public override string PublishedName => _sender != null ? _sender.spoutName : "";

        public override void Configure(string publishedName, Texture source, bool keepAlpha)
        {
            if (_sender == null)
            {
                _sender = gameObject.AddComponent<SpoutSender>();
                _sender.SetResources(_resources);
                _sender.spoutName = publishedName;
                _sender.captureMethod = CaptureMethod.Texture;
            }
            _sender.sourceTexture = source;
            _sender.keepAlpha = keepAlpha;
        }

        void OnEnable()
        {
            if (_sender != null) _sender.enabled = true;
        }

        void OnDisable()
        {
            if (_sender != null) _sender.enabled = false;
        }

        public override IEnumerable<string> FindSources() => SpoutManager.GetSourceNames();

        public override TextureReceiver Receive(string source)
        {
            var receiver = gameObject.AddComponent<SpoutTextureReceiver>();
            receiver.Connect(source, _resources);
            return receiver;
        }
    }

    public sealed class SpoutTextureReceiver : TextureReceiver
    {
        SpoutReceiver _receiver;

        public override Texture Picture => _receiver != null ? _receiver.receivedTexture : null;

        public void Connect(string source, SpoutResources resources)
        {
            _receiver = gameObject.AddComponent<SpoutReceiver>();
            _receiver.SetResources(resources);
            _receiver.sourceName = source;
        }

        void OnDestroy()
        {
            if (_receiver != null) Destroy(_receiver);
        }
    }
}
