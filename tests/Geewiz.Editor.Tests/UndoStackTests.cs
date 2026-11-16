namespace Geewiz.Editor.Tests;

public class UndoStackTests
{
    sealed class Box { public int Value; }

    static IUndoableAction Set(Box box, int to)
    {
        var from = box.Value;
        return new UndoableAction($"Set {to}", () => box.Value = to, () => box.Value = from);
    }

    [Fact]
    public void Execute_Undo_Redo_RoundTrips()
    {
        var box = new Box();
        var stack = new UndoStack();

        stack.Execute(Set(box, 1));
        stack.Execute(Set(box, 2));
        Assert.Equal(2, box.Value);

        Assert.True(stack.Undo());
        Assert.Equal(1, box.Value);
        Assert.Equal("Set 2", stack.NextRedoName);

        Assert.True(stack.Undo());
        Assert.Equal(0, box.Value);
        Assert.False(stack.Undo());

        Assert.True(stack.Redo());
        Assert.True(stack.Redo());
        Assert.Equal(2, box.Value);
        Assert.False(stack.Redo());
    }

    [Fact]
    public void NewAction_ClearsRedo()
    {
        var box = new Box();
        var stack = new UndoStack();
        stack.Execute(Set(box, 1));
        stack.Undo();
        stack.Execute(Set(box, 5));

        Assert.False(stack.CanRedo);
        Assert.Single(stack.UndoEntries);
    }

    [Fact]
    public void Limit_DropsOldestEntries()
    {
        var box = new Box();
        var stack = new UndoStack { Limit = 3 };
        for (var i = 1; i <= 5; i++) stack.Execute(Set(box, i));

        Assert.Equal(3, stack.UndoEntries.Count);
        Assert.Equal("Set 3", stack.UndoEntries[0].Name);
        while (stack.Undo()) { }
        Assert.Equal(2, box.Value);
    }

    [Fact]
    public void Record_DoesNotReapplyTheChange()
    {
        var applied = 0;
        var stack = new UndoStack();
        stack.Record(new UndoableAction("x", () => applied++, () => applied--));
        Assert.Equal(0, applied);

        stack.Undo();
        Assert.Equal(-1, applied);
    }

    sealed class Add(Box box, int amount) : IUndoableAction
    {
        int _amount = amount;
        public string Name => $"Add {_amount}";
        public void Do() => box.Value += _amount;
        public void Undo() => box.Value -= _amount;
        public bool TryMerge(IUndoableAction next)
        {
            if (next is not Add add) return false;
            _amount += add._amount;
            return true;
        }
    }

    [Fact]
    public void ConsecutiveMergeableActions_BecomeOneEntry()
    {
        var box = new Box();
        var stack = new UndoStack();
        stack.Execute(new Add(box, 1));
        stack.Execute(new Add(box, 2));
        stack.Execute(new Add(box, 3));

        Assert.Single(stack.UndoEntries);
        Assert.Equal("Add 6", stack.NextUndoName);
        stack.Undo();
        Assert.Equal(0, box.Value);
    }

    [Fact]
    public void Merging_StopsAfterUndoAndBreakMerge()
    {
        var box = new Box();
        var stack = new UndoStack();
        stack.Execute(new Add(box, 1));
        stack.Execute(new Add(box, 1));
        stack.BreakMerge();
        stack.Execute(new Add(box, 1));
        Assert.Equal(2, stack.UndoEntries.Count);

        stack.Undo();
        stack.Execute(new Add(box, 10));
        Assert.Equal(2, stack.UndoEntries.Count);
        Assert.Equal(12, box.Value);
    }

    [Fact]
    public void Group_IsOneEntry_UndoneInReverseOrder()
    {
        var log = new List<string>();
        var stack = new UndoStack();

        using (stack.BeginGroup("Both"))
        {
            stack.Execute(new UndoableAction("a", () => log.Add("do a"), () => log.Add("undo a")));
            using (stack.BeginGroup("inner"))
                stack.Execute(new UndoableAction("b", () => log.Add("do b"), () => log.Add("undo b")));
            Assert.False(stack.CanUndo); // can't undo half a group
        }

        Assert.Single(stack.UndoEntries);
        Assert.Equal("Both", stack.NextUndoName);

        log.Clear();
        stack.Undo();
        Assert.Equal(["undo b", "undo a"], log);
        stack.Redo();
        Assert.Equal(["undo b", "undo a", "do a", "do b"], log);
    }

    [Fact]
    public void EmptyGroup_RecordsNothing()
    {
        var stack = new UndoStack();
        using (stack.BeginGroup("nothing")) { }
        Assert.Empty(stack.UndoEntries);
    }

    [Fact]
    public void Dirty_TracksTheSavePoint()
    {
        var box = new Box();
        var stack = new UndoStack();
        Assert.False(stack.IsDirty);

        stack.Execute(Set(box, 1));
        Assert.True(stack.IsDirty);

        stack.MarkClean();
        Assert.False(stack.IsDirty);

        stack.Execute(Set(box, 2));
        Assert.True(stack.IsDirty);
        stack.Undo();
        Assert.False(stack.IsDirty); // back at the save point

        stack.Undo();
        Assert.True(stack.IsDirty);
        stack.Redo();
        Assert.False(stack.IsDirty);
    }

    [Fact]
    public void Dirty_SavePointLostWhenItsRedoBranchIsDiscarded()
    {
        var box = new Box();
        var stack = new UndoStack();
        stack.Execute(Set(box, 1));
        stack.MarkClean();
        stack.Undo();
        stack.Execute(Set(box, 9)); // discards the branch containing the save point

        Assert.True(stack.IsDirty);
        stack.Undo();
        Assert.True(stack.IsDirty); // the saved state can never be reached again
    }

    [Fact]
    public void Dirty_SavePointLostWhenTrimmedAway()
    {
        var box = new Box();
        var stack = new UndoStack { Limit = 2 };
        stack.Execute(Set(box, 1));
        stack.MarkClean();
        stack.Execute(Set(box, 2));
        stack.Execute(Set(box, 3)); // trims "Set 1"; the saved state is now "before Set 2", still reachable
        stack.Undo();
        Assert.True(stack.IsDirty);
        stack.Undo();
        Assert.Equal(1, box.Value);
        Assert.False(stack.IsDirty);

        stack.Redo();
        stack.Redo();
        stack.Execute(Set(box, 4)); // trims "Set 2": the saved state can no longer be reached
        while (stack.Undo()) { }
        Assert.Equal(2, box.Value);
        Assert.True(stack.IsDirty);
    }

    [Fact]
    public void FailingUndo_LeavesHistoryIntact()
    {
        var stack = new UndoStack();
        stack.Record(new UndoableAction("boom", () => { }, () => throw new InvalidOperationException()));

        Assert.Throws<InvalidOperationException>(() => stack.Undo());
        Assert.Single(stack.UndoEntries);
        Assert.Empty(stack.RedoEntries);
    }

    [Fact]
    public void Changed_FiresOnEveryMutation()
    {
        var box = new Box();
        var stack = new UndoStack();
        var count = 0;
        stack.Changed += () => count++;

        stack.Execute(Set(box, 1));
        stack.Undo();
        stack.Redo();
        stack.Clear();
        Assert.Equal(4, count);
    }
}
