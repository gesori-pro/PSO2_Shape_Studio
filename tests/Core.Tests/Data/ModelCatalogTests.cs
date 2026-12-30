using Microsoft.Data.Sqlite;
using Pso2ShapeStudio.GameData;

namespace Pso2ShapeStudio.Core.Tests.Data;

public sealed class ModelCatalogTests
{
    [Fact]
    public void ModManagerNames_ContainGlobalBasewearReference()
    {
        var item = ModManagerItemNames.Find("basewear", 201630);

        Assert.NotNull(item);
        Assert.Equal("N-コンバットジャケットT2[Ba]", item.Japanese);
        Assert.Equal("N-Combat Jacket T2 [Ba]", item.GlobalEnglish);
        Assert.Equal("Venatrix Body", ModManagerItemNames.Find("cast_body", 400940)?.GlobalEnglish);
        Assert.Equal(37_846, ModManagerItemNames.Count);
    }

    [Theory]
    [InlineData(1, "costume")]        // classic full outfit
    [InlineData(39999, "costume")]
    [InlineData(40000, "cast_body")]  // classic cast band
    [InlineData(59999, "cast_body")]
    [InlineData(105000, "setwear")]   // NGS T1 sets
    [InlineData(201630, "setwear")]   // NGS T2 sets
    [InlineData(299999, "setwear")]
    [InlineData(300000, "cast_body")] // NGS cast band
    [InlineData(400001, "cast_body")]
    [InlineData(500001, "setwear")]   // NGS genderless sets
    [InlineData(600001, "cast_body")]
    public void ClassifyCostumeId_SplitsByIdBand(int id, string expected)
    {
        Assert.Equal(expected, ModelCatalog.ClassifyCostumeId(id));
    }

    [Theory]
    [InlineData("basewear", "N-コンバットジャケットT2[Ba]", "N-Combat Jacket T2 [Ba]", "basewear")]
    [InlineData("basewear", "N-バニースーツ[Se]", "N-Bunny Suit [Se]", "setwear")]
    [InlineData("basewear", "N-バニースーツ[Se]", "", "setwear")]      // JP name only
    [InlineData("basewear", "", "N-Bunny Suit [Se]", "setwear")]      // EN name only
    [InlineData("basewear", "名前なし", "", "basewear")]               // no suffix -> stays
    [InlineData("outerwear", "N-何か[Se]", "", "outerwear")]           // only basewear refines
    public void RefineWearType_SplitsSetwearByNameSuffix(
        string objectType, string japanese, string english, string expected)
    {
        Assert.Equal(expected, ModelCatalog.RefineWearType(objectType, japanese, english));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(20000, false)]
    [InlineData(30000, false)]
    [InlineData(217300, true)]
    public void SetwearLinksIgnoreEmptyOuterwear(int? id, bool loaded) =>
        Assert.Equal(loaded, SalonIndex.HasOuterwear(id));

