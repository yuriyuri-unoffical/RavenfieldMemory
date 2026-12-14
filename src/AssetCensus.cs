using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using Object = UnityEngine.Object;

namespace RavenfieldMemory
{
    // Diagnostic only. Never retain a Unity object across snapshots. Runtime
    // size is the engine's estimate, not the private commit of that category.
    internal static class AssetCensus
    {
        internal static string Capture(string phase)
        {
            var line = new StringBuilder("assetCensus phase=" + phase);
            var timer = Stopwatch.StartNew();
            long mono = Profiler.GetMonoUsedSizeLong();
            MemoryCounters.Sample sample;
            if (MemoryCounters.TryRead(out sample))
                line.Append(" commit=").Append(sample.Commit).Append(" privateWorking=").Append(sample.PrivateWorking);
            line.Append(" Managed=").Append(mono);
            Measure<AnimationClip>(line);
            Measure<Texture2D>(line);
            Measure<AudioClip>(line);
            Measure<Mesh>(line);
            Measure<Shader>(line);
            Measure<Material>(line);
            Measure<RenderTexture>(line);
            line.Append(" scanMs=").Append(timer.Elapsed.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture));
            return line.ToString();
        }

        static void Measure<T>(StringBuilder line) where T : Object
        {
            var watch = Stopwatch.StartNew();
            int live = 0, readable = 0, created = 0, unknown = 0, duplicateNames = 0;
            long bytes = 0, sameNameBytes = 0;
            var names = typeof(T) == typeof(Shader) ? new HashSet<string>(StringComparer.Ordinal) : null;
            foreach (var asset in Resources.FindObjectsOfTypeAll<T>())
            {
                if (!asset) continue;
                ++live;
                long size = Profiler.GetRuntimeMemorySizeLong(asset);
                if (size > 0) bytes += size; else unknown++;
                if (names != null && !names.Add(asset.name))
                {
                    duplicateNames++;
                    sameNameBytes += Math.Max(0, size);
                }
                if (typeof(T) == typeof(Texture2D) && ((Texture2D)(Object)asset).isReadable) readable++;
                if (typeof(T) == typeof(Mesh) && ((Mesh)(Object)asset).isReadable) readable++;
                if (typeof(T) == typeof(RenderTexture) && ((RenderTexture)(Object)asset).IsCreated()) created++;
            }
            string name = typeof(T).Name;
            line.Append(' ').Append(name).Append('=').Append(bytes).Append('/').Append(live)
                .Append('/').Append(unknown).Append('/')
                .Append(watch.Elapsed.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture));
            if (typeof(T) == typeof(Texture2D) || typeof(T) == typeof(Mesh))
                line.Append(' ').Append(name).Append("Readable=").Append(readable);
            if (names != null)
                line.Append(" sameNameShaders=").Append(duplicateNames).Append('/').Append(sameNameBytes);
            if (typeof(T) == typeof(RenderTexture))
                line.Append(" rtCreated=").Append(created);
        }
    }
}
