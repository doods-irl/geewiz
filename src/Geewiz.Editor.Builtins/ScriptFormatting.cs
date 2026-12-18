using Geewiz.Core;
using Geewiz.Editor.Text;

namespace Geewiz.Editor.Builtins;

public static class ScriptFormatting
{
    public const string Preference = "geewiz.code.formatOnSave";
    public static Func<string,string>? Formatter { get; set; }

    internal static void BeforeSave(CodeDocument document)
    {
        if (document.Language != CodeLanguage.CSharp || !document.IsDirty || !CodeDocuments.FormatOnSave || Formatter is not { } format) return;
        try
        {
            var before = document.Text;
            var after = format(before);
            if (before == after) return;
            if (!before.Where(c=>!char.IsWhiteSpace(c)).SequenceEqual(after.Where(c=>!char.IsWhiteSpace(c))))
                throw new InvalidDataException("Formatter changed tokens.");
            var position = document.Cursor;
            document.SelectAll();
            document.Paste(after);
            document.SetCursor(position);
        }
        catch (Exception e) { Log.Warning($"Saving without formatting. {e.Message}"); }
    }
}
