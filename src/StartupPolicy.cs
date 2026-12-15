using System;
using System.Collections.Generic;
using System.IO;

namespace RavenfieldMemory
{
    internal static class StartupPolicy
    {
        static readonly Guid Previous = new Guid("01e42e23-7b0e-4530-876b-1f40739138ce");
        static readonly Guid Stable = new Guid("49372f45-3773-4e55-a091-fa5215583be0");
        internal const bool ReleaseStaticMeshesDefault = false;
        internal const bool AllowUnverifiedDefault = false;
        static Guid trial;

        internal static bool VerifiedBuild(Guid id)
        {
            return id == Stable || id == Previous;
        }

        // Permission is scoped to the loaded game module, never to other assemblies.
        internal static bool ConfigureBuild(Guid id, string unity, bool platform, bool optIn)
        {
            trial = Guid.Empty;
            if (!platform || unity != "2020.3.49f1" || id == Guid.Empty) return false;
            if (VerifiedBuild(id)) return true;
            if (!optIn) return false;
            trial = id;
            return true;
        }

        internal static bool PatchBuild(Guid id)
        {
            return VerifiedBuild(id) || (trial != Guid.Empty && id == trial);
        }

        internal static void ResetBuild() { trial = Guid.Empty; }

        internal static bool AllowTwoStage(bool requested, IEnumerable<string> plugins, IEnumerable<string> assemblies)
        {
            return requested && !HasRavenM(plugins) && !HasRavenM(assemblies);
        }

        static bool HasRavenM(IEnumerable<string> names)
        {
            foreach (string name in names)
            {
                if (string.IsNullOrEmpty(name)) continue;
                int at = name.IndexOf("RavenM", StringComparison.OrdinalIgnoreCase);
                // Accept RavenM, RavenM.API and RavenMPlugin without matching RavenMod.
                if (at >= 0 && (at + 6 == name.Length || !char.IsLower(name[at + 6]))) return true;
            }
            return false;
        }

        internal static bool GuardEveryQueue(bool dynamicAdmission, bool twoStage, int physicalMiB)
        {
            return dynamicAdmission || (twoStage && physicalMiB <= 20 * 1024);
        }

        // Two full waves of the game's four workers. Stop looking as soon
        // as the batch qualifies. Previously rejected native packages don't count.
        internal static bool LargeBatch(IEnumerable<FileInfo> files, Func<FileInfo, bool> isNew)
        {
            int count = 0;
            foreach (var file in files)
                if (isNew(file) && ++count == 8) return true;
            return false;
        }
    }
}
