using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityMCP.Editor.Core;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Utilities
{
    // Resolve once per request. Never dispatch arbitrary getters or enumerate user-defined sequences.
    internal sealed class RuntimeMember
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public |
                                            BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly Dictionary<Type, string[]> Properties = new Dictionary<Type, string[]>
        {
            [typeof(Component)] = new[] { "name", "tag" },
            [typeof(Behaviour)] = new[] { "enabled", "isActiveAndEnabled" },
            [typeof(Transform)] = new[] { "position", "localPosition", "rotation", "localRotation", "localScale", "childCount" },
            [typeof(Rigidbody)] = new[] { "mass", "isKinematic", "useGravity", "position", "angularVelocity",
#if UNITY_6000_0_OR_NEWER
                "linearVelocity",
#else
                "velocity",
#endif
            },
            [typeof(Collider)] = new[] { "enabled", "isTrigger" }
        };

        internal readonly string Name;
        internal Type ValueType => access.Type;
        private readonly ParameterExpression input = Expression.Parameter(typeof(Component), "component");
        private readonly Expression access;
        private Func<Component, object> reader;

        internal static Type Resolve(string component)
        {
            if (string.IsNullOrWhiteSpace(component)) throw MCPException.InvalidParams("Specify a component type.");
            var matches = TypeCache.GetTypesDerivedFrom<Component>()
                .Where(t => !t.ContainsGenericParameters && (t.FullName == component || t.Name == component))
                .Take(2).ToArray();
            if (matches.Length != 1)
                throw MCPException.InvalidParams($"Unknown or ambiguous component '{component}'. Use its full name.");
            return matches[0];
        }

        internal static Component Target(long id, string component)
        {
            var obj = ObjectIdUtilities.FindById(id);
            Component target = obj as Component;
            if (obj is GameObject go)
            {
                var matches = go.GetComponents(Resolve(component));
                if (matches.Length != 1)
                    throw MCPException.InvalidParams("Expected one matching component. Pass a component ID to disambiguate.");
                target = matches[0];
            }
            else if (target && !string.IsNullOrEmpty(component) && !Resolve(component).IsInstanceOfType(target))
                throw MCPException.InvalidParams("Component type does not match the target.");
            if (!target || !target.gameObject.scene.isLoaded || EditorUtility.IsPersistent(target))
                throw MCPException.InvalidParams("Expected a loaded scene component or GameObject ID.");
            return target;
        }

        private static IEnumerable<Type> ScriptTypes(Type type)
        {
            for (; type != null && type != typeof(MonoBehaviour) && typeof(MonoBehaviour).IsAssignableFrom(type);
                 type = type.BaseType)
                yield return type;
        }

        internal static IEnumerable<string> Names(Type type)
        {
            foreach (var t in ScriptTypes(type))
            foreach (var field in t.GetFields(Fields))
            {
                if (field.Name.StartsWith("<") && field.Name.EndsWith(">k__BackingField"))
                    yield return field.Name.Substring(1, field.Name.IndexOf('>') - 1);
                else if (!field.Name.Contains("<")) yield return field.Name;
            }
            foreach (var pair in Properties)
                if (pair.Key.IsAssignableFrom(type))
                    foreach (var name in pair.Value) yield return name;
        }

        internal static RuntimeMember[] Select(Type type, string[] fields, int max)
        {
            if (fields == null || fields.Length == 0 || fields.Length > max ||
                fields.Any(f => string.IsNullOrWhiteSpace(f) || f.Length > 128) || fields.Distinct().Count() != fields.Length)
                throw MCPException.InvalidParams($"Select 1–{max} unique fields.");
            return fields.Select(f => new RuntimeMember(type, f)).ToArray();
        }

        private RuntimeMember(Type type, string path)
        {
            Name = path;
            string[] parts = path.Split('.');
            var instance = Expression.Convert(input, type);
            foreach (Type t in ScriptTypes(type))
            {
                var field = t.GetField(parts[0], Fields) ?? t.GetField($"<{parts[0]}>k__BackingField", Fields);
                if (field == null) continue;
                access = Expression.Field(instance, field);
                break;
            }
            if (access == null)
            {
                foreach (var pair in Properties)
                {
                    if (!pair.Key.IsAssignableFrom(type) || !pair.Value.Contains(parts[0])) continue;
                    access = Expression.Property(Expression.Convert(input, pair.Key), parts[0]);
                    break;
                }
            }
            if (access == null || parts.Length > 2 || access.Type.IsPointer)
                throw MCPException.InvalidParams($"Unknown or unsupported field '{path}'.");
            if (parts.Length == 2)
            {
                var axis = access.Type.GetField(parts[1], BindingFlags.Instance | BindingFlags.Public);
                if (!IsVector(access.Type) || axis == null || axis.FieldType != typeof(float))
                    throw MCPException.InvalidParams($"Expected a vector axis in '{path}'.");
                access = Expression.Field(access, axis);
            }
        }

        private static bool IsVector(Type type) => type == typeof(Vector2) || type == typeof(Vector3) ||
            type == typeof(Vector4) || type == typeof(Quaternion);

        internal Func<Component, double> Sampler()
        {
            Expression number;
            if (access.Type == typeof(bool))
                number = Expression.Condition(access, Expression.Constant(1d), Expression.Constant(0d));
            else if (IsNumber(access.Type))
                number = Expression.Convert(access, typeof(double));
            else throw MCPException.InvalidParams($"'{Name}' must be numeric, boolean or a vector axis.");
            return Expression.Lambda<Func<Component, double>>(number, input).Compile();
        }

        internal static bool IsNumber(Type type) => !type.IsEnum && Type.GetTypeCode(type) >= TypeCode.SByte &&
            Type.GetTypeCode(type) <= TypeCode.Decimal;

        internal object Read(Component component)
        {
            reader ??= Expression.Lambda<Func<Component, object>>(Expression.Convert(access, typeof(object)), input).Compile();
            return reader(component);
        }

        internal static object Summary(object value, int limit)
        {
            if (value == null) return null;
            if (value is Object obj) return obj ? new { id = ObjectIdUtilities.GetId(obj), name = obj.name } : null;
            Type type = value.GetType();
            if (value is string text) return text.Length <= 256 ? text : text.Substring(0, 256) + "…";
            if (type.IsEnum || value is char) return value.ToString();
            if (IsNumber(type) || value is bool) return value;
            if (IsVector(type)) return Newtonsoft.Json.Linq.JObject.Parse(JsonUtility.ToJson(value));
            if (value is IList list && ((type.IsArray && type.GetArrayRank() == 1) ||
                (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))))
            {
                int count = list.Count;
                var items = new object[Math.Min(count, limit)];
                for (int i = 0; i < items.Length; i++) items[i] = Summary(list[i], 0);
                return new { count, items, truncated = count > limit };
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            {
                var dictionary = (IDictionary)value;
                var entries = new List<object>();
                if (limit > 0)
                {
                    foreach (DictionaryEntry pair in dictionary)
                    {
                        entries.Add(new { key = Summary(pair.Key, 0), value = Summary(pair.Value, 0) });
                        if (entries.Count == limit) break;
                    }
                }
                return new { count = dictionary.Count, entries, truncated = dictionary.Count > entries.Count };
            }
            return new { type = type.FullName };
        }
    }
}
