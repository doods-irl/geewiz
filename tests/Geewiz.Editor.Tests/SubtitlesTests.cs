using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>What is said and heard, in writing: when each part shows, to whom, and from which side.</summary>
[Collection("Audio")] // the folder sounds are in is global
public class SubtitlesTests
{
    [Fact]
    public void Captions_AreReadWithTimes_FromSrt_OrShared()
    {
        Assert.Equal([(0f, 2.5f, "Wait."), (2.5f, 63f, "Listen\nto that."), (63f, 70f, "Gone.")], Subtitles.Parts("0.0 Wait.\n2.5 Listen\nto that.\n1:03 Gone.", 70));
        Assert.Equal([(1f, 3.5f, "One\ntwo"), (4f, 5f, "Three")], Subtitles.Parts("1\n00:00:01,000 --> 00:00:03,500\nOne\ntwo\n\n2\n00:00:04.000 --> 00:00:05.000 align:left\nThree\n", 9));
        Assert.Equal([(0f, 1f, "Abcd"), (1f, 4f, "Abcdefghijkl")], Subtitles.Parts("Abcd\n\nAbcdefghijkl", 4));
        Assert.Equal([(0f, 3f, "3 men are coming")], Subtitles.Parts("3 men are coming", 3));        // a number isn't a time
        Assert.Empty(Subtitles.Parts("", 3));
    }

    [Fact]
    public void WhatIsSaid_ShowsLongEnough_AndSoundsOnlyToThoseWhoAsk()
    {
        using var session = new GameSession(new Scene());
        void Run(float seconds) { for (var t = 0f; t < seconds - 1e-3f; t += 1 / 60f) session.Tick(1 / 60f); }
        string[] Shown() => [.. Subtitles.Wanted.Select(l => l.Text)];
        Subtitles.Say("Hello there", "Anna");
        Subtitles.Sound("Glass breaks", 5);
        Assert.Equal(["Hello there"], Shown());
        Subtitles.Sounds = true;
        Assert.Equal(["Hello there", "Glass breaks"], Shown());
        Subtitles.On = false;
        Assert.Equal(["Glass breaks"], Shown());
        Subtitles.On = true;
        Run(1.4f);
        Assert.Equal(2, Shown().Length);
        Run(.3f);
        Assert.Equal(["Glass breaks"], Shown());
        Subtitles.Sounds = false;
    }

    [Fact]
    public void ASource_ShowsItsParts_InTime_WhereItIsHeard()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "Assets"));
        var before = AudioClips.ProjectRoot;
        AudioClips.ProjectRoot = dir.Path;
        try
        {
            using (var file = new BinaryWriter(File.Create(Path.Combine(dir.Path, "Assets", "Talk.wav"))))
            {
                const int rate = 8000, count = rate * 4;
                file.Write("RIFF"u8); file.Write(36 + count * 2); file.Write("WAVEfmt "u8); file.Write(16); file.Write((short)1); file.Write((short)1);
                file.Write(rate); file.Write(rate * 2); file.Write((short)2); file.Write((short)16); file.Write("data"u8); file.Write(count * 2); file.Write(new byte[count * 2]);
            }
            var scene = new Scene();
            scene.Create("Camera").Add(new Camera());
            AudioSource Talker(string name, Vector3 at)
            {
                var entity = scene.Create(name);
                entity.Transform.Position = at;
                return (AudioSource)entity.Add(new AudioSource { Clip = "Assets/Talk.wav", Speaker = name, Caption = "0.0 First\n2.0 Second", MaxDistance = 20 });
            }
            Talker("Near", new(-9, 0, -1));
            Talker("Far", new(0, 0, -90));
            using var session = new GameSession(SceneFile.Deserialize(SceneFile.Serialize(scene)));
            void Run(float seconds) { for (var t = 0f; t < seconds - 1e-3f; t += 1 / 60f) session.Tick(1 / 60f); }
            Run(1);
            var line = Assert.Single(Subtitles.Lines);
            Assert.Equal(("First", "Near", false), (line.Text, line.Speaker, line.IsSound));
            Assert.Equal(-1, UISubtitles.Side(line.From, Camera.MainIn(session.Scene)));
            var source = session.Scene.All().Single(e => e.Name == "Near").Get<AudioSource>()!;
            source.Time = 2.1f;                 // (with no sound output a sound keeps real time, and this test doesn't)
            Run(.5f);
            Assert.Equal("Second", Assert.Single(Subtitles.Lines).Text);
            source.Stop();
            Run(3);
            Assert.Empty(Subtitles.Lines);
        }
        finally { AudioClips.ProjectRoot = before; }
    }

    [Fact]
    public void TheArrow_PointsToWhatIsOutOfView()
    {
        var scene = new Scene();
        var camera = (Camera)scene.Create("Camera").Add(new Camera());
        int At(float x, float z) { var e = scene.Create("Sound"); e.Transform.Position = new(x, 0, z); return UISubtitles.Side(e, camera); }
        Assert.Equal((0, 0, -1, 1, 1), (At(0, -10), At(4, -10), At(-10, -2), At(10, 2), At(1, 10)));
        Assert.Equal(0, UISubtitles.Side(null, camera));
        Assert.Equal(UISubtitles.VoiceOf("Anna"), UISubtitles.VoiceOf("anna"));
    }
}
