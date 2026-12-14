using System;
using System.IO;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace RavenfieldMemory
{
    // On the verified build both loader paths construct the content context
    // before calling Unity. Key by that context, never by the file name alone.
    internal static class ShaderSource
    {
        sealed class Stamp
        {
            internal string Path, Digest;
            internal long Length, Modified;
            internal ModInformation Owner;
        }

        static ConditionalWeakTable<ModContentInformation, Stamp> stamps;

        internal static void Install(Harmony harmony)
        {
            var target = AccessTools.DeclaredMethod(typeof(ModContentInformation), "ContentAssetBundleOfMod",
                new[] { typeof(string), typeof(ModInformation) });
            if (target == null || !target.IsStatic || target.ReturnType != typeof(ModContentInformation))
                throw new MissingMethodException();
            var existing = Harmony.GetPatchInfo(target);
            if (existing != null && existing.Owners.Count != 0) throw new InvalidOperationException();
            Initialize();
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(ShaderSource), "Remember"));
        }

        internal static void Initialize() { stamps = new ConditionalWeakTable<ModContentInformation, Stamp>(); }
        internal static void Shutdown() { stamps = null; }

        static bool Clean(FileInfo file)
        {
            file.Refresh();
            return file.Exists && file.Length > 0 && file.Length <= ShaderIndex.MaxBundle &&
                (file.Attributes & FileAttributes.ReparsePoint) == 0 &&
                file.Extension.Equals(".rfc", StringComparison.OrdinalIgnoreCase) &&
                !File.Exists(file.FullName + ".patch") && !File.Exists(Path.ChangeExtension(file.FullName, ".patch"));
        }

        internal static void Remember(string __0, ModInformation __1, ModContentInformation __result, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal || stamps == null || __result == null || __1 == null ||
                    !ReferenceEquals(__result.sourceMod, __1)) return;
                var file = new FileInfo(__0);
                if (!Clean(file)) return;
                var record = new Stamp { Owner = __1, Path = file.FullName,
                    Length = file.Length, Modified = file.LastWriteTimeUtc.Ticks };
                using (var source = file.OpenRead()) record.Digest = ShaderIndex.Digest(source);
                if (Clean(file) && record.Length == file.Length && record.Modified == file.LastWriteTimeUtc.Ticks)
                    stamps.Add(__result, record);
            }
            catch (Exception) { if (__result != null && stamps != null) stamps.Remove(__result); }
        }

        internal static bool Matches(ModContentInformation info, FileInfo file, string digest)
        {
            Stamp record;
            return stamps != null && stamps.TryGetValue(info, out record) &&
                ReferenceEquals(record.Owner, info.sourceMod) && record.Path == file.FullName &&
                record.Digest == digest && Clean(file) && file.Length == record.Length &&
                file.LastWriteTimeUtc.Ticks == record.Modified;
        }
    }
}
