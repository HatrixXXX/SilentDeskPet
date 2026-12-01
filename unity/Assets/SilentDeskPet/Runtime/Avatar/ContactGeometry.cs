using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    // The tables and immutable triangle lists are shared. Pose trees, transforms,
    // temporary meshes and response history remain inside each contact solver.
    internal static class ContactGeometry
    {
        static readonly Dictionary<string, byte[]> bytes = new Dictionary<string, byte[]>();
        static readonly Dictionary<string, int[]> indices = new Dictionary<string, int[]>();
        public static Stream Open(string name)
        {
            if (!bytes.TryGetValue(name, out var data))
            {
                var resource = Resources.Load<TextAsset>("ContactGeometry/" + name);
                if (resource == null) throw new FileNotFoundException("Missing fixed contact geometry: " + name);
                data = resource.bytes;
                bytes.Add(name, data);
            }
            return new MemoryStream(data, false);
        }
        public static int[] ReadIndices(BinaryReader reader, string source)
        {
            string key = source + ":" + reader.BaseStream.Position;
            int count = reader.ReadInt32();
            if (indices.TryGetValue(key, out var cached))
            {
                if (cached.Length != count) throw new InvalidDataException("Contact table length changed");
                reader.BaseStream.Position += count * 2L;
                return cached;
            }
            var result = new int[count];
            for (int i = 0; i < count; i++) result[i] = reader.ReadUInt16();
            indices.Add(key, result);
            return result;
        }
    }
}
