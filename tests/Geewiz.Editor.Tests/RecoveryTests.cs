using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Services;

namespace Geewiz.Editor.Tests;

/// <summary>Copies of unsaved work, and getting them back after a session that didn't quit normally.</summary>
[Collection("Prefabs")] // CodeDocuments is shared
public sealed class RecoveryTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly string _root;

    public RecoveryTests()
    {
        _root = ProjectSession.Create("Recovery", _dir.Path, asArchive: false);
        CodeDocuments.SaveAndClear();
    }

    public void Dispose()
    {
        foreach (var d in CodeDocuments.All.ToList()) if (d.IsDirty) d.Revert();
        CodeDocuments.SaveAndClear();
        _dir.Dispose();
    }

    (EditorContext Editor, SceneService Scenes, Recovery Recovery) Session()
    {
        var editor = new EditorContext();
        editor.Project.Session = ProjectSession.Open(_root, Path.Combine(_dir.Path, "cache"));
        new ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Geewiz Standard Panels");
        editor.Scenes.LoadForProject();
        var scenes = (SceneService)editor.Scenes;
        var recovery = new Recovery(editor, scenes);
        recovery.Tick(); // notices the project
        return (editor, scenes, recovery);
    }

    /// <summary>The process dies: its lock on its folder goes with it, and nothing else happens.</summary>
    static void Crash(Recovery recovery)
    {
        var field = typeof(Recovery).GetField("_lock", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        (field.GetValue(recovery) as FileStream)?.Dispose();
        field.SetValue(recovery, null);
    }

    [Fact]
    public void AfterACrash_TheUnsavedSceneAndCode_AreOfferedBack()
    {
        var script = Path.Combine(_root, "Assets", "Scripts", "Mover.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        File.WriteAllText(script, "float speed = 1;\n");

        var (editor, scenes, recovery) = Session();
        editor.Scenes.CreateEntity("Unsaved Rock");
        var document = CodeDocuments.Get(script)!;
        document.SetCursor(new Text.TextPosition(0, 15));
        document.Type("0");
        recovery.Write();
        recovery.Flush();
        // ...and the power goes: no Finish, the documents are never saved. (A new process would also find the lock free.)
        Crash(recovery);
        document.Revert();
        CodeDocuments.SaveAndClear();

        var left = Recovery.LeftOver(_root);
        Assert.Equal(2, left.Count);
        var scene = Assert.Single(left, i => i.IsScene);
        Assert.Contains("Unsaved Rock", scene.Text);
        var code = Assert.Single(left, i => !i.IsScene);
        Assert.Equal("Assets/Scripts/Mover.cs", code.Path);
        Assert.Equal("float speed = 10;\n", code.Text);

        // The next session restores them: the scene opens unsaved, the code goes into its document as an undoable edit.
        var (next, nextScenes, nextRecovery) = Session();
        Assert.DoesNotContain(next.Scenes.Active.All(), e => e.Name == "Unsaved Rock");
        nextRecovery.Restore(scene);
        nextRecovery.Restore(code);
        Assert.Contains(next.Scenes.Active.All(), e => e.Name == "Unsaved Rock");
        Assert.True(nextScenes.HasUnsavedChanges);
        var restored = CodeDocuments.Get(script)!;
        Assert.Equal("float speed = 10;\n", restored.Text);
        Assert.True(restored.IsDirty);
        Assert.Equal("float speed = 1;\n", File.ReadAllText(script)); // nothing written over the file until you save
        restored.Undo();
        Assert.Equal("float speed = 1;\n", restored.Text);
        Assert.Empty(Recovery.LeftOver(_root));
        restored.Revert();
    }

    [Fact]
    public void QuittingNormally_LeavesNothingBehind()
    {
        var (editor, _, recovery) = Session();
        editor.Scenes.CreateEntity("Rock");
        recovery.Write();
        recovery.Flush();
        Assert.True(Directory.Exists(Recovery.FolderOf(_root)));
        editor.Scenes.Save();
        recovery.Finish();
        Assert.False(Directory.Exists(Recovery.FolderOf(_root)));
        Assert.Empty(Recovery.LeftOver(_root));
    }

    [Fact]
    public void ASessionStillRunning_IsNotOfferedToAnother()
    {
        var (editor, _, recovery) = Session();
        editor.Scenes.CreateEntity("Rock");
        recovery.Write();
        recovery.Flush();
        Assert.Empty(Recovery.LeftOver(_root)); // its folder is locked: it's someone's live work, not left over
        editor.Scenes.Save();
        recovery.Finish();
    }

    [Fact]
    public void CopiesThatMatchTheFile_AreNotOffered()
    {
        var (editor, scenes, recovery) = Session();
        editor.Scenes.Save();
        editor.Scenes.CreateEntity("Rock");
        recovery.Write();
        recovery.Flush();
        editor.Scenes.Save(); // saved, but the session died before it could tidy up
        Crash(recovery);
        Assert.Empty(Recovery.LeftOver(_root));
    }
}
