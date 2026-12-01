using System;
using System.Collections.Generic;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    internal static class FixedAlphaMasks
    {
        [Serializable] sealed class Entry { public string material,alpha; public int width,height; [NonSerialized] public byte[] bytes; }
        [Serializable] sealed class Document { public Entry[] masks; }
        static Dictionary<string,Entry> entries;
        public static bool Opaque(Material material,Vector2 uv)
        {
            if(material==null)return false;
            if(entries==null)
            {
                entries=new Dictionary<string,Entry>(StringComparer.Ordinal);
                var text=Resources.Load<TextAsset>("FixedAlphaMasks");
                if(text==null)throw new InvalidOperationException("Fixed avatar alpha hit masks are missing");
                foreach(var entry in JsonUtility.FromJson<Document>(text.text).masks){entry.bytes=Convert.FromBase64String(entry.alpha);entries.Add(entry.material,entry);}
            }
            if(!entries.TryGetValue(material.name,out var mask))return true;
            var scale=material.mainTextureScale;var offset=material.mainTextureOffset;
            float u=Mathf.Repeat(uv.x*scale.x+offset.x,1),v=Mathf.Repeat(uv.y*scale.y+offset.y,1);
            int x=Mathf.Min(mask.width-1,(int)(u*mask.width));
            int y=Mathf.Min(mask.height-1,(int)(v*mask.height));
            // PNG rows start at the top, while Unity texture UVs start at the bottom.
            return mask.bytes[(mask.height-1-y)*mask.width+x]>=32;
        }
    }
}
