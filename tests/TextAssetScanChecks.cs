// Compile with src/TextAssetScan.cs using the same references as QueueTests.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RavenfieldMemory;
using UnityEngine;

static class TextAssetScanChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs ev) {
            foreach (string dir in args.Take(2))
            {
                string dll = Path.Combine(dir, new AssemblyName(ev.Name).Name + ".dll");
                if (File.Exists(dll)) return Assembly.LoadFrom(dll);
            }
            return null;
        };
        Check();
    }

    static void Require(bool pass)
    {
        if (!pass) throw new InvalidOperationException("Unexpected TextAsset snapshot lifetime");
    }

    static bool Scan(CodeInstruction i)
    {
        var m = i.operand as MethodInfo;
        return m != null && m.DeclaringType == typeof(Resources) && m.Name == "FindObjectsOfTypeAll" &&
               m.ReturnType == typeof(TextAsset[]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check()
    {
        var t = typeof(ModManager);
        var field = AccessTools.DeclaredField(t, "beforeBundleLoadTextAssets");
        ILGenerator generator;
        var acquire = PatchProcessor.GetOriginalInstructions(t.GetMethod("RequestBundleLoad"), out generator);
        var assign = PatchProcessor.GetOriginalInstructions(t.GetMethod("ReleaseBundleLoadAndAssignRSBundleID"), out generator);
        var end = PatchProcessor.GetOriginalInstructions(t.GetMethod("FinalizeLoadedModContent"), out generator);
        Require(acquire.Count(Scan) == 1 && assign.Count(Scan) == 1);
        Require(acquire.Count(i => i.opcode == OpCodes.Stfld && Equals(i.operand, field)) == 1);
        int release = assign.FindIndex(i => i.Calls(t.GetMethod("ReleaseBundleLoad")));
        Require(release >= 0 && release < assign.FindIndex(i => i.LoadsField(field)));
        Require(!end.Any(i => i.LoadsField(field)) && end.Any(i => i.opcode == OpCodes.Stfld &&
            Equals(i.operand, t.GetField("contentHasFinishedLoading"))));
        for (int mask = 0; mask < 8; ++mask)
        {
            var source = new TextAsset[7];
            var fieldValue = source;
            int result = TextAssetScan.Release((mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0, ref fieldValue);
            Require(mask == 3 ? result == 7 && fieldValue == null : result == -1 && ReferenceEquals(source, fieldValue));
        }
        var empty = new TextAsset[0];
        Require(TextAssetScan.Release(true, true, false, ref empty) == 0 && empty == null);
        Require(TextAssetScan.Release(true, true, false, ref empty) == -1);
        Console.WriteLine("PASS TextAsset scan IL, snapshot lifetime and repeated completion");
    }
}
