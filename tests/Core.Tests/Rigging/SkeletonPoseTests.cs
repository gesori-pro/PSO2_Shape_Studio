using System.Numerics;
using AquaModelLibrary.Data.PSO2.Aqua;
using Pso2ShapeStudio.Formats;
using Pso2ShapeStudio.Rigging;

namespace Pso2ShapeStudio.Core.Tests.Rigging;

public sealed class SkeletonPoseTests
{
    private static string AqpPath => TestPaths.ReferenceAqp;
    private static string AqnPath => TestPaths.ReferenceAqn;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoScaleChildFollowsShearedParentPositionAndUnscaledAxes(bool turnAboutY)
    {
        var nodes = AquaNode.GenerateBasicAQN();
        var middle = nodes.nodeList[0];
        middle.parentId = 0;
        nodes.nodeList.Add(middle);
        var child = middle;
        child.parentId = 1;
        child.boneShort1 = 0x100;
        var offset = new Vector3(1, 2, 3);
        child.SetInverseBindPoseMatrixFromUninvertedMatrix(Matrix4x4.CreateTranslation(offset));
        nodes.nodeList.Add(child);
        var pose = new SkeletonPose(AqnSkeleton.Load(nodes.GetBytesNIFL(), "test.aqn"));

        var stretch = new Vector3(3, 1, 1);
        var axis = turnAboutY ? Vector3.UnitY : Vector3.UnitZ;
        var rotation = Quaternion.CreateFromAxisAngle(axis, MathF.PI / 4);
        pose.SetDelta(0, BoneDelta.Identity with { Scale = stretch });
        pose.SetDelta(1, BoneDelta.Identity with { Rotation = rotation });
        pose.Rebuild();

        var turn = Matrix4x4.CreateFromQuaternion(rotation);
        // Around Y, X and Z are sheared equally and keep their original roll.
        // Around Z, the stretched Y direction determines the child's rotation.
        var expected = turnAboutY ? turn : Matrix4x4.CreateRotationZ(MathF.Atan2(3, 1));
        expected.Translation = Vector3.Transform(offset, turn * Matrix4x4.CreateScale(stretch));
        AssertClose(expected, pose.WorldMatrices[2]);

        pose.SetDelta(1, BoneDelta.Identity);
        var animated = pose.WorldWithLocals(new Dictionary<int, Matrix4x4> { [1] = turn });
        AssertClose(expected, animated[2]);

        static void AssertClose(Matrix4x4 expected, Matrix4x4 actual) =>
            Assert.InRange(AqnSkeleton.MatrixMaximumDifference(expected, actual), 0, 1e-5f);
    }

    [ExternalDataFact("PSO2_SHAPE_TEST_DATA")]
    public void BindPoseSkinMatricesAndAllVerticesAreIdentity()
    {
        var skeleton = AqnSkeleton.Load(AqnPath);
        var pose = new SkeletonPose(skeleton);
        var model = AqpLoader.Load(AqpPath);

        var matrixMaximum = pose.SkinMatrices.Max(matrix =>
            AqnSkeleton.MatrixMaximumDifference(matrix, Matrix4x4.Identity));
        var vertexMaximum = 0f;
        var vertices = 0;

        foreach (var mesh in model.Meshes)
        {
            for (var index = 0; index < mesh.Positions.Length; index++)
            {
                var transformed = CpuSkinning.TransformPosition(
                    mesh.Positions[index],
                    mesh.Weights[index],
                    mesh.PaletteIndices[index],
                    mesh.Palette,
                    pose.SkinMatrices);
                vertexMaximum = Math.Max(vertexMaximum, Vector3.Distance(mesh.Positions[index], transformed));
                vertices++;
            }
        }

        Assert.Equal(78_973, vertices);
        Assert.True(matrixMaximum < 1e-5f, $"Bind skin matrix error was {matrixMaximum:G9}");
        Assert.True(vertexMaximum < 1e-5f, $"Bind vertex error was {vertexMaximum:G9}");
    }

    [ExternalDataFact("PSO2_SHAPE_TEST_DATA")]
    public void BreastScaleMovesWeightedVertices()
    {
        var skeleton = AqnSkeleton.Load(AqnPath);
        var pose = new SkeletonPose(skeleton);
        pose.SetDelta("l_breast", new BoneDelta(new Vector3(1.3f), Vector3.Zero, Quaternion.Identity));
        pose.Rebuild();
        var model = AqpLoader.Load(AqpPath);

        var moved = 0;
        foreach (var mesh in model.Meshes)
        {
            for (var index = 0; index < mesh.Positions.Length; index++)
            {
                var transformed = CpuSkinning.TransformPosition(
                    mesh.Positions[index], mesh.Weights[index], mesh.PaletteIndices[index], mesh.Palette, pose.SkinMatrices);
                if (Vector3.DistanceSquared(mesh.Positions[index], transformed) > 1e-12f)
                {
                    moved++;
                }
            }
        }

        Assert.True(moved > 0, "l_breast scale did not move any vertices.");
    }
}
