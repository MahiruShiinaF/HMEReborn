using System.Collections.Generic;
using UnityEngine;

namespace SL15.Shared
{
    // Local-space edges shared by the HDRP preview and the LabAPI plugin.
    internal static class PrimitiveEdges
    {
        public const float DefaultWidth = .025f;
        public const float MinWidth = .005f;
        public const float MaxWidth = .20f;
        public const string DefaultColor = "#111827FF";
        private const int Sides = 12;
        internal readonly struct Edge
        {
            public readonly Vector3 Center, Scale;
            public readonly Quaternion Rotation;
            public Edge(Vector3 a, Vector3 b, float width)
            {
                Center = (a + b) * .5f;
                Rotation = Quaternion.FromToRotation(Vector3.forward, b - a);
                Scale = new Vector3(width, width, (b - a).magnitude + width);
            }
        }

        internal static List<Edge> Build(int shape, float width)
        {
            width = Mathf.Clamp(width, MinWidth, MaxWidth);
            var result = new List<Edge>(36);
            void Line(Vector3 a, Vector3 b) => result.Add(new Edge(a, b, width));
            void Loop(Vector3[] points, Vector3 depth)
            {
                for (int i = 0; i < points.Length; i++)
                {
                    Vector3 a = points[i], b = points[(i + 1) % points.Length];
                    Line(a, b);
                    if (depth == Vector3.zero) continue;
                    Line(a + depth, b + depth);
                    Line(a, a + depth);
                }
            }
            // Circumscribed chords stay outside a curved surface even at minimum width.
            float radius = .5f / Mathf.Cos(Mathf.PI / Sides);
            Vector3 Arc(Vector3 x, Vector3 y, int i)
            {
                float a = i * 2f * Mathf.PI / Sides;
                return (Mathf.Cos(a) * x + Mathf.Sin(a) * y) * radius;
            }
            void Ring(Vector3 center, Vector3 x, Vector3 y)
            {
                for (int i = 0; i < Sides; i++) Line(center + Arc(x,y,i), center + Arc(x,y,i+1));
            }
            var u = Vector3.up;
            var r = Vector3.right;
            var f = Vector3.forward;
            switch (shape)
            {
                case 0:
                    Ring(Vector3.zero,r,f);
                    Ring(Vector3.zero,r,u);
                    Ring(Vector3.zero,f,u);
                    break;
                case 1:
                    foreach (var axis in new[]{r, f})
                    {
                        for (int i = 0; i < Sides; i++)
                        {
                            var center = u * (i < Sides/2 ? .5f : -.5f);
                            Line(center + Arc(axis,u,i), center + Arc(axis,u,i+1));
                        }
                        foreach (float sign in new[]{-.5f,.5f})
                            Line(axis*sign - u*.5f, axis*sign + u*.5f);
                    }
                    break;
                case 2:
                    Ring(u,r,f);
                    Ring(-u,r,f);
                    foreach (var axis in new[]{r,-r,f,-f}) Line(axis*.5f-u, axis*.5f+u);
                    break;
                case 3:
                case 4:
                case 5:
                    var x = r * (shape == 4 ? 5f : .5f);
                    var z = (shape == 5 ? u : f) * x.x;
                    var h = shape == 3 ? u*.5f : Vector3.zero;
                    Loop(new[]{-x-z-h, x-z-h, x+z-h, -x+z-h}, h*2);
                    break;
                case 6:
                    Ring(-f*.5f,r,u);
                    foreach (var axis in new[]{r,-r,u,-u}) Line((axis-f)*.5f,f*.5f);
                    break;
                case 7:
                case 8:
                case 9:
                case 10:
                    Loop(shape >= 9
                        ? new[]{new Vector3(-1,-1,0),new Vector3(-.00051f,-1,0),new Vector3(0,.00006f,0)}
                        : new[]{new Vector3(0,.5f,0),new Vector3(-.5f,-.5f,0),new Vector3(.5f,-.5f,0)},
                        shape == 8 ? -f*.025f : shape == 10 ? -f*.05f : Vector3.zero);
                    break;
            }
            return result;
        }
    }
}
