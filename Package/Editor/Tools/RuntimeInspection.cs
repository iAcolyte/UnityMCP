using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Utilities;

namespace UnityMCP.Editor.Tools
{
    public static class RuntimeInspection
    {
        [MCPTool("inspect_runtime", "Inspect scene component fields, including private fields and automatic properties. " +
            "Omit fields to discover readable names. No custom getters.", Category = "Diagnostics", ReadOnlyHint = true)]
        public static object Inspect(
            [MCPParam("target_id", "Component ID or GameObject ID from find_gameobject.", true)] long targetId,
            [MCPParam("component", "Required when targeting a GameObject.")] string component = null,
            [MCPParam("fields", "Up to 12 names or vector axes, for example position.y.")] string[] fields = null,
            [MCPParam("item_limit", "Maximum array, List or Dictionary entries per field, 0 to 16.")] int itemLimit = 8)
        {
            if (itemLimit < 0 || itemLimit > 16) throw MCPException.InvalidParams("item_limit must be 0–16.");
            var target = RuntimeMember.Target(targetId, component);
            var type = target.GetType();
            var id = ObjectIdUtilities.GetId(target);
            if (fields == null || fields.Length == 0)
                return new { id, component = type.FullName, fields = RuntimeMember.Names(type).Distinct().OrderBy(n => n).ToArray() };
            var values = RuntimeMember.Select(type, fields, 12).ToDictionary(m => m.Name,
                m => RuntimeMember.Summary(m.Read(target), itemLimit));
            return new { id, component = type.FullName, values };
        }

        [MCPTool("query_scene", "Select loaded scene components. All where conditions must match. Returns component and " +
            "GameObject IDs for inspect_runtime and watch_variables.", Category = "Diagnostics", ReadOnlyHint = true)]
        public static object Query(
            [MCPParam("component", "Component type, e.g. Rigidbody or Transform.", true)] string component,
            [MCPParam("fields", "Up to 8 columns. Collection columns show counts.")] string[] fields = null,
            [MCPParam("where", "Up to 8 filters: mass < 0.01, isKinematic == false, name ~= Wire. Operators == != < <= > >= ~= (contains).")] string[] where = null,
            [MCPParam("include_inactive", "Include inactive objects.")] bool includeInactive = false,
            [MCPParam("offset", "Number of matching rows to skip.")] int offset = 0,
            [MCPParam("limit", "Page size, 1–50.")] int limit = 20)
        {
            if (offset < 0 || limit < 1 || limit > 50 || where?.Length > 8)
                throw MCPException.InvalidParams("Invalid page or filter count.");
            var type = RuntimeMember.Resolve(component);
            var columns = RuntimeMember.Select(type, fields ?? new[] { "name" }, 8);
            var filters = (where ?? Array.Empty<string>()).Select(s => Filter(type, s)).ToArray();
            var rows = new List<object>();
            int skipped = 0;
            int? next = null;
#if UNITY_6000_0_OR_NEWER
            var objects = UnityEngine.Object.FindObjectsByType(type, includeInactive ?
                FindObjectsInactive.Include : FindObjectsInactive.Exclude, FindObjectsSortMode.InstanceID);
#else
            var objects = UnityEngine.Object.FindObjectsOfType(type, includeInactive);
#endif
            foreach (Component target in objects)
            {
                if (!target || !target.gameObject.scene.isLoaded || !Matches(target, filters)) continue;
                if (skipped < offset) { skipped++; continue; }
                if (rows.Count == limit) { next = offset + rows.Count; break; }
                rows.Add(new
                {
                    id = ObjectIdUtilities.GetId(target),
                    gameobject_id = ObjectIdUtilities.GetId(target.gameObject),
                    scene = target.gameObject.scene.name,
                    values = columns.ToDictionary(c => c.Name, c => RuntimeMember.Summary(c.Read(target), 0))
                });
            }
            return new { rows, next_offset = next };
        }

        private static bool Matches(Component target, Func<Component, bool>[] filters)
        {
            foreach (var filter in filters)
                if (!filter(target)) return false;
            return true;
        }

        private static Func<Component, bool> Filter(Type type, string condition)
        {
            if (string.IsNullOrWhiteSpace(condition) || condition.Length > 256)
                throw MCPException.InvalidParams("Invalid filter length.");
            var match = Regex.Match(condition, @"^\s*([\w.]+)\s*(==|!=|<=|>=|~=|<|>)\s*(.+)$");
            if (!match.Success) throw MCPException.InvalidParams($"Invalid condition: {condition}");
            var member = RuntimeMember.Select(type, new[] { match.Groups[1].Value }, 1)[0];
            string op = match.Groups[2].Value;
            string literal = match.Groups[3].Value.Trim();
            if (literal.Length == 0) throw MCPException.InvalidParams("Missing filter value.");
            if (op == "~=" && member.ValueType == typeof(string))
                return c => member.Read(c) is string s && s.IndexOf(literal, StringComparison.OrdinalIgnoreCase) >= 0;
            if (op == "~=") throw MCPException.InvalidParams("Contains requires a string field.");
            if (RuntimeMember.IsNumber(member.ValueType))
            {
                if (!double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
                    double.IsNaN(number) || double.IsInfinity(number))
                    throw MCPException.InvalidParams("Expected a finite number.");
                var sample = member.Sampler();
                return c => op switch
                {
                    "<" => sample(c) < number, "<=" => sample(c) <= number,
                    ">" => sample(c) > number, ">=" => sample(c) >= number,
                    "==" => sample(c) == number, _ => sample(c) != number
                };
            }
            if (op != "==" && op != "!=") throw MCPException.InvalidParams("Ordering requires a number.");
            bool equals = op == "==";
            if (literal == "null" && !member.ValueType.IsValueType)
                return c => IsNull(member.Read(c)) == equals;
            if (member.ValueType == typeof(string))
                return c => ((string)member.Read(c) == literal) == equals;
            if (member.ValueType == typeof(bool) && bool.TryParse(literal, out bool expected))
            {
                var sample = member.Sampler();
                return c => (sample(c) == 1d) == (expected == equals);
            }
            if (member.ValueType.IsEnum && Enum.IsDefined(member.ValueType, literal))
                return c => (member.Read(c).ToString() == literal) == equals;
            throw MCPException.InvalidParams($"Unsupported comparison for '{member.Name}'.");
        }

        private static bool IsNull(object value) => value == null || value is UnityEngine.Object obj && !obj;
    }
}
