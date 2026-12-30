using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>How an object's row looks in the Hierarchy: a colour ("Red", or "#E05A4F"), and whether it is a heading. Only for the editor; games never look at it.</summary>
public sealed record RowLook(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Color = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Heading = false);
