using System.Collections.Generic;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The skin materials of one aircraft while liveries with a surface of their own come and go. The game gives a livery a colour map and one gloss value; metal, smoothness and panel lines belong to the
    /// aircraft. This puts a livery's own maps into the shader's _Metallic (red = metal, alpha = smoothness) and _Normal, remembers what was there, and puts that back for the next livery.
    /// Colour, gloss, hit points and the damage maps stay the game's business: holes, soot and dents work as ever. No game types here, so that the editor can test it.
    /// </summary>
    internal sealed class LiverySurface
    {
        public static readonly int Metallic = Shader.PropertyToID("_Metallic"), Normal = Shader.PropertyToID("_Normal");

        private struct Maps { public Texture Metallic, Normal; }

        private readonly Dictionary<Material, Maps> own = new Dictionary<Material, Maps>();

        /// <summary>Some material wears a livery's maps now.</summary>
        public bool Worn => own.Count > 0;

        /// <param name="materials">the aircraft's own instances, never a shared asset</param>
        /// <param name="metallic">null = the aircraft's own map</param>
        /// <param name="normal">null = the aircraft's own map</param>
        /// <returns>how many materials were changed; 0 for a livery without maps on an aircraft that never wore any</returns>
        public int Put(IEnumerable<Material> materials, Texture metallic, Texture normal)
        {
            bool plain = metallic == null && normal == null;
            if (plain && own.Count == 0) return 0;
            int changed = 0;
            foreach (Material m in materials)
            {
                if (m == null || !m.HasProperty(Metallic) || !m.HasProperty(Normal)) continue;
                if (!own.TryGetValue(m, out Maps was))
                {
                    if (plain) continue;
                    own[m] = was = new Maps { Metallic = m.GetTexture(Metallic), Normal = m.GetTexture(Normal) };
                }
                m.SetTexture(Metallic, metallic != null ? metallic : was.Metallic);
                m.SetTexture(Normal, normal != null ? normal : was.Normal);
                changed++;
            }
            if (plain) own.Clear();
            return changed;
        }
    }
}
