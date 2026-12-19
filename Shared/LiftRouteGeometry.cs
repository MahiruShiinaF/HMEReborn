using System;
using System.Collections.Generic;
using UnityEngine;

#nullable enable
namespace PMER.Lifts
{
    // Compiled into the server and copied verbatim into Studio15 by Sync-LiftSources.ps1.
    public static class LiftRouteGeometry
    {
        public static float Length(Vector3[] path)
        {
            float total = 0f;
            for (int i = 1; i < path.Length; i++) total += Vector3.Distance(path[i-1], path[i]);
            return total;
        }

        public static float Turn(float fraction, float length, float lead) =>
            Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(lead, length-lead, length*Mathf.Clamp01(fraction)));

        public static Vector3 Point(Vector3[] path, float fraction)
        {
            float remaining = Length(path) * Mathf.Clamp01(fraction);
            for (int i = 1; i < path.Length; i++)
            {
                float segment = Vector3.Distance(path[i-1], path[i]);
                if (segment > 0f && remaining <= segment)
                    return Vector3.Lerp(path[i-1], path[i], remaining / segment);
                remaining -= segment;
            }
            return path[path.Length-1];
        }

        public static Vector3[] Build(Vector3 from, Vector3 to,
            Vector3 lower, Vector3 upper, Quaternion a, Quaternion b,
            bool diagonal, bool standardDoor, bool manual, Vector3 bend, Vector3[] authored, out float lead,
            bool tallFrame = false)
        {
            bool turns = Quaternion.Angle(a, b) > .01f;
            bool outsideTurn = !manual && turns && (to.y-from.y <= 6.01f || tallFrame);
            bool verticalEnds = !manual && turns && !outsideTurn;
            // The diagonal cargo platform extends below its pivot. Clear the
            // landing panel before moving the wide deck across its plane.
            float straight = Mathf.Clamp((to.y-from.y)*.25f,3f,standardDoor ? 5f : 8f);
            Vector3[] points = authored;
            if (outsideTurn)
            {
                // Short shafts cannot fit the rotating car between both frames.
                // Leave each landing backwards with fixed facing, then turn on
                // the outside section before approaching the destination dock.
                float rear = diagonal ? 12f : 6f;
                // Keep the middle section behind both landing planes. A fixed
                // right offset can put a 90-degree arrival in front of its door.
                Vector3 away = -(a*Vector3.forward+b*Vector3.forward);
                if(away.sqrMagnitude<.001f)away=a*Vector3.right;
                Vector3 side = away.normalized*(diagonal ? 24f : 12f);
                var exit = from-a*Vector3.forward*rear;
                var entry = to-b*Vector3.forward*rear;
                points = new[] { exit,exit+side,entry+side,entry };
            }
            else if (verticalEnds) points = new[] { from+Vector3.up*straight, to-Vector3.up*straight };
            else if (points.Length == 0 && bend != Vector3.zero) points = new[] { (from+to)*.5f+bend };
            if (manual && turns && standardDoor && points.Length > 1)
            {
                points = ClearLanding(points, lower, a);
                points = ClearLanding(points, upper, b);
            }
            var path = new Vector3[points.Length+2];
            path[0] = from;
            Array.Copy(points,0,path,1,points.Length);
            path[path.Length-1] = to;
            float length = Length(path);
            lead = Lead(length,to.y-from.y,standardDoor,diagonal,manual,turns,tallFrame);
            return path;
        }

        public static float Lead(float length, float height, bool standardDoor, bool diagonal, bool manual, bool turns,
            bool tallFrame = false)
        {
            if (!manual && turns && (height <= 6.01f || tallFrame)) return diagonal ? 36f : 18f;
            if (!manual && turns && height > 6.01f)
                return Mathf.Clamp(height*.25f,3f,standardDoor ? 5f : 8f);
            return length > 6.01f ? 3f : length*.25f;
        }

        private static Vector3[] ClearLanding(Vector3[] points, Vector3 position, Quaternion rotation)
        {
            const float side = 5.2f, depth = 3.6f;
            var inverse = Quaternion.Inverse(rotation);
            var clearance = new Bounds(Vector3.zero,new Vector3(2f*side,7f,2f*depth));
            List<Vector3>? adjusted = null;
            for (int i = 1; i < points.Length; i++)
            {
                var a = inverse*(points[i-1]-position);
                var b = inverse*(points[i]-position);
                if (Mathf.Min(a.z,b.z)>-depth || Mathf.Max(a.z,b.z)<depth ||
                    !clearance.IntersectRay(new Ray(a,b-a),out float hit) || hit >= (b-a).magnitude) continue;
                adjusted ??= new List<Vector3>(points);
                float x = Mathf.Sign(a.x+b.x)*(side+.1f);
                var first = new Vector3(x,a.y,Mathf.Sign(a.z)*(depth+.1f));
                var last = new Vector3(x,b.y,Mathf.Sign(b.z)*(depth+.1f));
                int at = adjusted.Count-(points.Length-i);
                if ((first-a).sqrMagnitude>.0001f) adjusted.Insert(at++,position+rotation*first);
                if ((last-b).sqrMagnitude>.0001f) adjusted.Insert(at,position+rotation*last);
            }
            return adjusted?.ToArray() ?? points;
        }
    }
}
