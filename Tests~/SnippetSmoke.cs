// Copy into an isolated project's embedded UnityMCP Editor folder.
// Run Unity -batchmode -nographics -projectPath ... -executeMethod SnippetSmoke.Check (without -quit).
using System;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Tools;
using UnityMCP.Editor.Utilities;

public static class SnippetSmoke
{
    public static async void Check()
    {
        try
        {
            if (ToolRegistry.GetDefinition("csharp-exec") == null) throw new Exception("Missing tool");
            try
            {
                CSharpExec.Execute("return 1;");
                throw new Exception("Executed without review");
            }
            catch (MCPException) { }

            using var timeout = new CancellationTokenSource(30000);
            var obj = new GameObject("SnippetTest");
            var result = await SnippetCompiler.Run("await Task.Yield(); return target.name;", false,
                ObjectIdUtilities.GetId(obj), timeout.Token, () => true);
            var summary = CSharpExec.FormatResult(new { item = obj });
            if (!summary.Contains("\"name\":\"SnippetTest\"") || summary.Length > 120)
                throw new Exception("Nested Unity object not summarized");
            UnityEngine.Object.DestroyImmediate(obj);
            if (!Equals(result, "SnippetTest")) throw new Exception("Object or continuation mismatch");
            if (!Equals(await SnippetCompiler.Run("6 * 7", true, 0, timeout.Token, () => true), 42))
                throw new Exception("Expression mismatch");
            try
            {
                await SnippetCompiler.Run("42", true, 0, timeout.Token, () => false);
                throw new Exception("Ran after approval was withdrawn");
            }
            catch (InvalidOperationException e) when (e.Message.Contains("review session ended")) { }
            try
            {
                await SnippetCompiler.Run("int bad = ;", false, 0, timeout.Token, () => true);
                throw new Exception("Invalid code succeeded");
            }
            catch (InvalidOperationException e) when (e.Message.Contains("snippet.cs(1,")) { }
            using var cancel = new CancellationTokenSource(3000);
            try
            {
                await SnippetCompiler.Run("await Task.Delay(6000, token);", false, 0, cancel.Token, () => true);
                throw new Exception("Deadline ignored");
            }
            catch (OperationCanceledException) { }
            Debug.Log("SNIPPET TEST PASSED");
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }
}
