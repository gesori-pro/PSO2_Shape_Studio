using System.Numerics;
using AquaModelLibrary.Data.PSO2.Aqua;
using Pso2ShapeStudio.Formats;
using Pso2ShapeStudio.Rigging;

namespace Pso2ShapeStudio.Core.Tests.Rigging;

public sealed class SalonRigTests
{
    [Fact]
    public void ReusedAccessoryKeepsSeparateOffsetsWhenMovedToAFinger()
    {
        var nodes = AquaNode.GenerateBasicAQN("neck");
        var finger = nodes.nodeList[0];
        finger.parentId = 0;
        finger.boneName.SetString("l_finger_31");
        finger.SetInverseBindPoseMatrixFromUninvertedMatrix(Matrix4x4.CreateTranslation(1, 2, 3));
        nodes.nodeList.Add(finger);
        var body = AqnSkeleton.Load(nodes.GetBytesNIFL(), "body.aqn");
        var pose = new SkeletonPose(body);
        pose.SetDelta(0, BoneDelta.Identity with { Position = Vector3.UnitY });
        pose.Rebuild();
        var model = AqnSkeleton.Load(AquaNode.GenerateBasicAQN("model").GetBytesNIFL(), "part.aqn");
        var first = new SalonRig("accessory", model, new Dictionary<string, Matrix4x4>(),
            [("neck", "root")], 0);
        var second = first with
        {
            AttachPoint = 46,
            Locals = new Dictionary<string, Matrix4x4> { ["model"] = Matrix4x4.CreateTranslation(0, 0, 0.1f) }
        };
        var result = SalonRig.Pose(body, pose, [first, second]);
        Assert.Equal(4, result.Count);
        Assert.Equal(pose.SkinMatrices, result.Take(2));
        Assert.Equal(pose.WorldMatrices[0].Translation, result[2].Translation);
        Assert.Equal(pose.WorldMatrices[1].Translation + Vector3.UnitZ * 0.1f, result[3].Translation);
        Assert.Single(model.Bones);
    }
}
