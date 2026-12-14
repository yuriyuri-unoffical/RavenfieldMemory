using System;
using System.IO;
using System.Globalization;
using System.Collections.Generic;

namespace RavenfieldMemory.Tools
{
    public sealed class GameLogSection
    {
        public int Section, Lines, NullReferences, BoneStackLines, RotationStackLines;
        public int UnreadableLines, IndexErrors, VertexErrors, UnloadPasses;
        public double? MaxUnloadMs, FindLiveMsAtMax, MappingMsAtMax, MarkMsAtMax, DeleteMsAtMax, MarkPercentAtMax;
        public int? LoadedAtMax;
        double maximum = -1;

        static int? ReadCount(string s)
        {
            const string prefix = " unused Assets to reduce memory usage. Loaded Objects now: ";
            int pos = s.IndexOf(prefix,StringComparison.Ordinal);
            if (pos <= 10 || !s.EndsWith(".",StringComparison.Ordinal)) return null;
            int first = pos + prefix.Length, count;
            if (s.Length <= first+1 || !int.TryParse(s.Substring(first,s.Length-first-1),NumberStyles.None,
                    CultureInfo.InvariantCulture, out count)) return null;
            return count;
        }

        static double? Duration(string s, string label)
        {
            int pos=s.IndexOf(label,StringComparison.Ordinal);
            if (pos<0) return null;
            int first=pos+label.Length, end=s.IndexOf(" ms",first,StringComparison.Ordinal);
            double result;
            if (end<=first || !double.TryParse(s.Substring(first,end-first),NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out result) || !Finite(result)) return null;
            return result;
        }

        static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value) && value>=0; }

        void IncludePass(string s, double time, int? count)
        {
            UnloadPasses++;
            if (time<=maximum) return;
            maximum=time;
            MaxUnloadMs=Math.Round(time,2);
            LoadedAtMax=count;
            FindLiveMsAtMax=Duration(s, "(FindLiveObjects: ");
            MappingMsAtMax=Duration(s, " CreateObjectMapping: ");
            MarkMsAtMax=Duration(s, " MarkObjects: ");
            DeleteMsAtMax=Duration(s, " DeleteObjects: ");
            MarkPercentAtMax=time>0 && MarkMsAtMax.HasValue && MarkMsAtMax.Value<=time ?
                (double?)Math.Round(100*(MarkMsAtMax.Value/time),2) : null;
        }

        // Only counters cross the boundary back to PowerShell. Do not retain
        // arbitrary paths, fragments, Steam identifiers or stack contents.
        public static GameLogSection[] Scan(string path)
        {
            var parts = new List<GameLogSection>();
            var row = new GameLogSection();
            using(var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using(var reader = new StreamReader(stream, System.Text.Encoding.UTF8, true, 65536))
            {
                string line;
                int? pending = null;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith("Loading scene ", StringComparison.Ordinal))
                    {
                        parts.Add(row);
                        row = new GameLogSection { Section = parts.Count };
                    }
                    row.Lines++;
                    string s = line.TrimStart();
                    int? count = pending;
                    pending = s.StartsWith("Unloading ",StringComparison.Ordinal) ? ReadCount(s) : null;
                    if (s.StartsWith("NullReferenceException",StringComparison.Ordinal)) row.NullReferences++;
                    else if (s.StartsWith("at ActiveRaggy.HumanBoneTransformAnimated",StringComparison.Ordinal)) row.BoneStackLines++;
                    else if (s.StartsWith("at CopyRotation.LateUpdate",StringComparison.Ordinal)) row.RotationStackLines++;
                    else if (s.StartsWith("Not allowed to access triangles/indices on mesh",StringComparison.Ordinal)) row.IndexErrors++;
                    else if (s.StartsWith("Not allowed to access vertices on mesh",StringComparison.Ordinal)) row.VertexErrors++;
                    else if (s.StartsWith("Total: ", StringComparison.Ordinal))
                    {
                        int end = s.IndexOf(" ms (FindLiveObjects:", StringComparison.Ordinal);
                        double time;
                        if (end>7 && double.TryParse(s.Substring(7, end-7), NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out time) && Finite(time))
                            row.IncludePass(s,time,count);
                    }
                    if (s.Contains("isReadable is false")) row.UnreadableLines++;
                }
            }
            parts.Add(row);
            return parts.ToArray();
        }
    }
}
