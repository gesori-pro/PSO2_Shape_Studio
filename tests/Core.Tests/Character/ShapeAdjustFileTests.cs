using System.Numerics;
using AquaModelLibrary.Data.PSO2.Aqua;
using Pso2ShapeStudio.Character;
using Pso2ShapeStudio.Formats;
using Pso2ShapeStudio.GameData;
using Pso2ShapeStudio.Rigging;

namespace Pso2ShapeStudio.Core.Tests.Character;

public sealed class ShapeAdjustFileTests
{
    private static string AqnPath => TestPaths.ReferenceAqn;
    private static string OriginalPath => TestPaths.ReferenceShape;
    private static string GoldenPath => TestPaths.GoldenShape;

    [Fact]
    public void CastBodyTableCoversEverySliderAndFinger()
    {
        var names = Proportions.BodyNodeNames("pl_rbd_400940_rm");
        Assert.Equal(172, names.Count);
        Assert.Equal(172, names.Values.Distinct().Count());
        Assert.Equal("pl_rbd_400940_rm", names[0]);
        Assert.Equal("camera_target", names[171]);
        foreach (var (name, id) in ShapeSliders.Groups.SelectMany(group => group.NodeIds))
            Assert.Equal(name, names[id]);

        var ids = names.ToDictionary(pair => pair.Value, pair => pair.Key);
        var groups = ShapeSliders.ConfigureGroups([], [new("elbow", "Elbow", "l_elbow", "r_elbow")], ids);
        var profile = new ShapeProfile { ["elbow"] = new(new Vector3(1.13f), Vector3.Zero, Vector3.Zero) };
        var motion = ShapeAdjustFile.Build(names, profile, null, groups).Motion;
        var saved = ShapeAdjustFile.Load(motion.GetBytesNIFL());
        Assert.Equal("l_elbow", saved.Adjustments[95].Name);
        Assert.Equal("r_elbow", saved.Adjustments[120].Name);
        Assert.Equal(profile["elbow"], saved.ToProfile(groups)["elbow"]);
        Assert.Equal([1u, 18u], saved.Motion.motionKeys[95].keyData.Single(k => k.keyType == 3).frameTimings);
        saved.Motion.motionKeys[95].keyData.RemoveAt(0);
        Assert.Null(saved.StandaloneNodeNames());
    }

    [Fact]
    public void EditingAnArmKeepsAsymmetryAndRejectsAnimations()
    {
        var names = Proportions.BodyNodeNames("pl_rbd_300050_rm");
        var original = ShapeAdjustFile.Build(names, new ShapeProfile(),
            new Dictionary<int, ShapeAdjustment>
            {
                [23] = new("l_upperarm", new Vector3(0.88f), Vector3.UnitX, null),
                [31] = new("r_upperarm", new Vector3(0.96f), Vector3.UnitZ, null),
                [74] = new("l_finger_00", new Vector3(0.71f), null, null),
            }, []).Motion;
        original.moHeader.endFrame = 120;
        foreach (var key in original.motionKeys.SelectMany(n => n.keyData).Where(k => k.keyCount == 2))
        {
            key.vector4Keys.Add(key.vector4Keys[1]);
            key.keyCount++;
            key.frameTimings.Add(1922);
        }
        var source = ShapeAdjustFile.Load(original.GetBytesNIFL());
        Assert.NotNull(source.StandaloneNodeNames());
        var profile = source.ToProfile();
        var noEdit = source.WithEdits(profile, ShapeSliders.Groups);
        Assert.Equal(original.GetBytesNIFL(), noEdit.Motion.GetBytesNIFL());
        profile["upperarm"] = profile["upperarm"] with { Scale = new Vector3(1.1f) };
        profile["hand"] = ShapeValue.Identity with { Position = Vector3.UnitY };
        var edited = source.WithEdits(profile, ShapeSliders.Groups);
        var saved = ShapeAdjustFile.Load(edited.Motion.GetBytesNIFL());
        Assert.Equal(120, saved.EndFrame);
        Assert.NotNull(saved.StandaloneNodeNames());
        Assert.Equal(new Vector3(1.1f), saved.Adjustments[31].Scale);
        Assert.Equal(Vector3.UnitZ, saved.Adjustments[31].Position);
        Assert.Equal(source.Adjustments[74], saved.Adjustments[74]);
        Assert.Equal(new Vector3(0.96f), source.Adjustments[31].Scale);
        var scale = saved.Motion.motionKeys[31].keyData.Single(k => k.keyType == 3);
        Assert.Equal([1u, 16u, 1922u], scale.frameTimings);
        scale.vector4Keys[2] = Vector4.Zero;
        Assert.Null(saved.StandaloneNodeNames());
        Assert.Throws<InvalidDataException>(() => saved.WithEdits(profile, ShapeSliders.Groups));
    }

