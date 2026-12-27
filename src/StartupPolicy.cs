using System;
using System.Collections.Generic;
using System.IO;

namespace RavenfieldMemory
{
    internal static class StartupPolicy
    {
        static readonly Guid Previous = new Guid("01e42e23-7b0e-4530-876b-1f40739138ce");
        static readonly Guid Build27380233 = new Guid("49372f45-3773-4e55-a091-fa5215583be0");
        static readonly Guid Stable = new Guid("e9c0a21d-9f40-4f07-af1b-577b1501dd83");
        static readonly Guid NavPrevious = new Guid("8934ab06-3b88-465a-bfca-7e5c18b703f9");
        static readonly Guid NavStable = new Guid("28fc7f0d-e35f-439e-9350-f8d25469519b");
        internal const string ExpectedUnity = "2020.3.49f1";
        internal const bool ReleaseStaticMeshesDefault = false;
        internal const bool AllowUnverifiedDefault = false;
        static Guid verifiedContract, trial, verifiedNav;

        internal static bool KnownBuild(Guid id)
        {
            return id == Stable || id == Build27380233 || id == Previous;
        }

        internal static bool VerifiedBuild(Guid id)
        {
            return KnownBuild(id) || (verifiedContract != Guid.Empty && id == verifiedContract);
        }

        internal static bool KnownNavigation(Guid id)
        {
            return id == NavStable || id == NavPrevious;
        }

        internal static bool VerifiedNavigation(Guid id)
        {
            return KnownNavigation(id) || (verifiedNav != Guid.Empty && id == verifiedNav);
        }

        // Permission is scoped to the loaded game module, never to other assemblies.
        internal static bool ConfigureBuild(Guid id, string unity, bool platform, bool optIn, bool contractVerified = false)
        {
            verifiedContract = Guid.Empty;
            trial = Guid.Empty;
            if (!platform || unity != ExpectedUnity || id == Guid.Empty) return false;
            if (KnownBuild(id)) return true;
            if (contractVerified)
            {
                verifiedContract = id;
                return true;
            }
            if (!optIn) return false;
            trial = id;
            return true;
        }

        internal static bool ConfigureNavigation(Guid id, string unity, bool platform, bool contractVerified = false)
        {
            verifiedNav = Guid.Empty;
            if (!platform || unity != ExpectedUnity || id == Guid.Empty) return false;
            if (KnownNavigation(id)) return true;
            if (!contractVerified) return false;
            verifiedNav = id;
            return true;
        }

        internal static bool PatchBuild(Guid id)
        {
            return VerifiedBuild(id) || (trial != Guid.Empty && id == trial);
        }

        internal static void ResetBuild()
        {
            verifiedContract = Guid.Empty;
            trial = Guid.Empty;
            verifiedNav = Guid.Empty;
        }

        internal static bool NeedsRavenMBridge(bool requested, IEnumerable<string> plugins, IEnumerable<string> assemblies)
        {
            return requested && (HasRavenM(plugins) || HasRavenM(assemblies));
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
