using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RavenfieldMemory
{
    internal static class SkinThumbnails
    {
        const int Size = VehicleThumbStore.Size;
        static readonly Dictionary<ActorSkin, KeyValuePair<string, int>> keys =
            new Dictionary<ActorSkin, KeyValuePair<string, int>>();
        static ManualLogSource log;
        static FieldInfo hasImage;
        static MethodInfo loaded;
        static bool warned;

        internal static void Install(ManualLogSource logger)
        {
            log = logger;
            hasImage = AccessTools.Field(typeof(PickerEntryObject), "hasImage");
            loaded = AccessTools.PropertySetter(typeof(PickerEntryObject), "hasLoadedImageAndData");
            if (hasImage == null || hasImage.FieldType != typeof(bool) || loaded == null)
            {
                loaded = null;
                log.LogWarning("Native skin thumbnail binding unavailable");
            }
        }

        // Harvest and cold registration use the same serialized RFC order.
        // Titles are neither unique nor stable across languages.
        internal static void Register(string key, IList<ActorSkin> skins)
        {
            if (log == null) return;
            for (int i = 0; i < skins.Count; ++i)
                keys[skins[i]] = new KeyValuePair<string, int>(key, i);
        }

        internal static string PathFor(ActorSkin skin, int team)
        {
            KeyValuePair<string, int> key;
            return skin != null && keys.TryGetValue(skin, out key)
                ? VehicleThumbStore.SkinPath(CatalogStore.ThumbnailFolder, key.Key, key.Value, team) : null;
        }

        internal static void Clear() { keys.Clear(); }
        internal static void Shutdown() { Clear(); log = null; loaded = null; warned = false; }

        static void Warn(Exception ex)
        {
            if (warned || log == null) return;
            warned = true;
            log.LogWarning("Skin thumbnail cache: " + ex.GetType().Name);
        }

        internal static Texture2D Decode(byte[] data)
        {
            if (data == null) return null;
            Texture2D texture = null;
            try
            {
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (ImageConversion.LoadImage(texture, data, true) && texture.width == Size && texture.height == Size)
                    return texture;
            }
            catch (Exception ex) { Warn(ex); }
            if (texture) Object.Destroy(texture);
            return null;
        }

        internal static bool TryBind(SkinEntryObject row)
        {
            if (loaded == null) return false;
            var entry = row.CastedEntry;
            var path = PathFor(entry.skin, -1);
            if (path == null || entry.texture || !System.IO.File.Exists(path)) return false;
            Texture2D texture = null;
            Sprite sprite = null;
            var previous = row.image;
            CachedSkinImage owner = null;
            try
            {
                texture = Decode(VehicleThumbStore.Read(path));
                if (!texture) return false;
                sprite = Sprite.Create(texture, new Rect(0, 0, Size, Size), Vector2.zero, 100);
                if (!sprite) return false;
                owner = row.gameObject.AddComponent<CachedSkinImage>();
                row.image = sprite;
                entry.texture = texture;
                hasImage.SetValue(row, true);
                row.SetTitleAndImage(entry.GetName());
                loaded.Invoke(row, new object[] { true });
                owner.Entry = entry;
                owner.Image = sprite;
                owner.Texture = texture;
                sprite = null;
                texture = null;
                return true;
            }
            catch (Exception ex)
            {
                if (owner) Object.Destroy(owner);
                row.image = previous;
                entry.texture = null;
                if (sprite) hasImage.SetValue(row, previous != null);
                Warn(ex);
                return false;
            }
            finally
            {
                if (sprite) Object.Destroy(sprite);
                if (texture) Object.Destroy(texture);
            }
        }

        // Both renderers can return non-readable textures. Never change the
        // source or retain a reference to its model just to save a thumbnail.
        internal static void Save(string path, Texture source)
        {
            if (path == null || !source || source.width < 32 || source.width != source.height) return;
            var previous = RenderTexture.active;
            RenderTexture target = null;
            Texture2D copy = null;
            try
            {
                target = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(source, target);
                RenderTexture.active = target;
                copy = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, Size, Size), 0, 0, false);
                // A cleared render target is a valid PNG, but never a portrait.
                var corner = copy.GetPixel(0, 0);
                bool detail = false;
                for (int y = 8; !detail && y < Size; y += 16)
                    for (int x = 8; x < Size; x += 16)
                        if (copy.GetPixel(x, y) != corner) { detail = true; break; }
                if (!detail) return;
                VehicleThumbStore.EnqueueWrite(path, ImageConversion.EncodeToPNG(copy));
            }
            catch (Exception ex) { Warn(ex); }
            finally
            {
                RenderTexture.active = previous;
                if (target) RenderTexture.ReleaseTemporary(target);
                if (copy) Object.Destroy(copy);
            }
        }
    }

    internal sealed class CachedSkinImage : MonoBehaviour
    {
        internal SkinEntryData Entry;
        internal Sprite Image;
        internal Texture2D Texture;

        void OnDestroy()
        {
            if (Entry != null && ReferenceEquals(Entry.texture, Texture)) Entry.texture = null;
            if (Image) Destroy(Image);
            if (Texture) Destroy(Texture);
        }
    }
}
