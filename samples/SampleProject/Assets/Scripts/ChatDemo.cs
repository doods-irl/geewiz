using System.Linq;
using Geewiz;

/// <summary>The UI Demo's chat: what's typed goes to the bottom of the list, and the rest move up.</summary>
public class ChatDemo : Script
{
    // The text box calls this on Enter (its "On Enter Call"), and hands itself over.
    public void Send(UITextBox box)
    {
        if (box.Text.Trim().Length == 0) return;
        if (Find("Rows")?.Get<UILayoutGroup>() is not { } list) return;
        var rows = list.Entity.Children.Select(e => e.Get<UIText>()).ToList();
        for (var i = 0; i + 1 < rows.Count; i++) rows[i].Text = rows[i + 1].Text;
        rows[^1].Text = $"<color=#7fd1ff>You:</color> <noparse>{box.Text}</noparse>";
        list.ScrollOffset = list.MaxScroll;
        box.Text = "";
    }
}
