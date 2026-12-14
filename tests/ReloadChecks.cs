// Standalone C#5 tests. Compile with /define:RELOAD_CHECKS and src/Reload/*.cs.
// Run from the project root. Existing source files are read as fixture bytes.
#if RELOAD_CHECKS
using System;
using System.IO;
using System.Collections.Generic;

namespace BepInEx.Logging
{
    public class ManualLogSource
    {
        public void LogInfo(string text) { }
        public void LogWarning(string text) { }
    }
}
namespace HarmonyLib
{
    public class Harmony
    {
        public Harmony(string id) { }
        public void Patch(object target, HarmonyMethod before, HarmonyMethod after, HarmonyMethod finalizer = null)
        {
            if (ReferenceEquals(target, typeof(GameManager)) && (before == null || before.Name != "Prepare" ||
                after == null || after.Name != "Finish" || finalizer == null || finalizer.Name != "OnFailure"))
                throw new InvalidOperationException("Missing completion hooks");
        }
        public void UnpatchSelf() { }
    }
    public class HarmonyMethod
    {
        public readonly string Name;
        public HarmonyMethod(Type type, string name) { Name = name; }
    }
    public static class AccessTools { public static object Method(Type t, string name) { return t; } }
}
namespace UnityEngine
{
    public class Component
    {
        static int sequence;
        public int Id = ++sequence;
        public int GetInstanceID() { return Id; }
        public static implicit operator bool(Component obj) { return obj != null; }
    }
    public class GameObject
    {
        public readonly Dictionary<Type, Component> Parts = new Dictionary<Type, Component>();
        public T GetComponent<T>() where T : Component
        {
            Component component;
            return Parts.TryGetValue(typeof(T), out component) ? (T)component : null;
        }
    }
}
class WeaponContentMod : UnityEngine.Component { }
class VehicleContentMod : UnityEngine.Component { }
class ActorSkinContentMod : UnityEngine.Component { }
class MutatorContentMod : UnityEngine.Component { }
class CampaignContentMod : UnityEngine.Component { }
class LoadModWorker { public enum State { Failed, Success } }
class LoadContentDialog { public static bool hasError = false; }
class GameManager
{
    public static bool Menu = true;
    public static bool IsInMainMenu() { return Menu; }
    public static bool IsIngame(out bool noGameplay) { noGameplay = true; return false; }
    public static bool IsPlayingCampaign() { return false; }
    public static bool IsTestingContentMod() { return false; }
}
class ModManager
{
    public static ModManager instance;
    public List<ModInformation> mods = new List<ModInformation>();
    public bool contentHasFinishedLoading = true;
    public Dictionary<object, object> mutatorConfiguration = new Dictionary<object, object>();
    public List<ModInformation> GetActiveMods() { return mods.FindAll(m => m.IsActive()); }
}
class ModInformation
{
    public bool contentError = false, active = true;
    public bool missing;
    public bool enabled { get { return active; } }
    public bool IsActive() { return enabled && content != null; }
    public ModInformation content { get { return missing ? null : this; } }
    public List<FileInfo> Files = new List<FileInfo>();
    public List<FileInfo> GetGameContent() { return Files; }
    public List<WeaponContentMod> weaponContentMods = new List<WeaponContentMod>();
    public List<VehicleContentMod> vehicleContentMods = new List<VehicleContentMod>();
    public List<ActorSkinContentMod> skinContentMods = new List<ActorSkinContentMod>();
    public List<MutatorContentMod> mutatorContentMods = new List<MutatorContentMod>();
    public List<CampaignContentMod> campaignContentMods = new List<CampaignContentMod>();
}
class ModContentInformation
{
    public string bundlePath;
    public ModInformation sourceMod;
    public UnityEngine.GameObject contentObject = new UnityEngine.GameObject();
    public bool hasPatch;
    public bool HasPatchData() { return hasPatch; }
}

namespace RavenfieldMemory
{
    internal static partial class ReloadAudit
    {
        static readonly object Key = new object(), Value = new object();
        static ModInformation first, second;
        static void Check(bool ok, string test)
        {
            if (!ok) throw new InvalidOperationException(test + " " + Summary());
        }