    [Fact]
    public void Search_WithWearWhitelist_ExcludesOtherCategories()
    {
        var root = Path.Combine(Path.GetTempPath(), $"pso2-catalog-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "objects.db");
        try
        {
            CreateDatabase(path);
            var catalog = new ModelCatalog(path);

            // A bare token that matches the hair record and both wear records.
            var unrestricted = catalog.Search("N-");
            Assert.Contains(unrestricted, record => record.ObjectType == "hair");

            var restricted = catalog.Search("N-", 100, ModelCatalog.WearObjectTypes);
            Assert.NotEmpty(restricted);
            Assert.All(restricted, record =>
                Assert.Contains(record.ObjectType, ModelCatalog.WearObjectTypes));
            Assert.DoesNotContain(restricted, record => record.ObjectType == "hair");
            Assert.Contains(restricted, record => record.ObjectType == "setwear");

            var parts = catalog.Search("400940", 100, ModelCatalog.WearObjectTypes, ngsCastOnly: true);
            Assert.Equal(["cast_arms", "cast_body", "cast_legs"], parts.Select(p => p.ObjectType));
            Assert.Equal("Venatrix Body", Assert.Single(catalog.Search("베나트릭스")).NameEnglish);
            Assert.Equal(400940, Assert.Single(catalog.Search("", 1, ["cast_arms"], ngsCastOnly: true)).Id);
            Assert.Equal(2, catalog.Search("", 100, ["cast_arms"]).Count);
            Assert.Equal(400940, Assert.Single(catalog.Search("", 1, ["cast_arms"], preferNgs: true)).Id);
            Assert.Equal("cast_arms", catalog.FindWearByFile("pl_am_400940_ex.ice")?.ObjectType);
            Assert.Equal("cast_body", catalog.FindWearByFile("pl_bd_400940.ice")?.ObjectType);
            Assert.Equal("cast_legs", catalog.FindWearByFile("pl_lg_400940.ice")?.ObjectType);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// legLength is the footwear factor the pose multiplies into body_root.
    /// Entries that have none - outerwear, and anything that is not worn on
    /// the legs - must read back as null rather than a silent 1.0, so the
    /// pose can tell "no adjustment" from "adjustment of exactly one".
    /// </summary>
    [Fact]
    public void LegLengthSurvivesTheRoundTripAndStaysNullWhenAbsent()
    {
        var root = Path.Combine(Path.GetTempPath(), $"pso2-catalog-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "objects.db");
        try
        {
            CreateDatabase(path);
            var catalog = new ModelCatalog(path);

            var basewear = catalog.FindByTypeAndId("basewear", 201630);
            Assert.NotNull(basewear);
            Assert.Equal(1.03341f, basewear.LegLength!.Value, 5);

            var setwear = catalog.FindByTypeAndId("setwear", 205990);
            Assert.Equal(1.09467f, setwear!.LegLength!.Value, 5);

            Assert.Null(catalog.FindByTypeAndId("hair", 110000)!.LegLength);
            Assert.Null(catalog.FindByTypeAndId("skin", 100000)!.LegLength);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FindByTypeAndId_ReturnsLinkedWearIds()
    {
        var root = Path.Combine(Path.GetTempPath(), $"pso2-catalog-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "objects.db");
        try
        {
            CreateDatabase(path);
            var catalog = new ModelCatalog(path);

            var setwear = catalog.FindByTypeAndId("setwear", 205990);
            Assert.NotNull(setwear);
            Assert.Equal(100400, setwear.LinkedOuterId);
            Assert.Null(setwear.LinkedInnerId);
            Assert.Equal(new ModelColorMapping(3, 4, 0, 0), setwear.ColorMapping);
            Assert.Null(catalog.FindByTypeAndId("setwear", 999999));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FindWearByFile_MatchesEitherHashOrTheExtractedName()
    {
        var root = Path.Combine(Path.GetTempPath(), $"pso2-catalog-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "objects.db");
        try
        {
            CreateDatabase(path);
            var catalog = new ModelCatalog(path);

            foreach (var file in new[]
            {
                @"G:\pso2_bin\data\win32\1e75629697436ed480353c3ebc1c59b3",
                @"G:\pso2_bin\data\win32\CF540EC3FF917CD65E9FD3E67F4FECFA",
                @"C:\extracted\pl_bw_201630_ex.ice",
                @"C:\extracted\PL_BW_201630.ice",
            })
            {
                var record = catalog.FindWearByFile(file);
                Assert.NotNull(record);
                Assert.Equal(201630, record.Id);
                Assert.Equal(1.03341f, record.LegLength!.Value, 5);
                Assert.Equal(new ModelColorMapping(3, 4, 0, 0), record.ColorMapping);
            }

            // Only wear: a hair file, and names that merely end alike, match nothing.
            Assert.Null(catalog.FindWearByFile(@"G:\pso2_bin\data\win32\c"));
            Assert.Null(catalog.FindWearByFile(@"C:\extracted\x_pl_bw_201630.ice"));
            Assert.Null(catalog.FindWearByFile(@"C:\extracted\unknown.ice"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Search_MatchesTypeIdNameAndHashTokens()
    {
        var root = Path.Combine(Path.GetTempPath(), $"pso2-catalog-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "objects.db");
        try
        {
            CreateDatabase(path);
            var catalog = new ModelCatalog(path);

            var byId = Assert.Single(catalog.Search("201630"));
            Assert.Equal("basewear", byId.ObjectType);
            Assert.Single(catalog.Search("basewear コンバット"));
            Assert.Single(catalog.Search("cf540ec3"));
            var skins = catalog.GetByObjectType("skin");
            Assert.Equal([100000, 200000], skins.Select(skin => skin.Id));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// An NGS-only install has win32reboot but no classic win32, so it passes
    /// the data-folder check and then has no character-making index to read.
    /// That used to surface as "Object reference not set to an instance of an
    /// object"; it has to name the actual problem instead.
    /// </summary>
    [Fact]
    public void BuildWithoutClassicDataReportsTheMissingIndex()
    {
        var root = Path.Combine(Path.GetTempPath(), $"pso2-ngsonly-{Guid.NewGuid():N}");
        var dataPath = Path.Combine(root, "pso2_bin", "data");
        // The reboot layout stores files as win32reboot/<2 hex>/<30 hex>.
        var rebootPrefix = Path.Combine(dataPath, "win32reboot", "ab");
        Directory.CreateDirectory(rebootPrefix);
        File.WriteAllBytes(
            Path.Combine(rebootPrefix, "0123456789abcdef0123456789abcd"), [0]);
        try
        {
            var validation = Pso2DataLocator.ValidateSelectedPath(dataPath);
            Assert.True(validation.IsValid, "an NGS-only layout still counts as a game folder");

            var locator = new Pso2DataLocator(validation.DataPath!);
            var exception = Assert.Throws<Pso2CharacterIndexMissingException>(
                () => ModelCatalog.BuildFromGame(locator, Path.Combine(root, "objects.db")));

            Assert.Contains(exception.ExpectedPath, exception.Message, StringComparison.Ordinal);
            Assert.Contains("win32", exception.ExpectedPath, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(root, "objects.db")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Selecting the data folder with a trailing separator used to shift the
    /// whole game-file lookup one level down - Directory.GetParent treats
    /// "...\data\\" as if it named something inside data, so every file was
    /// searched for under data\data and reported missing while the reported
    /// path still looked right.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("\\")]
    public void DataFolderResolvesTheSameWithOrWithoutATrailingSeparator(string suffix)
    {
        var root = Path.Combine(Path.GetTempPath(), $"pso2-trailing-{Guid.NewGuid():N}");
        var binPath = Path.Combine(root, "pso2_bin");
        var dataPath = Path.Combine(binPath, "data");
        Directory.CreateDirectory(Path.Combine(dataPath, "win32"));
        File.WriteAllBytes(
            Path.Combine(dataPath, "win32", new string('a', 32)), [0]);
        try
        {
            var validation = Pso2DataLocator.ValidateSelectedPath(dataPath + suffix);
            Assert.True(validation.IsValid, validation.Message);
            Assert.Equal(dataPath, validation.DataPath);

            var locator = new Pso2DataLocator(dataPath + suffix);
            Assert.Equal(dataPath, locator.DataPath);
            Assert.Equal(binPath, locator.BinPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void CreateDatabase(string path)
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA user_version=4;
            CREATE TABLE objects(
                object_type TEXT NOT NULL,
                id INTEGER NOT NULL,
                adjusted_id INTEGER NOT NULL,
                name_jp TEXT NOT NULL,
                name_en TEXT NOT NULL,
                file_name TEXT NOT NULL,
                hash TEXT NOT NULL,
                ex_file_name TEXT,
                ex_hash TEXT,
                linked_inner_id INTEGER,
                linked_outer_id INTEGER,
                color_red INTEGER NOT NULL,
                color_green INTEGER NOT NULL,
                color_blue INTEGER NOT NULL,
                color_alpha INTEGER NOT NULL,
                leg_length REAL,
                PRIMARY KEY(object_type, id)
            );
            INSERT INTO objects VALUES(
                'basewear', 201630, 201630, 'N-コンバットジャケットT2[Ba]', '',
                'character/making_reboot/pl_bw_201630.ice',
                '1e75629697436ed480353c3ebc1c59b3',
                'character/making_reboot_ex/pl_bw_201630_ex.ice',
                'cf540ec3ff917cd65e9fd3e67f4fecfa', NULL, NULL, 3, 4, 0, 0, 1.03341
            );
            INSERT INTO objects VALUES(
                'skin', 100000, 100000, 'ベースボディT1', 'Base Body T1',
                'character/making_reboot/pl_sk_100000.ice', 'a', NULL, NULL, NULL, NULL,
                11, 12, 0, 0, NULL
            );
            INSERT INTO objects VALUES(
                'skin', 200000, 200000, 'ベースボディT2', 'Base Body T2',
                'character/making_reboot/pl_sk_200000.ice', 'b', NULL, NULL, NULL, NULL,
                11, 12, 0, 0, NULL
            );
            INSERT INTO objects VALUES(
                'hair', 110000, 110000, 'N-ポニーテール', 'N-Ponytail',
                'character/making_reboot/pl_hr_110000.ice', 'c', NULL, NULL, NULL, NULL,
                17, 18, 0, 0, NULL
            );
            INSERT INTO objects VALUES(
                'setwear', 205990, 205990, 'N-ドレスセット', 'N-Dress Set',
                'character/making_reboot/pl_bd_205990.ice', 'd', NULL, NULL, NULL, 100400,
                3, 4, 0, 0, 1.09467
            );
            INSERT INTO objects VALUES
                ('cast_arms', 40001, 40001, '', 'Legacy Arms', 'character/making/pl_am_40001.ice',
                 'e', NULL, NULL, NULL, NULL, 0, 0, 0, 0, NULL),
                ('cast_arms', 400940, 400940, '', 'Venatrix Arms', 'character/making_reboot/pl_am_400940.ice',
                 'f', 'character/making_reboot_ex/pl_am_400940_ex.ice', 'g', NULL, NULL, 0, 0, 0, 0, NULL),
                ('cast_body', 400940, 400940, '', 'Venatrix Body', 'character/making_reboot/pl_bd_400940.ice',
                 'h', NULL, NULL, NULL, NULL, 0, 0, 0, 0, NULL),
                ('cast_legs', 400940, 400940, '', 'Venatrix Legs', 'character/making_reboot/pl_lg_400940.ice',
                 'i', NULL, NULL, NULL, NULL, 0, 0, 0, 0, NULL);
            ALTER TABLE objects ADD COLUMN name_local TEXT NOT NULL DEFAULT '';
            UPDATE objects SET name_local='베나트릭스 바디' WHERE object_type='cast_body' AND id=400940;
            """;
        command.ExecuteNonQuery();
    }
}
