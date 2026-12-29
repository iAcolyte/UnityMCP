// Use a disposable project with this file in the embedded package's Editor directory,
// ReferenceProbe.cs in Assets, and the stage 2 RuntimeSmoke and RuntimeProbe tests installed.
// Run -batchmode -nographics -executeMethod DiagnosticsSmoke.Check without -quit.
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityMCP.Editor.Core;
using static UnityMCP.Editor.Utilities.ObjectIdUtilities;

public static class DiagnosticsSmoke
{
    private static JToken Call(string tool, object args)
    {
        var request = JObject.FromObject(new { jsonrpc = "2.0", id = Guid.NewGuid().ToString(),
            method = "tools/call", @params = new { name = tool, arguments = args } });
        var reply = JObject.Parse(MCPServer.Instance.HandleRequest(request.ToString()));
        if (reply["error"] != null || (bool)reply["result"]["isError"]) throw new Exception(reply.ToString());
        return JToken.Parse((string)reply["result"]["content"][0]["text"]);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void Check()
    {
        string folder = "Assets/Diag" + Guid.NewGuid().ToString("N");
        try
        {
            AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            var first = new GameObject("Body");
            var second = new GameObject("Other");
            var rb = first.AddComponent<Rigidbody>();
            rb.mass = 3;
            var box = first.AddComponent<BoxCollider>();
            var sphere = second.AddComponent<SphereCollider>();
            second.transform.position = Vector3.right * 0.6f;
            var joint = first.AddComponent<FixedJoint>();
            joint.connectedBody = second.AddComponent<Rigidbody>();
            joint.enableCollision = false;
            var report = Call("inspect_physics", new { target_id = GetId(first) });
            Require(report["components"].Count() == 3, "Missing body, collider or joint");
            var pair = new { target_id = GetId(box), other_id = GetId(sphere) };
            var contact = Call("inspect_physics", pair);
            Require((bool)contact["overlap"] && contact["notes"].Any(n => (string)n == "joint_disables_collision"), contact.ToString());
            second.transform.position = Vector3.right * 4;
            Require(!(bool)Call("inspect_physics", pair)["overlap"], "separated pair");
            Require(Call("inspect_physics", new { }).Count() == 32, "layer matrix");
            var refs = Call("find_references", new { target_id = GetId(joint.connectedBody) });
            Require(refs["matches"].Any(m => (long)m["owner_id"] == GetId(joint)), "joint reference");
            UnityEngine.Object.DestroyImmediate(joint);

            var probe = (MonoBehaviour)first.AddComponent(TypeCache.GetTypesDerivedFrom<MonoBehaviour>()
                .Single(t => t.Name == "ReferenceProbe"));
            var child = new GameObject("Nested");
            child.transform.SetParent(first.transform);
            using (var serialized = new SerializedObject(probe))
            {
                var nodes = serialized.FindProperty("nodes");
                nodes.arraySize = 1;
                nodes.GetArrayElementAtIndex(0).objectReferenceValue = child;
                serialized.FindProperty("link").objectReferenceValue = sphere;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            first.SetActive(false);
            refs = Call("find_references", new { target_id = GetId(child) });
            Require(refs["matches"].Any(m => (string)m["property"] == "nodes.Array.data[0]"), "inactive array link");
            UnityEngine.Object.DestroyImmediate(second);
            var missing = Call("find_references", new { missing = true });
            Require(missing["matches"].Any(m => (string)m["property"] == "link"), "dangling reference");
            first.SetActive(true);
            string a = folder + "/A.prefab", b = folder + "/B.prefab";
            var source = PrefabUtility.SaveAsPrefabAsset(first, a);
            rb.mass = 7;
            UnityEngine.Object.DestroyImmediate(box);
            first.AddComponent<CapsuleCollider>();
            PrefabUtility.SaveAsPrefabAsset(first, b);
            string script = AssetDatabase.GetAssetPath(MonoScript.FromMonoBehaviour(probe));
            var usages = Call("find_references", new { scope = "project", asset_path = script, folder });
            Require(usages["matches"].Count(m => (string)m["property"] == "m_Script") == 2, usages.ToString());
            var changes = Call("compare_prefabs", new { source_path = a, other_path = b })["differences"];
            Require(changes.Any(d => (string)d["kind"] == "added") && changes.Any(d => (string)d["kind"] == "removed")
                && changes.Any(d => (string)d["property"] == "m_Mass" && (int)d["to"] == 7), changes.ToString());
            Require(!changes.Any(d => (string)d["property"] == "nodes.Array.data[0]"), "false internal reference difference");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            var body = instance.GetComponent<Rigidbody>();
            body.mass = 9;
            PrefabUtility.RecordPrefabInstancePropertyModifications(body);
            instance.AddComponent<SphereCollider>();
            instance.transform.GetChild(0).name = "Renamed";
            PrefabUtility.RecordPrefabInstancePropertyModifications(instance.transform.GetChild(0).gameObject);
            changes = Call("compare_prefabs", new { instance_id = GetId(instance) })["differences"];
            Require(changes.Any(d => (string)d["property"] == "m_Mass" && (bool)d["prefab_override"]), changes.ToString());
            Require(changes.Any(d => (string)d["kind"] == "added" && (string)d["type"] == "UnityEngine.SphereCollider"),
                "added component");
            Require(changes.Any(d => (string)d["property"] == "m_Name" && (string)d["to"] == "Renamed"), "child rename");
            Require(!changes.Any(d => (string)d["property"] == "nodes.Array.data[0]"), "instance remapping");
            UnityEngine.Object.DestroyImmediate(instance);
            UnityEngine.Object.DestroyImmediate(first);
            Debug.Log("DIAGNOSTICS TEST PASSED");
        }
        catch (Exception ex)
        {
            Debug.LogError("DIAGNOSTICS FAIL " + ex);
            EditorApplication.Exit(1);
            return;
        }
        finally { AssetDatabase.DeleteAsset(folder); }
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene);
        RuntimeSmoke.Check();
    }
}
