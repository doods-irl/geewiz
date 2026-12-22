using System.Net.Http;
using System.Security.Cryptography;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Scanned ground materials for Living Land, fetched when asked for and kept for every project on this computer. All are Poly Haven's (https://polyhaven.com), given to the public domain
/// under CC0, and taken from a public mirror of them on GitHub (https://github.com/zuujis-cc0). Each file is checked against its SHA-256 below, so a file that is not the one expected is
/// never used.
/// </summary>
public static class MaterialLibrary
{
    /// <summary>The four pictures of a material: colour, OpenGL normals, shade and roughness (ARM), and height.</summary>
    public static readonly string[] Maps = ["diff", "nor_gl", "arm", "disp"];

    /// <summary>A material: its name at Poly Haven, the mirror's repository it is in, and the size and checksum of each of its <see cref="Maps"/>.</summary>
    public sealed record Entry(string Id, string Repository, (long Bytes, string Sha256)[] Files)
    {
        public long Bytes => Files.Sum(f => f.Bytes);
    }

    /// <summary>Where they are kept.</summary>
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Geewiz", "Materials");

    public static IReadOnlyList<Entry> Entries { get; } =
    [
        .. Catalogue.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line =>
        {
            var c = line.Split('|');
            return new Entry(c[0], c[1], [.. c.Skip(2).Select(f => (long.Parse(f.Split(':')[0]), f.Split(':')[1]))]);
        }),
    ];

    static string Name(string id, string map) => $"{id}_{map}_1k.jpg";

    /// <summary>One of a material's pictures on this computer, or null.</summary>
    public static string? File(string id, string map) => Path.Combine(Folder, id, Name(id, map)) is var file && System.IO.File.Exists(file) ? file : null;

    /// <summary>Whether all of a material is here. (Files are only put in place once checked, so being there is enough.)</summary>
    public static bool Has(string id) => Maps.All(m => File(id, m) is not null);

    /// <summary>What is not here yet.</summary>
    public static List<Entry> Missing() => [.. Entries.Where(e => !Has(e.Id))];

    /// <summary>Fetches everything that is missing, a few files at a time. Returns how many materials came. Reports 0 to 1.</summary>
    public static async Task<int> Download(Action<float>? progress, CancellationToken cancel, HttpMessageHandler? handler = null)
    {
        using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Geewiz-LivingLand/1.0");
        http.Timeout = TimeSpan.FromMinutes(5);
        var missing = Missing();
        long total = Math.Max(1, missing.Sum(e => e.Bytes)), done = 0;
        using var turns = new SemaphoreSlim(4);
        await Task.WhenAll(missing.SelectMany(e => Maps.Select((map, k) => (Entry: e, Map: map, Expected: e.Files[k]))).Select(async f =>
        {
            await turns.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                if (File(f.Entry.Id, f.Map) is null)
                {
                    var name = Name(f.Entry.Id, f.Map);
                    var bytes = await http.GetByteArrayAsync($"https://raw.githubusercontent.com/zuujis-cc0/{f.Entry.Repository}/main/{f.Entry.Id}/1k/{name}", cancel).ConfigureAwait(false);
                    if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(f.Expected.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"{name} is not the file expected, so it was not kept.");
                    var folder = Directory.CreateDirectory(Path.Combine(Folder, f.Entry.Id)).FullName;
                    var part = Path.Combine(folder, name + "." + Guid.NewGuid().ToString("N"));
                    await System.IO.File.WriteAllBytesAsync(part, bytes, cancel).ConfigureAwait(false);
                    System.IO.File.Move(part, Path.Combine(folder, name), overwrite: true);
                }
                progress?.Invoke(Interlocked.Add(ref done, f.Expected.Bytes) / (float)total);
            }
            finally { turns.Release(); }
        })).ConfigureAwait(false);
        return missing.Count;
    }

    // name | repository | size:sha256 of colour, normals, ARM and height at 1K
    const string Catalogue = """
        sand_01|polyhaven-textures-ground-and-terrain-5|485088:a73b90eaa6d675ef57e7d48a8cf23e1f412e353ab2e29cf73930b8ecd4e76875|877821:73984aecdc35b1ffbc322d64b7f8d8165b06970d11f37dd47010609fcb532704|131275:7a331aae0c26cfdba9096fc4fd0b8601d556b3e3ab92ddf4832a1c6a24a7292c|171703:0829894a0e6c5b5c1208b1e50b1ad1d72ee5729412c1069c681b798ef80b2161
        coast_sand_01|polyhaven-textures-ground-and-terrain|960614:58af2e40100f7f405703a86d593af64379f822c4786850def23ecfc921450d54|1146826:fe4d045aec99e71e80f682fcf0ad958d2dff1fe614b73178b304d1bac047b54a|662421:eeb552fb26de45ae5c52d3db6f96f8f0414fdbfa335c1d27ef5f59b6ef01a5c8|325269:e7f08f61db1de5b3efa8b8856544f69e66a69cdfa94c535d3e5759d23effec71
        brown_mud|polyhaven-textures-ground-and-terrain|501955:df3f135c899f10a3b018738343b222cbc67d13e7c76c5d8da834a3d34c984417|1011780:ac517ca39eb507ae0f27e2b3db431c60888f9b5c3c52bec49d2c0775da0920cb|224431:40a5ac438f23ea454ff45f3f62f0fe4ac5b89c42fd070d10e7d41c51252caf88|226558:3f39beb6caf6e5547902d01703e57f1da207bb2f3f7b423efc0cae755fcf5b4d
        river_small_rocks|polyhaven-textures-ground-and-terrain-4|1028735:adbcaae1f1445d5b49797c71ea2c3f43ccaf7b109f933a427f0d0993d1dbbc51|1365737:983f99bd61cdcdeb3d2ebe0cbba851fd58f249d38f9e76a25084a558ee56e8e6|932251:af3438a86857c15bf9efcc6abbbef0648d586312271540c34dc86b64901c8f66|267156:6752a6beff2d59fdeb9a62aeb443f01d1c7549e8f3a7196980695b183402713c
        forest_leaves_03|polyhaven-textures-ground-and-terrain-2|1000751:9e6604b5958dfa46a6353a8358774e0d35dc0b8dd4c926570eef3134d7d9d92c|1404719:b3055048b1f1ef26cd2b42ce7abea1e17f875e8fd31e449fe132546ab102f9d9|1044455:6e712345b46d7642f11f83dfd71b61dd810dc217300e0e5ef1d3862aff38856a|405956:cfbb21d02723aa1aaf4e4e0b488108e804e2d16986701d1b7f9dd474e7929a82
        snow_02|polyhaven-textures-ground-and-terrain-5|325497:523a4e69c90b96d787dd69b897f29a2b3761a017024405c60aa630d1e8e9009a|1081858:9495ec680616b8340e2cbecbd151bff84c690cfad4209e90cc98d2d0ba81f810|88100:1bf5380767702c1ea758f60585c1db1d655d99a2468d359b55d654e6272cc633|143888:aa3e8bcb3158bd27ce69c60aa6ba73370c3f15009788d4b95371e53b4d8e6214
        leaves_forest_ground|polyhaven-textures-ground-and-terrain-3|1135712:e4aa2be8f80192378bc8aca363fc01b1f01639ebea5a87a3973c549861a01b7a|1380468:78b24836c2a1ddcfbd81a493de89ee0722319187b39016022a21e63d710c9284|976450:353c4b6cf159a0acd89ecc3ebf69fccc9f4876e1f0ddb07f7c38265304b0c270|544067:305aded33a25e27b9c27e79cc8a25fe8447e9c6e604e07550698b4b29c8083f0
        forest_leaves_04|polyhaven-textures-ground-and-terrain-2|423500:a898e6ef0668a40faaf1bcbc6b024f6ef437ec424a10fa47aa6d35d013c9dade|581919:6b7c4086fc28b7b1f11f4d04aedcc27772ce3bb894cfc00835b4637092c1bb0c|355419:e253ba0615d1da2376a18d8edf26dd02a0be92e5729efd3402be02f7f2ae53be|146105:2d434700f1c38bc3ec49eb5ec0b27aeed2e4a0b42c71c0390f0e55ecbfc5cc72
        mud_forest|polyhaven-textures-ground-and-terrain-4|952076:6b874ef298dd06671624032311e0dd1456251a92e396883852bf5ec75cd099eb|1480930:7ccce706a05d804ecf961c4c6be2ab5f496e717e05b13bd87fa086c9e082c3cf|829634:5c2e4a8ab7146f98350d11de3c6a3032741509a7ac8aaf5c34b8277fb23d568b|521145:ac2c11f92ec85a0206f60816659bcb385f8d7b33d0c032b9679f735f5de536c4
        rocky_terrain_02|polyhaven-textures-ground-and-terrain-4|843188:d570c10b1d5302f4fde9e0e94f4cbab0d5e112fc3fe2b3b91c38a98bd3ddaf4b|993692:f4f9d9671c660f4e509e96d5da3091887dfd557e1353e313fa2d1dc789499ffd|524868:1894a2b068c006b27087703b8b8ffb9ac67af469481897d395f54735d699a8a1|238902:86283342d3faa7a5b6e67438b5c3de5a8eaab3139ee133404bcb6124093dd2d2
        ganges_river_pebbles|polyhaven-textures-ground-and-terrain-2|868952:8a52d8712e8fc184eee1f8fd4598f051c9d82dfa00371b1b88e1d2c7518faa56|1212799:80ea9d0cf01402632e1161def4d4f4efc99df21c5382de90c8c16ee827ea7735|802567:37b8f017bac62b3e792d88747803d7772490ebc5b06feb2e8faa1545d81f15f8|411390:839c30aedb5c9c8898cc525f8c1ca9340f8beb3893475e8073b7875a4832fa9e
        rocks_ground_01|polyhaven-textures-ground-and-terrain-4|748640:294214908cbb1785125954ac5e631cb12ad05f2c2960458cf5fc485799841294|1394176:3e4b405b57d3515169e585e005a0b8d6155a169350e6190124669ca6ed334c51|237032:4cc15989f2110511ee06aea1386c4b0e56e65a03eab4782d2a1c677fae34c5fc|216345:21ab4d8412edb33bb594a86bc8819b67b05e8397165372df3023059e9beabf7c
        grass_path_2|polyhaven-textures-ground-and-terrain-2|716010:7f30b163739435c11f500f3818c7bb4922bab5f2734cc9ba6dd36817f0c9a8ab|831959:4f6e911619d4c79a6bc340a64eac1e5fcbae8e54ea2674ed1892f6a9a1dfb5fa|201977:0fd19818f13c18ef2c3621bc91a3aeda9262a964ffed0bb20611980fceb09fe3|186594:259e38a84e4f715c81eed5ed7d675001a8580e3a4dbe03499e6892269ba38ebb
        lichen_rock|polyhaven-textures-stone-2|1070311:780128a5757920a7e30c50042e8975e8333ef4ae5809b30bb5be6a2f9fec3ec5|1259569:a3510a296030a1e312ef589a872ae416f2d23203a7b7c0c9e3646e8109c6a61c|802718:10b16d185c2ff5f4ac3894f2d3aec2a959c0d34766f8e5445ff1d10d7170aae9|322057:4f92597a03fc305931e58bcb362744efc0e54cda0a45fad6f4eeab3483b4d814
        mossy_rock|polyhaven-textures-stone-2|1124438:4dbf37f1b0465c9c8914213163923be159716f5b97fb6946437b6c5e143ef540|995727:232cdd6a9fdfd01bb8bb1f8f604c53dbca79fa0d3d7995edf85c9945757aa8df|926941:1c1b8da603c93e863ccb68a8f4fcc6ff02774b83d9a6e9422c7d4aa77397b6a3|208904:593ed7b5d842d1306e8d6094ac9f509af7616bed69af5ad26a5d46c651230149
        withered_grass|polyhaven-textures-ground-and-terrain-5|1138384:8bebfb639ef74f651bc445526c46c845beee52a86d831848b82eb2bbbf2d98ee|1472149:5afc122862b4c91fa5fc4d4290e1b61d5abfdfa36a2ae05b754b5a8e32e9a110|1109845:94107e39002fd6de0c9993107b50e5a4379db15144a90009e3d4da2d11ab94d3|708467:a49673e103a735d0ffecae1cd63d2bb7aba76316bab6dc50b12051537271cbee
        cliff_side|polyhaven-textures-stone|859756:5c6858541108fc34e5726ecf4d8d942d6301155c489e7341619260f2909570c5|1007837:28583860810a7d6d8ffddeaaff463408fc580338fd5a92c67b058207e75375a3|551350:6ec77eadb99d00a0a0e68ae40b09e4cc4931941ada1114e5a4d9dd94e8a046dd|210785:ea5b276f7ecc84e0f8052229499d0db2af56907e26a66768509047fdff3507bd
        mud_cracked_dry_riverbed_002|polyhaven-textures-ground-and-terrain-3|740567:b180810587890ab310ae3568f128a7eb179028436ce4508f5734caca0794198c|1358195:ce36e5481c11d5bc3738a28959db96151de7a44b32d4fee910876e67a7dfeb6f|952347:98c58115ca27ab9029e8dabc1b3a5fc02d4c7c2ee2429d4094581f66bd744cb0|505185:78d19c220ef706b072bb1385097999e365c161ce179e4f170100820228ee3ab3
        rocky_trail|polyhaven-textures-ground-and-terrain-4|1076180:7f20d83cd4a67f9c38abf72f39f5a3749a962e90bdc156998be027b1227a5bd6|1398291:087b8912c8cf40a528965c4282a5b3e4be011da5790273ffcdb5bd2697bde7dd|1085984:4c1a5a64fad1049a9e9719a9af5f4b9d4eabef5307de81d7828f5170d0c4c172|418491:0509ab95fe3b38c62711bdfa481ce9d7becb8ad8e25fdf2ff6d8ffc2a94fb744
        dry_decay_leaves|polyhaven-textures-ground-and-terrain-2|756437:0dfdb176dff08d921391852ac150da7ddc82920035914fd667b3cab456fdf7a0|1072874:836a3a8c6d885e16b42c8d270235481ebea166e024941e81931ee8a7b7485c83|841918:acd21b76be41b9bd0a692487a7688a4056cc56f9991b07901de26c0726c4c8c2|415515:dcce9c80345aac9a8d421482f026b46ea5a732f5675555981adf3b5df19a1235
        cracked_red_ground|polyhaven-textures-ground-and-terrain|720673:36f41dc2e889c5473c784f3316baf6ac0d4f4e6ad21205781c60e767aa640644|1105496:2ca767265e31ee3be95c82ee8892cc1e278ce6655026915678c01aa58894c199|729394:86b45929c4d42909912fc73ac84cd9db1e4f7f40bb71733b9c60ab88d0cd060d|423384:04db111da428091a3e3b79203420b33b9e8e1deb0a878120656e0e50506945ea
        dry_river_pebbles|polyhaven-textures-ground-and-terrain-2|876327:fee6e37afda0396857e0b7ae79fb7eaf3aa40eab71fba0cbb66d43f258f564a6|1137689:6e266f6cde5ed79b103533bd14bb4a29fbb5966c00782790bd5db41d12ab4e97|795617:325d28a518b0dd302191aac834174e8abfe0ac77ccadd806f4d1f83007260434|363601:0356b989d8875c6c061ed78ff1f4e0551ffab11ab563e2fe9c50f8c988f726aa
        dry_riverbed_rock|polyhaven-textures-stone|1099450:5dc1fd5777f613451a703d2fc292d4a4e79987f90b991efa98c7ca02458c6a8a|1021996:d7d8acb52f0ca5bf29a5b7c43fe5b88ab89d3bc399b9f8cbe9f4d3e53828ff34|837134:bb948a4d7e6cf9c2d01b6283da7789b2550c148515f02a56d9dfb1cd8f0ca998|269491:b5a0cd29515ac750caadf24e9b73278356031449d47e2775c05e915e176c11f8
        dark_rock_02|polyhaven-textures-stone|592452:09cf66947bfe49fa1278ff341159063a43d96aae0bdf9f21536ff94feddef322|1028835:011bec5690fa6bba771e745603cbd400d4cbe21ae254af0330680b3a1a7d9a92|660892:769d8c8607b9b0cdfa588a550893a7ef041e2f058a406b18a31ae85693151a7c|206430:bfa40abd47a88f32af11900f04d2e21b85a09e2ce90c76efcb4dc8e2b69f79b1
        grass_ground|polyhaven-textures-ground-and-terrain-2|876584:a79cc5ed65af0f80261b39a383b64a8c5272c5144d724deb43dbc29f0e4cd19b|1310516:7000e2ccd479bb7b66dcdf4faef7b47554324566886314ca620cbf03e274e826|896135:b8c13e5972827dda6465fc98bbb8b3a0e67215bf8e864c729072fc9c1cc502ef|732755:7363f35a24809de03f965ca6afaf1786722473c5155b16548cd3f04ea25b3a95
        """;
}
