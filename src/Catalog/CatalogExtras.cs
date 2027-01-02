using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using Ravenfield.Mutator.Configuration;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RavenfieldMemory
{
    internal sealed partial class CatalogRecord
    {
        internal ActorSkinContentMod SkinMod;
        internal MutatorContentMod MutatorMod;
        internal ActorSkin[] Skins = new ActorSkin[0];
        internal MutatorEntryData[] Mutators = new MutatorEntryData[0];
        Mesh[] retargeted;
        int registeredMutators;
        static readonly Action<ModManager, MutatorEntryData> registerMutator =
            (Action<ModManager, MutatorEntryData>)Delegate.CreateDelegate(typeof(Action<ModManager, MutatorEntryData>),
                AccessTools.DeclaredMethod(typeof(ModManager), "RegisterMutator"));

        static void WriteExtras(BinaryWriter writer, ModInformation mod, GameObject root)
        {
            var skins = root.GetComponent<ActorSkinContentMod>();
            writer.Write(skins != null);
            if (skins)
            {
                writer.Write(skins.skins.Count);
                foreach (var skin in skins.skins)
                {
                    if (!CatalogAccess.HasBody(skin) || skin.sourceMod != mod || !ModManager.instance.actorSkins.Contains(skin))
                        throw new InvalidDataException("Incomplete skin registration");
                    writer.Write(skin.name);
                    writer.Write((int)skin.rigSettings.version);
                }
            }
            var mutators = root.GetComponent<MutatorContentMod>();
            writer.Write(mutators != null);
            if (!mutators) return;
            writer.Write(mutators.mutators.Count);
            foreach (var entry in mutators.mutators)
            {
                if (entry == null || entry.sourceMod != mod || !entry.mutatorPrefab ||
                    !ModManager.instance.mutatorConfiguration.ContainsKey(entry))
                    throw new InvalidDataException("Incomplete mutator registration");
                writer.Write(entry.name);
                WriteString(writer, entry.description);
                writer.Write(entry.isVisible);
                WriteString(writer, entry.configuration == null ? null : JsonUtility.ToJson(entry.configuration));
                var image = entry.menuImage;
                if (image) WriteImage(writer, image, new Rect(0, 0, image.width, image.height));
                else writer.Write(0);
            }
        }

        void ReadExtras(BinaryReader reader)
        {
            if (reader.ReadBoolean())
            {
                SkinMod = Root.AddComponent<ActorSkinContentMod>();
                Skins = new ActorSkin[Count(reader)];
                retargeted = new Mesh[Skins.Length];
                for (int i = 0; i < Skins.Length; i++)
                {
                    var skin = Skins[i] = new ActorSkin { name = reader.ReadString(), sourceMod = mod };
                    skin.rigSettings.version = (ActorSkin.RigSettings.RigVersion)reader.ReadInt32();
                }
                SkinMod.skins = new List<ActorSkin>(Skins);
            }
            if (!reader.ReadBoolean()) return;
            MutatorMod = Root.AddComponent<MutatorContentMod>();
            Mutators = new MutatorEntryData[Count(reader)];
            for (int i = 0; i < Mutators.Length; i++)
            {
                var entry = Mutators[i] = new MutatorEntryData {
                    name = reader.ReadString(), description = ReadString(reader),
                    isVisible = reader.ReadBoolean(), sourceMod = mod
                };
                string fields = ReadString(reader);
                if (fields != null) entry.configuration = JsonUtility.FromJson<MutatorConfiguration>(fields);
                entry.menuImage = ReadImage(reader);
            }
            MutatorMod.mutators = new List<MutatorEntryData>(Mutators);
        }

        void RegisterExtras(ModManager manager)
        {
            if (SkinMod)
            {
                mod.skinContentMods.Add(SkinMod);
                manager.actorSkins.AddRange(Skins);
            }
            if (!MutatorMod) return;
            mod.mutatorContentMods.Add(MutatorMod);
            foreach (var entry in Mutators)
            {
                // The native ID is the hash key. Assign it before inserting into any set.
                registerMutator(manager, entry);
                registeredMutators++;
                if (GameManager.IsTestingContentMod()) GameManager.instance.gameInfo.activeMutators.Add(entry);
                manager.loadedMutators.Add(entry);
            }
        }

        static void FixMaterials(ActorSkin.MeshSkin part)
        {
            if (part == null || part.materials == null) return;
            foreach (var material in part.materials) FixBundleShaders.FixMaterialShader(material);
        }

        internal void BindExtras(ModContentInformation info)
        {
            var skins = info.contentObject.GetComponent<ActorSkinContentMod>();
            var mutators = info.contentObject.GetComponent<MutatorContentMod>();
            if ((bool)skins != (bool)SkinMod || (skins && skins.skins.Count != Skins.Length) ||
                (bool)mutators != (bool)MutatorMod || (mutators && mutators.mutators.Count != Mutators.Length))
                throw new InvalidDataException("Skin or mutator layout changed");
            for (int i = 0; i < Skins.Length; i++)
            {
                var source = skins.skins[i];
                var skin = Skins[i];
                if (!CatalogAccess.HasBody(source)) throw new InvalidDataException("Incomplete skin body");
                if (source.name != skin.name || source.rigSettings.version != skin.rigSettings.version)
                    throw new InvalidDataException("Skin changed");
                skin.characterSkin = source.characterSkin;
                skin.armSkin = source.armSkin;
                skin.kickLegSkin = source.kickLegSkin;
                if (info.requiresShaderReload)
                {
                    FixMaterials(skin.characterSkin);
                    FixMaterials(skin.armSkin);
                    FixMaterials(skin.kickLegSkin);
                }
                RetargetSkin.Retarget(skin);
                retargeted[i] = skin.characterSkin.mesh;
                skins.skins[i] = skin;
            }
            if (Catalog.Loading)
                foreach (var entry in Mutators)
                    if (GameManager.instance.gameInfo.activeMutators.Contains(entry))
                        BindMutator(entry, info);
        }

        internal void BindMutator(MutatorEntryData entry, ModContentInformation info)
        {
            if (entry.mutatorPrefab) return;
            int index = Array.IndexOf(Mutators, entry);
            if (index < 0 || Mutators[index] != entry) throw new InvalidDataException("Unknown mutator");
            var source = info.contentObject.GetComponent<MutatorContentMod>().mutators[index];
            if (source.name != entry.name || !source.mutatorPrefab)
                throw new InvalidDataException("Mutator changed");
            // Keep the same configuration provider the preset was applied to.
            entry.mutatorPrefab = source.mutatorPrefab;
            try { ModManager.instance.SetupMutatorPrefabs(entry, info); }
            catch { entry.mutatorPrefab = null; throw; }
        }

        internal void ClearExtras()
        {
            for (int i = 0; i < Skins.Length; i++)
            {
                // Retarget makes its own Mesh clone outside the AssetBundle.
                if (retargeted[i]) Object.Destroy(retargeted[i]);
                retargeted[i] = null;
                var skin = Skins[i];
                skin.characterSkin = skin.armSkin = skin.kickLegSkin = null;
            }
            foreach (var entry in Mutators) entry.mutatorPrefab = null;
        }

        void DisposeExtras()
        {
            for (int i = 0; i < registeredMutators; i++)
                ModManager.instance.mutatorConfiguration.Remove(Mutators[i]);
            foreach (var entry in Mutators)
                if (entry != null && entry.menuImage) Object.Destroy(entry.menuImage);
        }
    }
}