    [ExternalDataFact("PSO2_GAME_DIR")]
    public void CastPartsUseTheBodyShapeTableEvenWithAShortLocalSkeleton()
    {
        var locator = new Pso2DataLocator(TestPaths.GameDirectory);
        foreach (var (part, group, id) in new[] { ("bd", "breast", 41), ("am", "hand", 27), ("lg", "thigh", 52) })
        {
            var file = locator.Resolve($"character/making_reboot/pl_{part}_400940.ice");
            Assert.NotNull(file);
            var archive = ModelArchiveLoader.Load(file.Path);
            var skeleton = archive.Skeleton!;
            var model = Assert.Single(archive.Models);
            Assert.Equal(4, model.TextureCount);
            Assert.Contains(model.Materials, m => m.ColorMapping.Red == Pso2ColorChannel.Cast1 &&
                m.ColorMapping.Alpha == Pso2ColorChannel.Cast4 && m.DiffuseTexture is not null);
            var preferred = ShapeSliders.PreferredCastGroup(model, skeleton);
            Assert.NotEqual("bodyroot", preferred);
            var profile = new ShapeProfile { [group] = new(new Vector3(1.1f), Vector3.Zero, Vector3.Zero) };
            var built = ShapeAdjustFile.Build(skeleton, profile);
            var saved = ShapeAdjustFile.Load(built.Motion.GetBytesNIFL());
            var names = saved.StandaloneNodeNames()!;
            Assert.Equal(172, names.Count);
            Assert.Equal(ShapeSliders.Groups.Single(g => g.Key == group).LeftBone, names[id]);
            Assert.Equal(profile[group], saved.ToProfile()[group]);
            var bone = skeleton.Bones.Single(b => b.Name == names[id]);
            if (part != "bd") Assert.NotEqual(id, bone.Index);
            var pose = ShapeSliders.Apply(skeleton, saved.ToProfile());
            Assert.NotEqual(Matrix4x4.Identity, pose.SkinMatrices[bone.Index]);
            Assert.Contains(archive.Models.SelectMany(m => m.Meshes), mesh =>
                mesh.Positions.Where((p, i) => Vector3.Distance(p, CpuSkinning.TransformPosition(
                    p, mesh.Weights[i], mesh.PaletteIndices[i], mesh.Palette, pose.SkinMatrices)) > 1e-5f).Any());
        }
    }

    [ExternalDataFact("PSO2_GAME_DIR")]
    public void CastPartStartsOnAWeightedJointWhenOnlyTheTwistIsUsed()
    {
        var locator = new Pso2DataLocator(TestPaths.GameDirectory);
        var legs = ModelArchiveLoader.Load(locator.Resolve("character/making_reboot/pl_lg_300870.ice")!.Path);
        Assert.Equal("thightw2", ShapeSliders.PreferredCastGroup(Assert.Single(legs.Models), legs.Skeleton!));
    }

    [ExternalDataFact("PSO2_GAME_DIR")]
    public void ExistingCastAdjustmentsKeepTheirOwnNamesAndUneditedTracks()
    {
        var locator = new Pso2DataLocator(TestPaths.GameDirectory);
        foreach (var (part, name, endFrame, group) in new[]
                 {
                     ("am_300050", "pl_rbd_300050_rm_sa.aqm", 120, "upperarm"),
                     ("bd_400870", "pl_rbd_400340_bd_sa.aqm", 1, "waist"),
                 })
        {
            var file = locator.Resolve($"character/making_reboot/pl_{part}.ice")!;
            var archive = ModelArchiveLoader.Load(file.Path);
            Assert.Equal(name, archive.ShapeAdjustName);
            var source = ShapeAdjustFile.Load(archive.ShapeAdjustData!);
            var profile = source.ToProfile();
            var raw = source.Motion.GetBytesNIFL();
            Assert.Equal(raw, source.WithEdits(profile, ShapeSliders.Groups).Motion.GetBytesNIFL());
            profile[group] = profile[group] with { Scale = new Vector3(1.17f) };
            var saved = ShapeAdjustFile.Load(source.WithEdits(profile, ShapeSliders.Groups).Motion.GetBytesNIFL());
            Assert.Equal(endFrame, saved.EndFrame);
            Assert.Equal(source.StandaloneNodeNames(), saved.StandaloneNodeNames());
            Assert.InRange(Vector3.Distance(profile[group].Scale, saved.ToProfile()[group].Scale), 0, 1e-5f);
            Assert.Equal(raw, source.Motion.GetBytesNIFL());
        }
    }

