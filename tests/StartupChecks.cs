using System;
using System.IO;
using System.Linq;
using RavenfieldMemory;

static class StartupChecks
{
    static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception(why);
    }

    static void Main()
    {
        var clean = new[] { "org.ravenfield.memory", "RavenfieldMemory", "RavenMod", "RavenMusic" };
        Check(!StartupPolicy.NeedsRavenMBridge(true, clean, clean), "unrelated plugin matched");
        Check(!StartupPolicy.NeedsRavenMBridge(false, new[] { "RavenM" }, clean), "manual off ignored");
        Check(StartupPolicy.NeedsRavenMBridge(true, new[] { "net.foo.ravenm.core" }, clean), "plugin GUID");
        Check(StartupPolicy.NeedsRavenMBridge(true, clean, new[] { "RavenM" }), "assembly name");
        Check(StartupPolicy.NeedsRavenMBridge(true, clean, new[] { "RavenMPlugin" }), "plugin assembly");
        Check(!StartupPolicy.ReleaseStaticMeshesDefault, "mesh release must be opt-in");
        Check(StartupPolicy.VerifiedBuild(new Guid("01e42e23-7b0e-4530-876b-1f40739138ce")), "previous");
        Check(StartupPolicy.VerifiedBuild(new Guid("49372f45-3773-4e55-a091-fa5215583be0")), "build 27380233");
        Check(StartupPolicy.VerifiedBuild(new Guid("e9c0a21d-9f40-4f07-af1b-577b1501dd83")), "build 27595107");
        Check(!StartupPolicy.VerifiedBuild(Guid.Empty), "unsupported build");
        Check(StartupPolicy.VerifiedNavigation(new Guid("8934ab06-3b88-465a-bfca-7e5c18b703f9")), "nav previous");
        Check(StartupPolicy.VerifiedNavigation(new Guid("28fc7f0d-e35f-439e-9350-f8d25469519b")), "nav 27595107");
        Check(!StartupPolicy.VerifiedNavigation(Guid.Empty), "unsupported nav");
        const string unity = "2020.3.49f1";
        Guid unknown = Guid.NewGuid();
        Guid unknownNav = Guid.NewGuid();
        foreach (var build in new[] { "01e42e23-7b0e-4530-876b-1f40739138ce", "49372f45-3773-4e55-a091-fa5215583be0", "e9c0a21d-9f40-4f07-af1b-577b1501dd83" })
        {
            var id = new Guid(build);
            Check(StartupPolicy.KnownBuild(id), "known build");
            Check(StartupPolicy.ConfigureBuild(id, unity, true, false) && StartupPolicy.PatchBuild(id), "verified default");
            Check(!StartupPolicy.ConfigureBuild(id, unity, false, true), "platform bypass");
        }
        Check(!StartupPolicy.AllowUnverifiedDefault && !StartupPolicy.ConfigureBuild(unknown, unity, true, false), "trial default");
        Check(!StartupPolicy.ConfigureBuild(Guid.Empty, unity, true, true, true), "missing module");
        Check(!StartupPolicy.ConfigureBuild(unknown, "2020.3.48f1", true, true, true), "unity bypass");
        Check(!StartupPolicy.ConfigureBuild(unknown, unity, false, true, true), "platform bypass");
        Check(StartupPolicy.ConfigureBuild(unknown, unity, true, false, true) &&
            StartupPolicy.VerifiedBuild(unknown) && StartupPolicy.PatchBuild(unknown) && !StartupPolicy.KnownBuild(unknown), "contract verified");
        Check(!StartupPolicy.VerifiedBuild(Guid.NewGuid()) && !StartupPolicy.PatchBuild(Guid.NewGuid()), "contract scope");
        Check(StartupPolicy.ConfigureBuild(unknown, unity, true, true, false) &&
            StartupPolicy.PatchBuild(unknown) && !StartupPolicy.VerifiedBuild(unknown), "opt-in trial");
        Check(!StartupPolicy.ConfigureNavigation(unknownNav, unity, true, false), "unverified nav rejected");
        Check(!StartupPolicy.ConfigureNavigation(unknownNav, "2020.3.48f1", true, true), "nav unity bypass");
        Check(!StartupPolicy.ConfigureNavigation(unknownNav, unity, false, true), "nav platform bypass");
        Check(StartupPolicy.ConfigureNavigation(unknownNav, unity, true, true) &&
            StartupPolicy.VerifiedNavigation(unknownNav) && !StartupPolicy.KnownNavigation(unknownNav), "nav contract verified");
        Check(!StartupPolicy.VerifiedNavigation(Guid.NewGuid()), "nav scope");
        StartupPolicy.ResetBuild();
        Check(!StartupPolicy.VerifiedBuild(unknown) && !StartupPolicy.PatchBuild(unknown) &&
            !StartupPolicy.PatchBuild(Guid.Empty) && !StartupPolicy.VerifiedNavigation(unknownNav), "reset revoked");
        foreach (int ram in new[] { 8192, 16384, 20480 })
            Check(StartupPolicy.GuardEveryQueue(false, true, ram), "low-memory fallback");
        Check(!StartupPolicy.GuardEveryQueue(false, true, 20481), "high-memory warm start");
        Check(!StartupPolicy.GuardEveryQueue(false, false, 8192), "explicit native loading");
        Check(StartupPolicy.GuardEveryQueue(true, false, 32768), "manual pressure guard");
        var files = Enumerable.Range(1, 20).Select(i => new FileInfo(i + ".rfc"));
        int calls = 0;
        Check(!StartupPolicy.LargeBatch(files, f => ++calls > 13), "seven misses");
        calls = 0;
        Check(StartupPolicy.LargeBatch(files, f => ++calls > 2) && calls == 10, "stop after eight misses");
        Console.WriteLine("PASS startup policy, RavenM, build guards, automatic admission and mesh default");
    }
}
