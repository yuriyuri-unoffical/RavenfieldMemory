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
        Check(StartupPolicy.AllowTwoStage(true, clean, clean), "unrelated plugin blocked");
        Check(!StartupPolicy.AllowTwoStage(false, clean, clean), "manual off ignored");
        Check(!StartupPolicy.AllowTwoStage(true, new[] { "net.foo.ravenm.core" }, clean), "plugin GUID");
        Check(!StartupPolicy.AllowTwoStage(true, clean, new[] { "RavenM" }), "assembly name");
        Check(!StartupPolicy.AllowTwoStage(true, clean, new[] { "RavenMPlugin" }), "plugin assembly");
        Check(!StartupPolicy.ReleaseStaticMeshesDefault, "mesh release must be opt-in");
        Check(StartupPolicy.VerifiedBuild(new Guid("01e42e23-7b0e-4530-876b-1f40739138ce")), "previous");
        Check(StartupPolicy.VerifiedBuild(new Guid("49372f45-3773-4e55-a091-fa5215583be0")), "current");
        Check(!StartupPolicy.VerifiedBuild(Guid.Empty), "unsupported build");
        const string unity = "2020.3.49f1";
        Guid unknown = Guid.NewGuid();
        foreach (var build in new[] { "01e42e23-7b0e-4530-876b-1f40739138ce", "49372f45-3773-4e55-a091-fa5215583be0" })
        {
            var id = new Guid(build);
            Check(StartupPolicy.ConfigureBuild(id, unity, true, false) && StartupPolicy.PatchBuild(id), "verified default");
            Check(!StartupPolicy.ConfigureBuild(id, unity, false, true), "platform bypass");
        }
        Check(!StartupPolicy.AllowUnverifiedDefault && !StartupPolicy.ConfigureBuild(unknown, unity, true, false), "trial default");
        Check(!StartupPolicy.ConfigureBuild(Guid.Empty, unity, true, true), "missing module");
        Check(!StartupPolicy.ConfigureBuild(unknown, "2020.3.48f1", true, true), "unity bypass");
        Check(!StartupPolicy.ConfigureBuild(unknown, unity, false, true), "platform bypass");
        Check(StartupPolicy.ConfigureBuild(unknown, unity, true, true) && StartupPolicy.PatchBuild(unknown), "opt-in");
        Check(!StartupPolicy.VerifiedBuild(unknown) && !StartupPolicy.PatchBuild(Guid.NewGuid()), "scope");
        StartupPolicy.ResetBuild();
        Check(!StartupPolicy.PatchBuild(unknown) && !StartupPolicy.PatchBuild(Guid.Empty), "trial revoked");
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
