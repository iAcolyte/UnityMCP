using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Utilities;
using Object = UnityEngine.Object;
using static UnityMCP.Editor.Utilities.ObjectIdUtilities;

namespace UnityMCP.Editor.Tools
{
    public static class ComparePrefabs
    {
        [MCPTool("compare_prefabs", "Compare two prefab asset paths or one scene instance against its nearest prefab. " +
            "Reports hierarchy, components, serialized differences and override flags without opening Prefab Mode.",
            Category = "Diagnostics", ReadOnlyHint = true)]
        public static object Compare(
            [MCPParam("source_path", "Baseline .prefab asset path.")] string sourcePath = null,
            [MCPParam("other_path", "Second .prefab asset path.")] string otherPath = null,
            [MCPParam("instance_id", "Scene GameObject or component ID instead of both paths.")] long instanceId = 0,
            [MCPParam("offset", "Skip this many differences.")] int offset = 0,
            [MCPParam("limit", "Page size, 1–100.")] int limit = 50)
        {
            if (offset < 0 || limit < 1 || limit > 100) throw MCPException.InvalidParams("Invalid page.");
            GameObject other;
            if (instanceId != 0)
            {
                if (sourcePath != null || otherPath != null)
                    throw MCPException.InvalidParams("Choose instance_id or two prefab paths.");
                var obj = FindById(instanceId);
                var go = obj is Component c ? c.gameObject : obj as GameObject;
                if (!go || !go.scene.isLoaded || !PrefabUtility.IsPartOfPrefabInstance(go))
                    throw MCPException.InvalidParams("Expected a loaded prefab instance.");
                other = PrefabUtility.GetNearestPrefabInstanceRoot(go);
                sourcePath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(other);
            }
            else other = Load(otherPath);
            var baseline = Index(Load(sourcePath));
            var candidate = Index(other);
            if (instanceId != 0)
            {
                // Source identity survives renames, sibling moves and deleted duplicate components.
                var keys = new Dictionary<Object, string>();
                foreach (var pair in candidate)
                {
                    var original = PrefabUtility.GetCorrespondingObjectFromSourceAtPath(pair.Key, sourcePath);
                    keys[pair.Key] = original && baseline.TryGetValue(original, out string key) ? key : "+" + pair.Value;
                }
                candidate = keys;
            }
            var left = baseline.ToDictionary(p => p.Value, p => p.Key);
            var right = candidate.ToDictionary(p => p.Value, p => p.Key);
            var differences = new List<object>();
            int skipped = 0;
            bool extra = false;
            void Add(object row)
            {
                if (skipped < offset) { skipped++; return; }
                if (differences.Count == limit) extra = true;
                else differences.Add(row);
            }

            foreach (string key in left.Keys.Union(right.Keys).OrderBy(k => k, StringComparer.Ordinal))
            {
                if (extra) break;
                left.TryGetValue(key, out Object a);
                right.TryGetValue(key, out Object b);
                if (!a || !b)
                {
                    Add(new { target = key, kind = a ? "removed" : "added", type = (a ? a : b).GetType().FullName });
                    continue;
                }
                if (a is Transform ta && b is Transform tb && ta.parent && tb.parent &&
                    (baseline[ta.parent] != candidate[tb.parent] || ta.GetSiblingIndex() != tb.GetSiblingIndex()))
                    Add(new { target = key, kind = "moved", from_parent = baseline[ta.parent],
                        to_parent = candidate[tb.parent], from_index = ta.GetSiblingIndex(), to_index = tb.GetSiblingIndex() });

                using var before = new SerializedObject(a);
                using var after = new SerializedObject(b);
                var seen = new HashSet<string>();
                foreach (var property in SerializedWalk.Leaves(after))
                {
                    if (extra) break;
                    string path = property.propertyPath;
                    seen.Add(path);
                    using var prior = before.FindProperty(path);
                    bool overridden = instanceId != 0 && property.prefabOverride;
                    bool same = prior != null && Equal(prior, property, baseline, candidate);
                    if (same && !overridden) continue;
                    Add(new { target = key, property = path, kind = same ? "override" : "changed",
                        prefab_override = overridden, from = Value(prior, baseline), to = Value(property, candidate) });
                }
                if (extra) break;
                foreach (var prior in SerializedWalk.Leaves(before))
                {
                    if (extra) break;
                    if (!seen.Contains(prior.propertyPath))
                        Add(new { target = key, property = prior.propertyPath, kind = "removed_property",
                            from = Value(prior, baseline) });
                }
            }
            return new { source_path = sourcePath, other_path = otherPath, instance_id = instanceId,
                differences, next_offset = extra ? (int?)(offset + differences.Count) : null };
        }

        private static GameObject Load(string path)
        {
            if (!string.IsNullOrEmpty(path) && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (asset) return asset;
            }
            throw MCPException.InvalidParams("Expected a valid .prefab asset path.");
        }

        private static Dictionary<Object, string> Index(GameObject root)
        {
            var index = new Dictionary<Object, string>();
            void Visit(Transform node, string path)
            {
                index.Add(node.gameObject, path);
                var counts = new Dictionary<string, int>();
                foreach (var component in node.GetComponents<Component>())
                {
                    if (!component) continue;
                    string type = component.GetType().FullName;
                    counts.TryGetValue(type, out int n);
                    index.Add(component, $"{path}::{type}[{n}]");
                    counts[type] = n + 1;
                }
                counts.Clear();
                foreach (Transform child in node)
                {
                    string name = Uri.EscapeDataString(child.name);
                    counts.TryGetValue(name, out int n);
                    Visit(child, $"{path}/{name}[{n}]");
                    counts[name] = n + 1;
                }
            }
            Visit(root.transform, ".");
            return index;
        }

        private static bool Equal(SerializedProperty a, SerializedProperty b,
            Dictionary<Object, string> left, Dictionary<Object, string> right)
        {
            if (a.propertyType != b.propertyType) return false;
            if (a.propertyType != SerializedPropertyType.ObjectReference) return SerializedProperty.DataEquals(a, b);
            var x = a.objectReferenceValue;
            var y = b.objectReferenceValue;
            if (!x || !y) return x == y && ObjectIdUtilities.HasDanglingReference(a) == ObjectIdUtilities.HasDanglingReference(b);
            return x == y || (left.TryGetValue(x, out string l) && right.TryGetValue(y, out string r) && l == r);
        }

        private static object Value(SerializedProperty p, Dictionary<Object, string> index)
        {
            if (p == null) return null;
            if (p.propertyType == SerializedPropertyType.ObjectReference)
            {
                var obj = p.objectReferenceValue;
                if (!obj) return ObjectIdUtilities.HasDanglingReference(p) ? "<missing>" : null;
                if (index.TryGetValue(obj, out string key)) return key;
                return new { id = GetId(obj), path = AssetDatabase.GetAssetPath(obj), obj.name };
            }
            if (p.propertyType == SerializedPropertyType.Integer) return p.longValue;
            if (p.propertyType == SerializedPropertyType.Float) return p.doubleValue;
            if (p.propertyType == SerializedPropertyType.ArraySize) return p.intValue;
            if (p.propertyType == SerializedPropertyType.String)
                return RuntimeMember.Summary(p.stringValue, 0);
            return SerializedPropertyHelper.SerializePropertyValue(p, 0, 1);
        }
    }
}
