using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>UI Demo</b> scene from code: a form with text boxes and dropdowns, a chat list that scrolls, and what text can look like. Runs only with GEEWIZ_BUILD_UIDEMO set to the project folder to write into.</summary>
public class UIDemoSceneBuilder
{
    const string Chat = """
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
        """;

    [Fact]
    public void BuildTheUIDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_UIDEMO") is not { Length: > 0 } project) return;
        var scene = Scene.CreateDefault("UI Demo");
        scene.Environment.Sky = SkyMode.Physical;
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 18.2f;
        Entity Put(string name, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            scene.Attach(entity, parent);
            return entity;
        }
        T At<T>(T element, float x, float y, float w, float h) where T : UIElement
        {
            (element.Anchor, element.Offset, element.Size) = (UIAnchor.TopLeft, new Vector2(x, y), new Vector2(w, h));
            return element;
        }
        var white = Vector4.One;
        UIText Label(string text, float size, float x, float y, float w, float h) =>
            At(new UIText { Text = text, FontSize = size, Align = TextAlign.Left, Wrap = false }, x, y, w, h);

        var canvas = Put("Canvas", null, new Canvas());
        var menu = Put("Menu", canvas, At(new UIPanel { Color = default }, 0, 0, 1920, 1080), new UIMenu { Id = "Main", StartVisible = true });
        Put("Title", menu, At(new UIText
        {
            Text = "New Adventure", FontSize = 130, Align = TextAlign.Left, Wrap = false, OutlineWidth = 5, OutlineColor = new(0.1f, 0.05f, 0.15f, 1), Color = new(1, 0.86f, 0.5f, 1),
            ShadowColor = new(0, 0, 0, 0.6f), ShadowOffset = new(4, 10), ShadowSoftness = 12,
        }, 90, 50, 1100, 170));

        var form = Put("Form", menu, At(new UIPanel { Color = new(0.05f, 0.06f, 0.09f, 0.88f), CornerRadius = 18 }, 90, 250, 800, 740));
        void Row(int i, string label, UIElement element)
        {
            var y = 30 + i * 84;
            Put($"{label} Label", form, Label(label, 28, 36, y, 230, 60));
            Put(label, form, At(element, 270, y, 494, 60));
        }
        Row(0, "Name", new UITextBox { Placeholder = "What are you called?", Kind = TextBoxKind.Name, MaxLength = 20 });
        Row(1, "Seed", new UITextBox { Placeholder = "Any number", Kind = TextBoxKind.WholeNumber, MaxLength = 9 });
        Row(2, "Password", new UITextBox { Placeholder = "For friends to join", Kind = TextBoxKind.Password });
        Row(3, "Difficulty", new UIDropdown { Options = ["Relaxed", "Normal", "Hard", "Merciless"], Selected = 1 });
        Row(4, "Starting Place", new UIDropdown { Options = ["Riverbank", "Marsh", "Old Forest", "Limestone Hills", "Coast", "High Desert", "Canyon", "Harbour", "Wasteland", "Snow Line"], Selected = 0 });
        Put("Notes Label", form, Label("Notes", 28, 36, 450, 230, 60));
        Put("Notes", form, At(new UITextBox { Placeholder = "As many lines as you like", MultiLine = true, FontSize = 26 }, 270, 450, 494, 160));
        Put("Start", form, At(new UIButton { Text = "Start", FontSize = 34 }, 270, 640, 494, 70));