        static void Reset(bool retire, bool selection = false)
        {
            Shutdown();
            Check(Generation == 0 && BeforeLoad == null && !FinishedThisLoad && !RetiredThisLoad, "shutdown reset");
            Install(null, retire, selection);
            Check(Summary().Contains("reload=ready"), "install");
            var manager = ModManager.instance = new ModManager();
            first = new ModInformation();
            second = new ModInformation();
            first.Files.Add(new FileInfo("src/Reload/ReloadAudit.cs"));
            first.Files.Add(new FileInfo("src/Reload/Retirement.cs"));
            second.Files.Add(new FileInfo("tests/ReloadChecks.cs"));
            manager.mods.Add(first);
            manager.mods.Add(second);
            manager.mutatorConfiguration.Add(Key, Value);
        }

        static void Cycle(string test)
        {
            var manager = ModManager.instance;
            if (test == "subset") second.active = false;
            int index = Generation;
            Begin(manager);
            Check(Generation == index+1 && !FinishedThisLoad && !RetiredThisLoad, "new load reset");
            if (test == "overlap") Begin(manager);
            if (test == "order") first.Files.Reverse();
            if (test == "prefix") first.vehicleContentMods[0] = new VehicleContentMod();
            if (test == "list") second.vehicleContentMods = new List<VehicleContentMod>(second.vehicleContentMods);
            if (test == "digest") previous.Jobs[first.Files[0].FullName].Digest = "changed";
            foreach (var mod in manager.GetActiveMods())
                foreach (var file in mod.Files)
                {
                    StartJob(file, mod);
                    var info = new ModContentInformation { sourceMod = mod, bundlePath = file.FullName,
                                                           hasPatch = test == "patch" };
                    var item = new VehicleContentMod();
                    if (test == "identity" && mod == second) item.Id = first.vehicleContentMods[0].Id;
                    info.contentObject.Parts.Add(typeof(VehicleContentMod), item);
                    mod.vehicleContentMods.Add(item);
                    if (mod == second)
                    {
                        var mutator = new MutatorContentMod();
                        info.contentObject.Parts.Add(typeof(MutatorContentMod), mutator);
                        mod.mutatorContentMods.Add(mutator);
                    }
                    if (test != "missed") Registered(info);
                    if (test == "duplicate") Registered(info);
                    if (test != "unfinished") Done(file, test == "failed" ? LoadModWorker.State.Failed :
                                                                            LoadModWorker.State.Success);
                }
            if (test == "error") Error();
            if (test == "tail") second.vehicleContentMods.Add(new VehicleContentMod());
            int count = first.vehicleContentMods.Count;
            Completion token;
            Prepare(out token);
            Check(token != null && !FinishedThisLoad && !RetiredThisLoad &&
                  first.vehicleContentMods.Count == count && previous == null, "prefix did not commit");
            if (test == "throws")
            {
                OnFailure(token, new InvalidOperationException("fixture"));
                Finish(token, true); // a stale callback must do nothing
                Check(!FinishedThisLoad && !RetiredThisLoad && previous == null && current == null &&
                      Summary().Contains("status=original-threw"), "failed original");
                return;
            }
            if (test == "nested")
            {
                Completion nested;
                Prepare(out nested);
                Finish(nested, true);
                Check(nested == null && !FinishedThisLoad && !RetiredThisLoad, "nested completion");
            }
            if (test == "newer")
            {
                Begin(manager);
                Finish(token, true);
                OnFailure(token, new InvalidOperationException("stale finalizer"));
                Check(current != null && !FinishedThisLoad && !RetiredThisLoad &&
                      Generation == index+2 && previous == null, "stale completion after new load");
                return;
            }
            if (test == "late-prefix") first.vehicleContentMods[0] = new VehicleContentMod();
            if (test == "late-table") second.vehicleContentMods = new List<VehicleContentMod>(second.vehicleContentMods);
            if (test == "late-tail") second.mutatorContentMods[1] = new MutatorContentMod();
            if (test == "late-subset") second.active = false;
            if (test == "late-file") second.Files.Clear();
            if (test == "late-error") Error();
            if (test == "late-dialog") LoadContentDialog.hasError = true;
            if (test == "late-scene") GameManager.Menu = false;
            if (test == "late-manager") ModManager.instance = new ModManager { mods = manager.mods };
            if (test == "late-unfinished") manager.contentHasFinishedLoading = false;
            Finish(token, test != "suppressed");
            OnFailure(token, null);
            Check(FinishedThisLoad == (test != "suppressed"), "postfix completion marker");
            GameManager.Menu = true;
            LoadContentDialog.hasError = false;
            Check(manager.mutatorConfiguration.Count == 1 && manager.mutatorConfiguration[Key] == Value, "configuration");
            Check(!Summary().Contains(".cs") && !Summary().Contains("src"), "privacy");
        }

