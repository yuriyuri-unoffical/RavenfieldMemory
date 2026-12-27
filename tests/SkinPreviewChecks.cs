using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RavenfieldMemory;
using UnityEngine;

static class SkinPreviewChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e) {
            foreach (var root in args)
            {
                string dll = Path.Combine(root, new AssemblyName(e.Name).Name + ".dll");
                if (File.Exists(dll)) return Assembly.LoadFrom(dll);
            }
            return null;
        };
        Check();
    }

    static void Reject(IEnumerable<CodeInstruction> code)
    {
        try { SkinPreview.WrapRender(code).ToList(); }
        catch (MissingMethodException) { return; }
        throw new Exception("Accepted an unsafe skin render site");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check()
    {
        ILGenerator gen;
        var load = AccessTools.DeclaredMethod(typeof(SkinEntryObject), "LoadImageAndData");
        var factory = AccessTools.DeclaredMethod(typeof(SkinEntryObject), "RenderTexture");
        var start = AccessTools.DeclaredMethod(typeof(MonoBehaviour), "StartCoroutine", new[] { typeof(IEnumerator) });
        var code = PatchProcessor.GetOriginalInstructions(load, out gen);
        int launch = code.FindIndex(i => i.Calls(start));
        if (launch < 0) throw new Exception("Missing coroutine launch");
        Reject(code.Concat(code));
        Reject(code.Where(i => !i.Calls(factory)));
        Reject(code.Take(launch));
        Reject(code.Select((i, n) => n == launch - 2 ? new CodeInstruction(OpCodes.Ldnull) : i));
        code.Insert(launch, new CodeInstruction(OpCodes.Nop));
        var patched = SkinPreview.WrapRender(code).ToList();
        var watch = AccessTools.DeclaredMethod(typeof(SkinPreview), "Watch");
        if (patched.Any(i => i.Calls(start)) || patched.Count(i => i.Calls(watch)) != 1 ||
            patched.Count(i => i.Calls(factory)) != 1 || patched.Count != code.Count)
            throw new Exception("Native preview launch not wrapped exactly once");

        // The suspended iterator can only resume after the model has already
        // been handed to the camera. Check both native yields and their order.
        var body = PatchProcessor.GetOriginalInstructions(AccessTools.EnumeratorMoveNext(factory), out gen);
        int wait = body.FindIndex(i => i.operand is ConstructorInfo &&
            ((ConstructorInfo)i.operand).DeclaringType == typeof(WaitForEndOfFrame));
        int draw = body.FindIndex(i => i.Calls(AccessTools.DeclaredMethod(typeof(GamePreview), "RenderSkinPreview")));
        int title = body.FindIndex(i => i.Calls(AccessTools.Method(typeof(PickerEntryObject), "SetTitleAndImage")));
        if (wait < 0 || draw <= wait || title <= draw ||
            !body.Skip(wait).Take(draw - wait).Any(i => i.opcode == OpCodes.Ret) ||
            !body.Skip(draw).Take(title - draw).Any(i => i.opcode == OpCodes.Ret) ||
            AccessTools.Field(typeof(PickerEntryObject), "queuedLoadImageAndData").FieldType != typeof(bool))
            throw new Exception("Skin preview coroutine layout changed");
        Console.WriteLine("PASS skin preview native yield order, exact launch, shifted and invalid call sites");
    }
}

namespace RavenfieldMemory
{
    // This suite verifies the native launch IL without running a Unity camera.
    static class SkinThumbnails
    {
        internal static bool TryBind(SkinEntryObject row) { return false; }
    }
    static class VehiclePreview
    {
        internal static void ReserveSkin(SkinEntryObject row, IEnumerator iterator) { }
        internal static void ReleaseSkin(IEnumerator iterator) { }
    }
}
