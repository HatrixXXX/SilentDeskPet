using System;
using UnityEngine;

namespace SilentDeskPet.Avatar
{
    public sealed partial class SilentContactSolver
    {
        struct ContactTriangle
        {
            public Vector3 a, b, c, lo, hi, normal;
            float inverse, px, py, qx, qy;
            int axis;

            public ContactTriangle(Vector3 a, Vector3 b, Vector3 c)
            {
                this.a = a;
                this.b = b;
                this.c = c;
                lo = Vector3.Min(a, Vector3.Min(b, c));
                hi = Vector3.Max(a, Vector3.Max(b, c));
                Vector3 p = b - a, q = c - a;
                normal = Vector3.Cross(p, q);
                float x = Mathf.Abs(normal.x), y = Mathf.Abs(normal.y), z = Mathf.Abs(normal.z);
                axis = x >= y && x >= z ? 0 : y >= z ? 1 : 2;
                px = axis == 0 ? p.y : p.x;
                py = axis == 2 ? p.y : p.z;
                qx = axis == 0 ? q.y : q.x;
                qy = axis == 2 ? q.y : q.z;
                float d = px * qy - py * qx;
                inverse = Mathf.Abs(d) > 1e-11f ? 1f / d : 0f;
            }
            bool Inside(Vector3 v)
            {
                var d = v - a;
                float x = axis == 0 ? d.y : d.x, y = axis == 2 ? d.y : d.z;
                float p = (x * qy - y * qx) * inverse, q = (px * y - py * x) * inverse;
                return p > -.00002f && q > -.00002f && p + q < 1.00002f;
            }
            bool Edge(Vector3 p, Vector3 q, float u, float v)
            {
                return ((u < 0f) != (v < 0f)) && Inside(p + (q - p) * (u / (u - v)));
            }
            public bool Intersects(ref ContactTriangle t)
            {
                if (inverse == 0 || t.inverse == 0 || lo.x > t.hi.x || lo.y > t.hi.y || lo.z > t.hi.z ||
                    hi.x < t.lo.x || hi.y < t.lo.y || hi.z < t.lo.z)
                    return false;
                float u = Vector3.Dot(t.a - a, normal), v = Vector3.Dot(t.b - a, normal),
                      w = Vector3.Dot(t.c - a, normal);
                if ((u > 0 && v > 0 && w > 0) || (u < 0 && v < 0 && w < 0))
                    return false;
                float x = Vector3.Dot(a - t.a, t.normal), y = Vector3.Dot(b - t.a, t.normal),
                      z = Vector3.Dot(c - t.a, t.normal);
                if ((x > 0 && y > 0 && z > 0) || (x < 0 && y < 0 && z < 0))
                    return false;
                return Edge(t.a, t.b, u, v) || Edge(t.b, t.c, v, w) || Edge(t.c, t.a, w, u) ||
                       t.Edge(a, b, x, y) || t.Edge(b, c, y, z) || t.Edge(c, a, z, x);
            }
        }

