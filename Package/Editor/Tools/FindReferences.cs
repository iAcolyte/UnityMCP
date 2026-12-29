using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Utilities;
using Object = UnityEngine.Object;
using static UnityMCP.Editor.Utilities.ObjectIdUtilities;

namespace UnityMCP.Editor.Tools
{
    public static class FindReferences
    {
        [MCPTool("find_references", "Find serialized references to a scene ID or asset path, or search for missing " +
            "links. Project scope scans batches of 100 asset paths; closed scenes report direct dependencies only.",
            Category = "Diagnostics", ReadOnlyHint = true)]
        public static object Find(
            [MCPParam("target_id", "Exact Unity object ID.")] long targetId = 0,
            [MCPParam("asset_path", "Match an asset and its sub-assets, e.g. Assets/Scripts/Runner.cs.")] string path = null,
            [MCPParam("missing", "Find missing scripts and dangling object references instead of a target.")] bool missing = false,
            [MCPParam("scope", "scene (loaded scenes, including inactive objects) or project.")] string scope = "scene",
            [MCPParam("folder", "Project search folder.")] string folder = "Assets",
            [MCPParam("cursor", "Index of the first project asset in this batch.")] int cursor = 0,
            [MCPParam("offset", "Skip matches in the current batch.")] int offset = 0,
            [MCPParam("limit", "Maximum results, 1–100.")] int limit = 50)
        {
            if (string.IsNullOrEmpty(path)) path = null;
            if ((missing ? 1 : 0) + (path == null ? 0 : 1) + (targetId == 0 ? 0 : 1) != 1)
                throw MCPException.InvalidParams("Specify exactly one of target_id, asset_path or missing=true.");
            if (offset < 0 || limit < 1 || limit > 100 || cursor < 0 || (scope != "scene" && scope != "project"))
                throw MCPException.InvalidParams("Invalid page or scope.");
            var target = FindById(targetId);
            if (targetId != 0 && !target) throw MCPException.InvalidParams("Unknown target_id.");
            if (path != null && (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path)) || AssetDatabase.IsValidFolder(path)))
                throw MCPException.InvalidParams("Unknown asset.");
            var matches = new List<object>();
            int skipped = 0;
            int? nextCursor = null;
            bool extra = false;

            void Add(object row)
            {
                if (skipped < offset) { skipped++; return; }
                if (matches.Count == limit) extra = true;
                else matches.Add(row);
            }

            void Scan(Object owner, string source, string hierarchy)
            {
                using var serialized = new SerializedObject(owner);
                foreach (var field in SerializedWalk.Leaves(serialized))
                {
                    if (extra) return;
                    if (field.propertyType != SerializedPropertyType.ObjectReference) continue;
                    Object value = field.objectReferenceValue;
                    bool match = missing ? ObjectIdUtilities.HasDanglingReference(field) :
                        value && (path == null ? value == target : AssetDatabase.GetAssetPath(value) == path);
                    if (match)
                        Add(new { source, hierarchy, owner_id = GetId(owner), owner = owner.GetType().FullName,
                            property = field.propertyPath, kind = missing ? "missing" : "reference" });
                }
            }

            void ScanTree(GameObject root, string source)
            {
                foreach (var item in root.GetComponentsInChildren<Transform>(true))
                {
                    if (extra) break;
                    string hierarchy = AnimationUtility.CalculateTransformPath(item, root.transform);
                    hierarchy = root.name + (hierarchy.Length == 0 ? "" : "/" + hierarchy);
                    if (path != null && PrefabUtility.GetNearestPrefabInstanceRoot(item.gameObject) == item.gameObject &&
                        PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(item.gameObject) == path)
                        Add(new { source, hierarchy, owner_id = GetId(item.gameObject), kind = "prefab_instance" });
                    foreach (var part in item.GetComponents<Component>())
                    {
                        if (part) Scan(part, source, hierarchy);
                        else if (missing) Add(new { source, hierarchy, owner_id = GetId(item.gameObject), kind = "missing_script" });
                    }
                }
            }

            if (scope == "scene")
            {
                for (int i = 0; i < SceneManager.sceneCount && !extra; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (!scene.isLoaded) continue;
                    foreach (var root in scene.GetRootGameObjects())
                    {
                        if (extra) break;
                        ScanTree(root, scene.path);
                    }
                }
            }
            else
            {
                string dependency = missing ? null : path ?? AssetDatabase.GetAssetPath(target);
                if (!missing && string.IsNullOrEmpty(dependency))
                    throw MCPException.InvalidParams("Project searches require an asset target.");
                if (string.IsNullOrEmpty(folder) || !(folder == "Assets" || folder.StartsWith("Assets/")) ||
                    !AssetDatabase.IsValidFolder(folder)) throw MCPException.InvalidParams("Use an existing Assets folder.");
                var paths = AssetDatabase.FindAssets("", new[] { folder }).Select(AssetDatabase.GUIDToAssetPath)
                    .Where(p => !AssetDatabase.IsValidFolder(p)).OrderBy(p => p, StringComparer.Ordinal).ToArray();
                int end = (int)Math.Min(paths.Length, (long)cursor + 100);
                if (end < paths.Length) nextCursor = end;
                for (int i = cursor; i < end && !extra; i++)
                {
                    var asset = paths[i];
                    if (!missing && (asset == dependency || !AssetDatabase.GetDependencies(asset, false).Contains(dependency)))
                        continue;
                    int before = skipped + matches.Count;
                    if (asset.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                    {
                        var root = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
                        if (root) ScanTree(root, asset);
                    }
                    else if (asset.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) ||
                             asset.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var owner in AssetDatabase.LoadAllAssetsAtPath(asset))
                            if (owner) Scan(owner, asset, null);
                    }
                    if (!missing && before == skipped + matches.Count && !extra && path != null)
                        Add(new { source = asset, kind = "direct_dependency" });
                }
            }
            return new { matches, next_offset = extra ? (int?)(offset + matches.Count) : null,
                next_cursor = extra ? null : nextCursor };
        }
    }

    internal static class SerializedWalk
    {
        // Next(true) can revisit cyclic SerializeReference graphs. Enter each managed object only once.
        internal static IEnumerable<SerializedProperty> Leaves(SerializedObject obj)
        {
            using var iterator = obj.GetIterator();
            var visited = new HashSet<long>();
            bool enter = true;
            while (iterator.Next(enter))
            {
                enter = false;
                if (iterator.depth == 0 && (iterator.name == "m_GameObject" || iterator.name == "m_PrefabInstance" ||
                    iterator.name == "m_PrefabAsset" || iterator.name == "m_CorrespondingSourceObject" ||
                    iterator.name == "m_Component" || iterator.name == "m_Father" || iterator.name == "m_Children")) continue;
                if (iterator.propertyType == SerializedPropertyType.Generic)
                    enter = iterator.hasChildren;
                else if (iterator.propertyType == SerializedPropertyType.ManagedReference)
                    enter = iterator.hasChildren && visited.Add(iterator.managedReferenceId);
                else yield return iterator;
            }
        }
    }
}
