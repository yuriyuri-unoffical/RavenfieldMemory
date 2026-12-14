using System.Collections.Generic;
using UnityEngine;

namespace RavenfieldMemory
{
    internal static partial class Catalog
    {
        static bool releaseMeshes;
        static int meshesReleased;

        sealed partial class ScriptContext
        {
            readonly List<GameObject> prefabs = releaseMeshes ? new List<GameObject>() : null;
            readonly HashSet<Mesh> required = releaseMeshes ? new HashSet<Mesh>() : null;

            // Each RFC may share a mesh across several unrelated prefabs. Finish
            // collecting physics, particle, rig and script uses before any upload.
            internal int ReleaseMeshes(CatalogRecord record)
            {
                var render = new HashSet<Mesh>();
                foreach (var skin in record.Skins)
                {
                    if (skin.characterSkin != null) required.Add(skin.characterSkin.mesh);
                    if (skin.armSkin != null) required.Add(skin.armSkin.mesh);
                    if (skin.kickLegSkin != null) required.Add(skin.kickLegSkin.mesh);
                }
                var filters = new List<MeshFilter>();
                var skins = new List<SkinnedMeshRenderer>();
                var colliders = new List<MeshCollider>();
                var effects = new List<ParticleSystem>();
                foreach (var prefab in prefabs)
                {
                    if (!prefab) continue;
                    prefab.GetComponentsInChildren(true, filters);
                    foreach (var filter in filters)
                        if (filter.GetComponent<MeshRenderer>()) render.Add(filter.sharedMesh);
                    prefab.GetComponentsInChildren(true, skins);
                    foreach (var skinned in skins) render.Add(skinned.sharedMesh);
                    prefab.GetComponentsInChildren(true, colliders);
                    foreach (var collider in colliders) required.Add(collider.sharedMesh);
                    prefab.GetComponentsInChildren(true, effects);
                    foreach (var particles in effects)
                    {
                        var shape = particles.shape;
                        required.Add(shape.mesh);
                        if (shape.skinnedMeshRenderer) required.Add(shape.skinnedMeshRenderer.sharedMesh);
                        if (shape.meshRenderer)
                        {
                            var source = shape.meshRenderer.GetComponent<MeshFilter>();
                            if (source) required.Add(source.sharedMesh);
                        }
                    }
                }
                render.ExceptWith(required);
                int count = 0;
                foreach (var mesh in render)
                {
                    if (!mesh || !mesh.isReadable || mesh.blendShapeCount > 0) continue;
                    // Built-in primitives can also be read by a later scene's navigation graph.
                    switch (mesh.name)
                    {
                        case "Quad": case "Cube": case "Sphere":
                        case "Capsule": case "Cylinder": case "Plane": continue;
                    }
                    mesh.UploadMeshData(true);
                    if (!mesh.isReadable) ++count;
                }
                return count;
            }
        }
    }
}
