using System;
using System.IO;
using NOKit.Editor;
using UnityEditor;
using UnityEngine;

namespace QS46Vandal.Editor
{
    /// <summary>
    /// art/hud/tilt_icon.png becomes Assets/Mod/Generated/hud/&lt;prefix&gt;tilt_icon.png in the bundle; the plugin (TiltIcon) loads it by path. Size, clamping and mip maps
    /// as the game's own icon: white lines on solid black. Drawn by art/ui/tilt_icon.py.
    /// </summary>
    public static class HudIconBuilder
    {
        [NOKitBuilder(500)]
        public static void Build()
        {
            string path = Kit.WriteBytes("hud/" + Kit.Prefix + "tilt_icon.png", File.ReadAllBytes(Path.Combine(StockIndex.Root, "art", "hud", "tilt_icon.png")));
            Kit.Configure<TextureImporter>(path, i =>
            {
                i.textureType = TextureImporterType.Default;
                i.sRGBTexture = true;
                i.mipmapEnabled = true;
                i.wrapMode = TextureWrapMode.Clamp;
                i.anisoLevel = 1;
                i.npotScale = TextureImporterNPOTScale.None;
                i.textureCompression = TextureImporterCompression.CompressedHQ;
            });
            Texture2D t = Kit.Load<Texture2D>(path);
            if (t.width != 256 || t.height != 512) throw new Exception($"{path} is {t.width} x {t.height}, the gauge needs 256 x 512");
        }
    }
}
