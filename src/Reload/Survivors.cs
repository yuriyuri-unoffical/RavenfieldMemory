using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RavenfieldMemory
{
    // Opt-in diagnostic. FindObjectsOfTypeAll allocates arrays of managed
    // wrappers. They must go out of scope BEFORE any unused-asset collection.
    internal sealed class Survivors
    {
        readonly GenerationIndex ids = new GenerationIndex(200000);
        readonly FieldInfo snapshot = AccessTools.Field(typeof(ModManager), "beforeBundleLoadTextAssets");

        string Count<T>(int generation) where T : Object
        {
            int live = 0, prior = 0;
            foreach (var item in Resources.FindObjectsOfTypeAll<T>())
            {
                if (!item) continue;
                live++;
                if (ids.Observe(item.GetInstanceID(), generation)) prior++;
            }
            return live + "/" + prior;
        }

        string Holders(int generation)
        {
            var mm = ModManager.instance;
            if (!mm) return " holders=unknown";
            int prior = 0, stale = 0, prefabs = 0, cached = 0, pending = 0;
            var array = snapshot == null ? null : snapshot.GetValue(mm) as TextAsset[];
            if (array != null)
                foreach (var item in array)
                    if (item && ids.IsPrior(item.GetInstanceID(), generation)) prior++;
            if (mm.loadedMutators != null && mm.mutatorConfiguration != null)
            {
                var active = new HashSet<MutatorEntryData>(mm.loadedMutators);
                foreach (var key in mm.mutatorConfiguration.Keys)
                {
                    if (active.Contains(key)) continue;
                    stale++;
                    if (key.mutatorPrefab) prefabs++;
                }
            }
            foreach (var picker in Resources.FindObjectsOfTypeAll<VehiclePicker>())
            {
                if (!picker) continue;
                if (picker.cachedTextures != null) cached += picker.cachedTextures.Count;
                if (picker.waitingEntries != null) pending += picker.waitingEntries.Count;
            }
            return " textSnapshot=" + (array == null ? "na" : array.Length + "/" + prior) +
                " configOutsideList=" + stale + " outsideWithPrefab=" + prefabs +
                " pickerCached=" + cached + " pickerPending=" + pending;
        }

        internal string Capture(string label, int generation)
        {
            var timer = Stopwatch.StartNew();
            // All categories are disjoint. The first sample, generation 0,
            // excludes the game's initial objects from the prior counts.
            string line = "survivors=" + label + " generation=" + generation +
                " texture=" + Count<Texture2D>(generation) + " audio=" + Count<AudioClip>(generation) +
                " material=" + Count<Material>(generation) + " mesh=" + Count<Mesh>(generation) +
                " text=" + Count<TextAsset>(generation) +
                " entryRoots=" + Count<WeaponContentMod>(generation) +
                " vehicleRoots=" + Count<VehicleContentMod>(generation) +
                " skinRoots=" + Count<ActorSkinContentMod>(generation) +
                " mutatorRoots=" + Count<MutatorContentMod>(generation) +
                " campaignRoots=" + Count<CampaignContentMod>(generation) + Holders(generation);
            ids.End();
            return line + " scanMs=" + timer.Elapsed.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture);
        }
    }
}