    [Theory]
    [InlineData(75, 35, -120)]
    [InlineData(-150, -75, 22)]
    public void StandaloneShapeKeepsNodeNamesAndRotationWithoutASkeleton(float x, float y, float z)
    {
        var names = Enumerable.Range(0, ShapeAdjustFile.NodeCount)
            .ToDictionary(id => id, id => id == 132 ? "spine1_2" : $"bone_{id}");
        var profile = new ShapeProfile();
        var value = new ShapeValue(new Vector3(1.05f, 1f, 1f), Vector3.Zero, new Vector3(x, y, z));
        profile["waist"] = value;
        var source = ShapeAdjustFile.Build(names, profile, null, ShapeSliders.Groups);
        var loaded = ShapeAdjustFile.Load(source.Motion.GetBytesNIFL());
        Assert.Equal(names.OrderBy(e => e.Key), loaded.StandaloneNodeNames()!.OrderBy(e => e.Key));
        var actual = loaded.ToProfile()["waist"];
        Assert.Equal(value.Scale, actual.Scale);
        Assert.InRange(Vector3.Distance(value.EulerDegrees, actual.EulerDegrees), 0f, 0.0001f);
    }

    [ExternalDataFact("PSO2_SHAPE_TEST_DATA")]
    public void OriginalAqmRoundTripPreservesEveryKeyValue()
    {
        var original = new AquaMotion(File.ReadAllBytes(OriginalPath));
        var serialized = original.GetBytesNIFL();
        var reloaded = new AquaMotion(serialized);
        AssertMotionsEqual(original, reloaded, 0f);
    }

    [ExternalDataFact("PSO2_SHAPE_TEST_DATA")]
    public void WaistProfileWithCarriedOutfitMatchesGoldenKeys()
    {
        var skeleton = AqnSkeleton.Load(AqnPath);
        var carried = ShapeAdjustFile.Load(OriginalPath);
        var profile = carried.ToProfile();
        profile["waist"] = new ShapeValue(new Vector3(1.35f), Vector3.Zero, Vector3.Zero);
        var built = ShapeAdjustFile.Build(skeleton, profile, carried.Adjustments);
        var bytes = built.Motion.GetBytesNIFL();
        var reloaded = new AquaMotion(bytes);
        var golden = new AquaMotion(File.ReadAllBytes(GoldenPath));

        Assert.Equal(172, reloaded.motionKeys.Count);
        AssertMotionsEqual(golden, reloaded, 1e-5f);
    }

    [ExternalDataFact("PSO2_SHAPE_TEST_DATA")]
    public void LoadMapsExistingAqmBackToSliderValues()
    {
        var profile = ShapeAdjustFile.Load(GoldenPath).ToProfile();
        var waist = profile["waist"];
        Assert.InRange(waist.Scale.X, 1.34999f, 1.35001f);
        Assert.InRange(waist.Scale.Y, 1.34999f, 1.35001f);
        Assert.InRange(waist.Scale.Z, 1.34999f, 1.35001f);
    }

    [ExternalDataFact("PSO2_SHAPE_TEST_DATA")]
    public void BodyRootYScaleWritesNodeOneAndRoundTrips()
    {
        var skeleton = AqnSkeleton.Load(AqnPath);
        var profile = new ShapeProfile
        {
            ["bodyroot"] = new ShapeValue(new Vector3(1f, 1.06f, 1f), Vector3.Zero, Vector3.Zero),
        };

        var built = ShapeAdjustFile.Build(skeleton, profile);
        var root = Assert.Contains(1, built.Adjustments);
        Assert.Equal("body_root", root.Name);
        Assert.Equal(new Vector3(1f, 1.06f, 1f), root.Scale);

        var reloaded = ShapeAdjustFile.Load(built.Motion.GetBytesNIFL()).ToProfile()["bodyroot"];
        Assert.InRange(reloaded.Scale.Y, 1.05999f, 1.06001f);
    }

