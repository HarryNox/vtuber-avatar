using System;
using System.Collections.Generic;
using UnityEngine;

namespace VTuber.Output
{
    // Hands the finished picture with its alpha channel to other apps on the same computer (OBS): Syphon on macOS, Spout on
    // Windows. The implementations live in assemblies of their own that only compile for their platform and register here.
    public abstract class TextureSender : MonoBehaviour
    {
        public static Func<GameObject, UnityEngine.Object, TextureSender> Factory;
        // "Syphon" or "Spout"; empty where the platform has nothing of the kind.
        public static string SystemName = "";
        public static bool Available => Factory != null;

        // The name under which other apps see the picture.
        public abstract string PublishedName { get; }
        public abstract void Configure(string publishedName, Texture source, bool keepAlpha);

        // Verification: receives pictures the way OBS does.
        public abstract IEnumerable<string> FindSources();
        public abstract TextureReceiver Receive(string source);
    }

    public abstract class TextureReceiver : MonoBehaviour
    {
        public abstract Texture Picture { get; }
    }
}