        sealed class ContactTree
        {
            sealed class Node
            {
                public int first, count;
                public int left = -1, right = -1;
                public int[] points;
                public Vector3 lo, hi;
            }
            sealed class CompareAxis : System.Collections.Generic.IComparer<int>
            {
                public int axis;
                public Vector3[] centers;
                public int Compare(int a, int b)
                {
                    return centers[a][axis].CompareTo(centers[b][axis]);
                }
            }
            readonly int[] triangles, order, used, local, faceStamp, canonical;
            readonly ContactTriangle[] faces;
            readonly Vector3[] positions;
            readonly Node[] nodes;
            bool[] responsiveFaces;
            Vector3 lo, hi;
            int generation = -1;
            int faceRevision;
            public ContactTree(int[] triangles, Vector3[] rest)
            {
                this.triangles = triangles;
                canonical = new int[triangles.Length];
                var keys = new System.Collections.Generic.Dictionary<Vector3, int>();
                for (int k = 0; k < triangles.Length; k++)
                {
                    Vector3 point = rest[triangles[k]];
                    int id;
                    if (!keys.TryGetValue(point, out id))
                    {
                        id = keys.Count;
                        keys.Add(point, id);
                    }
                    canonical[k] = id;
                }
                var verts = new System.Collections.Generic.Dictionary<int, int>();
                local = new int[triangles.Length];
                for (int j = 0; j < triangles.Length; j++)
                {
                    int v = triangles[j], n;
                    if (!verts.TryGetValue(v, out n))
                    {
                        n = verts.Count;
                        verts.Add(v, n);
                    }
                    local[j] = n;
                }
                used = new int[verts.Count];
                foreach (var pair in verts)
                    used[pair.Value] = pair.Key;
                positions = new Vector3[used.Length];
                int nfaces = triangles.Length / 3;
                order = new int[nfaces];
                faces = new ContactTriangle[nfaces];
                faceStamp = new int[nfaces];
                var centers = new Vector3[nfaces];
                for (int i = 0; i < nfaces; i++)
                {
                    order[i] = i;
                    centers[i] =
                        (rest[triangles[i * 3]] + rest[triangles[i * 3 + 1]] + rest[triangles[i * 3 + 2]]) / 3f;
                }
                var list = new System.Collections.Generic.List<Node>();
                Partition(list, centers, 0, nfaces);
                nodes = list.ToArray();
            }
            // A solver must not search for a correction to contacts it cannot change.
            // Leave ordinary contact trees unfiltered; the hem supplies its own influence mask.
            public void RestrictToResponsiveVertices(bool[] responsive)
            {
                responsiveFaces = new bool[faces.Length];
                for (int i = 0; i < faces.Length; i++)
                    responsiveFaces[i] = responsive[triangles[3*i]] || responsive[triangles[3*i+1]] ||
                                         responsive[triangles[3*i+2]];
            }
            bool CanChange(int a, ContactTree other, int b)
            {
                return responsiveFaces == null && other.responsiveFaces == null ||
                    responsiveFaces != null && responsiveFaces[a] ||
                    other.responsiveFaces != null && other.responsiveFaces[b];
            }
            int Partition(System.Collections.Generic.List<Node> values, Vector3[] centers, int start, int length)
            {
                var node = new Node { first = start, count = length };
                int index = values.Count;
                values.Add(node);
                if (length <= 7)
                {
                    var vertices = new System.Collections.Generic.HashSet<int>();
                    for (int j = start; j < start + length; j++)
                    {
                        int t = order[j] * 3;
                        vertices.Add(local[t]);
                        vertices.Add(local[t + 1]);
                        vertices.Add(local[t + 2]);
                    }
                    node.points = new int[vertices.Count];
                    vertices.CopyTo(node.points);
                    return index;
                }
                Vector3 tiny = centers[order[start]], large = tiny;
                for (int j = start + 1; j < start + length; j++)
                {
                    var c = centers[order[j]];
                    tiny = Vector3.Min(tiny, c);
                    large = Vector3.Max(large, c);
                }
                Vector3 extent = large - tiny;
                int axis = extent.x > extent.y ? (extent.x > extent.z ? 0 : 2) : (extent.y > extent.z ? 1 : 2);
                Array.Sort(order, start, length, new CompareAxis { axis = axis, centers = centers });
                int half = length / 2;
                node.left = Partition(values, centers, start, half);
                node.right = Partition(values, centers, start + half, length - half);
                return index;
            }
            public void Update(SilentContactSolver solver, int current, bool index = true)
            {
                if (generation == current)
                    return;
                generation = current;
                faceRevision++;
                for (int i = 0; i < used.Length; i++)
                    positions[i] = solver.Point(used[i]);
                for (int i = nodes.Length - 1; i >= 0; i--)
                {
                    Node n = nodes[i];
                    if (n.left == -1)
                    {
                        var v = n.points;
                        Vector3 lower = positions[v[0]], upper = lower;
                        for (int k = 1; k < v.Length; k++)
                        {
                            var m = positions[v[k]];
                            lower = Vector3.Min(lower, m);
                            upper = Vector3.Max(upper, m);
                        }
                        n.lo = lower;
                        n.hi = upper;
                    }
                    else
                    {
                        var one = nodes[n.left];
                        var two = nodes[n.right];
                        n.lo = Vector3.Min(one.lo, two.lo);
                        n.hi = Vector3.Max(one.hi, two.hi);
                    }
                }
                lo = nodes[0].lo;
                hi = nodes[0].hi;
            }
            void Face(int n)
            {
                if (faceStamp[n] == faceRevision)
                    return;
                faceStamp[n] = faceRevision;
                int i = 3 * n;
                faces[n] =
                    new ContactTriangle(positions[local[i]], positions[local[i + 1]], positions[local[i + 2]]);
            }
            struct BoneBox
            {
                public int index;
                public Vector3 center, half;
            }
            BoneBox[] boxes;
            int boxFrame = -1;
            Vector3 boundLo, boundHi;
            bool hasShapes;
            public bool PrepareBounds(SilentContactSolver solver, Transform armRoot)
            {
                var mins = new Vector3[solver.bones.Length];
                var maxes = new Vector3[mins.Length];
                var included = new bool[mins.Length];
                foreach (int id in used)
                {
                    var w=solver.weights[id];
                    var low=solver.verts[id]; var high=low;
                    if (solver.morphedVertex!=null && solver.morphedVertex[id])
                    {
                        hasShapes=true;
                        low+=solver.morphLow[id]; high+=solver.morphHigh[id];
                    }
                    AddBox(w.boneIndex0,w.weight0,low,high,mins,maxes,included);
                    AddBox(w.boneIndex1,w.weight1,low,high,mins,maxes,included);
                    AddBox(w.boneIndex2,w.weight2,low,high,mins,maxes,included);
                    AddBox(w.boneIndex3,w.weight3,low,high,mins,maxes,included);
                }
                var bb=new System.Collections.Generic.List<BoneBox>();
                for(int i=0;i<included.Length;i++) if(included[i])
                    bb.Add(new BoneBox {index=i,center=(mins[i]+maxes[i])*.5f,half=(maxes[i]-mins[i])*.5f});
                boxes=bb.ToArray();
                boxFrame=-1;
                return armRoot!=null && bb.Exists(b=>solver.bones[b.index].IsChildOf(armRoot));
            }
            static void AddBox(int bone,float weight,Vector3 low,Vector3 high,Vector3[] mins,Vector3[] maxes,bool[] included)
            {
                if(weight<=0f)return;
                Accumulate(bone,weight,low,mins,maxes,included);
                Accumulate(bone,weight,high,mins,maxes,included);
            }
            static void Accumulate(int i, float w, Vector3 p, Vector3[] mins, Vector3[] maxes, bool[] used)
            {
                if (w <= 0)
                    return;
                if (!used[i])
                {
                    mins[i] = p;
                    maxes[i] = p;
                    used[i] = true;
                    return;
                }
                mins[i] = Vector3.Min(mins[i], p);
                maxes[i] = Vector3.Max(maxes[i], p);
            }
            void RefreshBounds(SilentContactSolver solver, int revision)
            {
                if (boxes==null) PrepareBounds(solver,null);
                if (boxFrame != revision)
                {
                    boxFrame = revision;
                    boundLo = new Vector3(900,900,900);
                    boundHi = -boundLo;
                    foreach (var box in boxes)
                    {
                        var m = solver.SkinMatrix(box.index);
                        var c = m.MultiplyPoint3x4(box.center);
                        var h = new Vector3(
                            Mathf.Abs(m.m00)*box.half.x + Mathf.Abs(m.m01)*box.half.y + Mathf.Abs(m.m02)*box.half.z,
                            Mathf.Abs(m.m10)*box.half.x + Mathf.Abs(m.m11)*box.half.y + Mathf.Abs(m.m12)*box.half.z,
                            Mathf.Abs(m.m20)*box.half.x + Mathf.Abs(m.m21)*box.half.y + Mathf.Abs(m.m22)*box.half.z);
                        boundLo = Vector3.Min(boundLo,c-h);
                        boundHi = Vector3.Max(boundHi,c+h);
                    }
                }

            }
            public bool MayTouch(SilentContactSolver solver,int revision,ContactTree first,ContactTree second)
            {
                RefreshBounds(solver,revision);
                return hasShapes && solver.extrapolatedMorph || InBounds(first,0) || InBounds(second,0);
            }
            public bool BroadHits(SilentContactSolver solver,int revision,ContactTree other)
            {
                return BroadHits(solver,revision,other,revision);
            }
            public bool BroadHits(SilentContactSolver solver,int revision,ContactTree other,int otherRevision)
            {
                // A disjoint conservative bone envelope rules out every triangle in the pair.
                // Braid indices use a separate skeleton and retain their exact hierarchy test.
                if (used[0]>=solver.verts.Length || other.used[0]>=solver.verts.Length) return true;
                RefreshBounds(solver,revision); other.RefreshBounds(solver,otherRevision);
                if(solver.extrapolatedMorph && (hasShapes || other.hasShapes)) return true;
                return !(boundLo.x>other.boundHi.x || boundHi.x<other.boundLo.x ||
                    boundLo.y>other.boundHi.y || boundHi.y<other.boundLo.y ||
                    boundLo.z>other.boundHi.z || boundHi.z<other.boundLo.z);
            }
            bool InBounds(ContactTree other, float gap)
            {
                return !(boundLo.x > other.hi.x + gap || boundLo.y > other.hi.y + gap ||
                         boundLo.z > other.hi.z + gap || boundHi.x < other.lo.x - gap ||
                         boundHi.y < other.lo.y - gap || boundHi.z < other.lo.z - gap);
            }
            bool SharesVertex(int a, int b)
            {
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        if (canonical[3 * a + i] == canonical[3 * b + j])
                            return true;
                return false;
            }
            public int SelfHits(int limit)
            {
                return Self(0, limit);
            }
            int Self(int index, int limit)
            {
                var n = nodes[index];
                if (n.left < 0)
                {
                    int count = 0;
                    for (int i = n.first; i < n.first + n.count; i++)
                    {
                        int a = order[i];
                        Face(a);
                        for (int j = i + 1; j < n.first + n.count; j++)
                        {
                            int b = order[j];
                            if (!CanChange(a, this, b) || SharesVertex(a, b))
                                continue;
                            Face(b);
                            if (faces[a].Intersects(ref faces[b]) && ++count >= limit)
                                return count;
                        }
                    }
                    return count;
                }
                int c = Hits(n.left, this, n.right, limit);
                if (c < limit)
                    c += Self(n.left, limit - c);
                if (c < limit)
                    c += Self(n.right, limit - c);
                return c;
            }
            public int Hits(ContactTree other, int limit)
            {
                return Hits(0, other, 0, limit);
            }
            int Hits(int aIndex, ContactTree other, int bIndex, int limit)
            {
                Node a = nodes[aIndex], b = other.nodes[bIndex];
                if (a.lo.x > b.hi.x || a.lo.y > b.hi.y || a.lo.z > b.hi.z || a.hi.x < b.lo.x || a.hi.y < b.lo.y ||
                    a.hi.z < b.lo.z)
                    return 0;
                if (a.left == -1 && b.left == -1)
                {
                    int found = 0;
                    for (int i = a.first; i < a.first + a.count; i++)
                    {
                        int x = order[i];
                        Face(x);
                        for (int j = b.first; j < b.first + b.count; j++)
                        {
                            int y = other.order[j];
                            if (!CanChange(x, other, y) || this == other && SharesVertex(x, y))
                                continue;
                            other.Face(y);
                            if (faces[x].Intersects(ref other.faces[y]) && ++found >= limit)
                                return found;
                        }
                    }
                    return found;
                }
                if (b.left == -1 || (a.left != -1 && a.count >= b.count))
                {
                    int hits = Hits(a.left, other, bIndex, limit);
                    return hits >= limit ? hits : hits + Hits(a.right, other, bIndex, limit - hits);
                }
                else
                {
                    int hits = Hits(aIndex, other, b.left, limit);
                    return hits >= limit ? hits : hits + Hits(aIndex, other, b.right, limit - hits);
                }
            }
        }
    }
}