    [ExternalDataFact("PSO2_SHAPE_TEST_DATA")]
    public void BodyRootIdentityRemovesCarriedHeightAdjustment()
    {
        var skeleton = AqnSkeleton.Load(AqnPath);
        var carried = new Dictionary<int, ShapeAdjustment>
        {
            [1] = new("body_root", new Vector3(1f, 1.08f, 1f), null, null),
        };

        var built = ShapeAdjustFile.Build(skeleton, new ShapeProfile(), carried);

        Assert.DoesNotContain(1, built.Adjustments.Keys);
    }

    [ExternalDataFact("PSO2_SHAPE_TEST_DATA")]
    public void CustomPairUsesSkeletonNodeIdsAndRoundTripsAsOneSlider()
    {
        var skeleton = AqnSkeleton.Load(AqnPath);
        var nodeIds = skeleton.Bones
            .Where(bone => bone.Index < ShapeAdjustFile.NodeCount)
            .ToDictionary(bone => bone.Name, bone => bone.Index, StringComparer.OrdinalIgnoreCase);
        var groups = ShapeSliders.ConfigureGroups(
            ShapeSliders.Groups.Select(group => group.Key),
            [new CustomShapeGroupDefinition(
                "custom_clavicle", "Custom Clavicle", "l_clavicle", "r_clavicle")],
            nodeIds);
        var profile = new ShapeProfile
        {
            ["custom_clavicle"] = new ShapeValue(
                new Vector3(1.1f, 1.2f, 1.3f),
                new Vector3(0.01f, 0.02f, 0.03f),
                new Vector3(5f, 10f, 15f)),
        };

        var built = ShapeAdjustFile.Build(skeleton, profile, groups: groups);
        var left = Assert.Contains(nodeIds["l_clavicle"], built.Adjustments);
        var right = Assert.Contains(nodeIds["r_clavicle"], built.Adjustments);
        Assert.Equal(profile["custom_clavicle"].Scale, left.Scale);
        Assert.Equal(ShapeSliders.MirrorPosition(profile["custom_clavicle"].Position), right.Position);

        var reloaded = ShapeAdjustFile.Load(built.Motion.GetBytesNIFL()).ToProfile(groups);
        Assert.InRange(reloaded["custom_clavicle"].Scale.X, 1.09999f, 1.10001f);
        Assert.InRange(reloaded["custom_clavicle"].Position.X, 0.00999f, 0.01001f);
    }

    private static void AssertMotionsEqual(AquaMotion expected, AquaMotion actual, float tolerance)
    {
        Assert.Equal(expected.moHeader.variant, actual.moHeader.variant);
        Assert.Equal(expected.moHeader.endFrame, actual.moHeader.endFrame);
        Assert.Equal(expected.motionKeys.Count, actual.motionKeys.Count);
        for (var nodeIndex = 0; nodeIndex < expected.motionKeys.Count; nodeIndex++)
        {
            var left = expected.motionKeys[nodeIndex];
            var right = actual.motionKeys[nodeIndex];
            Assert.Equal(left.mseg.nodeId, right.mseg.nodeId);
            Assert.Equal(left.keyData.Count, right.keyData.Count);
            for (var keyIndex = 0; keyIndex < left.keyData.Count; keyIndex++)
            {
                var leftKey = left.keyData[keyIndex];
                var rightKey = right.keyData[keyIndex];
                Assert.Equal(leftKey.keyType, rightKey.keyType);
                Assert.Equal(leftKey.dataType, rightKey.dataType);
                Assert.True(leftKey.vector4Keys.Count == rightKey.vector4Keys.Count,
                    $"node={nodeIndex}, key={leftKey.keyType}, expectedCount={leftKey.vector4Keys.Count}, actualCount={rightKey.vector4Keys.Count}");
                for (var valueIndex = 0; valueIndex < leftKey.vector4Keys.Count; valueIndex++)
                {
                    var a = leftKey.vector4Keys[valueIndex];
                    var b = rightKey.vector4Keys[valueIndex];
                    var error = Math.Max(
                        Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)),
                        Math.Max(Math.Abs(a.Z - b.Z), Math.Abs(a.W - b.W)));
                    Assert.True(error <= tolerance,
                        $"node={nodeIndex}, key={leftKey.keyType}, value={valueIndex}, error={error:G9}");
                }
            }
        }
    }
}