        static void Main()
        {
            Reset(false);
            Cycle(""); Cycle(""); Cycle("");
            Check(first.vehicleContentMods.Count == 6 && Summary().Contains("prefix=8 ") && !RetiredThisLoad, "observe");
            Reset(true);
            var originalList = first.vehicleContentMods;
            int seen = 0;
            BeforeLoad = delegate(int number) {
                seen = !FinishedThisLoad && !RetiredThisLoad ? number : -1;
                throw new InvalidOperationException("observer must not change the load");
            };
            for (int i = 0; i < 4; i++)
            {
                Cycle("");
                Check(RetiredThisLoad == (i > 0) && Generation == i+1 && seen == Generation, "retirement marker");
                Check(first.vehicleContentMods == originalList && originalList.Count == 2 &&
                      second.vehicleContentMods.Count == 1 && second.mutatorContentMods.Count == 1, "counts");
                if (i > 0) Check(Summary().Contains("reload=retired") && Summary().Contains("removed=4 "), "repeat");
            }
            Reset(true);
            Cycle("");
            GameManager.Menu=false;
            Cycle("");
            Check(first.vehicleContentMods.Count==4 && Summary().Contains("reload=not-menu"),"wrong scene");
            GameManager.Menu=true;
            string[] cases = { "order", "prefix", "list", "identity", "tail", "digest", "failed",
                               "error", "missed", "duplicate", "unfinished", "patch", "overlap", "subset" };
            foreach (var test in cases)
            {
                Reset(true);
                Cycle("");
                Cycle(test);
                Check(first.vehicleContentMods.Count == 4 && Summary().Contains("removed=0 ") && !RetiredThisLoad, test);
                if (test == "subset")
                {
                    second.active = true;
                    Cycle("");
                    Check(first.vehicleContentMods.Count == 6, "return to A");
                }
            }
            Reset(true, true);
            Cycle("");
            var sameTable = second.vehicleContentMods;
            var addressable = sameTable[0];
            Cycle("subset");
            Check(RetiredThisLoad && first.vehicleContentMods.Count == 2 && second.vehicleContentMods.Count == 1 &&
                  second.mutatorContentMods.Count == 1 && !second.active && ReferenceEquals(sameTable[0], addressable),
                  "disabled reference still resolves");
            second.active = true;
            Cycle("");
            for (int i = 0; i < 3; i++) {
                Check(RetiredThisLoad && first.vehicleContentMods.Count == 2 && second.vehicleContentMods.Count == 2 &&
                      second.mutatorContentMods.Count == 2 && ReferenceEquals(sameTable, second.vehicleContentMods) &&
                      ReferenceEquals(sameTable[0], addressable), "re-enabled project preserves earlier lookup");
                Cycle("");
            }
            Reset(true, true);
            Cycle("");
            second.missing = true;
            Cycle("");
            Check(!RetiredThisLoad && second.vehicleContentMods.Count == 1, "missing content is not user selection");
            Reset(true, true);
            Cycle("");
            first.Files.RemoveAt(1);
            Cycle("");
            Check(!RetiredThisLoad && first.vehicleContentMods.Count == 3, "one file missing inside project");
            Reset(true, true);
            Cycle("");
            second.vehicleContentMods[0] = new VehicleContentMod();
            Cycle("subset");
            Check(!RetiredThisLoad && first.vehicleContentMods.Count == 4, "stale leaving slot");
            string[] invalidated = { "late-prefix", "late-table", "late-tail", "late-file", "late-subset",
                "late-error", "late-dialog", "late-scene", "late-manager", "late-unfinished",
                "suppressed", "throws", "nested", "newer" };
            foreach (var test in invalidated)
            {
                Reset(true);
                Cycle("");
                Cycle(test);
                Check(first.vehicleContentMods.Count == 4 && !RetiredThisLoad && previous == null, test);
                if (test == "throws" || test == "suppressed")
                {
                    Cycle("");
                    Check(first.vehicleContentMods.Count == 6 && !RetiredThisLoad &&
                        Summary().Contains("reload=baseline"), "failed generation did not seed retirement");
                }
            }
            Shutdown();
            Console.WriteLine("Reload simulation passed. Observation, four equal loads, subset return, 14 registration and 14 completion rejection cases.");
        }
    }
}
#endif