        var chat = Put("Chat", menu, At(new UIPanel { Color = new(0.05f, 0.06f, 0.09f, 0.88f), CornerRadius = 18 }, 940, 250, 890, 380), new ChatScriptPlaceholder());
        var rows = Put("Rows", chat, At(new UILayoutGroup { Scrollable = true, DragToScroll = true, Spacing = 2, Padding = 10 }, 14, 14, 862, 270));
        string[] said = ["<color=#ffb86b>Ada:</color> Is anyone near the river?", "<color=#9be39b>Bo:</color> Two minutes away.", "<color=#ffb86b>Ada:</color> <i>Bring rope.</i>", "<color=#9be39b>Bo:</color> How much rope?",
            "<color=#ffb86b>Ada:</color> <b>All</b> of the rope.", "<color=#d6a3ff>Cleo:</color> The bridge is out again", "<color=#9be39b>Bo:</color> <wave>On my way</wave>", "<color=#d6a3ff>Cleo:</color> Watch the marsh, it's deeper than it looks", "<color=#ffb86b>Ada:</color> Noted.", "<color=#9be39b>Bo:</color> I have found the marsh."];
        for (var i = 0; i < said.Length; i++) Put($"Line {i + 1}", rows, new UIText { Text = said[i], FontSize = 26, Align = TextAlign.Left, Size = new(800, 40), Wrap = false });
        Put("Say", chat, At(new UITextBox { Placeholder = "Say something and press Enter", Method = "Send", StayAfterSubmit = true, FontSize = 26 }, 14, 302, 862, 62));

        var looks = Put("Looks", menu, At(new UIPanel { Color = new(0.05f, 0.06f, 0.09f, 0.88f), CornerRadius = 18 }, 940, 656, 890, 334));
        Put("Sizes", looks, Label("<size=13>Thirteen</size>  <size=16>Sixteen</size>  <size=20>Twenty</size>  <size=28>Twenty-eight</size>  <size=44>Forty-four</size>", 20, 30, 14, 840, 60));
        Put("Small", looks, new UIText { Anchor = UIAnchor.TopLeft, Offset = new(30, 74), Size = new(830, 60), FontSize = 18, Align = TextAlign.Left, VerticalAlign = VerticalAlign.Top, Font = Fonts.Regular,
            Text = "Small print stays sharp, because each letter is drawn at exactly the size you see it. AVATAR, Type, Wave and Yes sit evenly, too." });
        Put("Glow", looks, Label("Glow", 60, 30, 140, 230, 80));
        var glow = looks.Children[^1].Get<UIText>()!;
        (glow.ShadowColor, glow.ShadowOffset, glow.ShadowSoftness, glow.Color) = (new(0.2f, 0.75f, 1, 1), default, 16, new(0.85f, 0.97f, 1, 1));
        Put("Outline", looks, Label("Outline", 60, 260, 140, 280, 80));
        var outline = looks.Children[^1].Get<UIText>()!;
        (outline.OutlineWidth, outline.OutlineColor, outline.Color) = (4, new(0.85f, 0.2f, 0.25f, 1), white);
        Put("Spaced", looks, Label("SPACED", 44, 560, 140, 320, 80));
        looks.Children[^1].Get<UIText>()!.LetterSpacing = 12;
        Put("Languages", looks, Label("Zażółć gęślą jaźń · Příliš žluťoučký · İstanbul · Smørrebrød · ¿Qué?", 26, 30, 226, 830, 40));
        var fit = At(new UIText { Text = "A label that is much too long for its box draws itself smaller until it fits inside", FontSize = 34, ShrinkToFit = true, Wrap = false, Align = TextAlign.Left }, 30, 272, 830, 44);
        Put("Shrinks", looks, fit);

        var text = SceneFile.Serialize(scene);
        // (The script is only known to the project, so its component is written by name.)
        text = text.Replace("\"ChatScriptPlaceholder\"", "\"ChatDemo\"");
        Directory.CreateDirectory(Path.Combine(project, "Assets", "Scripts"));
        Directory.CreateDirectory(Path.Combine(project, "Assets", "Scenes"));
        File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "ChatDemo.cs"), Chat + "\n");
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "UI Demo.scene"), text);
        foreach (var made in new[] { "Scripts/ChatDemo.cs", "Scenes/UI Demo.scene" })
            Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
    }
}

public sealed class ChatScriptPlaceholder : Script;
