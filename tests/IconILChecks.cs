// Inspect the installed iterator in memory without issuing any texture requests.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RavenfieldMemory;
using UnityEngine.Networking;

static class IconILChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs ev) {
            foreach (string dir in args.Take(2))
            {
                string path = Path.Combine(dir, new AssemblyName(ev.Name).Name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        Run();
    }

    static void Check(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        Check(StartupPolicy.VerifiedBuild(typeof(ModManager).Module.ModuleVersionId), "Unknown game build");
        var move = Icons.TextureLoader();
        Check(move.DeclaringType.DeclaringType == typeof(ModManager) &&
            typeof(System.Collections.IEnumerator).IsAssignableFrom(move.DeclaringType), "Unexpected iterator");
        ILGenerator generator;
        var before = PatchProcessor.GetOriginalInstructions(move, out generator);
        var get = typeof(UnityWebRequestTexture).GetMethod("GetTexture", new[] { typeof(string) });
        var display = typeof(Icons).GetMethod("DisplayRequest");
        var icon = typeof(ModInformation).GetField("iconTexture");
        int call = before.FindIndex(c => c.Calls(get));
        int store = before.FindIndex(c => c.opcode == OpCodes.Stfld && Equals(c.operand, icon));
        var after = Icons.Rewrite(before).ToList();
        Check(call >= 0 && store > call && before[call].Calls(get) && after[call].Calls(display) &&
            before.Count == after.Count && before.Zip(after, (a,b) => ReferenceEquals(a,b) ? 0 : 1).Sum() == 1,
            "Unexpected request edit");
        var shifted = new[] { new CodeInstruction(OpCodes.Nop) }.Concat(before);
        Check(Icons.Rewrite(shifted).ElementAt(call + 1).Calls(display), "Relocated request rejected");
        var badDecode = before.ToList();
        badDecode[store - 1] = new CodeInstruction(OpCodes.Nop);
        var noStore = before.ToList();
        noStore[store] = new CodeInstruction(OpCodes.Nop);
        var duplicateCall = before.ToList();
        duplicateCall.Insert(call, new CodeInstruction(before[call]));
        var duplicateStore = before.ToList();
        duplicateStore.Insert(store, new CodeInstruction(before[store]));
        foreach (var invalid in new[] { after, badDecode, noStore, duplicateCall, duplicateStore })
        {
            try { Icons.Rewrite(invalid).ToList(); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException("Unsupported icon IL accepted");
        }
        Console.WriteLine("PASS texture iterator, relocated request, intact input and rejection of broken or duplicate sites");
    }
}
