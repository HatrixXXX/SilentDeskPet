using System;
using System.IO;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    // All actors read the same neutral head/hair surface. Only the pose
    // transforms belong to the actor.
    sealed class QHeadClothContact
    {
        sealed class Grid
        {
            internal readonly string Hash;
            internal readonly float Step;
            readonly Vector3 origin;
            readonly int nx, ny, nz;
            readonly short[] values;

            internal Grid(byte[] bytes)
            {
                using (var stream = new BinaryReader(new MemoryStream(bytes)))
                {
                    if (stream.ReadUInt32() != 0x31444851) throw new InvalidDataException("Invalid Q head contact field.");
                    Hash = BitConverter.ToString(stream.ReadBytes(32)).Replace("-", "");
                    nx = stream.ReadInt32(); ny = stream.ReadInt32(); nz = stream.ReadInt32();
                    origin = new Vector3(stream.ReadSingle(), stream.ReadSingle(), stream.ReadSingle());
                    Step = stream.ReadSingle();
                    int length = checked(nx * ny * nz);
                    if (Step <= 0 || stream.BaseStream.Length - stream.BaseStream.Position != 2L * length)
                        throw new InvalidDataException("Truncated Q head contact field.");
                    values = new short[length];
                    Buffer.BlockCopy(bytes, (int)stream.BaseStream.Position, values, 0, length * 2);
                }
            }

            // Trilinear interpolation and the gradient of that same distance.
            internal float Distance(Vector3 position, out Vector3 normal)
            {
                normal = Vector3.zero;
                var p = (position - origin) / Step;
                int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), z = Mathf.FloorToInt(p.z);
                if (x < 0 || y < 0 || z < 0 || x >= nx-1 || y >= ny-1 || z >= nz-1) return float.PositiveInfinity;
                int i = (x*ny + y)*nz + z, stride = ny*nz;
                float fx = p.x-x, fy = p.y-y, fz = p.z-z;
                float a=values[i], b=values[i+1], c=values[i+nz], d=values[i+nz+1];
                float e=values[i+stride], f=values[i+stride+1], g=values[i+stride+nz], h=values[i+stride+nz+1];
                float az=Mathf.Lerp(a,b,fz), cz=Mathf.Lerp(c,d,fz), ez=Mathf.Lerp(e,f,fz), gz=Mathf.Lerp(g,h,fz);
                float lo=Mathf.Lerp(az,cz,fy), hi=Mathf.Lerp(ez,gz,fy);
                normal = new Vector3(hi-lo, Mathf.Lerp(cz-az,gz-ez,fx),
                    Mathf.Lerp(Mathf.Lerp(b-a,d-c,fy),Mathf.Lerp(f-e,h-g,fy),fx));
                return Mathf.Lerp(lo,hi,fx)*.0001f;
            }
        }

        static TextAsset sharedAsset;
        static Grid sharedGrid;
        readonly Grid grid;
        readonly Transform root, head;
        readonly Matrix4x4 rest;
        Matrix4x4 toRest, fromRest;

        public QHeadClothContact(Transform root, Transform head, TextAsset source, string modelHash)
        {
            this.root = root;
            this.head = head;
            rest = root.worldToLocalMatrix * head.localToWorldMatrix;
            if (sharedAsset != source)
            {
                sharedGrid = new Grid(source.bytes);
                sharedAsset = source;
            }
            grid = sharedGrid;
            if (!string.Equals(grid.Hash, modelHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Q head contact field and character do not match.");
        }

        public void SetPose()
        {
            toRest = rest * head.worldToLocalMatrix * root.localToWorldMatrix;
            fromRest = toRest.inverse;
        }

        public float RestClearance(Vector3 position) => Mathf.Min(grid.Step*.5f,grid.Distance(position,out _));

        public Vector3 Correction(Vector3 position, float clearance)
        {
            float distance = grid.Distance(toRest.MultiplyPoint3x4(position),out var normal);
            if (distance >= clearance) return Vector3.zero;
            return fromRest.MultiplyVector(normal.normalized * (clearance-distance));
        }
    }
}
