using System.Collections.Generic;
using Klak.Syphon;
using UnityEngine;

namespace VTuber.Output
{
    public sealed class SyphonSender : TextureSender
    {
        SyphonServer _server;
        SyphonResources _resources;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Register()
        {
            SystemName = "Syphon";
            Factory = (owner, resources) =>
            {
                var sender = owner.AddComponent<SyphonSender>();
                sender._resources = (SyphonResources)resources;
                return sender;
            };
        }

        public override string PublishedName => _server != null ? _server.ServerName : "";

        public override void Configure(string publishedName, Texture source, bool keepAlpha)
        {
            if (_server == null)
            {
                _server = gameObject.AddComponent<SyphonServer>();
                _server.Resources = _resources;
                _server.ServerName = publishedName;
                _server.CaptureMethod = CaptureMethod.Texture;
            }
            if (_server.SourceTexture != source) _server.SourceTexture = source;
            _server.KeepAlpha = keepAlpha;
        }

        void OnEnable()
        {
            if (_server != null) _server.enabled = true;
        }

        void OnDisable()
        {
            if (_server != null) _server.enabled = false;
        }

        public override IEnumerable<string> FindSources() => SyphonServerDirectory.ServerNames;

        public override TextureReceiver Receive(string source)
        {
            var receiver = gameObject.AddComponent<SyphonReceiver>();
            receiver.Connect(source.Contains("/") ? source.Substring(source.IndexOf('/') + 1) : source);
            return receiver;
        }
    }

    public sealed class SyphonReceiver : TextureReceiver
    {
        SyphonClient _client;

        public override Texture Picture => _client != null ? _client.Texture : null;

        public void Connect(string server)
        {
            _client = gameObject.AddComponent<SyphonClient>();
            _client.ServerName = server;
        }

        void OnDestroy()
        {
            if (_client != null) Destroy(_client);
        }
    }
}
