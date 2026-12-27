using System;
using System.IO;
using System.Security.Cryptography;
using BepInEx;
using UnityEngine;

namespace RavenfieldMemory
{
    internal static class CatalogStore
    {
        static readonly string DefaultRoot = Path.Combine(Paths.BepInExRootPath, "RavenfieldMemory", "Catalog");
        static string Root = DefaultRoot;
        static string Folder = Path.Combine(Root, "v2");
        internal static string ThumbnailFolder { get { return Path.Combine(Root, "thumbs", "v1"); } }

        // Return true for the first scan, including a retry after an empty run.
        internal static bool PrepareDirectory(Guid trialBuild)
        {
            Root = trialBuild == Guid.Empty ? DefaultRoot : Path.Combine(DefaultRoot, trialBuild.ToString("N"));
            Folder = Path.Combine(Root, "v2");
            Directory.CreateDirectory(Folder);
            // An existing directory can still be read-only. Never open an
            // existing catalog record for this check.
            string probe = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                1, FileOptions.DeleteOnClose)) { }
            if (Directory.Exists(Path.Combine(Root, "v1"))) return false;
            foreach (var item in Directory.EnumerateFiles(Folder, "*.bin")) return false;
            return true;
        }

        internal static bool NeedsIndex(string key)
        {
            return key != null && !File.Exists(key + ".hot");
        }

        internal static bool IsNew(FileInfo file)
        {
            try
            {
                string key = Key(file);
                return !Exists(key) && NeedsIndex(key);
            }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }

        // Check a small prefix only for the catalog. CacheRoutes independently
        // verifies the complete source and LZ4 copy before opening a real bundle.
        internal static string Key(FileInfo file)
        {
            if (!file.Extension.Equals(".rfc", StringComparison.OrdinalIgnoreCase) ||
                File.Exists(file.FullName + ".patch") || File.Exists(Path.ChangeExtension(file.FullName, ".patch")))
                return null;
            using (var input = file.OpenRead())
            using (var sha = SHA256.Create())
            {
                byte[] header = new BinaryReader(input).ReadBytes(16384);
                string stamp = input.Length.ToString("x") + "-" + file.LastWriteTimeUtc.Ticks.ToString("x");
                return Path.Combine(Folder, stamp + "-" + BitConverter.ToString(sha.ComputeHash(header), 0, 16).Replace("-", ""));
            }
        }

        internal static bool Hit(FileInfo file)
        {
            try
            {
                string key = Key(file);
                return Exists(key);
            }
            catch (Exception) { return false; }
        }

        // v1 records are the weapon/vehicle prefix of v2. Only copy validated
        // values on first use. Old hot markers must never exclude newer types.
        static string Legacy(string key) { return Path.Combine(Root, "v1", Path.GetFileName(key) + ".bin"); }
        internal static bool Exists(string key)
        {
            return key != null && (File.Exists(key + ".bin") ||
                (!File.Exists(key + ".hot") && File.Exists(Legacy(key))));
        }

        internal static CatalogRecord Read(string key, ModInformation mod)
        {
            string path = key + ".bin";
            bool migrate = !File.Exists(path);
            using (var input = File.OpenRead(migrate ? Legacy(key) : path))
            using (var reader = new BinaryReader(input))
            {
                string expected = reader.ReadString();
                long position = input.Position;
                if (ContentDigest.Hex(input) != expected) throw new InvalidDataException("Damaged catalog record");
                input.Position = position;
                var record = CatalogRecord.Read(reader, mod);
                if (migrate)
                {
                    try { Directory.CreateDirectory(Folder); File.Copy(input.Name, path); }
                    catch (IOException) { }
                }
                return record;
            }
        }

        internal static bool Harvest(ModContentInformation info)
        {
            string key = Key(new FileInfo(info.bundlePath));
            if (key == null || info.HasPatchData()) return false;
            Directory.CreateDirectory(Folder);
            var root = info.contentObject;
            string reason;
            if (!Supported(root, out reason))
            {
                MarkHot(key, reason);
                return false;
            }
            using (var data = new MemoryStream())
            using (var output = new BinaryWriter(data))
            {
                try { CatalogRecord.Write(output, info.sourceMod, root); }
                catch { MarkHot(key); throw; }
                output.Flush();
                data.Position = 0;
                string path = key + ".bin";
                using (var writer = new BinaryWriter(File.Create(path + ".tmp")))
                {
                    writer.Write(ContentDigest.Hex(data));
                    data.WriteTo(writer.BaseStream);
                }
                if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
                else File.Move(path + ".tmp", path);
                if (File.Exists(key + ".hot")) File.Delete(key + ".hot");
            }
            var skins = root.GetComponent<ActorSkinContentMod>();
            if (skins) SkinThumbnails.Register(key, skins.skins);
            return true;
        }

        internal static void MarkHot(string key, string reason = "invalid")
        {
            if (File.Exists(key + ".bin")) File.Delete(key + ".bin");
            if (!File.Exists(key + ".hot")) File.WriteAllText(key + ".hot", reason);
        }

        static bool Supported(GameObject root, out string reason)
        {
            reason = "empty";
            int weapons = 0, vehicles = 0, skins = 0, mutators = 0;
            // Some packages use the registration object itself as the mutator
            // prefab. These components are visited only when the prefab loads.
            var content = root.GetComponent<MutatorContentMod>();
            bool self = content && content.mutators.Exists(e => e.mutatorPrefab == root);
            foreach (var component in root.GetComponents<Component>())
            {
                if (component is Transform || component is RequireGameVersion) continue;
                if (self && (component is Lua.ScriptedBehaviour || component is Ravenfield.Mods.Data.DataContainer)) continue;
                if (component is WeaponContentMod && ++weapons == 1) continue;
                if (component is VehicleContentMod && ++vehicles == 1) continue;
                if (component is ActorSkinContentMod && ++skins == 1) continue;
                if (component is MutatorContentMod && ++mutators == 1) continue;
                reason = component ? component.GetType().FullName : "missing";
                return false;
            }
            return weapons + vehicles + skins + mutators != 0;
        }
    }
}
